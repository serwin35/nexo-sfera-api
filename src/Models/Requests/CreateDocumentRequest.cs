using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Request of <c>POST /api/documents/sales-invoice</c>, <c>customer-order</c>, <c>purchase-invoice</c> and
/// <c>vat-margin-invoice</c>. A field the called endpoint does not write is refused (400, nothing created), never ignored.
/// Every one but <c>sales-invoice</c> refuses the payment (<see cref="PaymentMethodId"/>, <see cref="PaymentMethod"/>,
/// <see cref="IsDeferredPayment"/>, <see cref="DueDate"/>), <see cref="StatusId"/> and
/// <see cref="CalculatePricesFromGross"/>; <c>customer-order</c> and <c>purchase-invoice</c> also <see cref="SaleDate"/>.
/// </summary>
public class CreateDocumentRequest
{
    [Required]
    public DocumentType Type { get; set; }

    public int? CustomerId { get; set; }

    [MaxLength(13)]
    public string? CustomerNIP { get; set; }

    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// Branch (oddział) to create the document in: the symbol of a Nexo organisational unit the API key may name
    /// (<c>DefaultBranch</c> or <c>AllowedBranches</c>). Leave it out for the key's branch, as before. Only the endpoints in
    /// <c>GET /api/documents/capabilities</c> → <c>requestBranch</c> take it; every other endpoint refuses it (400).
    /// </summary>
    [MaxLength(50)]
    public string? BranchSymbol { get; set; }

    public DateTime? IssueDate { get; set; }

    public DateTime? SaleDate { get; set; }

    /// <summary>
    /// Due date of the requested deferred payment (<c>PlatnoscDokumentu.Termin</c>); <c>POST /api/documents/sales-invoice</c>
    /// only, together with <c>paymentMethodId</c> or <c>paymentMethod</c>. With an immediate form only a date on or before
    /// the issue date is accepted (the payment is made at issue). Not with <c>dueDays</c>.
    /// </summary>
    public DateTime? DueDate { get; set; }

    /// <summary>
    /// Term of the requested deferred payment in days (<c>PlatnoscDokumentu.TerminDni</c>, 0-3650); Nexo sets the due date
    /// from it. <c>POST /api/documents/sales-invoice</c> only (the other endpoints sharing this model refuse it), together
    /// with <c>paymentMethodId</c> or <c>paymentMethod</c>. Not with <c>dueDate</c>.
    /// </summary>
    public int? DueDays { get; set; }

    /// <summary>
    /// Name of the payment form (<c>FormaPlatnosci.Nazwa</c>, exact, case ignored), e.g. "Przelew" or "Gotówka"; or send
    /// <c>paymentMethodId</c>. On <c>POST /api/documents/sales-invoice</c> the invoice gets one payment in this form instead
    /// of Nexo's default; a form Nexo does not allow on the document is refused (400), never replaced by the default.
    /// </summary>
    [MaxLength(50)]
    public string? PaymentMethod { get; set; }

    /// <summary>
    /// Id of the payment form (<c>GET /api/dictionary/payment-methods</c>); alternative to <c>paymentMethod</c>.
    /// </summary>
    public int? PaymentMethodId { get; set; }

    /// <summary>
    /// Optional: the kind of payment the client expects. The form decides it in Nexo (a deferred form makes a deferred
    /// payment and a receivable, an immediate form is paid at issue); a value that contradicts the form is refused (400).
    /// Leave it out to let the form decide. <c>true</c> without a form is refused; <c>false</c> without a form keeps Nexo's
    /// default payment.
    /// </summary>
    public bool? IsDeferredPayment { get; set; }

    /// <summary>
    /// The documents are issued in PLN: leave it out or send PLN; any other currency is refused (400), never ignored.
    /// </summary>
    [MaxLength(3)]
    public string Currency { get; set; } = "PLN";

    /// <summary>
    /// Notes (<c>Dokument.Uwagi</c>) of a sales invoice or a customer order. Refused (400) by
    /// <c>POST /api/documents/vat-margin-invoice</c>, and by <c>POST /api/documents/purchase-invoice</c> when <c>type</c> is an
    /// invoice, a correction or a receipt (1, 2, 4, 10, 11): the bridge keeps notes off those documents. Set them with
    /// <c>PATCH /api/documents/{id}</c>.
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Document status ID. Historical sales invoices (IssueDate over 30 days back) default to 15 "Wydany towar i wykonane
    /// usługi": the WZ is created on save, dated with the invoice, and the save is refused when that day's stock is short.
    /// 4 "Bez rezerwacji", 11 "Odłożone wydanie towaru" and 17 create no WZ; send them only on purpose.
    /// </summary>
    public int? StatusId { get; set; }

    [Required]
    [MinLength(1)]
    public List<CreateDocumentItemRequest> Items { get; set; } = new();

    /// <summary>
    /// Whether to reserve document number before saving.
    /// If true: calls ZarezerwujNumer() before Zapisz() - number is reserved immediately, may create gaps if save fails.
    /// If false (default): number is assigned automatically during Zapisz() - no gaps in numbering.
    /// </summary>
    public bool ReserveNumber { get; set; } = false;

    /// <summary>
    /// Number of the document in its series, stated outright instead of the next free one (Nexo manual numbering,
    /// <c>IObiektNumerowany.ZarezerwujNumer(int)</c>). Used by historical imports to fill a gap with the number the
    /// customer got. Only <c>POST /api/documents/sales-invoice</c> and <c>POST /api/documents/receipt</c> apply it
    /// (see <c>GET /api/documents/capabilities</c>); every other endpoint refuses it with 400. Needs <c>issueDate</c>,
    /// because the series follows the date. The request fails with 400, and nothing is saved, when the series does not
    /// allow manual numbers, Nexo refuses the number (taken, breaks the date order) or reserves a different one.
    /// Takes precedence over <c>reserveNumber</c>.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int? DocumentNumber { get; set; }

    /// <summary>
    /// Manual extension of the stated number, "IT" for FS 2025/03/2/IT (<c>IObiektNumerowany.ZarezerwujNumer(int, string)</c>).
    /// Nexo counts numbers per extension, so number 2 can be taken without one and free with it. Only
    /// <c>POST /api/documents/sales-invoice</c> applies it (see <c>GET /api/documents/capabilities</c>), only together with
    /// <c>documentNumber</c>; every other endpoint refuses it with 400. 1-4 letters or digits, upper case, as Nexo stores
    /// it. The request fails with 400, and nothing is saved, when the series does not allow extensions or the reserved
    /// number does not show it; the number is never taken without the extension instead.
    /// </summary>
    public string? DocumentNumberExtension { get; set; }

    /// <summary>
    /// Form of the invoice, only on <c>POST /api/documents/sales-invoice</c> (see <c>GET /api/documents/capabilities</c>):
    /// <c>Papierowa</c> (a paper invoice, not sent to KSeF) or <c>KSEF</c>, case-insensitive. Applied to
    /// <c>Dokument.FormaFaktury</c> before the save; 400 and nothing saved when the invoice cannot take a form or Nexo
    /// keeps another one. Not set: Nexo's default. Every other endpoint refuses the field with 400.
    /// </summary>
    public string? InvoiceForm { get; set; }

    /// <summary>
    /// Whether to calculate document prices from gross (brutto) values.
    /// If true: the invoice is calculated from gross (Nexo <c>OperacjePrzeliczaniaPozycji.Brutto_ID</c>), a line's gross
    /// price times its quantity is its value; a line with both prices takes the gross one. Refused (nothing saved) when
    /// Nexo does not keep it. If false (default): calculated from net.
    /// </summary>
    public bool CalculatePricesFromGross { get; set; } = false;
}

public class CreateDocumentItemRequest
{
    public int? ProductId { get; set; }

    [MaxLength(50)]
    public string? ProductSymbol { get; set; }

    [MaxLength(20)]
    public string? ProductEan { get; set; }

    [MaxLength(200)]
    public string? Name { get; set; }

    [MaxLength(500)]
    public string? Description { get; set; }

    [Required]
    [Range(0.0001, double.MaxValue)]
    public decimal Quantity { get; set; }

    /// <summary>
    /// Unit of measure symbol of the line (must be one of the product's units, e.g. "szt", "m", "opak").
    /// Null/empty = the product's default sale (or purchase) unit. Quantity is interpreted in this unit.
    /// </summary>
    [MaxLength(10)]
    public string? Unit { get; set; }

    [Range(0, double.MaxValue)]
    public decimal? PriceNet { get; set; }

    [Range(0, double.MaxValue)]
    public decimal? PriceGross { get; set; }

    [Range(0, 100)]
    public decimal? DiscountPercent { get; set; }

    [MaxLength(5)]
    public string? VatRate { get; set; }

    /// <summary>
    /// Warehouse symbol for this item (optional - defaults to document warehouse)
    /// </summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }
}

/// <summary>
/// Body of <c>PATCH /api/documents/{id}</c>: the header fields to change on a saved document. A field that is not sent is
/// not touched; an empty string clears a text field. All or nothing (<c>Helpers/DocumentHeaderRules</c>): a field that
/// cannot be written is refused with its reason and nothing is saved.
/// </summary>
public class UpdateDocumentRequest
{
    /// <summary>
    /// Person who issued/created the document (text field - appears on printouts)
    /// </summary>
    [MaxLength(100)]
    public string? Wystawil { get; set; }

    /// <summary>
    /// Refused (400): <c>Dokument.WystawilaOsoba</c> is an <c>Osoba</c>, and this id never bound to one. Send
    /// <see cref="Wystawil"/> for the name on the document.
    /// </summary>
    public int? WystawilaOsobaId { get; set; }

    /// <summary>
    /// Person who received the document (for warehouse documents)
    /// </summary>
    [MaxLength(100)]
    public string? Odebral { get; set; }

    /// <summary>
    /// Notes/remarks
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// External document number (e.g., supplier invoice number for FZ)
    /// </summary>
    [MaxLength(50)]
    public string? ExternalNumber { get; set; }

    /// <summary>
    /// Refused (400): the due date is the payment's (<c>PlatnoscDokumentu.Termin</c>). Use
    /// <c>PUT /api/documents/{id}/payment-terms</c> or, for an FZ, <c>PUT /api/documents/{id}/dates</c>.
    /// </summary>
    public DateTime? DueDate { get; set; }

    /// <summary>
    /// Sale date (<c>DataSprzedazy</c>) of a trade document or a customer order. Refused for an FZ: its dates go through
    /// <c>PUT /api/documents/{id}/dates</c>.
    /// </summary>
    public DateTime? SaleDate { get; set; }

    /// <summary>
    /// Status (<c>StatusDokumentu</c>) of the document's own type. Refused: a status of other document types, a cancel
    /// status, a cancelled document, and a status that changes what the document does to stock.
    /// </summary>
    public int? StatusId { get; set; }

    /// <summary>
    /// Refused (400): a Nexo document has no description (<c>Dokument</c> has no <c>Opis</c>); notes are
    /// <see cref="Notes"/>.
    /// </summary>
    [MaxLength(500)]
    public string? Description { get; set; }

    /// <summary>Check everything and let Nexo validate the change (<c>MoznaZapisac</c>) without saving.</summary>
    public bool ValidateOnly { get; set; }

    /// <summary>Fields this endpoint does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}

public class DocumentQueryRequest
{
    /// <summary>
    /// Filter by document symbol (e.g., FS, FZ, ZK, ZD, PZ, WZ, etc.)
    /// </summary>
    public string? Symbol { get; set; }

    /// <summary>
    /// Search by document number or customer name
    /// </summary>
    public string? Search { get; set; }

    public DocumentType? Type { get; set; }
    public int? CustomerId { get; set; }

    /// <summary>
    /// Filter by customer NIP
    /// </summary>
    public string? CustomerNIP { get; set; }

    /// <summary>
    /// Filter by issue date from
    /// </summary>
    public DateTime? DateFrom { get; set; }

    /// <summary>
    /// Filter by issue date to
    /// </summary>
    public DateTime? DateTo { get; set; }

    /// <summary>
    /// Filter by sale date from
    /// </summary>
    public DateTime? SaleDateFrom { get; set; }

    /// <summary>
    /// Filter by sale date to
    /// </summary>
    public DateTime? SaleDateTo { get; set; }

    /// <summary>
    /// Filter by payment due date from
    /// </summary>
    public DateTime? DueDateFrom { get; set; }

    /// <summary>
    /// Filter by payment due date to
    /// </summary>
    public DateTime? DueDateTo { get; set; }

    public string? Status { get; set; }
    public int? StatusId { get; set; }
    public string? WarehouseSymbol { get; set; }
    public int? WarehouseId { get; set; }

    /// <summary>
    /// Only documents of this organisational unit (head office or branch; <c>branchId</c> of the list rows, ids from
    /// <c>GET /api/organization/branches</c>). Documents without a unit never match.
    /// </summary>
    public int? BranchId { get; set; }

    /// <summary>
    /// Filter by currency symbol (e.g., PLN, EUR, USD)
    /// </summary>
    public string? Currency { get; set; }

    /// <summary>
    /// Show only paid documents
    /// </summary>
    public bool PaidOnly { get; set; }

    /// <summary>
    /// Show only unpaid documents
    /// </summary>
    public bool UnpaidOnly { get; set; }

    /// <summary>
    /// Show only overdue documents (unpaid and past due date)
    /// </summary>
    public bool OverdueOnly { get; set; }

    /// <summary>
    /// Filter by KSeF status (sent, not_sent, error)
    /// </summary>
    public string? KsefStatus { get; set; }

    /// <summary>
    /// true: only cancelled (invalidated) documents; false: only documents that are not cancelled
    /// (StatusDokumentu.Uniewazniony).
    /// </summary>
    public bool? IsCanceled { get; set; }

    /// <summary>
    /// Delta sync: only documents whose header (Naglowek.Zmieniono) or settlement (Rozrachunek.Naglowek.Zmieniono, e.g. a
    /// payment) changed at or after this time. ISO 8601; without an offset the bridge host's local time is assumed.
    /// Combine with sortBy=modified_asc and an overlap of a few minutes.
    /// </summary>
    public DateTimeOffset? ModifiedSince { get; set; }

    /// <summary>
    /// Filter by minimum total gross amount
    /// </summary>
    public decimal? MinAmount { get; set; }

    /// <summary>
    /// Filter by maximum total gross amount
    /// </summary>
    public decimal? MaxAmount { get; set; }

    /// <summary>
    /// Sort order: date_desc (default), date_asc, amount_desc, amount_asc, number_desc, number_asc, customer_asc,
    /// customer_desc, modified_asc, modified_desc (latest of the document and settlement change times).
    /// </summary>
    public string SortBy { get; set; } = "date_desc";

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

/// <summary>
/// Request for realizing customer orders (ZK) to sales documents (FS, PA)
/// </summary>
public class RealizeOrderRequest
{
    /// <summary>
    /// Target document type: FS (invoice), PA (receipt), PAi (named receipt)
    /// </summary>
    [Required]
    public RealizeTargetDocumentType TargetDocumentType { get; set; }

    /// <summary>
    /// Order IDs to realize (at least one required)
    /// </summary>
    [Required]
    [MinLength(1)]
    public List<int> OrderIds { get; set; } = new();

    /// <summary>
    /// Optional: specific position IDs to realize (partial realization).
    /// If empty, all positions from orders will be realized.
    /// </summary>
    public List<int>? PositionIds { get; set; }

    /// <summary>
    /// Position consolidation method
    /// </summary>
    public PositionConsolidationMethod ConsolidationMethod { get; set; } = PositionConsolidationMethod.NoConsolidation;

    /// <summary>
    /// Whether to transfer immediate payments from orders
    /// </summary>
    public bool TransferImmediatePayments { get; set; } = true;

    /// <summary>
    /// Whether to transfer prepayments from orders
    /// </summary>
    public bool TransferPrepayments { get; set; } = true;

    /// <summary>
    /// Warehouse symbol (optional, defaults to order's warehouse)
    /// </summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// Issue date (optional, defaults to today)
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// Sale date (optional, defaults to IssueDate)
    /// </summary>
    public DateTime? SaleDate { get; set; }

    /// <summary>
    /// Additional notes
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Whether to reserve document number before saving
    /// </summary>
    public bool ReserveNumber { get; set; } = false;
}

/// <summary>
/// Target document type for order realization
/// </summary>
public enum RealizeTargetDocumentType
{
    /// <summary>Faktura sprzedaży - Sales Invoice</summary>
    FS = 0,
    /// <summary>Paragon - Receipt</summary>
    PA = 1,
    /// <summary>Paragon imienny - Named Receipt</summary>
    PAi = 2,
    /// <summary>Faktura zaliczkowa - Advance Invoice</summary>
    FZ_Zaliczka = 3
}

/// <summary>
/// Position consolidation method for document realization
/// </summary>
public enum PositionConsolidationMethod
{
    /// <summary>No consolidation - each position separately</summary>
    NoConsolidation = 0,
    /// <summary>Consolidate by unit of measure</summary>
    ConsolidateByUnit = 1,
    /// <summary>Consolidate regardless of unit</summary>
    ConsolidateIgnoreUnit = 2,
    /// <summary>Consolidate by unit and price</summary>
    ConsolidateByUnitAndPrice = 3
}

/// <summary>POST /api/documents/{id}/recalculate-from-gross: a saved FS or PA calculated again from gross.</summary>
public class RecalculateFromGrossRequest
{
    /// <summary>Every line of the document by its LP, with its quantity (checked, never changed) and gross unit price.</summary>
    public List<GrossRecalculationLine> Lines { get; set; } = new();

    /// <summary>Refused (nothing saved) when the recalculated net total differs (to the grosz).</summary>
    public decimal? ExpectedTotalNet { get; set; }

    /// <summary>Refused (nothing saved) when the recalculated gross total differs (to the grosz).</summary>
    public decimal? ExpectedTotalGross { get; set; }

    /// <summary>False (default): a dry run, the changes are discarded.</summary>
    public bool Apply { get; set; }
}

public class GrossRecalculationLine
{
    public int Lp { get; set; }

    public decimal Quantity { get; set; }

    public decimal PriceGross { get; set; }

    /// <summary>Optional product symbol of the line; refused when the document has another product at this LP.</summary>
    public string? Symbol { get; set; }

    /// <summary>
    /// Optional VAT rate of the line ("23", "8", "5", "0", "zw", "np"), set before the gross price: a document saved with
    /// the card's rate instead of the one it was issued with keeps its gross and gets its net and VAT back.
    /// </summary>
    public string? VatRate { get; set; }
}

/// <summary>POST /api/documents/{id}/issue-stock: the WZ of a saved sales invoice.</summary>
public class IssueStockRequest
{
    /// <summary>Status that creates automatic documents with an issue effect; default 15 "Wydany towar i wykonane usługi".</summary>
    public int? StatusId { get; set; }

    /// <summary>
    /// Date of the WZ (<c>DokumentHandlowy.DataMagazynowa</c>, date synchronisation off), for goods delivered after the
    /// invoice; default the invoice date. Not before the invoice date, not after today.
    /// </summary>
    public DateTime? WarehouseDate { get; set; }

    /// <summary>False (default): a dry run, the change is discarded.</summary>
    public bool Apply { get; set; }
}

/// <summary>POST /api/documents/{id}/reservations: release or restore the reservations of a saved document.</summary>
public class ReservationChangeRequest
{
    /// <summary>
    /// "release" or "restore". A customer order (ZK) with a reservation type is released whole by a status without
    /// reservation (Nexo drops every line's reservation, the supplementary one too); a ZK whose status reserves nothing is
    /// restored by <see cref="StatusId"/>. Any other document: line by line (ZwolnijRezerwacje,
    /// ZwiekszRezerwacjeDoMaksimum).
    /// </summary>
    public string Action { get; set; } = "";

    /// <summary>Product symbols of the lines to change; empty = every line. Refused where the status is changed.</summary>
    public List<string>? Symbols { get; set; }

    /// <summary>
    /// The status to set on a customer order: for "release" one without reservation (needed only when Nexo has more than
    /// one), for "restore" a reserving one, e.g. the release's <c>statusBefore</c>.
    /// </summary>
    public int? StatusId { get; set; }

    /// <summary>False (default): a dry run, the change is discarded.</summary>
    public bool Apply { get; set; }
}
