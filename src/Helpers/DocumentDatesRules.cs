using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The checks of <c>PUT /api/documents/{id}/dates</c> that need no SDK: the request, the invoice's facts as read from
/// Nexo (<see cref="DocumentFacts"/>), the invoice as Nexo holds it after the change and before the save
/// (<see cref="Snapshot"/>), the numbering period, the VAT register period, and what Nexo kept after the save.
/// <see cref="DocumentDatesWriter"/> runs them; any refusal saves nothing.
/// </summary>
/// <remarks>
/// <para>
/// Renumbering is Nexo's own (SDK 62.0.0.9537, IL of <c>InsERT.Moria.Numeracja.ObslugaNumeracji</c> and
/// <c>InsERT.Moria.Dokumenty.Logistyka.DokumentPart</c>): a saved document's numbering is initialised from its number
/// (<c>DokumentPart.Initialized</c> → <c>ZainicjujObslugeNumeracji</c> → <c>Zainicjalizuj</c>, which keeps it as
/// <c>OryginalnaSygnatura</c>). A change of a property that is part of the number (<c>DokumentPart.AnyPropertyChanged</c>
/// → <c>ObsluzPoZmianieWartosci</c>, <c>IZrodloNumerow.CzyElementNumeru</c>) reserves a number in the counter of the new
/// value and adds the info "Zaktualizowano rezerwacje numeru po zmianie kontekstu nadawanych numerów"; the save
/// (<c>ObsluzZapis</c>, editing mode) releases the original number (<c>ZwolnijOryginalnyNumer</c>) and approves the new one
/// (<c>ZatwierdzRezerwacje</c>). This is the path the Subiekt window takes when the date of a saved FZ is changed.
/// </para>
/// <para>
/// So the bridge never numbers anything itself: it sets the dates, reads the number Nexo shows
/// (<c>IObiektNumerowany.PodajPodgladNumeru</c>), and refuses when that number is not in the period of the corrected
/// numbering date. A stated <see cref="DocumentDatesRequest.Number"/> goes through <c>IObiektNumerowany.ZarezerwujNumer(int)</c>,
/// like <c>documentNumber</c> on new sales documents.
/// </para>
/// </remarks>
public static class DocumentDatesRules
{
    /// <summary>The document symbols this endpoint changes; <c>GET /api/documents/capabilities</c> → <c>documentDates</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedSymbols = new[] { "FZ" };

    /// <summary>The body fields; <c>GET /api/documents/capabilities</c> → <c>documentDatesFields</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedFields = new[]
    {
        "issueDate", "entryDate", "saleDate", "dueDate", "number", "expectedNumber", "acceptVatFlagChanges",
        "acceptOldDateInLockedPeriod", "expectedDuplicateIds", "validateOnly"
    };

    /// <summary>Most ids accepted in <c>expectedDuplicateIds</c>.</summary>
    public const int MaxExpectedDuplicates = 50;

    /// <summary>Nexo's company currency in Poland; an invoice in another one is refused (its exchange rate follows the dates).</summary>
    public const string SystemCurrency = "PLN";

    /// <summary><c>RodzajPlatnosci.Odroczona</c>.</summary>
    public const byte Deferred = 3;

    /// <summary>Earliest date accepted in any field.</summary>
    public static readonly DateTime Earliest = new(2000, 1, 1);

    /// <summary>A due date may lie at most this many days after the issue date.</summary>
    public const int MaxDueDays = 3650;

    /// <summary>Highest stated sequence number accepted.</summary>
    public const int MaxNumber = 999_999;

    /// <summary>Longest <c>expectedNumber</c> (<c>Sygnatura.PelnaSygnatura</c> is nvarchar(64)).</summary>
    public const int MaxNumberLength = 64;

    /// <summary>
    /// <c>DokumentDoKsiegowania.StatusKsiegowy</c> values that refuse a change: 3 "W przygotowaniu", 4 "Zatwierdzony",
    /// 5 "Zaksięgowany" (Dokumentacja_bazy_danych_nexo, table DokumentyDoKsiegowania).
    /// </summary>
    public static readonly IReadOnlyList<byte> LockingBookingStatuses = new byte[] { 3, 4, 5 };

    /// <summary><c>DokumentDoKsiegowania.StatusWysylki</c> 2 "Wysłany": the document went to the accounting office.</summary>
    public const byte SentToOffice = 2;

    /// <summary>
    /// <c>StatusKSeF</c> values of a document sent to KSeF or on its way there (the same list as
    /// <see cref="DocumentPaymentTermsRules.SentKsefStatuses"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> SentKsefStatuses = new[]
    {
        "WTrakcieWysylania", "Wyslano", "PrzyjetoWKsef", "PobranoUPO", "NumerNadanyRecznie"
    };

    /// <summary>Symbols of warehouse documents: an FZ linked to one of them as "related" has its own stock document.</summary>
    public static readonly IReadOnlyList<string> WarehouseSymbols = new[] { "PZ", "WZ", "PW", "RW", "MMW", "MMP", "KPZ", "KWZ" };

    /// <summary>JSON names of the dates, in the order they are reported.</summary>
    public const string IssueField = "issueDate";

    /// <inheritdoc cref="IssueField"/>
    public const string EntryField = "entryDate";

    /// <inheritdoc cref="IssueField"/>
    public const string SaleField = "saleDate";

    /// <inheritdoc cref="IssueField"/>
    public const string WarehouseField = "warehouseDate";

    /// <inheritdoc cref="IssueField"/>
    public const string DueField = "dueDate";

    /// <summary>JSON name of the number.</summary>
    public const string NumberField = "number";

    /// <summary>Name of the settlement's due date (<c>Rozrachunek.TerminPlatnosci</c>) in warnings.</summary>
    public const string SettlementDueField = "settlementDueDate";

    /// <summary>A due date more than this many days from the issue date is reported (a year typo, e.g. 2924).</summary>
    public const int DistantDueDays = 365;

    /// <summary>
    /// Another purchase invoice of the supplier (<c>FZ*</c>) with its number, supplier invoice number and branch
    /// (<c>MiejsceWprowadzenia.Symbol</c>).
    /// </summary>
    public sealed record SupplierInvoice(int Id, string? Number, string? ExternalNumber, bool Canceled, string? Branch = null);

    /// <summary>
    /// The duplicate check as a key granted some branches may see it: the matches in its branches (<see cref="Visible"/>,
    /// cancelled ones included) and whether an active match sits in a branch it was not granted (<see cref="HiddenActive"/>).
    /// A hidden match blocks the save like a visible one, but nothing of it is said: not its id, number or count.
    /// </summary>
    public sealed record DuplicateCheck(IReadOnlyList<SupplierInvoice> Visible, bool HiddenActive)
    {
        /// <summary>Active matches the key may see.</summary>
        public IReadOnlyList<SupplierInvoice> VisibleActive => Visible.Where(i => !i.Canceled).ToList();

        /// <summary>true when the change is refused with 409.</summary>
        public bool Blocks => HiddenActive || Visible.Any(i => !i.Canceled);
    }

    /// <summary>One payment of the invoice (<c>PlatnoscDokumentu</c>) and whether a finance document (KP/KW, bank operation) belongs to it.</summary>
    public sealed record Payment(int Id, byte Kind, decimal Amount, DateTime? DueDate, int? DueDays, bool HasFinanceDocument);

    /// <summary>
    /// A document Nexo links to the invoice (<see cref="DocumentLinks"/> relation names), with the unit that decides
    /// whether a key may see it (<see cref="Link"/>).
    /// </summary>
    public sealed record LinkedDocument(int Id, string? Symbol, string? Number, string Relation, DateTime? Date)
        : DocumentPartyRules.LinkedDocument(Id, Symbol, Number, Relation);

    /// <summary>
    /// <see cref="DocumentPartyRules.Link"/> with the document's date, which is withheld like its id and number when the
    /// key may not see it.
    /// </summary>
    public static DocumentDatesLinkDto Link(LinkedDocument document, IReadOnlyCollection<string> grantedBranches)
    {
        var link = DocumentPartyRules.Link(document, grantedBranches);
        return new DocumentDatesLinkDto
        {
            Id = link.Id,
            Number = link.Number,
            Symbol = link.Symbol,
            RelationType = link.RelationType,
            Accessible = link.Accessible,
            Date = link.Accessible ? document.Date : null,
        };
    }

    /// <summary>
    /// What Nexo holds for the invoice, read in SQL before anything is opened: number and its sequence, the four header
    /// dates, cancelled, currency, branch, KSeF number and status, settlement (amount, remaining, settlement entries),
    /// payments, corrections (KFZ), booking (<c>DokumentDoKsiegowania</c> status, result type, send status), trade
    /// transaction, Subiekt's period lock date (<c>BlokadaOkresowObrachunkowych.DoSubiekt</c>; Nexo refuses a document
    /// dated on or before it), linked documents, the accounting lock date (<c>Do</c>, a warning only), whether the lock
    /// could not be read (a refusal), the settlement's due date, the supplier invoice number and the supplier, and the date
    /// Nexo's period lock follows for this document type (<see cref="LockDateField"/>: <c>entryDate</c> for
    /// <c>DataDlaBlokadyOkresu.DataOtrzymania</c>, <c>issueDate</c> for <c>DataOryginalu</c>; read through
    /// <c>IParametryDokumentow.RodzajDatyDlaBlokadyOkresu(IKonfiguracjaObowiazujaca)</c>) or that it could not be read.
    /// </summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        int? Sequence,
        DateTime? IssueDate,
        DateTime EntryDate,
        DateTime? SaleDate,
        DateTime? WarehouseDate,
        bool Canceled,
        string? Currency,
        string? Branch,
        string? KsefNumber,
        string? KsefStatus,
        int? SettlementId,
        decimal SettlementAmount,
        decimal SettlementRemaining,
        int SettlementEntries,
        IReadOnlyList<Payment> Payments,
        int Corrections,
        byte? BookingStatus,
        byte? BookingResultType,
        byte? BookingSendStatus,
        string? Transaction,
        DateTime? LockDate,
        IReadOnlyList<LinkedDocument> Linked,
        DateTime? AccountingLockDate = null,
        bool LockUnreadable = false,
        DateTime? SettlementDueDate = null,
        string? ExternalNumber = null,
        int? SupplierId = null,
        string? LockDateField = null,
        bool LockSettingUnreadable = false);

    /// <summary>
    /// The invoice's number and dates at one moment: before the change, after it (in memory), or saved. With the two VAT
    /// flags Nexo re-evaluates when the issue date of a purchase document changes (<c>DokumentPart.DataWydaniaWystawienia
    /// OfDokumentChanged</c> → <c>UstawZnacznikWymaganejPodzielonejPlatnosci</c>, <c>UstawVatPodlegaOdliczeniu</c>, IL):
    /// <c>Dokument.VatPodlegaOdliczeniu</c> and <c>WymagaPodzielonejPlatnosci</c>; null when not read. Also the numbering
    /// counter (<c>Sygnatura.IdLicznika</c>), the settlement's due date (<c>Rozrachunek.TerminPlatnosci</c>; in the planned
    /// snapshot still the old value, with <see cref="SettlementRebuiltOnSave"/> when the payment's due date changed,
    /// because Nexo rebuilds the settlement only on save) and the VAT exemption reason (<c>PrzyczynaZwolnieniaVAT.Nazwa</c>).
    /// </summary>
    public sealed record Snapshot(
        string? Number,
        int? Sequence,
        DateTime? IssueDate,
        DateTime? EntryDate,
        DateTime? SaleDate,
        DateTime? WarehouseDate,
        DateTime? DueDate,
        int? DueDays,
        bool? VatDeductible = null,
        bool? SplitPayment = null,
        int? Counter = null,
        DateTime? SettlementDueDate = null,
        string? VatExemption = null,
        bool SettlementRebuiltOnSave = false);

    /// <summary>The snapshot of the facts, as read before the change.</summary>
    public static Snapshot Of(DocumentFacts facts) => new(
        facts.Number,
        facts.Sequence,
        facts.IssueDate,
        facts.EntryDate,
        facts.SaleDate,
        facts.WarehouseDate,
        facts.Payments.Count == 1 ? facts.Payments[0].DueDate : null,
        facts.Payments.Count == 1 ? facts.Payments[0].DueDays : null,
        SettlementDueDate: facts.SettlementDueDate);

    /// <summary>
    /// Checks of the request that need no SDK, one message per problem, prefixed with the field. Fields the endpoint does
    /// not know are refused, not ignored. <paramref name="today"/>: the bridge host's date.
    /// </summary>
    public static List<string> CheckRequest(DocumentDatesRequest request, DateTime today)
    {
        var errors = new List<string>();
        errors.AddRange((request.UnknownFields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => $"{key}: not applied by this endpoint (fields: {string.Join(", ", SupportedFields)})."));

        if (request.IssueDate == null && request.EntryDate == null && request.SaleDate == null && request.DueDate == null
            && request.Number == null)
        {
            errors.Add("Send at least one of issueDate, entryDate, saleDate, dueDate, number.");
        }

        CheckDate(errors, IssueField, request.IssueDate, today.Date);
        CheckDate(errors, EntryField, request.EntryDate, today.Date);
        CheckDate(errors, SaleField, request.SaleDate, today.Date);
        CheckDate(errors, DueField, request.DueDate, null);

        if (request.IssueDate is DateTime issue && request.EntryDate is DateTime entry && entry.Date < issue.Date)
        {
            errors.Add($"entryDate: {Day(entry)} is before issueDate {Day(issue)}; an invoice is received on or after its date.");
        }

        if (request.IssueDate is DateTime issued && request.DueDate is DateTime due)
        {
            if (due.Date < issued.Date)
            {
                errors.Add($"dueDate: {Day(due)} is before issueDate {Day(issued)}.");
            }
            else if ((due.Date - issued.Date).TotalDays > MaxDueDays)
            {
                errors.Add($"dueDate: more than {MaxDueDays} days after issueDate.");
            }
        }

        if (request.Number is int number)
        {
            if (number < 1 || number > MaxNumber)
            {
                errors.Add($"number: must be between 1 and {MaxNumber}.");
            }

            if (request.EntryDate == null && request.IssueDate == null)
            {
                errors.Add("number: send it with the corrected date that moves the invoice into another numbering period " +
                           "(entryDate); the number stays otherwise.");
            }
        }

        if (request.ExpectedDuplicateIds is { } expectedDuplicates)
        {
            if (expectedDuplicates.Count > MaxExpectedDuplicates)
            {
                errors.Add($"expectedDuplicateIds: at most {MaxExpectedDuplicates} ids.");
            }
            else if (expectedDuplicates.Any(i => i <= 0))
            {
                errors.Add("expectedDuplicateIds: every id must be greater than 0.");
            }
            else if (expectedDuplicates.Distinct().Count() != expectedDuplicates.Count)
            {
                errors.Add("expectedDuplicateIds: each id once.");
            }
        }

        if (request.ExpectedNumber != null && string.IsNullOrWhiteSpace(request.ExpectedNumber))
        {
            errors.Add("expectedNumber: must not be empty.");
        }
        else if (request.ExpectedNumber is { Length: > MaxNumberLength })
        {
            errors.Add($"expectedNumber: at most {MaxNumberLength} characters.");
        }
        else if (request.ExpectedNumber == null && !request.ValidateOnly)
        {
            errors.Add("expectedNumber: required to save; send the invoice's current number (e.g. \"FZ 2924/11/1\"), " +
                       "or validateOnly: true.");
        }

        return errors;
    }

    /// <summary>
    /// The 409 message when the invoice's number is not <c>expectedNumber</c> (letter case and every whitespace ignored),
    /// null when it is or none was sent.
    /// </summary>
    public static string? CheckExpected(DocumentDatesRequest request, DocumentFacts document) =>
        request.ExpectedNumber == null || SameNumber(request.ExpectedNumber, document.Number)
            ? null
            : $"expectedNumber: {Name(document)} has number {document.Number ?? "(none)"}, the request expects " +
              $"{request.ExpectedNumber.Trim()}; nothing was changed.";

    /// <summary>Two full numbers compare equal ignoring letter case and every whitespace ("FZ 2024/11/1" = "fz2024/11/1").</summary>
    public static bool SameNumber(string? left, string? right) =>
        left != null && right != null
        && string.Equals(Regex.Replace(left, @"\s+", string.Empty), Regex.Replace(right, @"\s+", string.Empty),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the invoice already has every requested value (dates as days, the due date of its single payment, and
    /// the stated sequence number): a replay of a saved change. Checked before <c>expectedNumber</c>, so a retry after a
    /// timeout is answered with the invoice as it is (<c>changed: false</c>) even though its number moved.
    /// </summary>
    public static bool IsAlreadyApplied(DocumentDatesRequest request, DocumentFacts document)
    {
        var now = Of(document);
        return (request.IssueDate is not DateTime issue || now.IssueDate?.Date == issue.Date)
               && (request.EntryDate is not DateTime entry || now.EntryDate?.Date == entry.Date)
               && (request.SaleDate is not DateTime sale || now.SaleDate?.Date == sale.Date)
               && (request.DueDate is not DateTime due || (document.Payments.Count == 1 && now.DueDate?.Date == due.Date))
               && (request.Number is not int number || document.Sequence == number);
    }

    /// <summary>
    /// Whether the bridge may change the invoice's dates: the refusals, each naming the invoice, empty when it may. A
    /// document outside <paramref name="grantedBranches"/> gets only the refusal a missing one gets
    /// (<see cref="RequestBranch.NotAccessible"/>); the writer answers it as not found before this.
    /// </summary>
    public static List<string> CheckDocument(
        DocumentFacts document,
        DocumentDatesRequest request,
        IReadOnlyCollection<string> grantedBranches)
    {
        if (!Accessible(document, grantedBranches))
        {
            return new List<string> { RequestBranch.NotAccessible("documentId", document.Id) };
        }

        var errors = new List<string>();
        var name = Name(document);
        if (!SupportedSymbols.Contains(document.Symbol, StringComparer.Ordinal))
        {
            errors.Add(document.Symbol == "KFZ"
                ? $"{name}: a purchase correction (KFZ) is not changed here: its dates also set when the correction is " +
                  "recognised (DaneKorygowanegoDokumentu.DataUjeciaKorekty). Only FZ."
                : $"{name}: only {string.Join(", ", SupportedSymbols)} is changed by this endpoint.");
            return errors;
        }

        if (document.Canceled) errors.Add($"{name}: it is cancelled.");

        if (document.LockUnreadable)
        {
            errors.Add($"{name}: Nexo's period lock (BlokadaOkresowObrachunkowych) could not be read, so the dates cannot be " +
                       "checked against it; nothing was changed.");
        }
        else if (document.LockSettingUnreadable && document.LockDate != null)
        {
            errors.Add($"{name}: Nexo's setting for the date the period lock follows (RodzajDatyDlaBlokadyOkresu) could not be " +
                       "read, so the dates cannot be checked against the lock; nothing was changed.");
        }

        if (!string.Equals(document.Currency, SystemCurrency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: it is in {document.Currency ?? "an unknown currency"}; its exchange rate follows the dates, " +
                       $"so only {SystemCurrency} invoices are changed.");
        }

        if (!string.IsNullOrWhiteSpace(document.KsefNumber))
        {
            errors.Add($"{name}: it has KSeF number {document.KsefNumber}; the e-invoice in KSeF fixes its dates.");
        }
        else if (document.KsefStatus != null && SentKsefStatuses.Contains(document.KsefStatus, StringComparer.Ordinal))
        {
            errors.Add($"{name}: its KSeF status is {document.KsefStatus}; the e-invoice in KSeF fixes its dates.");
        }

        if (document.Corrections > 0)
        {
            // Nexo's own rule as well: NieMoznaEdytowacGdyKorektaLubZaliczka.
            errors.Add($"{name}: it has {document.Corrections} correction(s) (KFZ), which copy its dates; Nexo does not " +
                       "edit a corrected document.");
        }

        errors.AddRange(CheckSettlement(document, request, name));
        errors.AddRange(CheckBooking(document, name));
        errors.AddRange(CheckDates(document, request, name));
        return errors;
    }

    /// <summary>
    /// Whether a key granted <paramref name="grantedBranches"/> (<see cref="RequestBranch.Granted"/>; empty: no limit) may
    /// change the invoice: it was entered in one of them.
    /// </summary>
    public static bool Accessible(DocumentFacts document, IReadOnlyCollection<string> grantedBranches) =>
        RequestBranch.Grants(grantedBranches, document.Branch);

    /// <summary>
    /// Warnings that do not stop the change: the invoice was sent to the accounting office, or an old or new date of the
    /// change lies on or before the accounting lock (<c>BlokadaOkresowObrachunkowych.Do</c>; Subiekt's own lock,
    /// <c>DoSubiekt</c>, is a refusal in <see cref="CheckDocument"/>).
    /// </summary>
    public static List<string> Warnings(DocumentFacts document, DocumentDatesRequest request)
    {
        var warnings = new List<string>();
        if (document.BookingSendStatus == SentToOffice)
        {
            warnings.Add($"{Name(document)} was already sent to the accounting office (DokumentDoKsiegowania.StatusWysylki = " +
                         "Wysłany); after the change the office gets a new version of it.");
        }

        if (document.AccountingLockDate is DateTime locked)
        {
            foreach (var (field, date) in TouchedDates(document, request).Where(t => t.Date <= locked.Date))
            {
                warnings.Add($"{field}: {Day(date)} is on or before the accounting lock ({Day(locked)}, " +
                             "BlokadaOkresowObrachunkowych.Do); tell the accountant before saving.");
            }
        }

        return warnings;
    }

    /// <summary>
    /// The duplicate check: other purchase invoices (<c>FZ*</c>) of the supplier with the same supplier invoice number
    /// (<c>NumerZewnetrzny</c>, letter case and every whitespace ignored, any year), split by what a key granted
    /// <paramref name="grantedBranches"/> (<see cref="RequestBranch.Granted"/>; empty: no limit) may see
    /// (<see cref="RequestBranch.Grants"/>; a match without a branch is visible only to an unlimited key). An active match
    /// refuses the change with 409 (<see cref="DuplicateCheck.Blocks"/>); a cancelled one is a warning. A year typo is
    /// where a second copy of an invoice hides.
    /// </summary>
    public static DuplicateCheck CheckDuplicates(
        DocumentFacts document,
        IEnumerable<SupplierInvoice> others,
        IReadOnlyCollection<string> grantedBranches)
    {
        var matches = SameSupplierNumber(document, others).ToList();
        return new DuplicateCheck(
            matches.Where(i => RequestBranch.Grants(grantedBranches, i.Branch)).ToList(),
            matches.Any(i => !i.Canceled && !RequestBranch.Grants(grantedBranches, i.Branch)));
    }

    /// <summary>Visible cancelled invoices of the supplier with the same number: a warning each, not a refusal.</summary>
    public static List<string> CancelledDuplicates(DuplicateCheck check) =>
        check.Visible
            .Where(i => i.Canceled)
            .Select(i => $"externalNumber: the supplier's cancelled {i.Number ?? "invoice"} (id {i.Id}) has the same invoice " +
                         $"number \"{i.ExternalNumber?.Trim()}\".")
            .ToList();

    /// <summary>
    /// Whether the change moves the issue or the receipt date to another year: the year-typo case, where a second copy of
    /// the invoice may hide and Nexo re-checks the supplier number's uniqueness in the new year.
    /// </summary>
    public static bool YearMoves(DocumentFacts document, DocumentDatesRequest request) =>
        (request.IssueDate is DateTime issue && issue.Year != document.IssueDate?.Year)
        || (request.EntryDate is DateTime entry && entry.Year != document.EntryDate.Year);

    /// <summary>
    /// What the duplicate check means for this request. When a year moves: a hidden active duplicate refuses (it cannot be
    /// acknowledged), and visible active duplicates refuse unless <c>expectedDuplicateIds</c> lists exactly their ids;
    /// <c>expectedDuplicateIds</c> that do not match refuse as well. Otherwise every duplicate is a warning. Returns the
    /// refusal (409) or null, and the warnings; ids and numbers only for visible matches.
    /// </summary>
    public static (string? Refusal, List<string> Warnings) DuplicateDecision(
        DocumentFacts document,
        DocumentDatesRequest request,
        DuplicateCheck check)
    {
        var warnings = CancelledDuplicates(check);
        var visible = check.VisibleActive.Select(i => i.Id).OrderBy(i => i).ToList();
        var expected = request.ExpectedDuplicateIds?.Distinct().OrderBy(i => i).ToList();
        if (!YearMoves(document, request))
        {
            if (check.Blocks)
            {
                warnings.Add($"WARNING {DuplicateMessage(document, check, refused: false)}");
            }

            return (null, warnings);
        }

        if (check.HiddenActive)
        {
            return (DuplicateMessage(document, check, refused: true), warnings);
        }

        var matches = expected != null && expected.SequenceEqual(visible);
        if (visible.Count > 0 && matches)
        {
            warnings.Add($"WARNING {DuplicateMessage(document, check, refused: false)} Accepted with expectedDuplicateIds.");
            return (null, warnings);
        }

        if (visible.Count > 0)
        {
            return (DuplicateMessage(document, check, refused: true) +
                    $" To go ahead anyway, send expectedDuplicateIds: [{string.Join(", ", visible)}].", warnings);
        }

        if (expected is { Count: > 0 })
        {
            return ($"expectedDuplicateIds: [{string.Join(", ", expected)}] does not match the duplicates of {Name(document)} " +
                    "(there are none in the branches of this API key); nothing was changed.", warnings);
        }

        return (null, warnings);
    }

    /// <summary>
    /// The duplicate message: the visible active duplicates by number and id, and for a match in a branch the key was not
    /// granted only that one exists there.
    /// </summary>
    public static string DuplicateMessage(DocumentFacts document, DuplicateCheck check, bool refused = true)
    {
        var visible = check.VisibleActive;
        var found = new List<string>();
        if (visible.Count > 0)
        {
            found.Add($"the supplier already has {string.Join(", ", visible.Select(d => $"{d.Number ?? "an invoice"} (id {d.Id})"))} with it");
        }

        if (check.HiddenActive)
        {
            found.Add(HiddenDuplicate);
        }

        return $"externalNumber: {Name(document)} has supplier invoice number \"{document.ExternalNumber?.Trim()}\", and " +
               $"{string.Join("; ", found)}; " + (refused
                   ? "settle which one is the real invoice before correcting its dates. Nothing was changed."
                   : "check that this is not the same invoice entered twice.");
    }

    /// <summary>What is said of a duplicate in a branch the API key was not granted: that it exists, nothing more.</summary>
    public const string HiddenDuplicate = "a purchase invoice with this supplier invoice number exists in a branch this API key cannot access";

    /// <summary>Supplier invoice numbers compare without letter case and whitespace (as <c>purchase-invoice/from-receipts</c>).</summary>
    public static string NormalizeExternalNumber(string? number) =>
        new string((number ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    /// <summary>
    /// The request field of the date the invoice is numbered by: <c>entryDate</c> or <c>issueDate</c>. Nexo's own answer
    /// first (<c>IZrodloNumerow.CzyDataNadaniaNumeru</c> for <c>DataWprowadzenia</c> / <c>DataWydaniaWystawienia</c>,
    /// null when it could not be asked), else the date whose year and month the number carries; null when neither says.
    /// </summary>
    public static string? NumberingDate(DocumentFacts document, bool? entryIsNumberingDate, bool? issueIsNumberingDate)
    {
        if (entryIsNumberingDate == true) return EntryField;
        if (issueIsNumberingDate == true) return IssueField;
        if (ContainsPeriod(document.Number, document.EntryDate)) return EntryField;
        if (document.IssueDate is DateTime issue && ContainsPeriod(document.Number, issue)) return IssueField;
        return null;
    }

    /// <summary>
    /// Whether <paramref name="number"/> carries the year and month of <paramref name="date"/> as yyyy/MM, MM/yyyy or
    /// yy/MM ("FZ 2924/11/1" carries 2924-11; "FZ 24/11/000007" carries 2024-11).
    /// </summary>
    public static bool ContainsPeriod(string? number, DateTime date)
    {
        if (string.IsNullOrWhiteSpace(number)) return false;

        foreach (Match match in YearMonth.Matches(number))
        {
            if (Int(match, "year") == date.Year && Int(match, "month") == date.Month) return true;
        }

        foreach (Match match in MonthYear.Matches(number))
        {
            if (Int(match, "year") == date.Year && Int(match, "month") == date.Month) return true;
        }

        foreach (Match match in ShortYearMonth.Matches(number))
        {
            if (Int(match, "year") == date.Year % 100 && Int(match, "month") == date.Month) return true;
        }

        return false;
    }

    /// <summary>"2024-11" of a date.</summary>
    public static string? Period(DateTime? date) => date?.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>
    /// Checks of the invoice as Nexo holds it after the change, before the save: every requested value is held, the
    /// number follows the numbering date (renumbered into the corrected period when that date moved to another month,
    /// unchanged otherwise, the stated number when one was sent), and the warehouse date did not move on an invoice with
    /// its own stock document. One message per problem; any one saves nothing.
    /// </summary>
    public static List<string> CheckPlanned(
        DocumentDatesRequest request,
        string? numberingDate,
        Snapshot before,
        Snapshot after,
        IReadOnlyList<LinkedDocument> linked,
        IReadOnlyCollection<string> grantedBranches)
    {
        var errors = new List<string>();
        Held(errors, IssueField, request.IssueDate, after.IssueDate);
        Held(errors, EntryField, request.EntryDate, after.EntryDate);
        Held(errors, SaleField, request.SaleDate, after.SaleDate);
        Held(errors, DueField, request.DueDate, after.DueDate);

        var (dateBefore, dateAfter, carriesPeriod, periodMoves) = PeriodMove(numberingDate, before, after);
        var renumbered = !SameNumber(before.Number, after.Number);

        if (after.Sequence == null || string.IsNullOrWhiteSpace(after.Number))
        {
            errors.Add($"number: Nexo shows no number after the change ({after.Number ?? "none"}); nothing was saved.");
        }
        else if (periodMoves)
        {
            if (!ContainsPeriod(after.Number, dateAfter!.Value))
            {
                errors.Add($"number: Nexo would number the invoice {after.Number}, which is not in the period of the corrected " +
                           $"{numberingDate} ({Period(dateAfter)}); nothing was saved.");
            }
        }
        else if (!carriesPeriod)
        {
            if (renumbered)
            {
                errors.Add($"number: Nexo would renumber the invoice from {before.Number} to {after.Number}, and the bridge " +
                           "cannot tell which date the series follows; nothing was saved.");
            }
        }
        else if (renumbered)
        {
            errors.Add($"number: Nexo would renumber the invoice from {before.Number} to {after.Number} although its " +
                       $"{numberingDate} stays in {Period(dateAfter ?? dateBefore)}; nothing was saved.");
        }

        if (request.Number is int stated)
        {
            if (!periodMoves)
            {
                errors.Add($"number: the corrected dates keep the invoice in its numbering period " +
                           $"({Period(dateAfter ?? dateBefore) ?? "unknown"}); its number {before.Number} stays.");
            }
            else if (after.Sequence != stated)
            {
                errors.Add($"number: Nexo shows {after.Number} after reserving {stated}; nothing was saved.");
            }
        }

        if (!SameDay(before.WarehouseDate, after.WarehouseDate))
        {
            var stock = linked
                .Where(d => d.Relation == DocumentLinks.Related && WarehouseSymbols.Contains(d.Symbol, StringComparer.Ordinal))
                .Select(d => DocumentPartyRules.Describe(d, grantedBranches))
                .ToList();
            if (stock.Count > 0)
            {
                errors.Add($"{WarehouseField}: Nexo would also move the warehouse date from {Day(before.WarehouseDate)} to " +
                           $"{Day(after.WarehouseDate)}, and the invoice has its own stock document " +
                           $"({string.Join(", ", stock)}); this endpoint does not move stock dates.");
            }
        }

        if (!request.AcceptVatFlagChanges)
        {
            Flag("vatDeductible", "VatPodlegaOdliczeniu", before.VatDeductible, after.VatDeductible);
            Flag("splitPayment", "WymagaPodzielonejPlatnosci", before.SplitPayment, after.SplitPayment);
        }

        return errors;

        void Flag(string field, string nexoField, bool? from, bool? to)
        {
            if (from.HasValue && to.HasValue && from != to)
            {
                errors.Add($"{field}: with the corrected dates Nexo would change {nexoField} from {Bool(from)} to {Bool(to)}; " +
                           "send acceptVatFlagChanges: true to accept it. Nothing was saved.");
            }
        }
    }

    /// <summary>
    /// Whether a stated <see cref="DocumentDatesRequest.Number"/> may be reserved, asked after the dates are set and
    /// before anything touches the numbering: only when Nexo already moved the invoice to another counter
    /// (<c>Sygnatura.IdLicznika</c>, when known) whose number carries the corrected period. Null when it may; otherwise the
    /// refusal, and nothing is reserved. <c>ZarezerwujNumer(int)</c> releases the reservation held before it; held only
    /// when the counter moved, that is Nexo's new reservation, never the invoice's saved number.
    /// </summary>
    public static string? CheckBeforeReserve(DocumentDatesRequest request, string? numberingDate, Snapshot before, Snapshot current)
    {
        if (request.Number is not int stated)
        {
            return null;
        }

        var (dateBefore, dateAfter, _, periodMoves) = PeriodMove(numberingDate, before, current);
        if (!periodMoves)
        {
            return $"number {stated}: the corrected dates keep the invoice in its numbering period " +
                   $"({Period(dateAfter ?? dateBefore) ?? "unknown"}); its number {before.Number} stays. Nothing was reserved.";
        }

        var counterMoved = before.Counter == null || current.Counter == null || before.Counter != current.Counter;
        if (SameNumber(before.Number, current.Number) || !counterMoved || !ContainsPeriod(current.Number, dateAfter!.Value))
        {
            return $"number {stated}: after the corrected {numberingDate} Nexo still shows {current.Number ?? "no number"} " +
                   $"(counter {current.Counter?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}), not a number of " +
                   $"{Period(dateAfter)}; nothing was reserved.";
        }

        return null;
    }

    /// <summary>
    /// Warnings for a replay (<see cref="IsAlreadyApplied"/>): the dates are already as requested, but the number still
    /// carries a period that is neither the receipt date's nor the issue date's, so Nexo did not renumber it.
    /// </summary>
    public static List<string> AlreadyAppliedWarnings(DocumentDatesRequest request, DocumentFacts document)
    {
        var warnings = new List<string>();
        if ((request.EntryDate.HasValue || request.IssueDate.HasValue) && CarriesAnyPeriod(document.Number)
            && !ContainsPeriod(document.Number, document.EntryDate)
            && !(document.IssueDate is DateTime issue && ContainsPeriod(document.Number, issue)))
        {
            warnings.Add($"number: the dates are already as requested, but {document.Number} carries another period than the " +
                         $"receipt date {Day(document.EntryDate)}; Nexo did not renumber it. Check it in Subiekt.");
        }

        return warnings;
    }

    /// <summary>Whether a number carries any year and month (yyyy/MM, MM/yyyy or yy/MM with a month 1-12).</summary>
    public static bool CarriesAnyPeriod(string? number) =>
        !string.IsNullOrWhiteSpace(number)
        && new[] { YearMonth, MonthYear, ShortYearMonth }.Any(pattern => pattern.Matches(number).Cast<Match>()
            .Any(m => Int(m, "month") is >= 1 and <= 12));

    private static (DateTime? DateBefore, DateTime? DateAfter, bool CarriesPeriod, bool PeriodMoves) PeriodMove(
        string? numberingDate, Snapshot before, Snapshot after)
    {
        var dateBefore = numberingDate == EntryField ? before.EntryDate : numberingDate == IssueField ? before.IssueDate : null;
        var dateAfter = numberingDate == EntryField ? after.EntryDate : numberingDate == IssueField ? after.IssueDate : null;

        // Only a number that carries the year and month of its numbering date says which period it belongs to.
        var carriesPeriod = dateBefore.HasValue && ContainsPeriod(before.Number, dateBefore.Value);
        var periodMoves = carriesPeriod && dateAfter.HasValue && Period(dateBefore) != Period(dateAfter);
        return (dateBefore, dateAfter, carriesPeriod, periodMoves);
    }

    /// <summary>Every field that differs between <paramref name="before"/> and <paramref name="after"/>, requested or not.</summary>
    public static List<DocumentFieldChangeDto> Changes(DocumentDatesRequest request, Snapshot before, Snapshot after)
    {
        var changes = new List<DocumentFieldChangeDto>();
        void Date(string field, string nexoField, DateTime? from, DateTime? to, bool requested)
        {
            if (!SameDay(from, to))
            {
                changes.Add(new DocumentFieldChangeDto
                {
                    Field = field, NexoField = nexoField, Before = Day(from), After = Day(to), Requested = requested,
                });
            }
        }

        if (!SameNumber(before.Number, after.Number))
        {
            changes.Add(new DocumentFieldChangeDto
            {
                Field = NumberField,
                NexoField = "NumerWewnetrzny.PelnaSygnatura",
                Before = before.Number,
                After = after.Number,
                Requested = request.Number.HasValue,
            });
        }

        Date(IssueField, "DataWydaniaWystawienia", before.IssueDate, after.IssueDate, request.IssueDate.HasValue);
        Date(EntryField, "DataWprowadzenia", before.EntryDate, after.EntryDate, request.EntryDate.HasValue);
        Date(SaleField, "DataSprzedazy", before.SaleDate, after.SaleDate, request.SaleDate.HasValue);
        Date(WarehouseField, "DataMagazynowa", before.WarehouseDate, after.WarehouseDate, false);
        Date(DueField, "PlatnoscDokumentu.Termin", before.DueDate, after.DueDate, request.DueDate.HasValue);
        Flag("vatDeductible", "VatPodlegaOdliczeniu", before.VatDeductible, after.VatDeductible);
        Flag("splitPayment", "WymagaPodzielonejPlatnosci", before.SplitPayment, after.SplitPayment);
        if (before.VatExemption != after.VatExemption && (before.VatExemption != null || after.VatExemption != null))
        {
            changes.Add(new DocumentFieldChangeDto
            {
                Field = "vatExemptionReason",
                NexoField = "PrzyczynaZwolnieniaVAT",
                Before = before.VatExemption,
                After = after.VatExemption,
                Requested = false,
            });
        }

        return changes;

        void Flag(string field, string nexoField, bool? from, bool? to)
        {
            if (from.HasValue && to.HasValue && from != to)
            {
                changes.Add(new DocumentFieldChangeDto
                {
                    Field = field,
                    NexoField = nexoField,
                    Before = from.Value ? "true" : "false",
                    After = to.Value ? "true" : "false",
                    Requested = false,
                });
            }
        }
    }

    /// <summary>
    /// Warnings for header dates that are still after <paramref name="today"/> once the change is made: a year typo the
    /// request did not correct (e.g. a sale date of 2924).
    /// </summary>
    public static List<string> FutureDates(Snapshot after, DateTime today)
    {
        var warnings = new List<string>();
        void Check(string field, DateTime? date)
        {
            if (date.HasValue && date.Value.Date > today.Date)
            {
                warnings.Add($"{field} is still {Day(date)}, after today; {Advice(field)}");
            }
        }

        Check(IssueField, after.IssueDate);
        Check(EntryField, after.EntryDate);
        Check(SaleField, after.SaleDate);
        Check(WarehouseField, after.WarehouseDate);

        // A due date may lie after today; one more than a year ahead is a year typo (e.g. 2924).
        void CheckDue(string field, DateTime? date)
        {
            if (date.HasValue && (date.Value.Date - today.Date).TotalDays > DistantDueDays)
            {
                warnings.Add($"{field} is still {Day(date)}, more than {DistantDueDays} days after today; {Advice(field)}");
            }
        }

        CheckDue(DueField, after.DueDate);
        if (!after.SettlementRebuiltOnSave)
        {
            CheckDue(SettlementDueField, after.SettlementDueDate);
        }
        return warnings;
    }

    /// <summary>Days apart beyond which an unrequested purchase or warehouse date is reported next to the issue date.</summary>
    public const int DistantDays = 90;

    /// <summary>
    /// Warnings for the purchase and warehouse dates that the request did not set and that lie more than
    /// <see cref="DistantDays"/> days from the issue date (else the receipt date) after the change, and for the payment's
    /// and the settlement's due date more than <see cref="DistantDueDays"/> days from it: the same year typo may sit there
    /// too (e.g. a purchase date of 2023-04-23 on an invoice issued 2024-04-23, a due date of 2924-11-22).
    /// </summary>
    public static List<string> DistantDates(DocumentDatesRequest request, Snapshot after)
    {
        var warnings = new List<string>();
        var anchor = after.IssueDate ?? after.EntryDate;
        if (anchor is not DateTime reference) return warnings;

        void Check(string field, DateTime? date, bool requested, int days)
        {
            if (!requested && date.HasValue && Math.Abs((date.Value.Date - reference.Date).TotalDays) > days)
            {
                warnings.Add($"{field} is {Day(date)}, more than {days} days from {(after.IssueDate.HasValue ? IssueField : EntryField)} " +
                             $"{Day(reference)}; {Advice(field)}");
            }
        }

        Check(SaleField, after.SaleDate, request.SaleDate.HasValue, DistantDays);
        Check(WarehouseField, after.WarehouseDate, false, DistantDays);
        Check(DueField, after.DueDate, request.DueDate.HasValue, DistantDueDays);
        if (!after.SettlementRebuiltOnSave)
        {
            Check(SettlementDueField, after.SettlementDueDate, false, DistantDueDays);
        }
        return warnings;
    }

    /// <summary>What to do about a date a warning names.</summary>
    private static string Advice(string field) => field switch
    {
        WarehouseField => "this endpoint does not change warehouse dates, check it in Subiekt.",
        SettlementDueField => "Nexo rebuilds the settlement from the payment on save; if it stays after the save, check it in Subiekt.",
        _ => $"send {field} if it carries the same typo.",
    };

    /// <summary>
    /// Whether the change moves the invoice between VAT register periods (JPK_V7). The bridge does not decide whether a
    /// JPK correction is needed: it states the periods and the dates JPK_V7 shows.
    /// </summary>
    /// <remarks>
    /// By default an FZ is recorded in the VAT purchase register of the month it was received: <c>DataWprowadzenia</c>
    /// ("Dla dokumentów odbieranych ... jest to data otrzymania", Dokumentacja_bazy_danych_nexo) and the right to deduct
    /// arises no earlier than the period of receipt (art. 86 ust. 10b pkt 1 ustawy o VAT); the taxpayer may also deduct in
    /// one of the next three periods (art. 86 ust. 11), and after that only by correcting the declaration for the period
    /// of the right (art. 86 ust. 13, within five years); whether a later period within the ust. 11 window is accepted is
    /// the accountant's decision. Whether Nexo's JPK generator
    /// takes exactly this date was not read from the SDK; the actual period of a filed JPK may differ when the accountant
    /// chose another one. <paramref name="today"/> decides whether the ust. 11 window (JPK_V7 for the fourth period, due
    /// on the 25th of the month after it) has passed.
    /// </remarks>
    public static VatPeriodImpactDto VatImpact(Snapshot before, Snapshot after, string? transaction, DateTime today)
    {
        var impact = new VatPeriodImpactDto
        {
            PeriodBefore = Period(before.EntryDate),
            PeriodAfter = Period(after.EntryDate),
            Basis = "Month of the receipt date (DataWprowadzenia), the default VAT purchase register period of an FZ " +
                    "(art. 86 ust. 10b pkt 1 VAT Act). Not checked against filed JPK_V7 files.",
        };
        impact.PeriodMoves = impact.PeriodBefore != impact.PeriodAfter;
        impact.IssueDateChanges = !SameDay(before.IssueDate, after.IssueDate);
        impact.EntryDateChanges = !SameDay(before.EntryDate, after.EntryDate);

        if (impact.PeriodMoves && after.EntryDate is DateTime received)
        {
            var period = new DateTime(received.Year, received.Month, 1);
            var first = Period(period.AddMonths(1));
            var last = Period(period.AddMonths(3));
            var deadline = period.AddMonths(4).AddDays(24);
            impact.Notes.Add(today.Date > deadline
                ? $"The invoice moves from VAT period {impact.PeriodBefore} to {impact.PeriodAfter}. The art. 86 ust. 11 window " +
                  $"({impact.PeriodAfter} to {last}, the last JPK_V7 due {Day(deadline)}) has passed (today {Day(today)}). " +
                  $"Deducting its VAT now needs a correction for {impact.PeriodAfter} (art. 86 ust. 13); whether a later period " +
                  $"within the ust. 11 window ({first} to {last}) is accepted is the accountant's decision. If the VAT was already " +
                  "deducted from the paper invoice, Nexo only catches up with what was filed. The bridge decides nothing."
                : $"The invoice moves from VAT period {impact.PeriodBefore} to {impact.PeriodAfter}. Its VAT may be deducted in " +
                  $"JPK_V7 for {impact.PeriodAfter} or one of the next three periods ({first} to {last}, art. 86 ust. 11); a " +
                  "period already filed without it needs a JPK_V7 correction. The decision belongs to the accountant; the " +
                  "bridge does not make it.");
        }
        else if (impact.EntryDateChanges)
        {
            impact.Notes.Add($"The receipt date changes within VAT period {impact.PeriodAfter}: JPK_V7 shows it as the " +
                             "purchase row's receipt date (DataWplywu). If JPK_V7 for that period was already filed with the " +
                             "old date, the accountant decides whether to correct it.");
        }

        if (impact.IssueDateChanges)
        {
            impact.Notes.Add($"The issue date changes from {Day(before.IssueDate)} to {Day(after.IssueDate)}: JPK_V7 shows it as " +
                             $"the purchase row's date (DataZakupu). The period ({impact.PeriodAfter}) " +
                             (impact.PeriodMoves ? "moves as above." : "does not move; if JPK_V7 for it was already filed " +
                                                                       "with the old date, the accountant decides whether to correct it."));
        }

        if (!string.IsNullOrWhiteSpace(transaction)
            && Regex.IsMatch(transaction, @"^\s*(WNT|IMP)|odwrotn", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            impact.Notes.Add($"The trade transaction is {transaction}: for an intra-EU acquisition, an import of services or " +
                             "reverse charge the VAT period follows other rules (output VAT too); check with the accountant.");
        }

        return impact;
    }

    /// <summary>
    /// What Nexo did not keep after the save, one message per field (the <c>allowTradeCredit</c> pattern): each requested
    /// date, the due date, and the number Nexo showed before the save. Empty when everything was kept.
    /// </summary>
    public static List<string> NotKept(int id, DocumentDatesRequest request, Snapshot planned, Snapshot saved)
    {
        var problems = new List<string>();
        void Date(string field, DateTime? requested, DateTime? kept)
        {
            if (requested.HasValue && !SameDay(requested, kept))
            {
                problems.Add($"{field}: document {id} was saved, but Nexo keeps {Day(kept)} (the request {Day(requested)}); " +
                             $"check it in Subiekt and with GET /api/documents/{id}.");
            }
        }

        Date(IssueField, request.IssueDate, saved.IssueDate);
        Date(EntryField, request.EntryDate, saved.EntryDate);
        Date(SaleField, request.SaleDate, saved.SaleDate);
        Date(DueField, request.DueDate, saved.DueDate);

        if (!SameNumber(planned.Number, saved.Number))
        {
            problems.Add($"number: document {id} was saved as {saved.Number ?? "(no number)"}, but Nexo showed " +
                         $"{planned.Number ?? "(no number)"} before the save; check it in Subiekt.");
        }

        if (request.DueDate.HasValue && saved.SettlementDueDate.HasValue && !SameDay(saved.SettlementDueDate, saved.DueDate))
        {
            problems.Add($"{SettlementDueField}: document {id} was saved with payment due date {Day(saved.DueDate)}, but its " +
                         $"settlement (Rozrachunek.TerminPlatnosci) is due {Day(saved.SettlementDueDate)}; check the payable in Subiekt.");
        }

        // VAT changes Nexo made during the save that the plan (checked and, for the flags, acknowledged) did not show.
        void Vat(string field, string nexoField, string? plannedValue, string? savedValue)
        {
            if (plannedValue != null && savedValue != null && plannedValue != savedValue)
            {
                problems.Add($"{field}: document {id} was saved with {nexoField} {savedValue}, but the plan showed {plannedValue}; " +
                             "Nexo changed it during the save. Check it in Subiekt.");
            }
        }

        Vat("vatDeductible", "VatPodlegaOdliczeniu", Flag(planned.VatDeductible), Flag(saved.VatDeductible));
        Vat("splitPayment", "WymagaPodzielonejPlatnosci", Flag(planned.SplitPayment), Flag(saved.SplitPayment));
        if (planned.VatExemption != saved.VatExemption)
        {
            problems.Add($"vatExemptionReason: document {id} was saved with PrzyczynaZwolnieniaVAT {saved.VatExemption ?? "(none)"}, " +
                         $"but the plan showed {planned.VatExemption ?? "(none)"}; Nexo changed it during the save. Check it in Subiekt.");
        }

        return problems;

        static string? Flag(bool? value) => value == null ? null : value.Value ? "true" : "false";
    }

    /// <summary>The saved values could not be read back.</summary>
    public static string ReadBackFailed(int id, string message) =>
        $"document {id} was saved, but reading it back failed ({message}); check it with GET /api/documents/{id}.";

    /// <summary>"documentId 113535 (FZ 2924/11/1)".</summary>
    public static string Name(DocumentFacts document)
    {
        var label = document.Number ?? document.Symbol;
        return string.IsNullOrEmpty(label) ? $"documentId {document.Id}" : $"documentId {document.Id} ({label})";
    }

    /// <summary>"2024-11-08", or "(none)".</summary>
    public static string Day(DateTime? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "(none)";

    private static void CheckDate(List<string> errors, string field, DateTime? date, DateTime? latest)
    {
        if (date is not DateTime value) return;

        if (value.TimeOfDay != TimeSpan.Zero)
        {
            errors.Add($"{field}: send a date without a time (yyyy-MM-dd).");
        }
        else if (value < Earliest)
        {
            errors.Add($"{field}: must not be before {Day(Earliest)}.");
        }
        else if (latest.HasValue && value > latest.Value)
        {
            errors.Add($"{field}: {Day(value)} is after today ({Day(latest)}).");
        }
    }

    private static IEnumerable<string> CheckSettlement(DocumentFacts document, DocumentDatesRequest request, string name)
    {
        var errors = new List<string>();
        if (document.SettlementEntries > 0 || (document.SettlementId != null && document.SettlementRemaining != document.SettlementAmount))
        {
            errors.Add($"{name}: it is already settled (fully or in part: {Money(document.SettlementAmount - document.SettlementRemaining)} " +
                       $"of {Money(document.SettlementAmount)}); a settled invoice keeps its dates. Undo the settlement first.");
        }

        foreach (var payment in document.Payments)
        {
            if (payment.Kind != Deferred)
            {
                errors.Add($"{name}: payment {payment.Id} is not deferred (RodzajPlatnosci {payment.Kind}); an immediate payment " +
                           $"or a prepayment carries its own date. Change it with PUT /api/documents/{document.Id}/payment-terms first.");
            }
            else if (payment.HasFinanceDocument)
            {
                errors.Add($"{name}: payment {payment.Id} has a finance document; it is not changed by the bridge.");
            }
        }

        if (request.DueDate.HasValue && document.Payments.Count != 1)
        {
            errors.Add(document.Payments.Count == 0
                ? $"dueDate: {name} has no payment to carry a due date."
                : $"dueDate: {name} has {document.Payments.Count} payments; only an invoice with a single payment gets a due date here.");
        }

        return errors;
    }

    private static IEnumerable<string> CheckBooking(DocumentFacts document, string name)
    {
        var errors = new List<string>();
        if (document.BookingStatus is byte status && LockingBookingStatuses.Contains(status))
        {
            errors.Add($"{name}: its accounting status is {BookingStatusName(status)} (DokumentDoKsiegowania.StatusKsiegowy {status}); " +
                       "a document the accountant is booking or has booked keeps its dates.");
        }

        return errors;
    }

    private static IEnumerable<string> CheckDates(DocumentFacts document, DocumentDatesRequest request, string name)
    {
        var errors = new List<string>();
        var issue = request.IssueDate?.Date ?? document.IssueDate?.Date;
        var entry = request.EntryDate?.Date ?? document.EntryDate.Date;
        if (issue.HasValue && entry < issue.Value && (request.IssueDate.HasValue || request.EntryDate.HasValue))
        {
            errors.Add($"{name}: the receipt date {Day(entry)} would be before the issue date {Day(issue)}.");
        }

        if (request.DueDate is DateTime due && issue.HasValue && !request.IssueDate.HasValue)
        {
            if (due.Date < issue.Value)
            {
                errors.Add($"dueDate: {Day(due)} is before the issue date {Day(issue)} of {name}.");
            }
            else if ((due.Date - issue.Value).TotalDays > MaxDueDays)
            {
                errors.Add($"dueDate: more than {MaxDueDays} days after the issue date of {name}.");
            }
        }

        // Nexo locks on one configured date (RodzajDatyDlaBlokadyOkresu), not on every date: only that one is checked.
        if (document.LockDate is DateTime locked && document.LockDateField is { } lockField)
        {
            foreach (var (field, date) in NewDates(document, request).Where(t => t.Field == lockField && t.Date <= locked.Date))
            {
                errors.Add($"{field}: the new date {Day(date)} is in a locked period (Nexo's period lock is {Day(locked)}); unlock it in Nexo first.");
            }

            if (!request.AcceptOldDateInLockedPeriod)
            {
                foreach (var (field, date) in OldDates(document, request).Where(t => t.Field == lockField && t.Date <= locked.Date))
                {
                    errors.Add($"{field}: the current date {Day(date)} is in a locked period (Nexo's period lock is {Day(locked)}). " +
                               "Moving a wrong date out of a closed period changes that period's records; send " +
                               "acceptOldDateInLockedPeriod: true once the accountant agrees, or unlock it in Nexo.");
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// The prominent warnings when <c>acceptOldDateInLockedPeriod</c> lets a date leave the locked period: one per date.
    /// </summary>
    public static List<string> OldDatesInLockedPeriod(DocumentFacts document, DocumentDatesRequest request) =>
        document.LockDate is DateTime locked && document.LockDateField is { } lockField && request.AcceptOldDateInLockedPeriod
            ? OldDates(document, request)
                .Where(t => t.Field == lockField && t.Date <= locked.Date)
                .Select(t => $"WARNING {t.Field}: the current date {Day(t.Date)} lies in the period locked up to {Day(locked)} " +
                             "(accepted with acceptOldDateInLockedPeriod). Moving it changes the records of a closed period: " +
                             "registers, JPK_V7 and reports for that period may no longer match what was filed.")
                .ToList()
            : new List<string>();

    /// <summary>The new value of every header date the request changes.</summary>
    private static List<(string Field, DateTime Date)> NewDates(DocumentFacts document, DocumentDatesRequest request) =>
        Changed(document, request).Select(c => (c.Field, c.New)).ToList();

    /// <summary>The current value of every header date the request changes.</summary>
    private static List<(string Field, DateTime Date)> OldDates(DocumentFacts document, DocumentDatesRequest request) =>
        Changed(document, request).Where(c => c.Old.HasValue).Select(c => (c.Field, c.Old!.Value)).ToList();

    private static List<(string Field, DateTime New, DateTime? Old)> Changed(DocumentFacts document, DocumentDatesRequest request)
    {
        var changed = new List<(string Field, DateTime New, DateTime? Old)>();
        void Add(string field, DateTime? requested, DateTime? current)
        {
            if (requested is DateTime value && !SameDay(value, current)) changed.Add((field, value.Date, current?.Date));
        }

        Add(IssueField, request.IssueDate, document.IssueDate);
        Add(EntryField, request.EntryDate, document.EntryDate);
        Add(SaleField, request.SaleDate, document.SaleDate);
        return changed;
    }

    /// <summary>The old and new value of every header date the request changes.</summary>
    private static List<(string Field, DateTime Date)> TouchedDates(DocumentFacts document, DocumentDatesRequest request)
    {
        var touched = new List<(string Field, DateTime Date)>();
        void Touch(string field, DateTime? requested, DateTime? current)
        {
            if (requested is not DateTime value || SameDay(value, current)) return;
            touched.Add((field, value.Date));
            if (current.HasValue) touched.Add((field, current.Value.Date));
        }

        Touch(IssueField, request.IssueDate, document.IssueDate);
        Touch(EntryField, request.EntryDate, document.EntryDate);
        Touch(SaleField, request.SaleDate, document.SaleDate);
        return touched.Distinct().ToList();
    }

    /// <summary>Every other invoice of the supplier with the same supplier invoice number, cancelled ones included.</summary>
    public static IEnumerable<SupplierInvoice> SameSupplierNumber(DocumentFacts document, IEnumerable<SupplierInvoice> others)
    {
        var wanted = NormalizeExternalNumber(document.ExternalNumber);
        return wanted.Length == 0
            ? Enumerable.Empty<SupplierInvoice>()
            : others.Where(i => i.Id != document.Id && NormalizeExternalNumber(i.ExternalNumber) == wanted).OrderBy(i => i.Id);
    }

    private static void Held(List<string> errors, string field, DateTime? requested, DateTime? held)
    {
        if (requested.HasValue && !SameDay(requested, held))
        {
            errors.Add($"{field}: Nexo holds {Day(held)} after the change, the request {Day(requested)}; nothing was saved.");
        }
    }

    private static bool SameDay(DateTime? left, DateTime? right) => left?.Date == right?.Date;

    /// <summary>The name Nexo shows for <c>DokumentDoKsiegowania.StatusKsiegowy</c>.</summary>
    public static string BookingStatusName(byte status) => status switch
    {
        0 => "Brak",
        1 => "Nieopisany",
        2 => "Opisany",
        3 => "W przygotowaniu",
        4 => "Zatwierdzony",
        5 => "Zaksięgowany",
        6 => "Nie podlega księgowaniu",
        _ => status.ToString(CultureInfo.InvariantCulture),
    };

    private static int Int(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Bool(bool? value) => value == true ? "true" : value == false ? "false" : "(none)";

    private static readonly Regex YearMonth = new(@"(?<!\d)(?<year>\d{4})/(?<month>\d{1,2})(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex MonthYear = new(@"(?<!\d)(?<month>\d{1,2})/(?<year>\d{4})(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex ShortYearMonth = new(@"(?<!\d)(?<year>\d{2})/(?<month>\d{1,2})(?!\d)", RegexOptions.CultureInvariant);
}
