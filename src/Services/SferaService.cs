using InsERT.Moria.Sfera;
using InsERT.Mox.Product;
using Microsoft.CSharp.RuntimeBinder;
// Extension methods for Sfera managers
using InsERT.Moria.ModelOrganizacyjny;
using InsERT.Moria.Asortymenty;
using InsERT.Moria.Klienci;
using InsERT.Moria.Dokumenty;
using InsERT.Moria.Logistyka;
using InsERT.Moria.Slowniki;
using InsERT.Moria.Finanse;
using InsERT.Moria.CennikiICeny;
using InsERT.Moria.Promocje;
using InsERT.Moria.Inwentaryzacja;
using InsERT.Moria.Deklaracje;
using InsERT.Moria.Intrastat;
using InsERT.Moria.KontrolaSkarbowa;
using InsERT.Moria.Raporty;
using InsERT.Moria.Wydruki;
using InsERT.Moria.HandelElektroniczny;
using InsERT.Moria.Naklejki;
using Microsoft.Extensions.Options;
using NexoSferaApi.Configuration;
using System.Collections.Concurrent;
using System.Windows.Forms;

namespace NexoSferaApi.Services;

/// <summary>
/// Sfera service that runs ALL SDK operations on a dedicated STA thread.
///
/// The InsERT Nexo SDK was designed for Windows desktop applications (Windows Forms, WPF)
/// which run on a Single-Threaded Apartment (STA) thread. Entity Framework 6 contexts
/// inside the SDK are NOT thread-safe and must be accessed from the same thread.
///
/// This service creates a persistent STA thread that handles:
/// 1. SDK initialization (connection, login, context setup)
/// 2. All subsequent SDK operations
///
/// This mimics how desktop apps like Artoit work - everything on one UI thread.
/// </summary>
public class SferaService : ISferaService, IDisposable
{
    private readonly SferaSettings _settings;
    private readonly ILogger<SferaService> _logger;
    private Uchwyt? _sfera;

    // Track currently logged-in operator for per-request operator switching
    private string? _currentNexoLogin;
    private string? _currentNexoPassword;

    // Dedicated STA thread for ALL SDK operations - mimics desktop app behavior
    private Thread? _sdkThread;
    private BlockingCollection<Action>? _workQueue;
    private readonly CancellationTokenSource _cts = new();
    private bool _threadStarted;
    private readonly object _threadLock = new();

    // WinForms application-level setup (SetCompatibleTextRenderingDefault in particular)
    // may only run once per process, BEFORE the first window handle is created.
    // With multiple pooled connections (one STA thread each) only the first thread may do it.
    private static int s_winFormsInitialized;

    // Current working context (warehouse/branch) - tracked so per-request tenant context
    // only touches the SDK when it actually changes. Accessed on the STA thread only.
    private string? _currentWarehouse;
    private string? _currentBranch;

    // The working context the connection started with: the configured default, else what the Sfera context held after
    // connect; null when it could not be read. Requests without their own value return the connection to it.
    private string? _startWarehouse;
    private string? _startBranch;

    // False when the SDK context may differ from _currentWarehouse/_currentBranch because a switch failed. The next
    // request then sets its value again (or is refused when that value is unknown).
    private bool _warehouseKnown = true;
    private bool _branchKnown = true;

    /// <summary>Cross-request state of this connection, partitioned per tenant (cleared on reconnect and dispose).</summary>
    public TenantStateStore TenantState { get; } = new();

    public bool IsConnected => _sfera != null;

    /// <summary>The database this connection is bound to.</summary>
    public string Database => _settings.Database;

    public SferaService(SferaSettings settings, ILogger<SferaService> logger)
    {
        _settings = settings;
        _logger = logger;
        StartSdkThread();
    }

    public SferaService(IOptions<SferaSettings> settings, ILogger<SferaService> logger)
        : this(settings.Value, logger)
    {
    }

    /// <summary>
    /// Starts the dedicated STA thread for SDK operations.
    /// This thread processes all SDK work items sequentially, just like a desktop app UI thread.
    /// CRITICAL: The thread must have WindowsFormsSynchronizationContext installed for EF6 to work!
    /// </summary>
    private void StartSdkThread()
    {
        lock (_threadLock)
        {
            if (_threadStarted) return;

            _workQueue = new BlockingCollection<Action>();

            _sdkThread = new Thread(() =>
            {
                _logger.LogInformation("SDK STA thread started (ThreadId: {ThreadId})", Environment.CurrentManagedThreadId);

                try
                {
                    // CRITICAL: Initialize Windows Forms context on this STA thread
                    // This is REQUIRED for Entity Framework 6 to work correctly!
                    // Without this, EF6 throws "Index was out of range" errors during document creation.
                    // Application-level setup may only run once per process (the SDK pool creates
                    // one SferaService per database) - SetCompatibleTextRenderingDefault throws
                    // if called after the first window handle exists.
                    if (Interlocked.Exchange(ref s_winFormsInitialized, 1) == 0)
                    {
                        Application.SetHighDpiMode(HighDpiMode.SystemAware);
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                    }

                    // Create a hidden form to initialize the SynchronizationContext
                    // This mimics how desktop apps (like Subiekt) initialize their UI thread
                    using var hiddenForm = new Form { Visible = false };
                    hiddenForm.Show();
                    hiddenForm.Hide();

                    _logger.LogInformation("SDK STA thread: WindowsFormsSynchronizationContext installed: {Context}",
                        SynchronizationContext.Current?.GetType().Name ?? "null");

                    _logger.LogInformation("SDK STA thread: Entering work loop");
                    foreach (var workItem in _workQueue.GetConsumingEnumerable(_cts.Token))
                    {
                        _logger.LogInformation("SDK STA thread: Picked up work item");
                        try
                        {
                            workItem();
                            _logger.LogInformation("SDK STA thread: Work item finished");
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Error executing SDK work item");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("SDK STA thread shutting down");
                }

                _logger.LogInformation("SDK STA thread exited");
            });

            _sdkThread.SetApartmentState(ApartmentState.STA);
            _sdkThread.IsBackground = true;
            _sdkThread.Name = "Nexo SDK STA Thread";
            _sdkThread.Start();
            _threadStarted = true;
        }
    }

    public async Task InitializeAsync()
    {
        // Run initialization on the dedicated STA thread
        await ExecuteOnSdkThreadAsync(() =>
        {
            if (_sfera != null) return;

            ConnectCore();
        });
    }

    public async Task ReinitializeAsync()
    {
        // Dispose the current connection (if any) and connect again - all on the STA thread,
        // so in-flight work items are never interleaved with the reconnect.
        await ExecuteOnSdkThreadAsync(() =>
        {
            if (_sfera != null)
            {
                try
                {
                    _sfera.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error disposing previous Sfera connection during reconnect");
                }

                _sfera = null;
                _currentNexoLogin = null;
                _currentNexoPassword = null;
                ForgetWorkingContext();
            }

            // Cached SDK data belongs to the previous connection.
            TenantState.Clear();

            ConnectCore();
        });
    }

    /// <summary>
    /// Establishes the Sfera connection, logs in the default operator and sets the working context.
    /// Must run on the SDK STA thread.
    /// </summary>
    private void ConnectCore()
    {
        try
        {
            _logger.LogInformation("Connecting to Sfera on STA thread (ThreadId: {ThreadId}): Server={Server}, Database={Database}",
                Environment.CurrentManagedThreadId, _settings.Server, _settings.Database);

            var menedzerPolaczen = new MenedzerPolaczen();

            DanePolaczenia danePolaczenia;
            if (_settings.UseWindowsAuth)
            {
                danePolaczenia = DanePolaczenia.Jawne(
                    serwer: _settings.Server,
                    baza: _settings.Database,
                    autentykacjaWindowsDoSerwera: true);
            }
            else
            {
                danePolaczenia = DanePolaczenia.Jawne(
                    serwer: _settings.Server,
                    baza: _settings.Database,
                    uzytkownikSerwera: _settings.SqlLogin,
                    hasloUzytkownikaSerwera: _settings.SqlPassword);
            }

            var productId = GetProductId(_settings.Product);
            _sfera = menedzerPolaczen.Polacz(danePolaczenia, productId);

            if (!_sfera.ZalogujOperatora(_settings.NexoLogin, _settings.NexoPassword))
            {
                throw new InvalidOperationException($"Failed to login operator: {_settings.NexoLogin}");
            }

            // Track the initial operator for per-request switching
            _currentNexoLogin = _settings.NexoLogin;
            _currentNexoPassword = _settings.NexoPassword;

            // Set working context - CRITICAL for document creation
            // SDK examples show this is required before any document operations
            SetWorkingContext();
            RememberStartingContext();

            _logger.LogInformation("Successfully connected to Sfera on STA thread");
            _logger.LogInformation("SDK STA thread: Initialization complete, thread ready for work items");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to Sfera");

            // Don't leave a half-initialized handle behind (e.g. connected but operator login failed) -
            // IsConnected must reflect a fully usable connection.
            try { _sfera?.Dispose(); } catch { /* best effort */ }
            _sfera = null;
            _currentNexoLogin = null;
            _currentNexoPassword = null;
            ForgetWorkingContext();

            throw;
        }
    }

    /// <summary>
    /// Executes an action on the dedicated SDK STA thread and waits for completion.
    /// RunContinuationsAsynchronously prevents continuations from running on the SDK thread.
    /// </summary>
    private Task ExecuteOnSdkThreadAsync(Action action)
    {
        if (_workQueue == null)
            throw new InvalidOperationException("SDK thread not started");

        // CRITICAL: RunContinuationsAsynchronously ensures that await continuations
        // don't run on the SDK thread, which would block it from processing more items
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _workQueue.Add(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        return tcs.Task;
    }

    /// <summary>
    /// Executes a function on the dedicated SDK STA thread and returns the result.
    /// RunContinuationsAsynchronously prevents continuations from running on the SDK thread.
    /// </summary>
    private Task<T> ExecuteOnSdkThreadAsync<T>(Func<T> func)
    {
        if (_workQueue == null)
            throw new InvalidOperationException("SDK thread not started");

        // CRITICAL: RunContinuationsAsynchronously ensures that await continuations
        // don't run on the SDK thread, which would block it from processing more items
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerId = Environment.CurrentManagedThreadId;

        _logger.LogInformation("ExecuteOnSdkThread: Adding work item from thread {CallerId}, queue count: {Count}",
            callerId, _workQueue.Count);

        _workQueue.Add(() =>
        {
            _logger.LogInformation("ExecuteOnSdkThread: Executing work item on thread {ThreadId}",
                Environment.CurrentManagedThreadId);
            try
            {
                var result = func();
                _logger.LogInformation("ExecuteOnSdkThread: Work item completed successfully");
                tcs.SetResult(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ExecuteOnSdkThread: Work item failed");
                tcs.SetException(ex);
            }
        });

        return tcs.Task;
    }

    public Uchwyt GetSfera()
    {
        if (_sfera == null)
        {
            throw new InvalidOperationException("Sfera is not initialized. Call InitializeAsync first.");
        }
        return _sfera;
    }

    /// <summary>
    /// Gets a manager by calling the corresponding extension method on Sfera
    /// Extension methods require static type resolution, cannot use dynamic
    /// </summary>
    public dynamic? GetManager(string managerMethodName)
    {
        if (_sfera == null)
        {
            throw new InvalidOperationException("Sfera is not initialized. Call InitializeAsync first.");
        }

        try
        {
            // Call extension methods on static Uchwyt type (not dynamic!)
            // Extension methods are resolved at compile time
            // Extension methods are in InsERT.Moria.* namespaces
            // They extend Uchwyt and must be called on static type (not dynamic!)
            return managerMethodName switch
            {
                // InsERT.Moria.Asortymenty
                "Asortymenty" => _sfera.Asortymenty(),
                "SzablonyAsortymentu" => _sfera.SzablonyAsortymentu(),
                "GrupyAsortymentu" => _sfera.GrupyAsortymentu(),
                "CechyAsortymentu" => _sfera.CechyAsortymentu(),
                "GrupyCechAsortymentu" => _sfera.GrupyCech(), // Alias for attribute groups
                "GrupyCech" => _sfera.GrupyCech(),
                // InsERT.Moria.Klienci
                "Podmioty" => _sfera.Podmioty(),
                "Grupy" => _sfera.Grupy(), // InsERT.Moria.Klienci.IGrupy
                "GrupyKontrahentow" => _sfera.Grupy(), // Alias for contractor groups
                "GrupyPodmiotow" => _sfera.Grupy(), // Alias for contractor groups
                // InsERT.Moria.Dokumenty
                "Dokumenty" => _sfera.Dokumenty(),
                "DokumentySprzedazy" => _sfera.DokumentySprzedazy(),
                "DokumentyZakupu" => _sfera.DokumentyZakupu(),
                "DokumentyElektroniczne" => _sfera.DokumentyElektroniczne(),
                "KorektyDokumentowSprzedazy" => _sfera.KorektyDokumentowSprzedazy(),
                "KorektyDokumentowZakupu" => _sfera.KorektyDokumentowZakupu(),
                // InsERT.Moria.Logistyka
                "Magazyny" => _sfera.Magazyny(),
                "WydaniaZewnetrzne" => _sfera.WydaniaZewnetrzne(),
                "PrzyjeciaZewnetrzne" => _sfera.PrzyjeciaZewnetrzne(),
                "WydaniaMiedzymagazynowe" => _sfera.WydaniaMiedzymagazynowe(),
                "PrzesunieciaMiedzymagazynowe" => _sfera.WydaniaMiedzymagazynowe(), // Alias
                "RozchodyWewnetrzne" => _sfera.RozchodyWewnetrzne(),
                "PrzychodyWewnetrzne" => _sfera.PrzychodyWewnetrzne(),
                "ZamowieniaOdKlientow" => _sfera.ZamowieniaOdKlientow(),
                "ZamowieniaDoDostawcow" => _sfera.ZamowieniaDoDostawcow(),
                "Oferty" => _sfera.Oferty(),
                // InsERT.Moria.Slowniki
                "StawkiVat" => _sfera.StawkiVat(),
                "JednostkiMiar" => _sfera.JednostkiMiar(),
                "Jednostki" => _sfera.JednostkiMiar(), // Alias
                "Waluty" => _sfera.Waluty(),
                // KursyWalut does not have an extension method - access via Waluty.Kursy or alternative
                "KursyWalut" => GetFirstExtensionManager("TabeleKursowWalut", "LinieKursowWalut"), // exchange rate tables (SDK: ITabeleKursowWalut)
                // FormyPlatnosci - try extension method, fallback to PodajObiektTypu
                "FormyPlatnosci" => GetFormyPlatnosciManager(),
                "SposobyPlatnosci" => GetFormyPlatnosciManager(), // Alias
                // InsERT.Moria.Cenniki
                "Cenniki" => _sfera.Cenniki(),
                "PoziomyCen" => _sfera.PoziomyCen(),
                // InsERT.Moria.Rabaty
                "Rabaty" => _sfera.Rabaty(),
                // InsERT.Moria.Finanse
                "OperacjeKasowe" => _sfera.OperacjeKasowe(),
                "OperacjeBankowe" => _sfera.OperacjeBankowe(),
                "Rozrachunki" => _sfera.Rozrachunki(),
                "StanowiskaKasowe" => _sfera.StanowiskaKasowe(),
                "RachunkiBankowe" => _sfera.RachunkiBankowe(),
                "RaportyKasowe" => _sfera.RaportyKasowe(),
                "WyciagiBankowe" => _sfera.WyciagiBankowe(),
                "RodzajeOperacjiKasowych" => _sfera.RodzajeOperacjiKasowych(),
                "RodzajeOperacjiBankowych" => _sfera.RodzajeOperacjiBankowych(),
                // InsERT.Moria.Klienci - Countries
                "Panstwa" => _sfera.Panstwa(),
                // InsERT.Moria.Inwentaryzacja - Stocktaking
                "SpisyInwentaryzacyjne" => _sfera.SpisyInwentaryzacyjne(),
                // InsERT.Moria.Deklaracje - Tax declarations
                "Deklaracje" => _sfera.Deklaracje(),
                // InsERT.Moria.DeklaracjeZUS - ZUS declarations (SDK 60.0.0: new creation methods)
                "DeklaracjeZUS" => _sfera.DeklaracjeZUS(),
                // InsERT.Moria.Intrastat - Intrastat declarations
                "DeklaracjeIntrastat" => _sfera.DeklaracjeIntrastat(),
                // InsERT.Moria.KontrolaSkarbowa - JPK (Jednolity Plik Kontrolny)
                "JednolitePlikiKontrolne" => _sfera.JednolitePlikiKontrolne(),
                "PaczkiJednolitychPlikowKontrolnych" => _sfera.PaczkiJednolitychPlikowKontrolnych(),
                "FabrykaDefinicjiJPK" => _sfera.FabrykaDefinicjiJPK(),
                "WersjeDefinicjiJPK" => _sfera.WersjeDefinicjiJPK(),
                "KonfiguracjeGeneratora" => _sfera.KonfiguracjeGeneratora(),
                // InsERT.Moria.Ksiegowosc - Accounting (SDK 60.0.0: accruals/deferrals)
                "RozliczeniaMiedzyokresowe" => _sfera.RozliczeniaMiedzyokresowe(),
                // InsERT.Moria.ProcesyKsiegowoKadrowe - Accounting/HR processes (SDK 60.0.0)
                "ProcesyKsiegowoKadrowe" => GetExtensionManager("ProcesyKsiegowoKadrowe"),
                // InsERT.Moria.Raporty - Reports
                "Raporty" => _sfera.Raporty(),
                // InsERT.Moria.Wydruki - Print templates
                "NaglowkiWydruku" => _sfera.NaglowkiWydruku(),
                "StopkiWydruku" => _sfera.StopkiWydruku(),
                "ParametryWydruku" => _sfera.ParametryWydruku(),
                "LogaWydruku" => _sfera.LogaWydruku(),
                // InsERT.Moria.HandelElektroniczny - E-commerce
                "KontaIntegracji" => _sfera.KontaIntegracji(),
                "OfertyInternetowe" => _sfera.OfertyInternetowe(),
                "ListyWysylkowe" => _sfera.ListyWysylkowe(),
                "PaczkiWysylkowe" => _sfera.PaczkiWysylkowe(),
                "GabarytyPaczki" => _sfera.GabarytyPaczki(),
                "GrupyOfert" => _sfera.GrupyOfert(),
                // InsERT.Moria.Naklejki - Labels
                "SzablonyNaklejek" => _sfera.SzablonyNaklejek(),
                // InsERT.Moria.Dokumenty.Logistyka - Logistics document configurations
                "Konfiguracje" => _sfera.Konfiguracje(),
                "StatusyDokumentow" => _sfera.StatusyDokumentow(),
                // E-invoice (KSeF) - use reflection to call extension methods
                "FabrykaGeneratorowEFaktury" => GetEInvoiceManager("FabrykaGeneratorowEFaktury"),
                "KoordynatorWysylaniaEFaktur" => GetEInvoiceManager("KoordynatorWysylaniaEFaktur"),
                // KSeF inbound: pulls e-invoices issued to my company into the DokumentyElektroniczne buffer
                "KoordynatorOdbioruEFaktur" => GetEInvoiceManager("KoordynatorOdbioruEFaktur"),
                "MenedzerImportuEFaktur" => GetEInvoiceManager("MenedzerImportuEFaktur"),
                // Production orders (kompletacja): ZPM = assembly, ZPR = disassembly
                "ZleceniaProdukcyjneMontowania" => GetExtensionManager("ZleceniaProdukcyjneMontowania"),
                "ZleceniaProdukcyjneRozkompletowania" => GetExtensionManager("ZleceniaProdukcyjneRozkompletowania"),
                // Settlement operations: no accessor - use Rozrachunki.Operacje (IOperacjeRozrachunkowe) on the Rozrachunki manager
                "OperacjeRozrachunkowe" => _sfera.Rozrachunki()?.Operacje,
                // E-commerce shipping orders (ZamowieniaWysylkowe) - InsERT.Moria.HandelElektroniczny
                "ZamowieniaWysylkowe" => GetExtensionManager("ZamowieniaWysylkowe"),
                // InsERT.Moria.Promocje - Promotions
                "Promocje" => _sfera.Promocje(),
                // InsERT.Moria.Kurierzy - Courier integrations
                "Kurierzy" => GetExtensionManager("Kurierzy"), // NOTE: no UchwytRozszerzenia accessor in SDK 61.1 (couriers are plugin integrations) - resolves to null
                // InsERT.Moria.SladRewizyjny - Audit trail
                "SladRewizyjny" => GetFirstExtensionManager("SladRewizyjny", "ZdarzeniaSladuRewizyjnego"), // SDK accessor: ZdarzeniaSladuRewizyjnego
                // InsERT.Moria.Komentarze - Comments
                "Komentarze" => _sfera.Komentarze(),
                // InsERT.Moria.BibliotekaZalacznikow - Attachments
                "BibliotekaZalacznikow" => _sfera.BibliotekaZalacznikow(),
                // InsERT.Moria.EwidencjaVAT - VAT records
                "ZapisyWEwidencjiVATSprzedazy" => GetFirstExtensionManager("ZapisyWEwidencjiVATSprzedazy", "ZapisyWEwidencjiVAT"), // SDK has one manager for both registers - filter by register type
                "ZapisyWEwidencjiVATZakupu" => GetFirstExtensionManager("ZapisyWEwidencjiVATZakupu", "ZapisyWEwidencjiVAT"),
                // InsERT.Moria.DokumentyDoKsiegowania - Documents for booking
                "DokumentyDoKsiegowania" => _sfera.DokumentyDoKsiegowania(),
                // InsERT.Moria.ImportKsiegowy - Accounting import
                "ImportKsiegowy" => GetFirstExtensionManager("ImportKsiegowy", "SchematyImportu"), // SDK accessor: SchematyImportu
                // InsERT.Moria.Kadry - Full HR
                "Pracownicy" => GetFirstExtensionManager("Pracownicy") ?? _sfera.Podmioty(), // employees are Podmioty in nexo (no Pracownicy accessor)
                "Umowy" => GetFirstExtensionManager("Umowy", "UmowyPracowniczeGr", "UmowyPracowniczeMGr"), // Gratyfikant (Gr) then micro (MGr)
                "Absencje" => GetExtensionManager("Absencje"), // NOTE: no employee-absence accessor in SDK 61.1 (only AbsencjeWlascicielskie = owner absences) - resolves to null
                // InsERT.Moria.Place - Payroll
                "ListyPlac" => GetFirstExtensionManager("ListyPlac", "ListyPlacGr", "ListyPlacMGr"),
                "RachunkiDoUmow" => GetFirstExtensionManager("RachunkiDoUmow", "RachunkiDoUmowPracowniczychGr", "RachunkiDoUmowPracowniczychMGr"),
                // InsERT.Moria.PolaWlasne2 - Custom fields v2
                "PolaWlasne" => GetFirstExtensionManager("PolaWlasne", "KonfiguracjePolWlasnych"), // SDK accessor: KonfiguracjePolWlasnych (PolaWlasne2)
                // InsERT.Moria.GaleriaZdjec - Photo gallery
                "GaleriaZdjec" => GetExtensionManager("GaleriaZdjec"), // NOTE: no global accessor in SDK 61.1 - galleries are per product: IAsortyment.PobierzGalerieZdjec()
                // InsERT.Moria.Kalendarze - Calendars
                "Kalendarze" => _sfera.Kalendarze(),
                // InsERT.Moria.ModelOrganizacyjny - Org structure
                "Oddzialy" => _sfera.Oddzialy(),
                "CentraKosztow" => GetExtensionManager("CentraKosztow"), // NOTE: no UchwytRozszerzenia accessor in SDK 61.1 - resolves to null
                // InsERT.Moria.Dzialania - Activities/CRM
                "Dzialania" => _sfera.Dzialania(),
                // InsERT.Moria.Procesy - Business processes
                "Procesy" => GetFirstExtensionManager("Procesy", "ProcesyOfertowe"), // SDK: ProcesyOfertowe (offer processes)
                // InsERT.Moria.Serwis - Service orders
                "ZleceniaSerwisowe" => _sfera.ZleceniaSerwisowe(),
                // InsERT.Moria.SrodkiTrwale - Fixed assets
                "SrodkiTrwale" => _sfera.SrodkiTrwale(),
                // InsERT.Moria.Pojazdy - Fleet management
                "Pojazdy" => _sfera.Pojazdy(),
                // InsERT.Moria.Archiwa - Archives
                "DaneArchiwalne" => GetFirstExtensionManager("DaneArchiwalne", "Archiwa"), // SDK accessor: Archiwa
                // InsERT.Moria.DowodyWewnetrzne - Internal documents
                "DowodyWewnetrzne" => _sfera.DowodyWewnetrzne(),
                // InsERT.Moria.SprawozdaniaFinansowe - Financial statements
                "SprawozdaniaFinansowe" => _sfera.SprawozdaniaFinansowe(),
                // InsERT.Moria.Uprawnienia - Permissions
                "Uprawnienia" => _sfera.Uprawnienia(),
                // InsERT.Moria.Remanenty - Remainders
                "Remanenty" => _sfera.Remanenty(),
                // InsERT.Moria.PPK - Employee Capital Plans
                "PPK" => GetFirstExtensionManager("PPK", "RaportyPPK", "ParametryPPK"), // ASSUMED: SDK exposes only RaportyPPK / ParametryPPK
                // InsERT.Moria.KlienciBiura - Office clients
                "KlienciBiura" => GetFirstExtensionManager("KlienciBiura", "WzorceKlientow"), // ASSUMED: SDK exposes WzorceKlientow / CennikiUslug, office clients themselves are Podmioty
                // InsERT.Moria.Komunikacja - Communication/notifications
                "Komunikacja" => GetFirstExtensionManager("Komunikacja", "WiadomosciSMS"),
                // InsERT.Moria.Parametry - System parameters
                "Parametry" => _sfera.Parametry(),
                // InsERT.Moria.OperacjeZewnetrzne - External operations
                "OperacjeZewnetrzne" => GetFirstExtensionManager("OperacjeZewnetrzne", "OperacjeZewnetrzneHistoria"),
                // InsERT.Moria.Urzadzenia - Devices (fiscal printers, readers)
                "Urzadzenia" => GetFirstExtensionManager("Urzadzenia", "UrzadzeniaZewnetrzne"), // SDK accessor: UrzadzeniaZewnetrzne
                // Aliases - map to the actual SDK manager methods
                "DokumentyHandlowe" => _sfera.DokumentySprzedazy(), // alias - same manager used for e-invoice generation
                "OfertyDlaKlientow" => _sfera.Oferty(), // alias - same manager
                _ => throw new ArgumentException($"Unknown manager: {managerMethodName}")
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting manager {MethodName}", managerMethodName);
            throw; // Re-throw so we can see the real error
        }
    }

    /// <summary>
    /// Gets FormyPlatnosci manager with fallback for different SDK versions.
    /// </summary>
    private dynamic? GetFormyPlatnosciManager()
    {
        if (_sfera == null) return null;

        // Try extension method first
        try
        {
            return _sfera.FormyPlatnosci();
        }
        catch (RuntimeBinderException)
        {
            _logger.LogInformation("FormyPlatnosci extension not available, trying PodajObiektTypu");
        }

        // Fallback: try getting via PodajObiektTypu with known interface names
        var interfaceNames = new[]
        {
            "InsERT.Moria.Slowniki.IFormyPlatnosci",
            "InsERT.Moria.Finanse.IFormyPlatnosci",
            "InsERT.Moria.IFormyPlatnosci"
        };

        foreach (var interfaceName in interfaceNames)
        {
            try
            {
                var result = GetManagerByType("InsERT.Moria", interfaceName);
                if (result != null)
                {
                    _logger.LogInformation("Got FormyPlatnosci via {Interface}", interfaceName);
                    return result;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to get FormyPlatnosci via {Interface}", interfaceName);
            }
        }

        _logger.LogWarning("FormyPlatnosci manager not available in this SDK version");
        return null;
    }

    /// <summary>
    /// Gets a manager by finding and invoking an extension method on Uchwyt via reflection.
    /// Searches ALL loaded InsERT.Moria.* assemblies for a static extension method with the given name
    /// that takes Uchwyt as its first parameter. This makes the code resilient to SDK version differences
    /// where extension methods may be defined in different assemblies.
    /// </summary>
    private dynamic? GetExtensionManager(string methodName)
    {
        if (_sfera == null) return null;

        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.FullName == null || !asm.FullName.Contains("InsERT.Moria")) continue;

            try
            {
                foreach (var type in asm.GetTypes())
                {
                    // Extension methods are defined in static classes
                    if (!type.IsClass || !type.IsAbstract || !type.IsSealed) continue;

                    var method = type.GetMethod(methodName,
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public,
                        null, new[] { typeof(InsERT.Moria.Sfera.Uchwyt) }, null);

                    if (method != null)
                    {
                        _logger.LogDebug("Found extension method {Method} in {Type}", methodName, type.FullName);
                        return method.Invoke(null, new object[] { _sfera });
                    }
                }
            }
            catch (System.Reflection.ReflectionTypeLoadException)
            {
                // Some assemblies may fail to load types - skip them
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error searching for {Method} in assembly {Assembly}", methodName, asm.FullName);
            }
        }

        _logger.LogWarning("Extension method {Method} not found on Uchwyt in any loaded InsERT.Moria assembly", methodName);
        return null;
    }

    /// <summary>
    /// Alias for GetExtensionManager - kept for backward compatibility with e-invoice code.
    /// </summary>
    private dynamic? GetEInvoiceManager(string methodName) => GetExtensionManager(methodName);

    /// <summary>
    /// Tries several UchwytRozszerzenia accessor names in order and returns the first that resolves.
    /// Used where the historical GetManager key does not match the real SDK accessor name
    /// (see docs/AUDIT-2026-09-04.md - "Broken manager keys").
    /// </summary>
    private dynamic? GetFirstExtensionManager(params string[] methodNames)
    {
        foreach (var name in methodNames)
        {
            try
            {
                var manager = GetExtensionManager(name);
                if (manager != null)
                {
                    return manager;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Extension manager {Name} not available", name);
            }
        }
        return null;
    }

    /// <summary>
    /// Gets a typed manager using reflection-based PodajObiektTypu&lt;T&gt;() call
    /// Use this for interfaces/services, not for standard managers
    /// </summary>
    public dynamic? GetManagerByType(string assemblyName, string typeName)
    {
        if (_sfera == null)
        {
            throw new InvalidOperationException("Sfera is not initialized. Call InitializeAsync first.");
        }

        // Find the type from loaded assemblies
        Type? managerType = null;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (asm.FullName != null && asm.FullName.Contains(assemblyName))
                {
                    managerType = asm.GetType(typeName);
                    if (managerType != null) break;
                }
            }
            catch { }
        }

        if (managerType == null)
        {
            _logger.LogWarning("Manager type {TypeName} not found in assembly {AssemblyName}", typeName, assemblyName);
            return null;
        }

        // Find the generic PodajObiektTypu method
        Type sferaType = _sfera.GetType();
        System.Reflection.MethodInfo? genericMethod = null;
        foreach (var m in sferaType.GetMethods())
        {
            if (m.Name == "PodajObiektTypu" && m.IsGenericMethod && m.GetParameters().Length == 0)
            {
                genericMethod = m;
                break;
            }
        }

        if (genericMethod == null)
        {
            _logger.LogWarning("PodajObiektTypu generic method not found on Sfera");
            return null;
        }

        // Create concrete method and invoke
        var concreteMethod = genericMethod.MakeGenericMethod(managerType);
        return concreteMethod.Invoke(_sfera, null);
    }

    /// <summary>
    /// Sets working context (warehouse, branch, cash register) - required before document operations
    /// SDK examples show this must be called after login and before any document creation
    /// </summary>
    private void SetWorkingContext()
    {
        if (_sfera == null) return;

        try
        {
            var kontekst = _sfera.Kontekst();

            // Set warehouse context
            if (!string.IsNullOrEmpty(_settings.DefaultWarehouse))
            {
                kontekst.UstawMagazynWedlugSymbolu(_settings.DefaultWarehouse);
                _currentWarehouse = _settings.DefaultWarehouse;
                _logger.LogInformation("Set warehouse context: {Warehouse}", _settings.DefaultWarehouse);
            }

            // Set branch context
            if (!string.IsNullOrEmpty(_settings.DefaultBranch))
            {
                kontekst.UstawOddzialWedlugSymbolu(_settings.DefaultBranch);
                _currentBranch = _settings.DefaultBranch;
                _logger.LogInformation("Set branch context: {Branch}", _settings.DefaultBranch);
            }

            // Set cash register context (optional)
            if (!string.IsNullOrEmpty(_settings.DefaultCashRegister))
            {
                kontekst.UstawStanowiskoKasoweWdlugSymbolu(_settings.DefaultCashRegister);
                _logger.LogInformation("Set cash register context: {CashRegister}", _settings.DefaultCashRegister);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to set working context. Document operations may fail.");
        }
    }

    /// <summary>
    /// Remembers the working context the connection starts with, so requests without their own warehouse or branch
    /// return the connection to it (<see cref="WorkingContextSwitch"/>). A configured default is the start; otherwise
    /// the value is read from the Sfera business context (<c>IKontekstBiznesowy</c>) after login. A value that cannot be
    /// read stays unknown (null), which makes requests that need it fail instead of run elsewhere. Must run on the SDK
    /// STA thread, after <see cref="SetWorkingContext"/>.
    /// </summary>
    private void RememberStartingContext()
    {
        string? contextWarehouse = null;
        string? contextBranch = null;
        try
        {
            var context = _sfera!.PodajObiektTypu<InsERT.Moria.IKontekstBiznesowy>();
            contextWarehouse = NullIfEmpty(context.Magazyn?.Symbol);
            contextBranch = NullIfEmpty(context.Oddzial?.Symbol);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the starting warehouse and branch from the Sfera context");
        }

        if (string.IsNullOrEmpty(_settings.DefaultWarehouse))
        {
            _startWarehouse = contextWarehouse;
            _currentWarehouse = contextWarehouse;
        }
        else
        {
            _startWarehouse = _settings.DefaultWarehouse;
        }

        if (string.IsNullOrEmpty(_settings.DefaultBranch))
        {
            _startBranch = contextBranch;
            _currentBranch = contextBranch;
        }
        else
        {
            _startBranch = _settings.DefaultBranch;
        }

        _warehouseKnown = true;
        _branchKnown = true;

        _logger.LogInformation("Connection {Database} starts in branch {Branch}, warehouse {Warehouse}",
            _settings.Database, _startBranch ?? "(unknown)", _startWarehouse ?? "(unknown)");

        static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Drops the tracked working context (disconnect): the next connect reads it again.</summary>
    private void ForgetWorkingContext()
    {
        _currentWarehouse = null;
        _currentBranch = null;
        _startWarehouse = null;
        _startBranch = null;
        _warehouseKnown = true;
        _branchKnown = true;
    }

    /// <summary>
    /// Switches to a different operator if credentials differ from current login.
    /// This enables per-request operator context based on API key credentials.
    /// Must be called on the SDK STA thread (inside ExecuteWithLockAsync).
    /// </summary>
    /// <param name="nexoLogin">The Nexo operator login (from API key claims)</param>
    /// <param name="nexoPassword">The Nexo operator password (from API key claims)</param>
    /// <returns>True if switch was successful or not needed, false if switch failed</returns>
    public bool SwitchOperatorIfNeeded(string? nexoLogin, string? nexoPassword)
    {
        if (_sfera == null) return false;

        // If no login specified or same as current, no switch needed
        if (string.IsNullOrEmpty(nexoLogin) || nexoLogin == _currentNexoLogin)
        {
            return true;
        }

        try
        {
            _logger.LogInformation("Switching operator from {Current} to {New}",
                (object?)_currentNexoLogin ?? "unknown", (object)nexoLogin);

            // Login new operator (ZalogujOperatora overwrites previous login - no explicit logout needed)
            if (!_sfera.ZalogujOperatora(nexoLogin, nexoPassword ?? ""))
            {
                _logger.LogError("Failed to login operator: {Login}. Attempting to restore previous operator.", (object)nexoLogin);

                // Try to restore the previous operator with ITS password (not the default one),
                // falling back to the default operator from settings.
                var restored = !string.IsNullOrEmpty(_currentNexoLogin)
                    && _sfera.ZalogujOperatora(_currentNexoLogin, _currentNexoPassword ?? "");

                if (!restored && _sfera.ZalogujOperatora(_settings.NexoLogin, _settings.NexoPassword))
                {
                    _currentNexoLogin = _settings.NexoLogin;
                    _currentNexoPassword = _settings.NexoPassword;
                }

                return false;
            }

            _currentNexoLogin = nexoLogin;
            _currentNexoPassword = nexoPassword;
            _logger.LogInformation("Successfully switched to operator: {Login}", (object)nexoLogin);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error switching operator to {Login}", (object)nexoLogin);
            return false;
        }
    }

    /// <summary>
    /// Gets the currently logged-in operator login.
    /// </summary>
    public string? GetCurrentOperatorLogin() => _currentNexoLogin;

    /// <summary>
    /// Direct (single-company) use: scoped to this database and the operator/context currently applied on it. In the
    /// multi-company setup the router supplies the request's tenant instead.
    /// </summary>
    public T GetTenantState<T>(string name, Func<T> factory) where T : class =>
        TenantState.GetOrAdd(TenantCacheKey.For(Database, _currentNexoLogin, _currentWarehouse, _currentBranch), name, factory);

    /// <summary>
    /// Ensures the requested operator is logged in; with no requested login, ensures the
    /// DEFAULT operator from settings (so a tenant switched by a previous request never
    /// leaks into requests authenticated with keys that don't override the operator).
    /// Must be called on the SDK STA thread.
    /// </summary>
    public bool EnsureOperator(string? requestedLogin, string? requestedPassword)
    {
        var targetLogin = string.IsNullOrEmpty(requestedLogin) ? _settings.NexoLogin : requestedLogin;
        var targetPassword = string.IsNullOrEmpty(requestedLogin) ? _settings.NexoPassword : (requestedPassword ?? "");

        if (targetLogin == _currentNexoLogin)
        {
            return true;
        }

        return SwitchOperatorIfNeeded(targetLogin, targetPassword);
    }

    /// <summary>
    /// Applies the per-request working context (warehouse/branch). With no requested values, returns the connection to
    /// its configured defaults, else to the context it started with (<see cref="WorkingContextSwitch"/>). Only touches
    /// the SDK when the context actually changes. Throws when the context cannot be set or restored, so the operation
    /// never runs in another tenant's context. Must be called on the SDK STA thread.
    /// </summary>
    public void ApplyRequestContext(string? requestedWarehouse, string? requestedBranch)
    {
        if (_sfera == null) return;

        var warehouse = WorkingContextSwitch.Decide("warehouse", requestedWarehouse, _settings.DefaultWarehouse,
            _startWarehouse, _currentWarehouse, _warehouseKnown);
        var branch = WorkingContextSwitch.Decide("branch", requestedBranch, _settings.DefaultBranch,
            _startBranch, _currentBranch, _branchKnown);

        foreach (var refused in new[] { warehouse, branch }.Where(part => part.Action == WorkingContextAction.Refuse))
        {
            _logger.LogError("Working context refused on database {Database}: {Refusal}", _settings.Database, refused.Refusal);
            throw new InvalidOperationException(refused.Refusal);
        }

        if (warehouse.Action == WorkingContextAction.Switch)
        {
            var symbol = warehouse.Target!;
            SwitchContext("warehouse", symbol, kontekst => kontekst.UstawMagazynWedlugSymbolu(symbol), known => _warehouseKnown = known);
            _currentWarehouse = symbol;
            _logger.LogInformation("Switched warehouse context to {Warehouse}", symbol);
        }

        if (branch.Action == WorkingContextAction.Switch)
        {
            var symbol = branch.Target!;
            SwitchContext("branch", symbol, kontekst => kontekst.UstawOddzialWedlugSymbolu(symbol), known => _branchKnown = known);
            _currentBranch = symbol;
            _logger.LogInformation("Switched branch context to {Branch}", symbol);
        }
    }

    /// <summary>
    /// One context switch. A failure marks the part unknown (the SDK may hold anything now) and throws, so the request
    /// does not run.
    /// </summary>
    private void SwitchContext(string part, string symbol, Action<KonfiguratorKontekstu> apply, Action<bool> setKnown)
    {
        try
        {
            apply(_sfera!.Kontekst());
            setKnown(true);
        }
        catch (Exception ex)
        {
            setKnown(false);
            _logger.LogError(ex, "Failed to switch the {Part} context to {Symbol} on database {Database}; the request was not run",
                part, symbol, _settings.Database);
            throw new InvalidOperationException(
                $"Could not switch the Nexo {part} to '{symbol}' for this API key: {ex.Message} The request was not run.", ex);
        }
    }

    private static ProductId GetProductId(string product)
    {
        return product.ToLower() switch
        {
            "subiekt" => ProductId.Subiekt,
            "rachmistrz" => ProductId.Rachmistrz,
            "rewizor" => ProductId.Rewizor,
            "gratyfikant" => ProductId.Gratyfikant,
            _ => ProductId.Subiekt
        };
    }

    /// <summary>
    /// Executes an SDK operation on the dedicated STA thread.
    /// All operations run sequentially on the same thread - just like a desktop app.
    /// No additional synchronization needed because the work queue serializes all operations.
    /// </summary>
    public Task<T> ExecuteWithLockAsync<T>(Func<T> operation)
    {
        return ExecuteOnSdkThreadAsync(operation);
    }

    /// <summary>
    /// Executes an async SDK operation on the dedicated STA thread.
    /// The STA thread has a WindowsFormsSynchronizationContext, so await continuations inside
    /// the operation are posted back to this thread - they can only run if the message queue
    /// is pumped. Blocking with GetResult() alone would therefore deadlock; we pump messages
    /// (Application.DoEvents) while waiting so posted continuations execute on the STA thread.
    /// </summary>
    public async Task<T> ExecuteWithLockAsync<T>(Func<Task<T>> operation)
    {
        return await ExecuteOnSdkThreadAsync(() =>
        {
            var task = operation();
            while (!task.IsCompleted)
            {
                Application.DoEvents();
                if (!task.IsCompleted)
                {
                    Thread.Sleep(1);
                }
            }
            return task.GetAwaiter().GetResult();
        });
    }

    /// <summary>
    /// Gets the database connection string built from SferaSettings.
    /// Used for diagnostic ADO.NET queries.
    /// </summary>
    /// <param name="forLegacySqlClient">If true, builds connection string compatible with System.Data.SqlClient (no TrustServerCertificate)</param>
    public string? GetConnectionString(bool forLegacySqlClient = false)
    {
        if (!IsConnected) return null;

        try
        {
            if (forLegacySqlClient)
            {
                // System.Data.SqlClient doesn't support TrustServerCertificate
                var legacyBuilder = new System.Data.SqlClient.SqlConnectionStringBuilder
                {
                    DataSource = _settings.Server,
                    InitialCatalog = _settings.Database
                };

                if (_settings.UseWindowsAuth)
                {
                    legacyBuilder.IntegratedSecurity = true;
                }
                else
                {
                    legacyBuilder.UserID = _settings.SqlLogin;
                    legacyBuilder.Password = _settings.SqlPassword;
                    legacyBuilder.IntegratedSecurity = false;
                }

                return legacyBuilder.ConnectionString;
            }

            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
            {
                DataSource = _settings.Server,
                InitialCatalog = _settings.Database
            };

            if (_settings.UseWindowsAuth)
            {
                builder.IntegratedSecurity = true;
            }
            else
            {
                builder.UserID = _settings.SqlLogin;
                builder.Password = _settings.SqlPassword;
                builder.IntegratedSecurity = false;
            }

            builder.TrustServerCertificate = true;
            return builder.ConnectionString;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error building connection string");
            return null;
        }
    }

    public void Dispose()
    {
        TenantState.Clear();

        // Signal the SDK thread to stop
        _cts.Cancel();
        _workQueue?.CompleteAdding();

        // Wait for the thread to finish (with timeout)
        if (_sdkThread?.IsAlive == true)
        {
            if (!_sdkThread.Join(TimeSpan.FromSeconds(5)))
            {
                _logger.LogWarning("SDK thread did not exit gracefully within timeout");
            }
        }

        // Dispose Sfera on the SDK thread if possible, otherwise just dispose
        try
        {
            _sfera?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error disposing Sfera");
        }

        _sfera = null;
        _workQueue?.Dispose();
        _cts.Dispose();
    }
}
