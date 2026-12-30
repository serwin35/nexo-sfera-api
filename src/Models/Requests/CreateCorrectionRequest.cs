using System.ComponentModel.DataAnnotations;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Request model for creating document corrections
/// </summary>
public class CreateCorrectionRequest
{
    /// <summary>
    /// Original document ID to correct (required for corrections of existing documents)
    /// </summary>
    public int? OriginalDocumentId { get; set; }

    /// <summary>
    /// Original document number (alternative to ID)
    /// </summary>
    [MaxLength(50)]
    public string? OriginalDocumentNumber { get; set; }

    /// <summary>
    /// Customer ID (for corrections without original document)
    /// </summary>
    public int? CustomerId { get; set; }

    /// <summary>
    /// Customer NIP (alternative to CustomerId)
    /// </summary>
    [MaxLength(13)]
    public string? CustomerNIP { get; set; }

    /// <summary>
    /// Warehouse symbol
    /// </summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// Correction issue date
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// Reason for correction. Optional: a correction of an existing document (<c>originalDocumentId</c>) refuses a
    /// non-empty reason until it can be applied, so a required reason would refuse every such request.
    /// </summary>
    [MaxLength(2000)]
    public string? CorrectionReason { get; set; }

    /// <summary>
    /// Additional notes
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Receipt return (ZW) of an existing PA only: the payment form (<c>FormaPlatnosci.Id</c>) the refund is paid by.
    /// Without it the refund goes back by the form the receipt was paid with, when the receipt has exactly one.
    /// </summary>
    public int? RefundPaymentMethodId { get; set; }

    /// <summary>
    /// Correction items (positions to correct)
    /// </summary>
    [Required]
    [MinLength(1)]
    public List<CreateCorrectionItemRequest> Items { get; set; } = new();

    /// <summary>
    /// Whether to reserve document number before saving.
    /// If true: calls ZarezerwujNumer() before Zapisz() - number is reserved immediately, may create gaps if save fails.
    /// If false (default): number is assigned automatically during Zapisz() - no gaps in numbering.
    /// </summary>
    public bool ReserveNumber { get; set; } = false;

    /// <summary>
    /// Correction of an existing document (<c>originalDocumentId</c>) only: build and check the correction, report its
    /// lines after each step (<c>trace</c>) and save nothing. Refused on the path without an original document.
    /// </summary>
    public bool DryRun { get; set; }
}

/// <summary>
/// Correction item - defines what to correct on a position
/// </summary>
public class CreateCorrectionItemRequest
{
    /// <summary>
    /// Original position ID (for correcting existing position)
    /// </summary>
    public int? OriginalPositionId { get; set; }

    /// <summary>
    /// Product ID (for new positions or when not linking to original)
    /// </summary>
    public int? ProductId { get; set; }

    /// <summary>
    /// Product symbol (alternative to ProductId)
    /// </summary>
    [MaxLength(50)]
    public string? ProductSymbol { get; set; }

    /// <summary>
    /// Corrected quantity (negative for returns)
    /// </summary>
    [Required]
    public decimal QuantityCorrection { get; set; }

    /// <summary>
    /// Corrected net price (optional, keeps original if not specified)
    /// </summary>
    public decimal? PriceNetCorrection { get; set; }

    /// <summary>
    /// Unit
    /// </summary>
    [MaxLength(10)]
    public string? Unit { get; set; }

    /// <summary>
    /// Reason for this item correction
    /// </summary>
    [MaxLength(500)]
    public string? ItemCorrectionReason { get; set; }
}

/// <summary>
/// Request for receipt/paragon creation
/// </summary>
public class CreateReceiptRequest
{
    /// <summary>
    /// Receipt type: regular (PA), named (PAi), fiscal (PAf)
    /// </summary>
    public ReceiptType Type { get; set; } = ReceiptType.Regular;

    /// <summary>
    /// Customer ID (optional for regular receipts, required for named receipts)
    /// </summary>
    public int? CustomerId { get; set; }

    /// <summary>
    /// Customer NIP (for named receipts)
    /// </summary>
    [MaxLength(13)]
    public string? CustomerNIP { get; set; }

    /// <summary>
    /// Warehouse symbol
    /// </summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// Branch (oddział) to create the document in: the symbol of a Nexo organisational unit the API key may name
    /// (<c>DefaultBranch</c> or <c>AllowedBranches</c>). Leave it out for the key's branch, as before. Only the endpoints in
    /// <c>GET /api/documents/capabilities</c> → <c>requestBranch</c> take it; every other endpoint refuses it (400).
    /// </summary>
    [MaxLength(50)]
    public string? BranchSymbol { get; set; }

    /// <summary>
    /// Issue date
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// Notes
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Name of the payment form (<c>FormaPlatnosci.Nazwa</c>, exact, case ignored), e.g. "Gotówka"; or send
    /// <c>paymentMethodId</c>. The receipt gets one payment in this form instead of Nexo's default; a form Nexo does not
    /// allow on the receipt (a deferred form without a buyer, for one) is refused (400), never replaced by the default.
    /// </summary>
    [MaxLength(50)]
    public string? PaymentMethod { get; set; }

    /// <summary>
    /// Id of the payment form (<c>GET /api/dictionary/payment-methods</c>); alternative to <c>paymentMethod</c>.
    /// </summary>
    public int? PaymentMethodId { get; set; }

    /// <summary>
    /// Optional: the kind of payment the client expects; the form decides it, a contradicting value is refused (400).
    /// <c>true</c> without a form is refused; <c>false</c> without a form keeps Nexo's default payment.
    /// </summary>
    public bool? IsDeferredPayment { get; set; }

    /// <summary>
    /// Due date of the requested deferred payment (a named receipt with a buyer), with <c>paymentMethodId</c> or
    /// <c>paymentMethod</c>. With an immediate form only a date on or before the issue date is accepted. Not with
    /// <c>dueDays</c>.
    /// </summary>
    public DateTime? DueDate { get; set; }

    /// <summary>Term of the requested deferred payment in days (0-3650), with a form. Not with <c>dueDate</c>.</summary>
    public int? DueDays { get; set; }

    /// <summary>The receipt is issued in PLN: leave it out or send PLN; any other currency is refused (400).</summary>
    [MaxLength(3)]
    public string? Currency { get; set; }

    /// <summary>
    /// Receipt items
    /// </summary>
    [Required]
    [MinLength(1)]
    public List<CreateDocumentItemRequest> Items { get; set; } = new();

    /// <summary>
    /// Calculate the receipt from gross (Nexo <c>OperacjePrzeliczaniaPozycji.Brutto_ID</c>): a line's gross price times its
    /// quantity is its value. A line with both prices takes the gross one. Refused (nothing saved) when Nexo does not keep it.
    /// </summary>
    public bool CalculatePricesFromGross { get; set; } = false;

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
}

public enum ReceiptType
{
    /// <summary>Regular receipt (PA)</summary>
    Regular = 0,
    /// <summary>Named receipt with customer data (PAi)</summary>
    Named = 1,
    /// <summary>Fiscal receipt from cash register (PAf)</summary>
    Fiscal = 2
}

/// <summary>
/// Request for proforma invoice creation
/// </summary>
public class CreateProformaRequest
{
    /// <summary>
    /// Customer ID
    /// </summary>
    public int? CustomerId { get; set; }

    /// <summary>
    /// Customer NIP
    /// </summary>
    [MaxLength(13)]
    public string? CustomerNIP { get; set; }

    /// <summary>
    /// Warehouse symbol
    /// </summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// Issue date
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// Due date for payment
    /// </summary>
    public DateTime? DueDate { get; set; }

    /// <summary>
    /// Validity period in days
    /// </summary>
    public int? ValidityDays { get; set; }

    /// <summary>
    /// Payment method
    /// </summary>
    [MaxLength(50)]
    public string? PaymentMethod { get; set; }

    /// <summary>
    /// Currency
    /// </summary>
    [MaxLength(3)]
    public string Currency { get; set; } = "PLN";

    /// <summary>
    /// Notes
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Proforma items
    /// </summary>
    [Required]
    [MinLength(1)]
    public List<CreateDocumentItemRequest> Items { get; set; } = new();

    /// <summary>
    /// Whether to reserve document number before saving.
    /// If true: calls ZarezerwujNumer() before Zapisz() - number is reserved immediately, may create gaps if save fails.
    /// If false (default): number is assigned automatically during Zapisz() - no gaps in numbering.
    /// </summary>
    public bool ReserveNumber { get; set; } = false;
}

/// <summary>
/// Request for advance invoice creation
/// </summary>
public class CreateAdvanceInvoiceRequest
{
    /// <summary>
    /// Refused (400): the bridge does not link the invoice to an order. An advance invoice of a ZK is
    /// <c>POST /api/documents/realize-orders</c> with <c>targetDocumentType</c> 3.
    /// </summary>
    public int? OrderId { get; set; }

    /// <summary>
    /// Customer ID
    /// </summary>
    public int? CustomerId { get; set; }

    /// <summary>
    /// Customer NIP
    /// </summary>
    [MaxLength(13)]
    public string? CustomerNIP { get; set; }

    /// <summary>
    /// Warehouse symbol
    /// </summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// Branch (oddział) to create the document in: the symbol of a Nexo organisational unit the API key may name
    /// (<c>DefaultBranch</c> or <c>AllowedBranches</c>). Leave it out for the key's branch, as before. Only the endpoints in
    /// <c>GET /api/documents/capabilities</c> → <c>requestBranch</c> take it; every other endpoint refuses it (400).
    /// </summary>
    [MaxLength(50)]
    public string? BranchSymbol { get; set; }

    /// <summary>
    /// Issue date
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// Sale date
    /// </summary>
    public DateTime? SaleDate { get; set; }

    /// <summary>
    /// Refused (400): the bridge does not write the advance; the invoice is for the value of its lines.
    /// </summary>
    [Range(0.01, double.MaxValue)]
    public decimal? AdvanceAmount { get; set; }

    /// <summary>
    /// Refused (400), as <see cref="AdvanceAmount"/>.
    /// </summary>
    [Range(0.01, 100)]
    public decimal? AdvancePercentage { get; set; }

    /// <summary>
    /// Refused (400): the invoice takes Nexo's default payment.
    /// </summary>
    [MaxLength(50)]
    public string? PaymentMethod { get; set; }

    /// <summary>
    /// Leave it out or send PLN; any other currency is refused (400).
    /// </summary>
    [MaxLength(3)]
    public string Currency { get; set; } = "PLN";

    /// <summary>
    /// Refused (400): the bridge keeps notes off an advance invoice. Set them with <c>PATCH /api/documents/{id}</c>.
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Lines of the invoice
    /// </summary>
    public List<CreateDocumentItemRequest>? Items { get; set; }

    /// <summary>
    /// Whether to reserve document number before saving.
    /// If true: calls ZarezerwujNumer() before Zapisz() - number is reserved immediately, may create gaps if save fails.
    /// If false (default): number is assigned automatically during Zapisz() - no gaps in numbering.
    /// </summary>
    public bool ReserveNumber { get; set; } = false;
}
