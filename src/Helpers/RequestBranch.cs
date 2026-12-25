using System.Security.Claims;
using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The branch (oddział) a write request names in <c>branchSymbol</c>, so that one API key issues documents in every branch
/// it was granted, not one key per branch. A key is granted its <c>DefaultBranch</c> and its <c>AllowedBranches</c>
/// (<c>ApiKeys:Keys</c>, read at start-up). A key without <c>AllowedBranches</c> is granted only its <c>DefaultBranch</c>,
/// and a key with neither may not name a branch.
/// </summary>
/// <remarks>
/// <para>
/// A request without <c>branchSymbol</c> works exactly as before. A named branch the key was not granted, or an empty
/// one, is refused (400) before anything reaches Nexo. A granted one:
/// <list type="bullet">
/// <item>becomes the request's branch in <c>SferaServiceRouter</c>, which switches the Sfera context to it before every
/// operation of the request, as for a key whose <c>DefaultBranch</c> it is. The next request puts back its own branch, as
/// before.</item>
/// <item>is set on the new document outright: <c>Utworz(Konfiguracja, ParametryTworzeniaDokumentu)</c> through
/// <see cref="TenantBranch.Parameters"/>. The context alone did not do it on prod (see <see cref="TenantBranch"/>).</item>
/// <item>is checked on the document (<c>Dokument.MiejsceWprowadzenia</c>) before a number is reserved and again before
/// <c>Zapisz()</c> (<see cref="Check"/>). Another branch refuses the document, with nothing saved.</item>
/// </list>
/// </para>
/// <para>
/// A correction or a return takes the branch of the document it corrects: setting the corrected document copies
/// <c>MiejsceWprowadzenia</c> (SDK 62, <c>DokumentPart.PrzepiszDoKorekty</c>). Those endpoints do not take
/// <c>branchSymbol</c>; <see cref="CheckInherited"/> refuses a correction Nexo would put elsewhere.
/// </para>
/// </remarks>
public static class RequestBranch
{
    /// <summary>The JSON body field.</summary>
    public const string Field = "branchSymbol";

    /// <summary>Claim holding one branch the API key may name (its <c>DefaultBranch</c> included), one claim per branch.</summary>
    public const string AllowedClaim = "NexoAllowedBranch";

    private const string DefaultBranchClaim = "NexoBranch";
    private const string DefaultWarehouseClaim = "NexoWarehouse";
    private const string ItemKey = "NexoSferaApi.RequestBranch";

    /// <summary>
    /// The endpoints that apply <see cref="Field"/>, as paths: they span two controllers.
    /// <c>GET /api/documents/capabilities</c> → <c>requestBranch</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[]
    {
        "/api/documents/sales-invoice",
        "/api/documents/receipt",
        "/api/documents/advance-invoice",
        "/api/documents/vat-margin-invoice",
        "/api/documents/purchase-invoice",
        "/api/documents/customer-order",
        "/api/warehouse-documents/wz",
        "/api/warehouse-documents/pz",
        "/api/warehouse-documents/rw",
        "/api/warehouse-documents/pw",
        "/api/warehouse-documents/mm"
    };

    /// <summary>Error for an endpoint that does not apply <see cref="Field"/>.</summary>
    public static readonly string Unsupported =
        $"{Field} is supported only by POST {string.Join(", POST ", SupportedEndpoints)}; " +
        "a correction or a return takes the branch of the document it corrects";

    /// <summary>
    /// The branch a request works in: <see cref="Branch"/> (null: no branch, as before), whether the request named it
    /// (<see cref="Requested"/>), or the refusal. <see cref="Warehouse"/> is the key's <c>DefaultWarehouse</c>.
    /// </summary>
    public sealed record Resolution(string? Branch, bool Requested, string? Refusal, string? Warehouse = null);

    /// <summary>
    /// Whether a key granted <paramref name="granted"/> (<see cref="Granted"/>; empty: no limit) may use a document entered
    /// in <paramref name="branch"/> (<c>Dokument.MiejsceWprowadzenia</c>'s symbol): it was granted that branch. A document
    /// it may not use is answered as one Nexo does not hold (<see cref="NotAccessible"/>).
    /// </summary>
    public static bool Grants(IReadOnlyCollection<string> granted, string? branch) =>
        granted.Count == 0 || (branch != null && granted.Contains(branch, StringComparer.Ordinal));

    /// <summary>
    /// The one answer for a document the request names that Nexo does not hold or that is outside the API key's branches
    /// (<see cref="Grants"/>), so a key limited to some branches learns nothing of another branch's documents: not their
    /// number, branch, payer, payments or balance. Checked first and said alone. One accepted exception, by design:
    /// <c>PUT /api/documents/{id}/dates</c> may refuse with "a purchase invoice with this supplier invoice number exists in
    /// a branch this API key cannot access" (<see cref="DocumentDatesRules.HiddenDuplicate"/>), which reveals that such an
    /// invoice exists, but never its id, number or branch. The reads of assembly orders (<see cref="AssemblyOrderReader"/>)
    /// are another: they say that a document lies outside the key's branches instead of leaving it out.
    /// </summary>
    public static string NotAccessible(string field, int documentId) =>
        $"{field} {documentId}: not found, or not in a branch this API key was granted.";

    /// <summary>
    /// Whether a key granted <paramref name="granted"/> (<see cref="Granted"/>) acts for the whole company: it has no
    /// branch limit, or it was granted every unit Nexo lists (<paramref name="companyUnits"/>: the head office and every
    /// branch, as <c>OrganizationUnits.ReadAll</c> and <c>GET /api/organization/branches</c> list them, deleted ones
    /// included). <paramref name="missing"/>: the units it was not granted; a unit without a symbol cannot be granted and
    /// counts as missing. An unknown or empty list never covers: a branch added later and not granted makes the key limited
    /// again.
    /// </summary>
    public static bool CoversCompany(
        IReadOnlyCollection<string> granted,
        IReadOnlyCollection<string?>? companyUnits,
        out List<string> missing)
    {
        missing = new List<string>();
        if (granted.Count == 0) return true;
        if (companyUnits == null || companyUnits.Count == 0) return false;

        foreach (var unit in companyUnits)
        {
            var symbol = string.IsNullOrEmpty(unit) ? "(a unit without a symbol)" : unit;
            if ((string.IsNullOrEmpty(unit) || !granted.Contains(unit, StringComparer.Ordinal)) && !missing.Contains(symbol))
            {
                missing.Add(symbol);
            }
        }

        return missing.Count == 0;
    }

    /// <summary>
    /// Null when a key granted <paramref name="granted"/> acts for the whole company (<see cref="CoversCompany"/>);
    /// otherwise the refusal (403): <paramref name="why"/> only such a key may do it, the branches the key has, and the
    /// ones it lacks or that the company's could not be read (<paramref name="companyUnits"/> null or empty).
    /// </summary>
    public static string? CompanyWideRefusal(
        string why,
        IReadOnlyCollection<string> granted,
        IReadOnlyCollection<string?>? companyUnits)
    {
        if (CoversCompany(granted, companyUnits, out var missing)) return null;

        var reason = missing.Count > 0
            ? $"it is not granted {string.Join(", ", missing)}"
            : "the company's branches could not be read";
        return $"{why}; this API key is limited to {string.Join(", ", granted)} and {reason}.";
    }

    /// <summary>
    /// The branches a key may name: its <paramref name="defaultBranch"/>, then <paramref name="configured"/>
    /// (<c>AllowedBranches</c>) in order, blanks and repeats left out. Exact symbols, as Nexo looks them up.
    /// </summary>
    public static IReadOnlyList<string> Allowed(string? defaultBranch, IEnumerable<string?>? configured)
    {
        var allowed = new List<string>();
        foreach (var symbol in new[] { defaultBranch }.Concat(configured ?? Enumerable.Empty<string?>()))
        {
            if (!string.IsNullOrWhiteSpace(symbol) && !allowed.Contains(symbol, StringComparer.Ordinal))
            {
                allowed.Add(symbol);
            }
        }

        return allowed;
    }

    /// <summary>
    /// The branch of a request: <paramref name="requested"/> when the key may name it, else the key's
    /// <paramref name="defaultBranch"/> (null: none). A named branch outside <paramref name="allowed"/>, or an empty one,
    /// is refused.
    /// </summary>
    public static Resolution Resolve(string? requested, string? defaultBranch, IReadOnlyCollection<string> allowed)
    {
        if (requested == null)
        {
            return new Resolution(string.IsNullOrEmpty(defaultBranch) ? null : defaultBranch, false, null);
        }

        if (string.IsNullOrWhiteSpace(requested))
        {
            return new Resolution(null, true, $"{Field} must not be empty (leave it out for the API key's branch); nothing saved.");
        }

        if (!allowed.Contains(requested, StringComparer.Ordinal))
        {
            return new Resolution(null, true, allowed.Count == 0
                ? $"{Field} '{requested}': this API key may not name a branch (it has no DefaultBranch or AllowedBranches); nothing saved."
                : $"{Field} '{requested}' is not allowed for this API key; allowed: {string.Join(", ", allowed)}; nothing saved.");
        }

        return new Resolution(requested, true, null);
    }

    /// <summary>
    /// <see cref="Resolve"/> for the request's API key (its claims). A named branch the key may name also becomes the
    /// branch <c>SferaServiceRouter</c> applies to every operation of this request (<see cref="Override"/>). Call it
    /// first in the action, before any <c>ExecuteWithLockAsync</c>.
    /// </summary>
    public static Resolution Apply(HttpContext context, string? requested)
    {
        ClaimsPrincipal user = context.User;
        string? defaultBranch = user.FindFirst(DefaultBranchClaim)?.Value;
        var allowed = Granted(user);
        var resolution = Resolve(requested, defaultBranch, allowed) with { Warehouse = user.FindFirst(DefaultWarehouseClaim)?.Value };
        if (resolution.Requested && resolution.Refusal == null)
        {
            context.Items[ItemKey] = resolution.Branch;
        }

        return resolution;
    }

    /// <summary>
    /// The branches the request's API key was granted (<see cref="Allowed"/> of its claims); empty for a key with neither
    /// <c>DefaultBranch</c> nor <c>AllowedBranches</c>.
    /// </summary>
    public static IReadOnlyList<string> Granted(ClaimsPrincipal user) =>
        Allowed(user.FindFirst(DefaultBranchClaim)?.Value, user.FindAll(AllowedClaim).Select(c => c.Value));

    /// <summary>The branch this request named and may use (<see cref="Apply"/>), else null.</summary>
    public static string? Override(HttpContext? context) =>
        context != null && context.Items.TryGetValue(ItemKey, out var branch) ? branch as string : null;

    /// <summary>The documents an endpoint creates in a requested branch, each with its default Nexo configuration.</summary>
    public enum Kind
    {
        /// <summary>Receipt (PA), <c>DaneDomyslne.Paragon</c>, as <c>UtworzParagon()</c>.</summary>
        Receipt,

        /// <summary>Named receipt, <c>DaneDomyslne.ParagonImienny</c>, as <c>UtworzParagonImienny()</c>.</summary>
        NamedReceipt,

        /// <summary>Fiscal receipt, <c>DaneDomyslne.ParagonFiskalny</c>, as <c>UtworzParagonFiskalny()</c>.</summary>
        FiscalReceipt,

        /// <summary>Advance invoice, <c>DaneDomyslne.FakturaVATZaliczkowa</c>, as <c>UtworzFaktureZaliczkowa()</c>.</summary>
        AdvanceInvoice,

        /// <summary>VAT margin invoice, <c>DaneDomyslne.FakturaVATMarza</c>, as <c>UtworzFaktureVATMarza()</c>.</summary>
        VatMarginInvoice,

        /// <summary>Purchase invoice (FZ), <c>DaneDomyslne.FakturaZakupuVAT</c>, as <c>UtworzFaktureZakupu()</c>.</summary>
        PurchaseInvoice,

        /// <summary>Customer order (ZK), <c>DaneDomyslne.ZamowienieOdKlienta</c>, as <c>UtworzZamowienieOdKlienta()</c>.</summary>
        CustomerOrder,

        /// <summary>External issue (WZ), <c>DaneDomyslne.WydanieZewnetrzne</c>, as <c>UtworzWydanieZewnetrzne()</c>.</summary>
        ExternalIssue,

        /// <summary>External receipt (PZ), <c>DaneDomyslne.PrzyjecieZewnetrzne</c>, as <c>UtworzPrzyjecieZewnetrzne()</c>.</summary>
        ExternalReceipt,

        /// <summary>Internal issue (RW), <c>DaneDomyslne.RozchodWewnetrzny</c>, as <c>RozchodyWewnetrzne().Utworz()</c>.</summary>
        InternalIssue,

        /// <summary>Internal receipt (PW), <c>DaneDomyslne.PrzychodWewnetrzny</c>, as <c>PrzychodyWewnetrzne().Utworz()</c>.</summary>
        InternalReceipt,

        /// <summary>
        /// Inter-warehouse transfer (MM): its receipt (MMP), <c>DaneDomyslne.PrzyjecieMiedzymagazynowe</c>, as
        /// <c>PrzyjeciaMiedzymagazynowe().Utworz()</c> before it makes the MMP one-step; the caller does that
        /// (<c>Helpers.InterWarehouseTransfer.Create</c>), and the MMW takes the MMP's branch.
        /// </summary>
        InterWarehouseTransfer
    }

    /// <summary>The document's name in refusals and logs.</summary>
    public static string Name(Kind kind) => kind switch
    {
        Kind.Receipt => "receipt (PA)",
        Kind.NamedReceipt => "named receipt",
        Kind.FiscalReceipt => "fiscal receipt",
        Kind.AdvanceInvoice => "advance invoice",
        Kind.VatMarginInvoice => "VAT margin invoice",
        Kind.PurchaseInvoice => "purchase invoice (FZ)",
        Kind.CustomerOrder => "customer order (ZK)",
        Kind.ExternalIssue => "WZ",
        Kind.ExternalReceipt => "PZ",
        Kind.InternalIssue => "RW",
        Kind.InternalReceipt => "PW",
        Kind.InterWarehouseTransfer => "MM",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>
    /// The new document (its business object) in the requested branch, or the refusal (nothing created). Without a
    /// requested branch nothing is done here, (null, null), and the endpoint creates the document as before.
    /// <paramref name="warehouseSymbol"/> null or empty: the key's <c>DefaultWarehouse</c>. Each <see cref="Kind"/> uses the
    /// default configuration the endpoint's own call uses (SDK 62: <c>UtworzX()</c> is <c>Utworz(DaneDomyslne.X)</c>).
    /// Must run on the SDK thread; the caller disposes the document.
    /// </summary>
    public static (object? Document, string? Refusal) Create(Uchwyt sfera, Resolution resolution, string? warehouseSymbol, Kind kind)
    {
        if (!resolution.Requested || string.IsNullOrEmpty(resolution.Branch))
        {
            return (null, null);
        }

        var (parameters, refusal) = TenantBranch.Parameters(sfera, resolution.Branch,
            string.IsNullOrEmpty(warehouseSymbol) ? resolution.Warehouse : warehouseSymbol);
        if (parameters == null)
        {
            return (null, refusal);
        }

        var defaults = sfera.Konfiguracje().DaneDomyslne;
        Konfiguracja? configuration = kind switch
        {
            Kind.Receipt => defaults.Paragon,
            Kind.NamedReceipt => defaults.ParagonImienny,
            Kind.FiscalReceipt => defaults.ParagonFiskalny,
            Kind.AdvanceInvoice => defaults.FakturaVATZaliczkowa,
            Kind.VatMarginInvoice => defaults.FakturaVATMarza,
            Kind.PurchaseInvoice => defaults.FakturaZakupuVAT,
            Kind.CustomerOrder => defaults.ZamowienieOdKlienta,
            Kind.ExternalIssue => defaults.WydanieZewnetrzne,
            Kind.ExternalReceipt => defaults.PrzyjecieZewnetrzne,
            Kind.InternalIssue => defaults.RozchodWewnetrzny,
            Kind.InternalReceipt => defaults.PrzychodWewnetrzny,
            Kind.InterWarehouseTransfer => defaults.PrzyjecieMiedzymagazynowe,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
        if (configuration == null)
        {
            return (null, $"Branch {resolution.Branch}: Nexo has no default {Name(kind)} configuration; nothing saved.");
        }

        object document = kind switch
        {
            Kind.Receipt or Kind.NamedReceipt or Kind.FiscalReceipt or Kind.AdvanceInvoice or Kind.VatMarginInvoice =>
                sfera.DokumentySprzedazy().Utworz(configuration, parameters),
            Kind.PurchaseInvoice => sfera.DokumentyZakupu().Utworz(configuration, parameters),
            Kind.CustomerOrder => sfera.ZamowieniaOdKlientow().Utworz(configuration, parameters),
            Kind.ExternalIssue => sfera.WydaniaZewnetrzne().Utworz(configuration, parameters),
            Kind.ExternalReceipt => sfera.PrzyjeciaZewnetrzne().Utworz(configuration, parameters),
            Kind.InternalIssue => sfera.RozchodyWewnetrzne().Utworz(configuration, parameters),
            Kind.InternalReceipt => sfera.PrzychodyWewnetrzne().Utworz(configuration, parameters),
            Kind.InterWarehouseTransfer => sfera.PrzyjeciaMiedzymagazynowe().Utworz(configuration, parameters),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
        return (document, null);
    }

    /// <summary>
    /// Null when the document may go on: no branch was named, or the document (<paramref name="header"/>, the
    /// <c>Dane</c> of the business object) is in it. Otherwise the refusal (400, nothing saved).
    /// </summary>
    public static string? Check(Resolution resolution, object? header, Kind kind, string stage, ILogger logger)
    {
        if (!resolution.Requested || string.IsNullOrEmpty(resolution.Branch))
        {
            return null;
        }

        string document = Name(kind);
        string? documentBranch = TenantBranch.Read(header);
        logger.LogInformation("Branch of the {Document} {Stage} (MiejsceWprowadzenia): {Branch}; requested branch: {Requested}",
            document, stage, documentBranch ?? "(none)", resolution.Branch);
        string? refusal = TenantBranch.Check(resolution.Branch, documentBranch, document);
        if (refusal != null)
        {
            logger.LogWarning("{Refusal}", refusal);
        }

        return refusal;
    }

    /// <summary>
    /// Null when the correction (<paramref name="correctionHeader"/>) is in the branch of the document it corrects
    /// (<paramref name="correctedHeader"/>), or that document's branch cannot be read. Otherwise the refusal (nothing saved).
    /// </summary>
    public static string? CheckInherited(object? correctionHeader, object? correctedHeader, string document)
    {
        string? corrected = TenantBranch.Read(correctedHeader);
        if (string.IsNullOrEmpty(corrected))
        {
            return null;
        }

        string? correction = TenantBranch.Read(correctionHeader);
        return string.Equals(corrected, correction, StringComparison.Ordinal)
            ? null
            : $"The {document} would be in branch {correction ?? "(none)"}, the document it corrects is in branch {corrected}; nothing saved.";
    }
}
