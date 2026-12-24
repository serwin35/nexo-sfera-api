using System.Globalization;
using System.Text.Json;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Rules of <c>PUT /api/documents/{id}/party</c> that need no SDK: which roles a document symbol takes, how Nexo reads
/// each role from the document's fields, what refuses the change before Nexo opens the document, what Nexo may change
/// with it, and what must hold after the save.
/// </summary>
/// <remarks>
/// <para>
/// Roles are Nexo's (<c>DokumentPodmiotExtensions.TypPodmiotu</c>, SDK 62.0.0.9537). Nexo reads a role as the first
/// non-empty field of a list that depends on the document's entity type (<c>DokumentPodmiotExtensions._getters</c>, read
/// from the IL of <c>InsERT.Moria.API</c>); <see cref="Party"/> is that table for FS (<c>DokumentDS</c>), FZ
/// (<c>DokumentDZ</c>), PZ and WZ. The writer checks it against Nexo's own reading
/// (<c>DokumentPodmiotExtensions.PodmiotNabywca</c> and its siblings) on the opened document and refuses on any
/// difference.
/// </para>
/// <para>
/// Every setter goes through <c>SferyczneUstawianiePodmiotu.SprobujUstawicPodmiot</c>, which itself refuses a missing
/// card, a role the document type does not have, and an inactive card (<c>PodmiotJestNieaktywnyKomunikat</c>), so no
/// request flag can put an inactive card on a document.
/// </para>
/// <para>
/// A role moves between two cards with the same NIP (<see cref="SameTaxpayer"/>), with one exception
/// (<see cref="SupplierFromOwnCompany"/>): the supplier of a PZ that names the own company's card as a placeholder moves
/// to the real supplier's card, another taxpayer. A PZ's stock is read before and after every save
/// (<see cref="StockChanges"/>).
/// </para>
/// </remarks>
public static class DocumentPartyRules
{
    public const string Seller = "seller";
    public const string Buyer = "buyer";
    public const string Recipient = "recipient";
    public const string Supplier = "supplier";
    public const string Payer = "payer";

    /// <summary>Every role name, in Nexo's order (<c>TypPodmiotu</c>: Sprzedawca, Nabywca, Odbiorca, Dostawca, Platnik).</summary>
    public static readonly IReadOnlyList<string> AllRoles = new[] { Seller, Buyer, Recipient, Supplier, Payer };

    /// <summary>The document symbols this endpoint changes.</summary>
    public static readonly IReadOnlyList<string> SupportedSymbols = new[] { "FS", "WZ", "FZ", "PZ" };

    /// <summary>
    /// The roles this endpoint changes, per symbol; the first is the document's main contractor (<c>Dokument.Podmiot</c>,
    /// Nexo's "Nabywca" on an FS, "Odbiorca" on a WZ, "Sprzedawca" on an FZ, "Dostawca" on a PZ).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> SupportedRoles =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["FS"] = new[] { Buyer, Recipient, Payer },
            ["WZ"] = new[] { Recipient, Buyer, Payer },
            ["FZ"] = new[] { Seller },
            ["PZ"] = new[] { Supplier },
        };

    /// <summary>
    /// The one exception to the same-taxpayer rule, per symbol: the roles that move from the own company's card (a
    /// placeholder) to a card of another taxpayer. A PZ received before its purchase invoice is entered with the own
    /// company as its supplier; the real supplier is set once the invoice arrives. See <see cref="KindOf"/> and
    /// <see cref="CheckSupplierFromOwnCompany"/>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> FromOwnCompanyRoles =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["PZ"] = new[] { Supplier },
        };

    /// <summary>The change kind of a role that moves between two cards with the same NIP (duplicate cards).</summary>
    public const string SameTaxpayer = "same-taxpayer";

    /// <summary>The change kind of a PZ supplier that moves from the own company's card to the real supplier.</summary>
    public const string SupplierFromOwnCompany = "supplier-from-own-company";

    /// <summary>The body fields the endpoint applies.</summary>
    public static readonly IReadOnlyList<string> SupportedFields = new[]
    {
        "role", "contractorId", "expectedContractorId", "expectedNumber", "validateOnly",
    };

    public const int MaxNumberLength = 64;

    /// <summary><c>Dokument.RolaInnegoPodmiotu</c> of a WZ: the other party (<c>NabywcaSprzedawca</c>) is the buyer.</summary>
    public const byte OtherPartyIsBuyer = 0;

    /// <summary><c>Dokument.RolaInnegoPodmiotu</c> of a WZ: the other party is the seller.</summary>
    public const byte OtherPartyIsSeller = 1;

    /// <summary>
    /// The only <c>StatusKSeF</c> values (<c>KSeFExtensions.StatusKSeF</c>) that let a party change: no e-invoice was
    /// generated yet, a paper invoice (<c>NieDotyczy</c>), or a document KSeF does not take (<c>NiePodlegaWysylce</c>, e.g.
    /// WZ, PZ, FZ). Any other status, and a status that cannot be read, refuses.
    /// </summary>
    public static readonly IReadOnlyList<string> PassingKsefStatuses = new[]
    {
        "DoWyslaniaNieWygenerowano", "NieDotyczy", "NiePodlegaWysylce",
    };

    /// <summary>The document this one was made with (<c>Dokument.DokumentPowiazany</c>, e.g. a WZ's FS, a PZ's FZ).</summary>
    public const string LinkedTo = "linked-to";

    /// <summary>A document whose <c>DokumentPowiazany</c> is this one (e.g. an FS's WZ).</summary>
    public const string LinkedFrom = "linked-from";

    /// <summary>An automatic WZ/PZ/KWZ/KPZ of this trade document (<c>DokumentHandlowy.Automatyczne…</c>).</summary>
    public const string Automatic = "automatic";

    /// <summary>The trade document this automatic WZ/PZ was made by (<c>DokumentZrodlowy</c>).</summary>
    public const string AutomaticOf = "automatic-of";

    /// <summary>An RW or DS document of this one (<c>Dokument.DokumentyRW</c>, <c>DokumentyDS</c>).</summary>
    public const string WarehouseDocument = "warehouse-document";

    /// <summary>The document whose line this one adds cost to (<c>PozycjaDlaKtorejDokumentZwiekszaKoszt</c>).</summary>
    public const string AddsCostTo = "adds-cost-to";

    /// <summary>
    /// A document that adds cost to a line of this one (<c>PozycjaDokumentu.DokumentyZwiekszajaceKoszty</c>), e.g. a
    /// carrier's invoice added to a PZ line; the other side of <see cref="AddsCostTo"/>.
    /// </summary>
    public const string CostAddedBy = "cost-added-by";

    /// <summary>
    /// The contractor cards a document's party fields name: <c>Podmiot</c>, <c>Odbiorca</c>, <c>NabywcaSprzedawca</c>
    /// (with <c>RolaInnegoPodmiotu</c>), <c>Dostawca</c>, <c>MojaFirma</c>, and the card of <c>Platnik</c> (a
    /// <c>PodmiotHistoria</c>).
    /// </summary>
    public sealed record PartyFields(int? Main, int? Recipient, int? Other, byte? OtherRole, int? Supplier, int? OwnCompany, int? Payer);

    /// <summary>A role as Nexo reads it: the card, and the <c>Dokument</c> field it comes from (null when empty).</summary>
    public sealed record RoleParty(string Role, int? ContractorId, string? Source);

    /// <summary>A contractor card (<c>Podmiot</c>).</summary>
    public sealed record Contractor(int Id, string? Symbol, string? Name, string? Nip, bool Active, bool OneTime, bool Undefined);

    /// <summary>A settlement of the document (<c>Rozrachunek</c>) and the contractor it names.</summary>
    public sealed record Settlement(int Id, decimal Amount, decimal Remaining, int Entries, int? ContractorId)
    {
        /// <summary>
        /// What else the settlement is tied to and would keep the old contractor: a bank order, a collection document,
        /// an assignment, an accounting note, a compensation proposal, register entries, accounting document lines.
        /// </summary>
        public IReadOnlyList<string> Attachments { get; init; } = Array.Empty<string>();

        /// <summary><c>Rozrachunek.RachunekBankowySplaty</c>: the bank account the settlement is repaid to.</summary>
        public int? RepaymentAccount { get; init; }

        /// <summary><c>RachunekBankowySplaty.Wlasciciel</c>: the card that owns the repayment account.</summary>
        public int? RepaymentAccountOwner { get; init; }

        /// <summary>The repayment account's number (<c>NumerBezSeparatorow</c>, else <c>Numer</c>), for messages.</summary>
        public string? RepaymentAccountNumber { get; init; }

        /// <summary><c>Rozrachunek.DomyslnySposobRozliczania</c> (<c>SposobRozliczaniaRozrachunku</c>).</summary>
        public byte RepaymentMethod { get; init; }

        /// <summary><c>Rozrachunek.Podtyp.Typ</c> (<c>TypRozrachunku</c>: 1 receivable, 2 liability); null without a subtype.</summary>
        public byte? Kind { get; init; }
    }

    /// <summary>A payment of the document (<c>PlatnoscDokumentu</c>).</summary>
    public sealed record Payment(int Id, byte Kind, decimal Amount, bool HasCashFlow);

    /// <summary>A document linked to this one.</summary>
    public record LinkedDocument(int Id, string? Symbol, string? Number, string Relation)
    {
        /// <summary>
        /// The unit it was entered in (<see cref="DocumentReadScope.Readable"/>); null when it was not read, which hides the
        /// document from a key with branches (fail closed).
        /// </summary>
        public DocumentUnit? Unit { get; init; }
    }

    /// <summary>
    /// The contractor data the document prints: <c>PodmiotWybrany</c> (name, NIP, the card it was taken from) and
    /// <c>AdresKontrahenta.LiniaCalosc</c>.
    /// </summary>
    public sealed record Printed(int? ContractorId, string? Name, string? Nip, string? Address);

    /// <summary>Refusals and warnings of one check.</summary>
    public sealed record Checked(List<string> Errors, List<string> Warnings);

    /// <summary>A date of the document, by the bridge's field name.</summary>
    public sealed record DatedField(string Field, DateTime? Date);

    /// <summary>The document's facts, read in SQL before anything is opened.</summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        string? Branch,
        bool Canceled,
        PartyFields Parties,
        string? KsefNumber,
        string? KsefStatus,
        int ElectronicDocuments,
        IReadOnlyList<Settlement> Settlements,
        IReadOnlyList<Payment> Payments,
        int Corrections,
        IReadOnlyList<LinkedDocument> Linked,
        byte? BookingStatus,
        byte? BookingSendStatus,
        IReadOnlyList<DatedField> Dates,
        DateTime? SubiektLock,
        DateTime? AccountingLock,
        bool LockUnreadable)
    {
        /// <summary>Deleted e-invoices Nexo keeps for the document (<c>DaneUsunietychDokumentowElektronicznych</c>).</summary>
        public int DeletedElectronicDocuments { get; init; }

        /// <summary><c>PowiazanieZDokumentemElektronicznym</c> is set.</summary>
        public bool ElectronicDocumentLink { get; init; }

        /// <summary><c>ReczniePowiazanyDokumentElektroniczny</c> is set.</summary>
        public bool ManualElectronicDocument { get; init; }

        /// <summary>
        /// The invoice form is offline or emergency KSeF (<c>KSeFExtensions.FormaFakturyNienatychmiastowa</c>: KSEFOffline,
        /// KSEFAwaryjna): the invoice still goes to KSeF with the parties it was issued with.
        /// </summary>
        public bool OfflineInvoiceForm { get; init; }

        /// <summary>The document's links could not be read; nothing can be said about them, so the change is refused.</summary>
        public bool LinksUnreadable { get; init; }

        /// <summary>
        /// The links Nexo keeps, counted in SQL apart from <see cref="DocumentFacts.Linked"/> (<c>DokumentPowiazany</c>, documents
        /// made with this one, <c>DokumentyPowiazane</c>, realization and associations both ways); any refuses.
        /// </summary>
        public int LinkCount { get; init; }

        /// <summary>Exported or sent JPK_V7 files whose period covers a date of the document (a warning).</summary>
        public IReadOnlyList<string> VatFiles { get; init; } = Array.Empty<string>();

        /// <summary>The JPK_V7 files could not be read (a warning).</summary>
        public bool VatFilesUnreadable { get; init; }
    }

    /// <summary>A line's quantity, prices and VAT rate.</summary>
    public sealed record Line(int Id, decimal Quantity, decimal UnitNet, decimal UnitGross, decimal Net, decimal Gross, string? VatRate);

    /// <summary>A payment's kind, amount, due date and payment form (<c>FormaPlatnosci</c>).</summary>
    public sealed record PaymentTerms(int Id, byte Kind, decimal Amount, DateTime? DueDate)
    {
        public int? FormId { get; init; }
    }

    /// <summary>
    /// What a party change must not move: amounts, currency, calculation method, transaction, price level, VAT flags,
    /// invoice form, lines and payments. <see cref="DeliveryMethod"/> may move (a warning).
    /// </summary>
    public sealed record Content(
        decimal Net,
        decimal Gross,
        decimal ToPay,
        string? Currency,
        Guid? Calculation,
        string? Transaction,
        int? PriceLevel,
        bool? VatDeductible,
        bool SplitPayment,
        byte? InvoiceForm,
        int? DeliveryMethod,
        IReadOnlyList<Line> Lines,
        IReadOnlyList<PaymentTerms> Payments)
    {
        /// <summary><c>IdentyfikatorPodatkowyKlienta</c>: the kind of the customer's tax id (NIP, VAT UE, PESEL, none).</summary>
        public byte? TaxIdKind { get; init; }

        /// <summary><c>ProceduryJpkVat</c>: the JPK_V7 procedure flags.</summary>
        public int JpkProcedures { get; init; }

        /// <summary><c>TypDokumentuJpkVat</c>: the JPK_V7 document type.</summary>
        public byte JpkDocumentType { get; init; }

        /// <summary><c>PrzyczynaZwolnieniaVAT</c>, by id.</summary>
        public int? VatExemptionReason { get; init; }

        /// <summary><c>KursWalutyDokumentu.Kurs</c>.</summary>
        public decimal? DocumentExchangeRate { get; init; }

        /// <summary><c>KursWalutyVat.Kurs</c>.</summary>
        public decimal? VatExchangeRate { get; init; }

        /// <summary><c>WyliczenieVAT</c>: how VAT is calculated.</summary>
        public int VatCalculation { get; init; }

        /// <summary><c>PodlegaDeklaracjiIntrastat</c>.</summary>
        public bool Intrastat { get; init; }

        /// <summary>
        /// <c>RachunekBankowyKlienta</c>, by its number (<see cref="AccountKey"/>): the contractor's bank account on the
        /// document. Compared by number, because the account the new card holds is another record with the same number.
        /// </summary>
        public string? CustomerBankAccount { get; init; }
    }

    /// <summary>The change as Nexo made it in memory: refusals, roles that followed, warnings.</summary>
    public sealed record Plan(List<string> Errors, List<string> Followed, List<string> Warnings);

    /// <summary>The document after the save, read back in SQL.</summary>
    public sealed record SavedState(
        PartyFields Parties,
        int? MainHistoryContractorId,
        decimal Net,
        decimal Gross,
        IReadOnlyList<Settlement> Settlements)
    {
        /// <summary>The contractor bank account's key (<see cref="Content.CustomerBankAccount"/>), read back in SQL.</summary>
        public string? CustomerBankAccount { get; init; }

        /// <summary>The NIP of the printed contractor data (<c>PodmiotWybrany.NIP</c>), read back in SQL.</summary>
        public string? MainHistoryNip { get; init; }
    }

    /// <summary>A stock record of a receipt's line: its lot, a receipt into the lot, or an issue taken from it.</summary>
    public const string StockLot = "lot";

    /// <summary>A receipt (<c>Przychod</c>) into a lot of the document.</summary>
    public const string StockReceipt = "receipt";

    /// <summary>An issue (<c>Rozchod</c> with a <c>Wydanie</c>) taken from a lot of the document, e.g. by a WZ.</summary>
    public const string StockIssue = "issue";

    /// <summary>A <c>Rozchod</c> without a <c>Wydanie</c> on a lot of the document: a reservation or the like.</summary>
    public const string StockReservation = "reservation";

    /// <summary>
    /// One stock record of the document's receiving lines (<c>Przyjecie.Partie</c>, their <c>Przychody</c>, and the
    /// <c>Rozchody</c> taken from them), compared before and after the save: a party change moves no stock.
    /// <paramref name="DocumentId"/> and <paramref name="DocumentNumber"/> name the document that issued it (an issue only);
    /// <paramref name="Cost"/> is its stock cost (<c>Rozchod.KosztMagazynowy</c>).
    /// </summary>
    public sealed record StockRecord(
        string Kind,
        int Id,
        int LineId,
        int? LotId,
        int? ReceiptId,
        decimal Quantity,
        DateTime? Date,
        string? Warehouse,
        int? DocumentId,
        string? DocumentNumber,
        decimal? Cost)
    {
        /// <summary>
        /// The unit the issuing document was entered in (<see cref="DocumentReadScope.Readable"/>); null when it was not
        /// read, which hides the document from a key with branches (fail closed).
        /// </summary>
        public DocumentUnit? IssuingUnit { get; init; }

        /// <summary>
        /// The issuing document's id, number and the issue's cost were withheld (<see cref="RedactStock"/>): the document
        /// is in a branch the API key was not granted.
        /// </summary>
        public bool Withheld { get; init; }
    }

    /// <summary>
    /// Whether a key granted <paramref name="grantedBranches"/> (empty: no limit) may see the document that issued
    /// <paramref name="record"/>, as <c>GET {id}/line-links</c> decides it (<see cref="DocumentReadScope.Readable"/>). A
    /// record without an issuing document has nothing to hide; an issuing document whose unit was not read is hidden.
    /// </summary>
    public static bool IssuerReadable(StockRecord record, IReadOnlyCollection<string> grantedBranches) =>
        record.DocumentId == null
        || (record.IssuingUnit is DocumentUnit unit && DocumentReadScope.Readable(grantedBranches, unit));

    /// <summary>
    /// The record as answered to a key granted <paramref name="grantedBranches"/>: whole when <see cref="IssuerReadable"/>,
    /// else without the issuing document's id and number and without the issue's cost (<see cref="StockRecord.Withheld"/>).
    /// The comparison before and after the save takes the records whole; only what is answered is redacted.
    /// </summary>
    public static StockRecord RedactStock(StockRecord record, IReadOnlyCollection<string> grantedBranches) =>
        IssuerReadable(record, grantedBranches)
            ? record
            : record with { DocumentId = null, DocumentNumber = null, Cost = null, Withheld = true };

    /// <summary>
    /// Whether a key granted <paramref name="grantedBranches"/> (empty: no limit) may see <paramref name="document"/>, as
    /// <c>GET {id}/line-links</c> decides it. A document whose unit was not read is hidden.
    /// </summary>
    private static bool LinkReadable(LinkedDocument document, IReadOnlyCollection<string> grantedBranches) =>
        grantedBranches.Count == 0
        || (document.Unit is DocumentUnit unit && DocumentReadScope.Readable(grantedBranches, unit));

    /// <summary>
    /// The linked document as answered to a key granted <paramref name="grantedBranches"/>: whole when the key may see it,
    /// else only its symbol and relation, <c>accessible: false</c>, as <c>GET {id}/line-links</c> answers such a link.
    /// </summary>
    public static DocumentPartyLinkDto Link(LinkedDocument document, IReadOnlyCollection<string> grantedBranches)
    {
        var readable = LinkReadable(document, grantedBranches);
        return new DocumentPartyLinkDto
        {
            Id = readable ? document.Id : null,
            Number = readable ? document.Number : null,
            Symbol = document.Symbol,
            RelationType = document.Relation,
            Accessible = readable,
        };
    }

    /// <summary>
    /// True when a party change of <paramref name="symbol"/> reads the stock of its receiving lines before and after the
    /// save (<see cref="StockChanges"/>): a PZ, whose lots other documents take from.
    /// </summary>
    public static bool ChecksStock(string symbol) => symbol == "PZ";

    /// <summary>The role name in lower case, or null when it is not one of <see cref="AllRoles"/>.</summary>
    public static string? NormalizeRole(string? role)
    {
        var normalized = role?.Trim().ToLowerInvariant();
        return normalized != null && AllRoles.Contains(normalized, StringComparer.Ordinal) ? normalized : null;
    }

    /// <summary>The roles Nexo defines for a document symbol; empty for a symbol this endpoint does not know.</summary>
    public static IReadOnlyList<string> Roles(string? symbol) => symbol switch
    {
        "FS" or "WZ" => AllRoles,
        "FZ" or "PZ" => new[] { Seller, Buyer, Recipient, Supplier },
        _ => Array.Empty<string>(),
    };

    /// <summary>The role that is the document's main contractor (<c>Dokument.Podmiot</c>).</summary>
    public static string MainRole(string symbol) => SupportedRoles[symbol][0];

    /// <summary>
    /// How Nexo reads <paramref name="role"/> of a <paramref name="symbol"/> document: the first non-empty field of the
    /// role's list (<c>DokumentPodmiotExtensions._getters</c>, SDK 62.0.0.9537).
    /// </summary>
    public static RoleParty Party(string symbol, string role, PartyFields f) => (symbol, role) switch
    {
        ("FS", Seller) => First(role, (f.OwnCompany, "MojaFirma")),
        ("FS", Buyer) => First(role, (f.Main, "Podmiot")),
        ("FS", Recipient) => First(role, (f.Recipient, "Odbiorca"), (f.Main, "Podmiot")),
        ("FS", Supplier) => First(role, (f.Supplier, "Dostawca"), (f.OwnCompany, "MojaFirma")),
        ("FS", Payer) => First(role, (f.Payer, "Platnik")),
        ("FZ", Seller) => First(role, (f.Main, "Podmiot")),
        ("FZ", Buyer) => First(role, (f.OwnCompany, "MojaFirma")),
        ("FZ", Recipient) => First(role, (f.Recipient, "Odbiorca"), (f.OwnCompany, "MojaFirma")),
        ("FZ", Supplier) => First(role, (f.Supplier, "Dostawca"), (f.Main, "Podmiot")),
        ("PZ", Seller) => First(role, (f.Other, "NabywcaSprzedawca"), (f.Main, "Podmiot")),
        ("PZ", Buyer) or ("PZ", Recipient) => First(role, (f.OwnCompany, "MojaFirma")),
        ("PZ", Supplier) => First(role, (f.Main, "Podmiot")),
        ("WZ", Seller) => f.OtherRole == OtherPartyIsSeller
            ? First(role, (f.Other, "NabywcaSprzedawca"), (f.OwnCompany, "MojaFirma"))
            : First(role, (f.OwnCompany, "MojaFirma")),
        ("WZ", Buyer) => f.OtherRole == OtherPartyIsBuyer
            ? First(role, (f.Other, "NabywcaSprzedawca"), (f.Main, "Podmiot"))
            : First(role, (f.Main, "Podmiot")),
        ("WZ", Recipient) => First(role, (f.Main, "Podmiot")),
        ("WZ", Supplier) => First(role, (f.OwnCompany, "MojaFirma")),
        ("WZ", Payer) => First(role, (f.Payer, "Platnik")),
        _ => throw new ArgumentOutOfRangeException(nameof(role), $"Nexo defines no {role} on a {symbol}."),
    };

    /// <summary>Every role of the document, as Nexo reads it from <paramref name="fields"/>.</summary>
    public static Dictionary<string, int?> Effective(string symbol, PartyFields fields) =>
        Roles(symbol).ToDictionary(role => role, role => Party(symbol, role, fields).ContractorId, StringComparer.Ordinal);

    /// <summary>
    /// Checks of the request that need no SDK, one message per problem, prefixed with the field. Fields the endpoint does
    /// not know are refused, not ignored.
    /// </summary>
    public static List<string> CheckRequest(DocumentPartyRequest request)
    {
        var errors = new List<string>();
        errors.AddRange((request.UnknownFields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => $"{key}: not applied by this endpoint (fields: {string.Join(", ", SupportedFields)})."));

        if (string.IsNullOrWhiteSpace(request.Role))
        {
            errors.Add($"role: required, one of {string.Join(", ", AllRoles)}.");
        }
        else if (NormalizeRole(request.Role) == null)
        {
            errors.Add($"role: \"{request.Role}\" is not a party role; use one of {string.Join(", ", AllRoles)}.");
        }

        if (request.ContractorId is not int target)
        {
            errors.Add("contractorId: required (the contractor card the role moves to).");
        }
        else if (target <= 0)
        {
            errors.Add("contractorId: must be a contractor card id (above 0).");
        }

        if (request.ExpectedContractorId is int expected)
        {
            if (expected <= 0)
            {
                errors.Add("expectedContractorId: must be a contractor card id (above 0).");
            }
            else if (expected == request.ContractorId)
            {
                errors.Add("contractorId: it is expectedContractorId; nothing would change.");
            }
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedContractorId: required to save (the card the role names now); optional with validateOnly.");
        }

        if (request.ExpectedNumber is { } number)
        {
            if (string.IsNullOrWhiteSpace(number))
            {
                errors.Add("expectedNumber: must not be blank.");
            }
            else if (number.Length > MaxNumberLength)
            {
                errors.Add($"expectedNumber: at most {MaxNumberLength} characters.");
            }
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedNumber: required to save (the document's current full number); optional with validateOnly.");
        }

        return errors;
    }

    /// <summary>"documentId 113535 (FS 12/2026)".</summary>
    public static string Name(int id, string? symbol, string? number)
    {
        var label = number ?? symbol;
        return string.IsNullOrEmpty(label) ? $"documentId {id}" : $"documentId {id} ({label})";
    }

    public static string Name(DocumentFacts document) => Name(document.Id, document.Symbol, document.Number);

    /// <summary>Null when this endpoint changes <paramref name="role"/> on a <paramref name="symbol"/>; otherwise why not.</summary>
    public static string? CheckRole(int id, string? symbol, string? number, string role)
    {
        var name = Name(id, symbol, number);
        if (symbol == null || !SupportedRoles.TryGetValue(symbol, out var roles))
        {
            return symbol is "KFS" or "KFZ" or "KWZ" or "KPZ"
                ? $"{name}: a correction ({symbol}) is not changed here; it keeps the parties of the document it corrects."
                : $"{name}: only {string.Join(", ", SupportedSymbols)} are changed by this endpoint.";
        }

        if (roles.Contains(role, StringComparer.Ordinal))
        {
            return null;
        }

        return (symbol, role) switch
        {
            ("FZ", Supplier) => $"{name}: on a purchase invoice the invoice's contractor is the seller (Nexo: " +
                                "UstawSprzedawceWedlugId); supplier is a separate \"other supplier\" (DostawcaWybrany) this " +
                                "endpoint does not change. Send role \"seller\".",
            ("PZ", Seller) => $"{name}: on an external receipt the contractor is the supplier; the separate seller " +
                              "(NabywcaSprzedawcaWybrany) is not changed by this endpoint, and a seller read from the " +
                              "supplier follows it. Send role \"supplier\".",
            _ => $"{name}: the {role} of a {symbol} is not changed by this endpoint; it changes {string.Join(", ", roles)}.",
        };
    }

    /// <summary>
    /// Every refusal of the document before Nexo opens it, one message per problem. A document outside the key's branches
    /// gives only <see cref="RequestBranch.NotAccessible"/>.
    /// </summary>
    public static List<string> CheckDocument(DocumentFacts document, string role, IReadOnlyCollection<string> grantedBranches)
    {
        if (!RequestBranch.Grants(grantedBranches, document.Branch))
        {
            return new List<string> { RequestBranch.NotAccessible("documentId", document.Id) };
        }

        var errors = new List<string>();
        var name = Name(document);
        if (CheckRole(document.Id, document.Symbol, document.Number, role) is { } roleError)
        {
            errors.Add(roleError);
            return errors;
        }

        if (document.Canceled)
        {
            errors.Add($"{name}: it is cancelled.");
        }

        if (!string.IsNullOrWhiteSpace(document.KsefNumber))
        {
            errors.Add($"{name}: it has KSeF number {document.KsefNumber}; the e-invoice in KSeF names its parties and does not " +
                       "change. A wrong party on an invoice in KSeF is fixed with a correction invoice.");
        }
        else if (document.KsefStatus == null)
        {
            errors.Add($"{name}: its KSeF status (KSeFExtensions.StatusKSeF) could not be read, so it cannot be shown that no " +
                       "e-invoice names its parties; nothing was changed.");
        }
        else if (!PassingKsefStatuses.Contains(document.KsefStatus, StringComparer.Ordinal))
        {
            errors.Add($"{name}: its KSeF status is {document.KsefStatus}; an e-invoice was generated or sent with its parties. " +
                       $"Only {string.Join(", ", PassingKsefStatuses)} are changed here.");
        }

        if (document.ElectronicDocuments > 0)
        {
            errors.Add($"{name}: Nexo holds {document.ElectronicDocuments} e-invoice(s) for it (DokumentElektroniczny), which " +
                       "keep the party they were made for.");
        }

        if (document.DeletedElectronicDocuments > 0)
        {
            errors.Add($"{name}: Nexo keeps {document.DeletedElectronicDocuments} deleted e-invoice(s) of it " +
                       "(DaneUsunietychDokumentowElektronicznych); one was generated with its parties.");
        }

        if (document.ElectronicDocumentLink || document.ManualElectronicDocument)
        {
            errors.Add($"{name}: it is linked to an e-invoice (PowiazanieZDokumentemElektronicznym or " +
                       "ReczniePowiazanyDokumentElektroniczny), which keeps the party it was made for.");
        }

        if (document.OfflineInvoiceForm)
        {
            errors.Add($"{name}: its invoice form is offline or emergency KSeF (KSEFOffline, KSEFAwaryjna); the invoice was " +
                       "handed over with its parties and still goes to KSeF with them.");
        }

        foreach (var settlement in document.Settlements)
        {
            if (settlement.Entries > 0 || settlement.Remaining != settlement.Amount)
            {
                errors.Add($"{name}: settlement {settlement.Id} is already settled (fully or in part: " +
                           $"{Money(settlement.Amount - settlement.Remaining)} of {Money(settlement.Amount)}); a settled " +
                           "document keeps its contractor. Undo the settlement first.");
            }

            if (settlement.Attachments.Count > 0)
            {
                errors.Add($"{name}: settlement {settlement.Id} is tied to {string.Join(", ", settlement.Attachments)}, which keep " +
                           "the old contractor. Undo those first.");
            }
        }

        foreach (var payment in document.Payments)
        {
            if (payment.Kind != DocumentDatesRules.Deferred)
            {
                errors.Add($"{name}: payment {payment.Id} is not deferred (RodzajPlatnosci {payment.Kind}); a paid or prepaid " +
                           "document keeps its contractor.");
            }
            else if (payment.HasCashFlow)
            {
                errors.Add($"{name}: payment {payment.Id} has a finance document (PrzeplywFinansowy); it keeps its contractor.");
            }
        }

        if (document.BookingStatus is byte status && DocumentDatesRules.LockingBookingStatuses.Contains(status))
        {
            errors.Add($"{name}: its accounting status is DokumentDoKsiegowania.StatusKsiegowy {status}; a document the " +
                       "accountant is booking or has booked keeps its contractor.");
        }

        if (document.LockUnreadable)
        {
            errors.Add($"{name}: Nexo's period lock (BlokadaOkresowObrachunkowych) could not be read, so the document cannot be " +
                       "checked against it; nothing was changed.");
        }
        else if (document.SubiektLock is DateTime locked)
        {
            // Every date of the document, not only the one Nexo's lock follows: the change rewrites the whole document.
            foreach (var date in document.Dates.Where(d => d.Date.HasValue && d.Date.Value.Date <= locked.Date))
            {
                errors.Add($"{name}: its {date.Field} {DocumentDatesRules.Day(date.Date)} is in a locked period (Nexo's period " +
                           $"lock is {DocumentDatesRules.Day(locked)}); unlock it in Nexo first.");
            }
        }

        if (document.Corrections > 0)
        {
            errors.Add($"{name}: it has {document.Corrections} correction(s), which keep the party it had; Nexo does not edit a " +
                       "corrected document.");
        }

        if (document.LinksUnreadable)
        {
            errors.Add($"{name}: its linked documents could not be read, so it cannot be shown that none would keep the old " +
                       "contractor; nothing was changed.");
        }
        else if (document.Linked.Count > 0 || document.LinkCount > 0)
        {
            var listed = document.Linked.Count > 0
                ? string.Join(", ", document.Linked.Select(d => Describe(d, grantedBranches)))
                : $"{document.LinkCount} document(s) Nexo keeps a link to";
            errors.Add($"{name}: it is linked to {listed}; linked documents are not moved together by this endpoint, so nothing " +
                       "was changed. Each is listed in linkedDocuments.");
        }

        return errors;
    }

    /// <summary>
    /// The refusal of a role whose previous card and target are not two cards of one taxpayer. This rule moves documents
    /// between duplicate cards: both cards must carry the same NIP (<see cref="CustomerNipRules.Normalize"/>), and
    /// neither may be empty. Its one exception, a PZ supplier placed on the own company's card, is
    /// <see cref="CheckSupplierFromOwnCompany"/> (<see cref="KindOf"/> chooses). <paramref name="previousId"/> is the card the role names now (null: the role is empty);
    /// <paramref name="previous"/> is that card, null when it could not be read.
    /// </summary>
    public static List<string> CheckSameTaxpayer(string symbol, string role, int? previousId, Contractor? previous, Contractor target)
    {
        var errors = new List<string>();
        if (previousId is not int previousCard)
        {
            errors.Add($"role: the {role} is empty; this endpoint moves a role only from one card to another card of the same " +
                       $"taxpayer (a duplicate card). {OutOfScope(symbol, role)}");
            return errors;
        }

        if (previous == null)
        {
            errors.Add($"role: contractor {previousCard}, the {role} now, could not be read, so its NIP cannot be compared; " +
                       "nothing was changed.");
            return errors;
        }

        var was = CustomerNipRules.Normalize(previous.Nip);
        var now = CustomerNipRules.Normalize(target.Nip);
        if (was == null || now == null)
        {
            var missing = new[] { (was, previous), (now, target) }.Where(p => p.Item1 == null).Select(p => Label(p.Item2));
            errors.Add($"contractorId: {string.Join(" and ", missing)} has no NIP, so it cannot be shown that both cards are " +
                       $"one taxpayer; this endpoint moves a role only between cards with the same NIP. {OutOfScope(symbol, role)}");
        }
        else if (was != now)
        {
            errors.Add($"contractorId: {Label(target)} has NIP {target.Nip}, {Label(previous)} (the {role} now) has NIP " +
                       $"{previous.Nip}; this endpoint moves a role only between cards with the same NIP. {OutOfScope(symbol, role)}");
        }
        else if (!IsPlausibleTaxId(now))
        {
            errors.Add($"contractorId: {Label(previous)} and {Label(target)} both have NIP \"{target.Nip}\", which is neither a " +
                       "Polish NIP with a valid check digit nor an EU VAT number with its country prefix, so it does not show " +
                       "that both cards are one taxpayer. Correct the NIP on the cards first; nothing was changed.");
        }

        return errors;
    }

    /// <summary>
    /// The normalized, plausible NIPs (<see cref="IsPlausibleTaxId"/>) of Nexo's own company cards
    /// (<c>PodmiotMojaFirma</c>).
    /// </summary>
    public static IReadOnlyList<string> OwnCompanyNips(IReadOnlyList<Contractor> ownCompany) =>
        ownCompany
            .Select(card => CustomerNipRules.Normalize(card.Nip))
            .OfType<string>()
            .Where(IsPlausibleTaxId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// True when <paramref name="card"/> stands for the own company: it is one of Nexo's own company cards
    /// (<c>PodmiotMojaFirma</c>), or it carries a plausible NIP of one of them.
    /// </summary>
    public static bool IsOwnCompany(Contractor card, IReadOnlyList<Contractor> ownCompany)
    {
        if (ownCompany.Any(own => own.Id == card.Id))
        {
            return true;
        }

        var nip = CustomerNipRules.Normalize(card.Nip);
        return nip != null && IsPlausibleTaxId(nip) && OwnCompanyNips(ownCompany).Contains(nip, StringComparer.Ordinal);
    }

    /// <summary>
    /// Which rule a change follows. <see cref="SupplierFromOwnCompany"/> when the role is one of
    /// <see cref="FromOwnCompanyRoles"/> of the symbol (the supplier of a PZ), the card it names now is the own company
    /// (<see cref="IsOwnCompany"/>), and the target carries another NIP; otherwise <see cref="SameTaxpayer"/>, the rule of
    /// every other change (<see cref="CheckSameTaxpayer"/>). A target with the previous card's NIP stays a same-taxpayer
    /// change, as before. <paramref name="ownCompany"/> null: Nexo's own company cards could not be read, so no card is
    /// recognised as the own company.
    /// </summary>
    public static string KindOf(string symbol, string role, Contractor? previous, Contractor target, IReadOnlyList<Contractor>? ownCompany)
    {
        if (previous == null || ownCompany == null
            || !FromOwnCompanyRoles.TryGetValue(symbol, out var roles) || !roles.Contains(role, StringComparer.Ordinal)
            || !IsOwnCompany(previous, ownCompany))
        {
            return SameTaxpayer;
        }

        var was = CustomerNipRules.Normalize(previous.Nip);
        return was != null && was == CustomerNipRules.Normalize(target.Nip) ? SameTaxpayer : SupplierFromOwnCompany;
    }

    /// <summary>
    /// The refusal added to a failed same-taxpayer check of a role that could move from the own company
    /// (<see cref="FromOwnCompanyRoles"/>) when Nexo's own company cards could not be read; null otherwise.
    /// </summary>
    public static string? OwnCompanyUnreadable(string symbol, string role, IReadOnlyList<Contractor>? ownCompany) =>
        ownCompany == null && FromOwnCompanyRoles.TryGetValue(symbol, out var roles) && roles.Contains(role, StringComparer.Ordinal)
            ? $"role: Nexo's own company cards (PodmiotMojaFirma) could not be read, so it cannot be shown whether the {role} " +
              "now is the own company as a placeholder; nothing was changed."
            : null;

    /// <summary>
    /// Refusals of a <see cref="SupplierFromOwnCompany"/> change before the document is opened, one per problem. The
    /// supplier the PZ names now (<paramref name="previous"/>) is the own company (<see cref="KindOf"/>); the own company
    /// must carry a plausible NIP; the target must not be an own company card, must carry a plausible NIP and not the own
    /// company's; and the PZ's seller must be read from its supplier (<c>Podmiot</c>, no separate
    /// <c>NabywcaSprzedawca</c>), so that it follows the supplier. Every refusal of <see cref="CheckDocument"/> (a linked
    /// FZ, a KPZ, the period lock, a settlement, booking) and <see cref="CheckTarget"/> applies as well.
    /// </summary>
    public static List<string> CheckSupplierFromOwnCompany(DocumentFacts document, Contractor previous, Contractor target, IReadOnlyList<Contractor> ownCompany)
    {
        var errors = new List<string>();
        var name = Name(document);
        var ownNips = OwnCompanyNips(ownCompany);
        if (ownNips.Count == 0)
        {
            errors.Add($"role: {Label(previous)}, the supplier now, stands for the own company, but no own company card " +
                       "(PodmiotMojaFirma) has a valid NIP, so it cannot be shown that the new supplier is another taxpayer. " +
                       "Correct the own company's NIP in Nexo first; nothing was changed.");
        }

        if (ownCompany.Any(own => own.Id == target.Id))
        {
            errors.Add($"contractorId: {Label(target)} is Nexo's own company card (PodmiotMojaFirma); the supplier moves from the " +
                       "own company to the real supplier's card.");
        }

        var nip = CustomerNipRules.Normalize(target.Nip);
        if (nip == null)
        {
            errors.Add($"contractorId: {Label(target)} has no NIP; the supplier moves from the own company only to a card with a " +
                       "valid NIP. Add the NIP to the card first; nothing was changed.");
        }
        else if (!IsPlausibleTaxId(nip))
        {
            errors.Add($"contractorId: {Label(target)} has NIP \"{target.Nip}\", which is neither a Polish NIP with a valid check " +
                       "digit nor an EU VAT number with its country prefix. Correct it on the card first; nothing was changed.");
        }
        else if (ownNips.Contains(nip, StringComparer.Ordinal))
        {
            errors.Add($"contractorId: {Label(target)} carries the own company's NIP {target.Nip}; it is not a supplier.");
        }

        if (document.Parties.Other is int seller)
        {
            errors.Add($"{name}: its seller is a separate card (NabywcaSprzedawca, contractor {seller}), which would not follow the " +
                       "supplier; the supplier moves from the own company only on a PZ whose seller is its supplier. Correct the " +
                       "PZ in Nexo; nothing was changed.");
        }

        return errors;
    }

    /// <summary>
    /// The change as Nexo made it in memory, for a <see cref="SupplierFromOwnCompany"/> change, on top of
    /// <see cref="CheckPlanned"/>: the seller must follow the supplier to <paramref name="target"/>, and the buyer and the
    /// recipient (the own company, <c>MojaFirma</c>) must not move. <see cref="CheckPlanned"/> alone would take a buyer
    /// that moved from the own company to the target for a role that followed.
    /// </summary>
    public static List<string> CheckOwnCompanyPlan(
        string name,
        int target,
        IReadOnlyDictionary<string, int?> before,
        IReadOnlyDictionary<string, int?> after)
    {
        var errors = new List<string>();
        if (Value(after, Seller) != target)
        {
            errors.Add($"{name}: its seller would be {Card(Value(after, Seller))}, not contractor {target}; the supplier moves " +
                       "from the own company only when the seller follows it. Nothing was saved.");
        }

        foreach (var role in new[] { Buyer, Recipient }.Where(r => Value(before, r) != Value(after, r)))
        {
            errors.Add($"{name}: Nexo would move its {role} from {Card(Value(before, role))} to {Card(Value(after, role))}; on a " +
                       "PZ it is the own company (MojaFirma) and stays. Nothing was saved.");
        }

        return errors;
    }

    /// <summary>
    /// What Nexo would print after a <see cref="SupplierFromOwnCompany"/> change, in place of <see cref="CheckPrinted"/>
    /// for the main contractor: the PZ must print the own company now (a NIP of <paramref name="ownNips"/>), and Nexo's
    /// copy must print the target's card and NIP. The change of the printed data is reported as a warning.
    /// </summary>
    public static Checked CheckPrintedSupplierFromOwnCompany(
        string name,
        Printed? before,
        Printed? after,
        IReadOnlyList<string> ownNips,
        Contractor target)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var was = CustomerNipRules.Normalize(before?.Nip);
        if (was == null || !ownNips.Contains(was, StringComparer.Ordinal))
        {
            errors.Add($"{name}: it prints NIP {Text(before?.Nip)} (PodmiotWybrany), not the own company's; the supplier moves from " +
                       "the own company only on a PZ that prints the own company. Nothing was saved.");
        }

        if (after?.ContractorId != target.Id)
        {
            errors.Add($"{name}: Nexo would print the data of {Card(after?.ContractorId)} (PodmiotWybrany), not of contractor " +
                       $"{target.Id}. Nothing was saved.");
        }

        if (CustomerNipRules.Normalize(after?.Nip) != CustomerNipRules.Normalize(target.Nip))
        {
            errors.Add($"{name}: Nexo would print NIP {Text(after?.Nip)} (PodmiotWybrany), {Label(target)} has NIP " +
                       $"{Text(target.Nip)}. Nothing was saved.");
        }

        if (errors.Count == 0)
        {
            warnings.Add($"{name}: the printed supplier changes from the own company \"{Text(before?.Name)}\", NIP " +
                         $"{Text(before?.Nip)}, \"{Text(before?.Address)}\" to \"{Text(after?.Name)}\", NIP {Text(after?.Nip)}, " +
                         $"\"{Text(after?.Address)}\". Check the printout.");
        }

        return new Checked(errors, warnings);
    }

    /// <summary>
    /// The stock after the save against before it (<see cref="StockChanges"/>): what the save may have changed, and what
    /// another document took meanwhile.
    /// </summary>
    public sealed record StockDifferences(List<string> Changed, List<string> TakenMeanwhile);

    /// <summary>
    /// The stock of the document's receiving lines after the save against before it, one message per difference.
    /// <see cref="StockDifferences.Changed"/> is what a party change must not do: a lot, receipt, issue or reservation that
    /// is gone, or changed in any field (quantity, date, warehouse, the lot or receipt it belongs to, the document that
    /// issued it, its cost), and a new record the save itself may have made. <see cref="StockDifferences.TakenMeanwhile"/>
    /// lists issues and reservations another document took from the lots between the two reads (a WZ entered in Subiekt):
    /// the save moved nothing. A new record counts as such only when every record read before is unchanged and it is
    /// <see cref="MayBeTakenMeanwhile"/>. The records are compared whole; the messages describe them as answered to a key
    /// granted <paramref name="grantedBranches"/> (<see cref="RedactStock"/>).
    /// </summary>
    public static StockDifferences StockChanges(
        IReadOnlyList<StockRecord> before,
        IReadOnlyList<StockRecord> after,
        IReadOnlyCollection<string> grantedBranches)
    {
        // An issue and a reservation are both a Rozchod: a reservation that became an issue is one changed record.
        static (string Table, int Id) Key(StockRecord record) => (record.Kind == StockReservation ? StockIssue : record.Kind, record.Id);

        var changes = new List<string>();
        var was = before.GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        var now = after.GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        string Shown(StockRecord record) => Describe(RedactStock(record, grantedBranches));
        foreach (var (key, record) in was.OrderBy(p => p.Key.Table, StringComparer.Ordinal).ThenBy(p => p.Key.Id))
        {
            if (!now.TryGetValue(key, out var saved))
            {
                changes.Add($"stock: {Shown(record)} is gone.");
            }
            else if (saved != record)
            {
                var (from, to) = (Shown(record), Shown(saved));
                if (from != to)
                {
                    changes.Add($"stock: {from} is now {to}.");
                }
                else if (!IssuerReadable(record, grantedBranches) || !IssuerReadable(saved, grantedBranches))
                {
                    changes.Add($"stock: {from} changed in a field of a document in a branch this API key was not granted.");
                }
                else
                {
                    changes.Add($"stock: {from} changed the unit of the document that issued it.");
                }
            }
        }

        var added = now.Where(p => !was.ContainsKey(p.Key))
            .OrderBy(p => p.Key.Table, StringComparer.Ordinal)
            .ThenBy(p => p.Key.Id)
            .Select(p => p.Value)
            .ToList();

        // Next to a changed or missing record, a new one may be the same goods posted again by the save.
        var unchanged = changes.Count == 0;
        var meanwhile = new List<string>();
        foreach (var record in added)
        {
            if (unchanged && MayBeTakenMeanwhile(record, before))
            {
                meanwhile.Add($"stock: {Shown(record)} is new: another document took it from the PZ while the supplier was being " +
                              "changed. Every lot, receipt and issue read right before the save is unchanged.");
            }
            else
            {
                changes.Add($"stock: {Shown(record)} is new.");
            }
        }

        return new StockDifferences(changes, meanwhile);
    }

    /// <summary>
    /// Whether a record that was not in <paramref name="before"/> can come from another document: a reservation, or an
    /// issue of a known document that had taken nothing from the PZ, taken from a receipt that was there before. A new lot
    /// or receipt, and another issue of a document that took from the PZ already, may come from the save.
    /// </summary>
    private static bool MayBeTakenMeanwhile(StockRecord record, IReadOnlyList<StockRecord> before) =>
        before.Any(r => r.Kind == StockReceipt && r.Id == record.ReceiptId && r.LotId == record.LotId)
        && (record.Kind == StockReservation
            || (record.Kind == StockIssue && record.DocumentId != null && before.All(r => r.DocumentId != record.DocumentId)));

    /// <summary>
    /// EU VAT number prefixes (VIES) other than Poland's: a Polish number must be a NIP with a valid check digit. Greece is
    /// EL, Northern Ireland XI.
    /// </summary>
    public static readonly IReadOnlySet<string> EuVatPrefixes = new HashSet<string>(StringComparer.Ordinal)
    {
        "AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "EL", "ES", "FI", "FR", "HR", "HU", "IE", "IT", "LT", "LU", "LV",
        "MT", "NL", "PT", "RO", "SE", "SI", "SK", "XI",
    };

    /// <summary>
    /// True when a normalized tax id (<see cref="CustomerNipRules.Normalize"/>) can name a taxpayer: ten digits with a
    /// valid NIP check digit (<see cref="CustomerCreator.IsValidPolishNip"/>) and not one digit repeated, or an EU prefix
    /// (<see cref="EuVatPrefixes"/>) followed by 2–13 letters and digits, at least two of them digits. A placeholder such as
    /// "BRAK" is not.
    /// </summary>
    public static bool IsPlausibleTaxId(string? normalized)
    {
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        if (normalized.Length == 10 && normalized.All(char.IsAsciiDigit))
        {
            // One digit ten times (0000000000, 1111111111) passes the check digit, but is a placeholder.
            return normalized.Distinct().Count() > 1 && CustomerCreator.IsValidPolishNip(normalized);
        }

        var rest = normalized.Length > 2 ? normalized[2..] : string.Empty;
        return EuVatPrefixes.Contains(normalized[..Math.Min(2, normalized.Length)])
               && rest.Length is >= 2 and <= 13
               && rest.All(char.IsAsciiLetterOrDigit)
               && rest.Count(char.IsAsciiDigit) >= 2;
    }

    /// <summary>The printed records a party change is checked on: the field, what it prints for, and whether it may be absent before.</summary>
    public sealed record PrintedField(string Field, string What, bool MayAppear);

    /// <summary>The main contractor: <c>PodmiotWybrany</c> with <c>AdresKontrahenta</c>; always printed.</summary>
    public static readonly PrintedField MainPrinted = new("PodmiotWybrany", "contractor", false);

    /// <summary>The recipient: <c>OdbiorcaWybrany</c> with <c>AdresOdbiorcy</c>; may appear when a recipient follows from empty.</summary>
    public static readonly PrintedField RecipientPrinted = new("OdbiorcaWybrany", "recipient", true);

    /// <summary>The payer: <c>Platnik</c> (its own history record) with <c>AdresPlatnika</c>; may appear like the recipient.</summary>
    public static readonly PrintedField PayerPrinted = new("Platnik", "payer", true);

    /// <summary>
    /// What Nexo would print after the change (Nexo's copy) against what the document prints now (SQL), for one printed
    /// record (<paramref name="field"/>; the main contractor by default). Another NIP refuses, and so does a record that
    /// disappears; another name or address is a warning that lists them, and so is a recipient or payer record that
    /// appears where there was none (a role that followed from empty).
    /// </summary>
    public static Checked CheckPrinted(string name, Printed? before, Printed? after, PrintedField? field = null)
    {
        field ??= MainPrinted;
        var errors = new List<string>();
        var warnings = new List<string>();
        if (field.MayAppear && before == null)
        {
            if (after != null)
            {
                warnings.Add($"{name}: it would print a {field.What} it did not print before ({field.Field}): \"{Text(after.Name)}\", " +
                             $"NIP {Text(after.Nip)}, address \"{Text(after.Address)}\". Check the printout.");
            }

            return new Checked(errors, warnings);
        }

        if (field.MayAppear && after == null)
        {
            errors.Add($"{name}: Nexo would no longer print its {field.What} \"{Text(before!.Name)}\" ({field.Field}). Nothing was saved.");
            return new Checked(errors, warnings);
        }

        if (CustomerNipRules.Normalize(before?.Nip) != CustomerNipRules.Normalize(after?.Nip))
        {
            var whose = ReferenceEquals(field, MainPrinted) ? string.Empty : $"the {field.What}'s ";
            errors.Add($"{name}: Nexo would print {whose}NIP {Text(after?.Nip)} instead of {Text(before?.Nip)} ({field.Field}); " +
                       "a party change keeps the taxpayer. Nothing was saved.");
        }

        var differences = new List<string>();
        if (!SameText(before?.Name, after?.Name))
        {
            differences.Add($"name \"{Text(before?.Name)}\" → \"{Text(after?.Name)}\"");
        }

        if (!SameText(before?.Address, after?.Address))
        {
            differences.Add($"address \"{Text(before?.Address)}\" → \"{Text(after?.Address)}\"");
        }

        if (differences.Count > 0)
        {
            var what = ReferenceEquals(field, MainPrinted) ? "contractor" : $"{field.What} ({field.Field})";
            warnings.Add($"{name}: the printed {what} data changes: {string.Join("; ", differences)}. Check the printout.");
        }

        return new Checked(errors, warnings);
    }

    /// <summary>The Nexo values that make a liability lose its repayment account when it moves (see <see cref="CheckRepaymentAccounts"/>).</summary>
    public const byte LiabilityKind = 2;

    /// <summary><c>SposobRozliczaniaRozrachunku.OperacjaBankowa</c> (2) and <c>DyspozycjaBankowa</c> (3).</summary>
    public static readonly IReadOnlyList<byte> BankRepaymentMethods = new byte[] { 2, 3 };

    /// <summary>
    /// Refusals of settlements that would lose their repayment account when they move to <paramref name="financialParty"/>.
    /// Nexo's <c>RozrachunekBO.AktualizujRachunekBankowySplaty</c> [IL], run when a settlement's <c>Podmiot</c> changes,
    /// clears <c>RachunekBankowySplaty</c> of a liability (<c>Podtyp.Typ</c> 2) repaid by bank (<c>DomyslnySposobRozliczania</c>
    /// 2 or 3) when the account's owner (<c>Wlasciciel</c>) is not the settlement's new contractor. The read-back would
    /// then find the account gone after a real save, so this refuses before it.
    /// </summary>
    public static List<string> CheckRepaymentAccounts(string name, IReadOnlyList<Settlement> settlements, int financialParty)
    {
        var errors = new List<string>();
        foreach (var s in settlements)
        {
            var moves = s.ContractorId != financialParty;
            if (!moves || s.RepaymentAccount == null || s.Kind != LiabilityKind || !BankRepaymentMethods.Contains(s.RepaymentMethod)
                || s.RepaymentAccountOwner == financialParty)
            {
                continue;
            }

            var owner = s.RepaymentAccountOwner is int ownerId ? $"of contractor {ownerId}" : "without an owner (Wlasciciel)";
            errors.Add($"{name}: settlement {s.Id} is a liability repaid by bank to account {MaskAccount(AccountKey(s.RepaymentAccountNumber))} " +
                       $"{owner} (RachunekBankowySplaty); Nexo clears that account when the settlement moves to " +
                       $"contractor {financialParty}. In Subiekt, clear the settlement's repayment account or set an account of " +
                       $"contractor {financialParty}, then retry; nothing was saved.");
        }

        return errors;
    }

    /// <summary>A bank account of a card: id, <c>Aktywny</c>, and its number's key (<see cref="AccountKey"/>).</summary>
    public sealed record BankAccount(int Id, bool Active, string? Key);

    /// <summary>The account to put on the document (null: none to put) with a warning that says so, or the refusal.</summary>
    public sealed record AccountChoice(int? AccountId, string? Error, string? Warning = null);

    /// <summary>
    /// What to do with the document's contractor bank account after the setter. Nexo clears <c>RachunekBankowyKlienta</c>
    /// when the main card leaves an FS or FZ [IL]. <paramref name="before"/> is the account's key before the change,
    /// <paramref name="stillSet"/> whether the copy still has one. When it was cleared, the new main card's active account
    /// with the same number is chosen (the lowest id); without one, the refusal says which account to add.
    /// </summary>
    public static AccountChoice KeepCustomerAccount(string name, string? before, bool stillSet, int? card, IEnumerable<BankAccount> cardAccounts)
    {
        if (before == null || stillSet)
        {
            return new AccountChoice(null, null);
        }

        if (before.StartsWith('('))
        {
            return new AccountChoice(null,
                $"{name}: Nexo removes its contractor bank account {before} (RachunekBankowyKlienta) with the old contractor; " +
                "an account without a number cannot be found on the new card. Nothing was saved.");
        }

        var match = card == null
            ? null
            : cardAccounts.Where(a => a.Active && a.Key == before).OrderBy(a => a.Id).FirstOrDefault();
        return match == null
            ? new AccountChoice(null, CustomerAccountMissing(name, before, card))
            : new AccountChoice(match.Id, null,
                $"{name}: Nexo removes its contractor bank account {MaskAccount(before)} (RachunekBankowyKlienta) with the old " +
                $"contractor; the bridge puts back the same number from contractor {card} (account {match.Id}).");
    }

    /// <summary>
    /// The refusal when Nexo cleared the document's contractor bank account (<c>RachunekBankowyKlienta</c>) with the old
    /// main card and the new card <paramref name="card"/> holds no active account with the same number.
    /// </summary>
    public static string CustomerAccountMissing(string name, string? account, int? card) =>
        card is int id
            ? $"{name}: Nexo removes its contractor bank account {MaskAccount(account)} (RachunekBankowyKlienta) with the old " +
              $"contractor, and contractor {id} has no active account with that number. Add account {MaskAccount(account)} to " +
              $"card {id} first (Subiekt or PUT /api/customers/{id} bankAccount), then retry; nothing was saved."
            : $"{name}: Nexo removes its contractor bank account {MaskAccount(account)} (RachunekBankowyKlienta) and the " +
              "document names no main contractor to take it from; nothing was saved.";

    /// <summary>
    /// The comparison key of a bank account number (<see cref="BankAccountNumberRules.Key"/>: letters and digits, upper
    /// case, an NRB without "PL"); null when there is none.
    /// </summary>
    public static string? AccountKey(string? number) => BankAccountNumberRules.Key(number);

    /// <summary>An account number for a message: the first two and the last four characters, the rest masked.</summary>
    public static string MaskAccount(string? key) => key switch
    {
        null or "" => "(none)",
        { Length: <= 6 } => new string('*', key.Length),
        _ => key[..2] + new string('*', key.Length - 6) + key[^4..],
    };

    /// <summary>
    /// The card a settlement of the document must name, as Nexo's <c>DokumentPodmiotExtensions.PodmiotFinansowy</c> reads
    /// it [IL]: the payer of a sales document (FS; a WZ is assumed to be one), the seller of a purchase document (FZ: the
    /// main contractor; PZ: <c>NabywcaSprzedawca</c>, else the main contractor). The writer checks this table against Nexo's
    /// own reading before every save that has a settlement.
    /// </summary>
    public static int? FinancialParty(string symbol, PartyFields fields) => symbol switch
    {
        "FS" or "WZ" => fields.Payer,
        "FZ" or "PZ" => Party(symbol, Seller, fields).ContractorId,
        _ => null,
    };

    /// <summary>
    /// The checks of <see cref="NotKept"/> that hold for any saved document, on a document whose role already names the
    /// target (a replay): the printed data belongs to the main contractor and carries <paramref name="expectedPrintedNip"/>
    /// (<see cref="PrintedNipOnReplay"/>; null: not compared), and each settlement names the financial party.
    /// </summary>
    public static List<string> NotKeptOnReplay(
        string symbol,
        PartyFields fields,
        int? mainHistoryContractorId,
        IReadOnlyList<Settlement> settlements,
        string? printedNip = null,
        string? expectedPrintedNip = null)
    {
        var errors = new List<string>();
        if (PrintedNipNotKept(printedNip, expectedPrintedNip) is { } nipError)
        {
            errors.Add(nipError);
        }

        if (mainHistoryContractorId != fields.Main)
        {
            errors.Add($"the printed contractor data (PodmiotWybrany) belongs to {Card(mainHistoryContractorId)}, the document " +
                       $"names {Card(fields.Main)}.");
        }

        var financialParty = FinancialParty(symbol, fields);
        foreach (var settlement in settlements.Where(s => s.ContractorId != financialParty))
        {
            errors.Add($"settlement {settlement.Id} names {Card(settlement.ContractorId)}; the document's financial party is " +
                       $"{Card(financialParty)}. Correct the settlement in Nexo.");
        }

        return errors;
    }

    /// <summary>
    /// The NIP the printed contractor data must carry on a replay, as <see cref="NotKept"/> checks it after a
    /// <see cref="SupplierFromOwnCompany"/> save: the target's, when the role is one of <see cref="FromOwnCompanyRoles"/>.
    /// Null (not compared) for every other role, and when <paramref name="previous"/> (the card the request expected) has the
    /// target's NIP: between two cards of one taxpayer the save keeps the printed NIP, which an old document may hold from
    /// before the card's NIP was corrected.
    /// </summary>
    public static string? PrintedNipOnReplay(string symbol, string role, Contractor? previous, Contractor? target)
    {
        var nip = CustomerNipRules.Normalize(target?.Nip);
        return nip != null
               && FromOwnCompanyRoles.TryGetValue(symbol, out var roles) && roles.Contains(role, StringComparer.Ordinal)
               && CustomerNipRules.Normalize(previous?.Nip) != nip
            ? target!.Nip
            : null;
    }

    /// <summary>
    /// The warning of a replay whose request does not say which card the role had (<c>expectedContractorId</c>, optional only
    /// with <c>validateOnly</c>): the printed NIP is not the card's (<see cref="PrintedNipOnReplay"/>), which is wrong after a
    /// change from the own company's card but usual on an older document. Null when they agree or are not compared.
    /// </summary>
    public static string? ReplayNipWarning(string name, string? printed, string? expected) =>
        PrintedNipNotKept(printed, expected) is { } difference
            ? $"{name}: {difference} An older document may hold the NIP the card had then; after a change from the own company's " +
              "card it must be the supplier's. Send expectedContractorId to have it checked."
            : null;

    /// <summary>
    /// How a replay treats the printed NIP: compared with <paramref name="expected"/> (a difference is
    /// <see cref="NotKeptOnReplay"/>, 500) when the request names the card the role had. Only a check may leave it out;
    /// without it an old printed NIP cannot be told from one that was not kept, so nothing is compared and a difference is
    /// a warning.
    /// </summary>
    public static (string? Compared, string? Warning) ReplayNip(
        string name, int? expectedContractorId, string? printed, string? expected) =>
        expectedContractorId == null ? (null, ReplayNipWarning(name, printed, expected)) : (expected, null);

    /// <summary>The warning of a replay on a document whose stock is checked (<see cref="ChecksStock"/>).</summary>
    public static string ReplayStockWarning(string name, bool read) =>
        (read
            ? $"{name}: stockAfter is its stock now; it was not compared with the stock before the change, which this request " +
              "cannot know. "
            : $"{name}: its stock could not be read, and it was not compared with the stock before the change. ") +
        "This answer does not confirm the stock: if an earlier answer to this change was a 500, compare it with that answer's " +
        "stockBefore, or check lot-trace.";

    /// <summary>What a person must know of a <see cref="SupplierFromOwnCompany"/> change that has to be taken back.</summary>
    public static string OneWay(string name) =>
        $"{name}: this endpoint does not undo the change: it moves the supplier neither back to the own company nor on to " +
        "another taxpayer. If the supplier is wrong, correct the PZ by hand in Subiekt.";

    private static string? PrintedNipNotKept(string? printed, string? expected) =>
        expected != null && CustomerNipRules.Normalize(printed) != CustomerNipRules.Normalize(expected)
            ? $"the printed contractor data (PodmiotWybrany) has NIP {Text(printed)}, the new supplier's card has NIP {expected}."
            : null;

    /// <summary>Refusals of the card the role moves to.</summary>
    public static List<string> CheckTarget(Contractor? card, int id)
    {
        if (card == null)
        {
            return new List<string> { $"contractorId: there is no contractor card {id}." };
        }

        var errors = new List<string>();
        var label = Label(card);
        if (!card.Active)
        {
            errors.Add($"contractorId: {label} is inactive; Nexo does not put an inactive card on a document " +
                       "(PodmiotJestNieaktywny). Activate it first.");
        }

        if (card.Undefined)
        {
            errors.Add($"contractorId: {label} is Nexo's undefined contractor (Nieokreslony).");
        }

        if (card.OneTime)
        {
            errors.Add($"contractorId: {label} is a one-time card (Jednorazowy); a saved document moves only to a regular card.");
        }

        return errors;
    }

    /// <summary>
    /// The number conflict (409), checked before <see cref="IsAlreadyApplied"/>: a request sent to the wrong document id
    /// must not answer 200 because that document happens to name the card already.
    /// </summary>
    public static List<string> CheckExpectedNumber(DocumentFacts document, DocumentPartyRequest request)
    {
        var conflicts = new List<string>();
        if (request.ExpectedNumber != null && !DocumentDatesRules.SameNumber(request.ExpectedNumber, document.Number))
        {
            conflicts.Add($"expectedNumber: {Name(document)} has number {document.Number ?? "(none)"}, not {request.ExpectedNumber}; " +
                          "nothing was changed.");
        }

        return conflicts;
    }

    /// <summary>
    /// Conflicts with what the client expects (409): the number (<see cref="CheckExpectedNumber"/>, also checked before
    /// the replay), and the card the role names now. The card is checked after <see cref="IsAlreadyApplied"/>, so a retry
    /// after a save answers 200 with <c>changed: false</c>.
    /// </summary>
    public static List<string> CheckExpected(DocumentFacts document, DocumentPartyRequest request, string role, int? current)
    {
        var conflicts = CheckExpectedNumber(document, request);
        var name = Name(document);
        if (request.ExpectedContractorId is int expected && expected != current)
        {
            conflicts.Add($"expectedContractorId: the {role} of {name} is {Card(current)}, not contractor {expected}; nothing was changed.");
        }

        return conflicts;
    }

    /// <summary>True when the role already names <paramref name="target"/>: a replay of a saved change.</summary>
    public static bool IsAlreadyApplied(int? current, int target) => current == target;

    /// <summary>Warnings that do not stop the change.</summary>
    public static List<string> Warnings(DocumentFacts document)
    {
        var warnings = new List<string>();
        var name = Name(document);
        if (document.BookingSendStatus == DocumentDatesRules.SentToOffice)
        {
            warnings.Add($"{name} was already sent to the accounting office (DokumentDoKsiegowania.StatusWysylki = " +
                         $"{DocumentDatesRules.SentToOffice}); tell the office about the new contractor.");
        }

        if (!document.LockUnreadable && document.AccountingLock is DateTime locked
            && document.Dates.Any(d => d.Date.HasValue && d.Date.Value.Date <= locked.Date))
        {
            warnings.Add($"{name} has a date on or before the accounting lock ({DocumentDatesRules.Day(locked)}); the accountant " +
                         "should know the contractor changed.");
        }

        if (document.VatFiles.Count > 0)
        {
            warnings.Add($"{name}: {string.Join(", ", document.VatFiles)} already covers its dates; the accountant decides whether " +
                         "the JPK_V7 must be corrected for the new contractor.");
        }
        else if (document.VatFilesUnreadable)
        {
            warnings.Add($"{name}: the JPK_V7 files could not be read, so it is not known whether one already covers its dates.");
        }

        return warnings;
    }

    /// <summary>
    /// Roles Nexo reads on the opened document (<paramref name="nexo"/>) that differ from <see cref="Party"/> applied to
    /// the document's fields (<paramref name="fields"/>, from SQL or from Nexo's copy): the document changed in between,
    /// or the role table does not match Nexo. Either refuses.
    /// </summary>
    public static List<string> CheckRoles(string name, IReadOnlyList<string> roles, IReadOnlyDictionary<string, int?> fields,
        IReadOnlyDictionary<string, int?> nexo, string fieldsSource)
    {
        return roles
            .Where(role => Value(fields, role) != Value(nexo, role))
            .Select(role => $"{name}: Nexo reads its {role} as {Card(Value(nexo, role))}, {fieldsSource} as " +
                            $"{Card(Value(fields, role))}; nothing was saved. Read the document again.")
            .ToList();
    }

    /// <summary>
    /// The change as Nexo made it in memory. The requested role must name <paramref name="target"/>. Another role may move
    /// only from the previous card (or from empty) to the target, as the payer of an FS follows its buyer; any other move
    /// refuses.
    /// </summary>
    public static Plan CheckPlanned(
        string name,
        string role,
        int? previous,
        int target,
        IReadOnlyList<string> roles,
        IReadOnlyDictionary<string, int?> before,
        IReadOnlyDictionary<string, int?> after)
    {
        var errors = new List<string>();
        var followed = new List<string>();
        var warnings = new List<string>();
        if (Value(after, role) != target)
        {
            errors.Add($"{name}: Nexo set its {role} to {Card(Value(after, role))}, not contractor {target} (e.g. the head " +
                       "office of the card); nothing was saved.");
        }

        foreach (var other in roles.Where(r => r != role))
        {
            var was = Value(before, other);
            var now = Value(after, other);
            if (was == now)
            {
                continue;
            }

            if (now == target && (was == previous || was == null))
            {
                followed.Add(other);
                warnings.Add(was == null
                    ? $"{name}: its {other} was empty; Nexo sets it to contractor {target} with the {role}."
                    : $"{name}: Nexo moves its {other} from contractor {was} to contractor {target} with the {role}.");
                continue;
            }

            errors.Add($"{name}: with the {role} Nexo would also change its {other} from {Card(was)} to {Card(now)}, which " +
                       "was not asked; nothing was saved. Change it in Nexo.");
        }

        return new Plan(errors, followed, warnings);
    }

    /// <summary>Everything a party change must not move, compared before and after Nexo made it in memory.</summary>
    public static List<string> ContentChanges(string name, Content before, Content after)
    {
        var changes = new List<string>();
        void Compare<T>(string what, T was, T now, Func<T, string> show)
        {
            if (!EqualityComparer<T>.Default.Equals(was, now))
            {
                changes.Add($"{name}: Nexo would change its {what} from {show(was)} to {show(now)} with the new contractor; " +
                            "nothing was saved. A party change keeps the document's amounts, VAT and payments.");
            }
        }

        Compare("net value", before.Net, after.Net, Money);
        Compare("gross value", before.Gross, after.Gross, Money);
        Compare("amount to pay", before.ToPay, after.ToPay, Money);
        Compare("currency", before.Currency, after.Currency, Text);
        Compare("calculation method (OperacjePrzeliczaniaPozycji)", before.Calculation, after.Calculation, g => g?.ToString() ?? "(none)");
        Compare("transaction (TransakcjaHandlowa)", before.Transaction, after.Transaction, Text);
        Compare("price level (PoziomCen)", before.PriceLevel, after.PriceLevel, i => i?.ToString(CultureInfo.InvariantCulture) ?? "(none)");
        Compare("VAT deduction flag (VatPodlegaOdliczeniu)", before.VatDeductible, after.VatDeductible, Bool);
        Compare("split payment flag (WymagaPodzielonejPlatnosci)", before.SplitPayment, after.SplitPayment, b => Bool(b));
        Compare("invoice form (FormaFaktury)", before.InvoiceForm, after.InvoiceForm, b => b?.ToString(CultureInfo.InvariantCulture) ?? "(none)");
        Compare("tax id kind (IdentyfikatorPodatkowyKlienta)", before.TaxIdKind, after.TaxIdKind, b => b?.ToString(CultureInfo.InvariantCulture) ?? "(none)");
        Compare("JPK_V7 procedures (ProceduryJpkVat)", before.JpkProcedures, after.JpkProcedures, i => i.ToString(CultureInfo.InvariantCulture));
        Compare("JPK_V7 document type (TypDokumentuJpkVat)", before.JpkDocumentType, after.JpkDocumentType, b => b.ToString(CultureInfo.InvariantCulture));
        Compare("VAT exemption reason (PrzyczynaZwolnieniaVAT)", before.VatExemptionReason, after.VatExemptionReason, Id);
        Compare("exchange rate (KursWalutyDokumentu)", before.DocumentExchangeRate, after.DocumentExchangeRate, Rate);
        Compare("VAT exchange rate (KursWalutyVat)", before.VatExchangeRate, after.VatExchangeRate, Rate);
        Compare("VAT calculation (WyliczenieVAT)", before.VatCalculation, after.VatCalculation, i => i.ToString(CultureInfo.InvariantCulture));
        Compare("Intrastat flag (PodlegaDeklaracjiIntrastat)", before.Intrastat, after.Intrastat, b => Bool(b));
        Compare("contractor bank account (RachunekBankowyKlienta)", before.CustomerBankAccount, after.CustomerBankAccount, MaskAccount);

        var lines = after.Lines.ToDictionary(l => l.Id);
        foreach (var line in before.Lines)
        {
            if (!lines.TryGetValue(line.Id, out var now))
            {
                changes.Add($"{name}: Nexo would remove or replace line {line.Id}; nothing was saved.");
            }
            else if (now != line)
            {
                changes.Add($"{name}: Nexo would change line {line.Id} from {Describe(line)} to {Describe(now)}; nothing was saved.");
            }
        }

        foreach (var added in after.Lines.Where(l => before.Lines.All(b => b.Id != l.Id)))
        {
            changes.Add($"{name}: Nexo would add line {Describe(added)}; nothing was saved.");
        }

        var payments = after.Payments.ToDictionary(p => p.Id);
        foreach (var payment in before.Payments)
        {
            if (!payments.TryGetValue(payment.Id, out var now))
            {
                changes.Add($"{name}: Nexo would remove or replace payment {payment.Id}; nothing was saved.");
            }
            else if (now != payment)
            {
                changes.Add($"{name}: Nexo would change payment {payment.Id} from {Describe(payment)} to {Describe(now)} (the new " +
                            "contractor's terms); nothing was saved.");
            }
        }

        foreach (var added in after.Payments.Where(p => before.Payments.All(b => b.Id != p.Id)))
        {
            changes.Add($"{name}: Nexo would add payment {Describe(added)}; nothing was saved.");
        }

        return changes;
    }

    /// <summary>What may move with the contractor and is only reported.</summary>
    public static List<string> SideEffects(string name, Content before, Content after)
    {
        var warnings = new List<string>();
        if (before.DeliveryMethod != after.DeliveryMethod)
        {
            warnings.Add($"{name}: Nexo changes its delivery method (SposobDostawy) from {Id(before.DeliveryMethod)} to " +
                         $"{Id(after.DeliveryMethod)}, the new contractor's default.");
        }

        return warnings;
    }

    /// <summary>
    /// What Nexo did not keep, compared in SQL after the save: the requested role, every other role against Nexo's plan,
    /// the main party's printed data, the totals, each settlement's contractor against the document's financial party
    /// (<c>DokumentPodmiotExtensions.PodmiotFinansowy</c>, read before the save), and each settlement's repayment bank
    /// account against <paramref name="settlementsBefore"/>. <paramref name="expectedPrintedNip"/> (a
    /// <see cref="SupplierFromOwnCompany"/> change: the target's NIP) is the NIP the printed contractor data must carry.
    /// </summary>
    public static List<string> NotKept(
        string symbol,
        string role,
        int target,
        IReadOnlyDictionary<string, int?> planned,
        SavedState saved,
        int? financialParty,
        decimal netBefore,
        decimal grossBefore,
        IReadOnlyList<Settlement> settlementsBefore,
        string? customerBankAccountBefore,
        string? expectedPrintedNip = null)
    {
        var errors = new List<string>();
        var effective = Effective(symbol, saved.Parties);
        if (PrintedNipNotKept(saved.MainHistoryNip, expectedPrintedNip) is { } nipError)
        {
            errors.Add(nipError);
        }

        if (saved.CustomerBankAccount != customerBankAccountBefore)
        {
            errors.Add($"the contractor bank account (RachunekBankowyKlienta) is {MaskAccount(saved.CustomerBankAccount)}, it was " +
                       $"{MaskAccount(customerBankAccountBefore)}.");
        }

        if (Value(effective, role) != target)
        {
            errors.Add($"{role}: saved as {Card(Value(effective, role))}, not contractor {target}.");
        }

        foreach (var other in Roles(symbol).Where(r => r != role && Value(effective, r) != Value(planned, r)))
        {
            errors.Add($"{other}: saved as {Card(Value(effective, other))}; Nexo had it as {Card(Value(planned, other))} before the save.");
        }

        if (saved.MainHistoryContractorId != saved.Parties.Main)
        {
            errors.Add($"the printed contractor data (PodmiotWybrany) belongs to {Card(saved.MainHistoryContractorId)}, the document " +
                       $"names {Card(saved.Parties.Main)}.");
        }

        if (saved.Net != netBefore || saved.Gross != grossBefore)
        {
            errors.Add($"totals: net {Money(netBefore)} → {Money(saved.Net)}, gross {Money(grossBefore)} → {Money(saved.Gross)}.");
        }

        foreach (var settlement in saved.Settlements.Where(s => s.ContractorId != financialParty))
        {
            errors.Add($"settlement {settlement.Id} names {Card(settlement.ContractorId)}; the document's financial party is " +
                       $"{Card(financialParty)}. Correct the settlement in Nexo.");
        }

        var accounts = settlementsBefore.ToDictionary(s => s.Id, s => s.RepaymentAccount);
        foreach (var settlement in saved.Settlements)
        {
            if (!accounts.TryGetValue(settlement.Id, out var was))
            {
                errors.Add($"settlement {settlement.Id} was not on the document before the save.");
            }
            else if (was != settlement.RepaymentAccount)
            {
                errors.Add($"settlement {settlement.Id}: its repayment bank account (RachunekBankowySplaty) moved from {Id(was)} to " +
                           $"{Id(settlement.RepaymentAccount)}.");
            }
        }

        foreach (var gone in settlementsBefore.Where(b => saved.Settlements.All(s => s.Id != b.Id)))
        {
            errors.Add($"settlement {gone.Id} is no longer on the document.");
        }

        return errors;
    }

    /// <summary>The document's fields that still name <paramref name="previous"/>.</summary>
    public static List<string> RemainingReferences(int? previous, PartyFields fields, IReadOnlyList<Settlement> settlements)
    {
        if (previous is not int card)
        {
            return new List<string>();
        }

        var references = new (int? Id, string Field)[]
            {
                (fields.Main, "Podmiot"),
                (fields.Recipient, "Odbiorca"),
                (fields.Other, "NabywcaSprzedawca"),
                (fields.Supplier, "Dostawca"),
                (fields.Payer, "Platnik"),
            }
            .Where(f => f.Id == card)
            .Select(f => $"Dokument.{f.Field} still names contractor {card}.")
            .ToList();
        references.AddRange(settlements.Where(s => s.ContractorId == card).Select(s => $"settlement {s.Id} still names contractor {card}."));
        return references;
    }

    /// <summary>"contractor 12 (K0001, Firma)".</summary>
    public static string Label(Contractor card)
    {
        var parts = new[] { card.Symbol, card.Name }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count == 0 ? $"contractor {card.Id}" : $"contractor {card.Id} ({string.Join(", ", parts)})";
    }

    private static RoleParty First(string role, params (int? Id, string Field)[] fields)
    {
        foreach (var (id, field) in fields)
        {
            if (id.HasValue)
            {
                return new RoleParty(role, id, field);
            }
        }

        return new RoleParty(role, null, null);
    }

    private static int? Value(IReadOnlyDictionary<string, int?> roles, string role) =>
        roles.TryGetValue(role, out var id) ? id : null;

    private static string Card(int? id) => id is int value ? $"contractor {value}" : "empty";

    internal static string Describe(LinkedDocument document) =>
        $"{document.Number ?? document.Symbol ?? "document"} (id {document.Id}, {document.Relation})";

    /// <summary><see cref="Describe(LinkedDocument)"/>, without the id and number of a document the key may not see.</summary>
    internal static string Describe(LinkedDocument document, IReadOnlyCollection<string> grantedBranches) =>
        LinkReadable(document, grantedBranches)
            ? Describe(document)
            : $"{document.Symbol ?? "a document"} in a branch this API key was not granted ({document.Relation})";

    private static string Describe(Line line) =>
        $"{line.Quantity.ToString(CultureInfo.InvariantCulture)} × {Money(line.UnitNet)} net / {Money(line.UnitGross)} gross, " +
        $"{Money(line.Net)} net / {Money(line.Gross)} gross, VAT {line.VatRate ?? "(none)"}";

    private static string Describe(StockRecord r)
    {
        var parts = new List<string> { $"{r.Kind} {r.Id} of line {r.LineId}" };
        if (r.Kind != StockLot && r.LotId is int lot) parts.Add($"lot {lot}");
        if (r.Kind is StockIssue or StockReservation && r.ReceiptId is int receipt) parts.Add($"receipt {receipt}");
        parts.Add($"quantity {r.Quantity.ToString(CultureInfo.InvariantCulture)}");
        if (r.Date is DateTime date) parts.Add(DocumentDatesRules.Day(date));
        if (r.Warehouse != null) parts.Add($"warehouse {r.Warehouse}");
        if (r.DocumentId is int document) parts.Add($"by {r.DocumentNumber ?? "document"} (id {document})");
        if (r.Withheld) parts.Add("by a document in a branch this API key was not granted");
        if (r.Cost is decimal cost) parts.Add($"cost {Money(cost)}");
        return $"({string.Join(", ", parts)})";
    }

    private static string Describe(PaymentTerms payment) =>
        $"kind {payment.Kind}, {Money(payment.Amount)}, due {DocumentDatesRules.Day(payment.DueDate)}, form {Id(payment.FormId)}";

    /// <summary>Why a different taxpayer is not this endpoint's change.</summary>
    private static string OutOfScope(string symbol, string role) => symbol switch
    {
        "FS" => $"A different {role} is a different invoice: issue a correction invoice (KFS); that is out of scope here.",
        "FZ" => "A different seller is another supplier's invoice: correct it, or delete it and enter the supplier's invoice; " +
                "that is out of scope here.",
        "PZ" when role == Supplier => "A different supplier is out of scope here, unless the PZ names the own company " +
                                      "(Nexo's PodmiotMojaFirma card, or a card with its NIP) as a placeholder supplier: " +
                                      "correct the PZ in Nexo.",
        _ => $"A different {role} is out of scope here: correct the {symbol} in Nexo.",
    };

    private static bool SameText(string? a, string? b) =>
        string.Equals(a?.Trim() ?? string.Empty, b?.Trim() ?? string.Empty, StringComparison.Ordinal);

    private static string Rate(decimal? rate) => rate?.ToString("0.######", CultureInfo.InvariantCulture) ?? "(none)";

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Text(string? value) => string.IsNullOrEmpty(value) ? "(none)" : value;

    private static string Id(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "(none)";

    private static string Bool(bool? value) => value == true ? "true" : value == false ? "false" : "(none)";
}
