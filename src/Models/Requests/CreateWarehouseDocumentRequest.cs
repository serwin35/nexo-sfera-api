using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Request for warehouse document creation (WZ, PZ, RW, PW, MM). A field that WZ, PZ, RW or PW does not write is refused
/// (400, nothing created), never ignored.
/// </summary>
public class CreateWarehouseDocumentRequest
{
    /// <summary>
    /// Document type: WZ (external release), PZ (external receipt),
    /// RW (internal consumption), PW (internal receipt), MM (inter-warehouse transfer)
    /// </summary>
    [Required]
    public WarehouseDocumentType Type { get; set; }

    /// <summary>
    /// Customer/Supplier ID of a WZ or PZ; an RW and a PW have no contractor and refuse it (400), as the NIP and the symbol
    /// </summary>
    public int? ContractorId { get; set; }

    /// <summary>
    /// Customer/Supplier NIP (alternative to ContractorId)
    /// </summary>
    [MaxLength(13)]
    public string? ContractorNIP { get; set; }

    /// <summary>
    /// Customer/Supplier Symbol (alternative to ContractorId/NIP) - SDK preferred method
    /// </summary>
    [MaxLength(50)]
    public string? ContractorSymbol { get; set; }

    /// <summary>
    /// Source warehouse symbol (required)
    /// </summary>
    [Required]
    [MaxLength(20)]
    public string WarehouseSymbol { get; set; } = string.Empty;

    /// <summary>
    /// Branch (oddział) to create the document in: the symbol of a Nexo organisational unit the API key may name
    /// (<c>DefaultBranch</c> or <c>AllowedBranches</c>). Leave it out for the key's branch, as before. Only the endpoints in
    /// <c>GET /api/documents/capabilities</c> → <c>requestBranch</c> take it; every other endpoint refuses it (400).
    /// </summary>
    [MaxLength(50)]
    public string? BranchSymbol { get; set; }

    /// <summary>
    /// Target warehouse symbol (required for MM - inter-warehouse transfer); refused (400) by WZ, PZ, RW and PW
    /// </summary>
    [MaxLength(20)]
    public string? TargetWarehouseSymbol { get; set; }

    /// <summary>
    /// Issue date
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// Refused (400) by WZ, PZ, RW and PW: the stock moves on <see cref="IssueDate"/>
    /// </summary>
    public DateTime? OperationDate { get; set; }

    /// <summary>
    /// Number of the supplier's document (<c>NumerZewnetrzny</c>), PZ only; refused (400) by WZ, RW and PW
    /// </summary>
    [MaxLength(50)]
    public string? RelatedDocumentNumber { get; set; }

    /// <summary>
    /// Refused (400) by WZ, PZ, RW and PW, as by <c>PATCH /api/warehouse-documents/{id}</c>: the SDK has no known member for
    /// the date of the contractor's document (<c>DocumentHeaderRules.ExternalDocumentDateRefused</c>).
    /// </summary>
    public DateTime? ExternalDocumentDate { get; set; }

    /// <summary>
    /// Notes
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Document items
    /// </summary>
    [Required]
    [MinLength(1)]
    public List<CreateWarehouseDocumentItemRequest> Items { get; set; } = new();

    /// <summary>
    /// Whether to reserve document number before saving.
    /// If true: calls ZarezerwujNumer() before Zapisz() - number is reserved immediately, may create gaps if save fails.
    /// If false (default): number is assigned automatically during Zapisz() - no gaps in numbering.
    /// </summary>
    public bool ReserveNumber { get; set; } = false;
}

/// <summary>
/// Warehouse document item. WZ, PZ, RW and PW do not write <see cref="BatchNumber"/>, <see cref="SerialNumber"/>,
/// <see cref="ExpirationDate"/>, <see cref="ProductionDate"/>, <see cref="SourceLocation"/> and <see cref="TargetLocation"/>:
/// a line that sends one refuses the document (400, nothing created).
/// </summary>
public class CreateWarehouseDocumentItemRequest
{
    /// <summary>
    /// Product ID
    /// </summary>
    public int? ProductId { get; set; }

    /// <summary>
    /// Product symbol (alternative to ProductId)
    /// </summary>
    [MaxLength(50)]
    public string? ProductSymbol { get; set; }

    /// <summary>
    /// Product EAN (alternative lookup)
    /// </summary>
    [MaxLength(20)]
    public string? ProductEan { get; set; }

    /// <summary>
    /// Quantity
    /// </summary>
    [Required]
    [Range(0.0001, double.MaxValue)]
    public decimal Quantity { get; set; }

    /// <summary>
    /// Unit
    /// </summary>
    [MaxLength(10)]
    public string? Unit { get; set; }

    /// <summary>
    /// Net unit price (for valued documents). On a PZ or PW the line is saved at this price, without Nexo's automatic
    /// discount, or the document is refused (400). WZ, RW and MM are valued by Nexo and may not keep it.
    /// </summary>
    public decimal? PriceNet { get; set; }

    /// <summary>
    /// Batch/Lot number
    /// </summary>
    [MaxLength(50)]
    public string? BatchNumber { get; set; }

    /// <summary>
    /// Serial number
    /// </summary>
    [MaxLength(100)]
    public string? SerialNumber { get; set; }

    /// <summary>
    /// Expiration date (for products with shelf life)
    /// </summary>
    public DateTime? ExpirationDate { get; set; }

    /// <summary>
    /// Production date
    /// </summary>
    public DateTime? ProductionDate { get; set; }

    /// <summary>
    /// Source location in warehouse
    /// </summary>
    [MaxLength(50)]
    public string? SourceLocation { get; set; }

    /// <summary>
    /// Target location in warehouse
    /// </summary>
    [MaxLength(50)]
    public string? TargetLocation { get; set; }
}

/// <summary>
/// Warehouse document types
/// </summary>
public enum WarehouseDocumentType
{
    /// <summary>Wydanie zewnętrzne - External release</summary>
    WZ = 0,
    /// <summary>Przyjęcie zewnętrzne - External receipt</summary>
    PZ = 1,
    /// <summary>Rozchód wewnętrzny - Internal consumption</summary>
    RW = 2,
    /// <summary>Przychód wewnętrzny - Internal receipt</summary>
    PW = 3,
    /// <summary>Przesunięcie międzymagazynowe - Inter-warehouse transfer</summary>
    MM = 4
}

/// <summary>
/// Request for supplier order creation (ZD - Zamowienie do dostawcy)
/// </summary>
public class CreateSupplierOrderRequest
{
    /// <summary>
    /// Supplier ID
    /// </summary>
    public int? SupplierId { get; set; }

    /// <summary>
    /// Supplier NIP
    /// </summary>
    [MaxLength(13)]
    public string? SupplierNIP { get; set; }

    /// <summary>
    /// Target warehouse symbol
    /// </summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// Order date
    /// </summary>
    public DateTime? OrderDate { get; set; }

    /// <summary>
    /// Refused (400): the bridge does not write it
    /// </summary>
    public DateTime? ExpectedDeliveryDate { get; set; }

    /// <summary>
    /// Leave it out or send PLN; any other currency is refused (400)
    /// </summary>
    [MaxLength(3)]
    public string Currency { get; set; } = "PLN";

    /// <summary>
    /// Refused (400): the bridge does not write it
    /// </summary>
    [MaxLength(50)]
    public string? PaymentMethod { get; set; }

    /// <summary>
    /// Notes
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Order items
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
/// Request for commercial offer creation (Oferta handlowa)
/// </summary>
public class CreateCommercialOfferRequest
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
    /// Offer title
    /// </summary>
    [MaxLength(200)]
    public string? Title { get; set; }

    /// <summary>
    /// Issue date
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// Refused (400): the bridge does not write it; <c>POST /api/offers</c> takes <c>validFrom</c> and <c>validTo</c>
    /// </summary>
    public DateTime? ValidUntil { get; set; }

    /// <summary>
    /// Leave it out or send PLN; any other currency is refused (400)
    /// </summary>
    [MaxLength(3)]
    public string Currency { get; set; } = "PLN";

    /// <summary>
    /// Notes
    /// </summary>
    [MaxLength(4000)]
    public string? Notes { get; set; }

    /// <summary>
    /// Offer items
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
/// Body of <c>PATCH /api/warehouse-documents/{id}</c> (WZ, PZ, RW, PW, MMW): the header fields to change. A field that is
/// not sent is not touched; an empty string clears a text field. All or nothing (<c>Helpers/DocumentHeaderRules</c>).
/// </summary>
public class UpdateWarehouseDocumentRequest
{
    /// <summary>
    /// Person who issued/created the document (text field - appears on printouts)
    /// </summary>
    [MaxLength(100)]
    public string? Wystawil { get; set; }

    /// <summary>
    /// Refused (400): <c>Dokument.WystawilaOsoba</c> is an <c>Osoba</c>, and this id never bound to one.
    /// </summary>
    public int? WystawilaOsobaId { get; set; }

    /// <summary>
    /// Person who received the document
    /// </summary>
    [MaxLength(100)]
    public string? Odebral { get; set; }

    /// <summary>
    /// Notes/remarks
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>
    /// External document number (e.g., supplier document number for PZ)
    /// </summary>
    [MaxLength(50)]
    public string? ExternalNumber { get; set; }

    /// <summary>
    /// Refused (400): SDK 62 has no member for the date of the contractor's document on a warehouse document.
    /// </summary>
    public DateTime? ExternalDocumentDate { get; set; }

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

/// <summary>
/// Query parameters for warehouse documents
/// </summary>
public class WarehouseDocumentQueryRequest
{
    public WarehouseDocumentType? Type { get; set; }
    public int? ContractorId { get; set; }
    public string? WarehouseSymbol { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

/// <summary>
/// Request for creating an internal issue (RW) that realizes a customer order (ZK).
/// </summary>
public class CreateRwFromOrderRequest
{
    /// <summary>Customer order (ZK) id.</summary>
    [Required]
    public int OrderId { get; set; }

    /// <summary>Order line ids to realize; empty = whole order.</summary>
    public List<int>? LineIds { get; set; }

    /// <summary>Warehouse symbol; defaults to the order's warehouse.</summary>
    [MaxLength(20)]
    public string? WarehouseSymbol { get; set; }

    public DateTime? IssueDate { get; set; }

    [MaxLength(2000)]
    public string? Notes { get; set; }

    /// <summary>How to group order lines on the RW (SDK: MetodaGrupowaniaPozycji).</summary>
    public PositionConsolidationMethod ConsolidationMethod { get; set; } = PositionConsolidationMethod.NoConsolidation;

    public bool ReserveNumber { get; set; } = false;
}

/// <summary>POST /api/warehouse-documents/{id}/line-product: move one PZ line to another product card.</summary>
public class ReceiptLineProductRequest
{
    /// <summary>Id of the PZ line (<c>PozycjaDokumentu.Id</c>).</summary>
    public int LineId { get; set; }

    /// <summary>The product the line holds now; refused when it holds another (a stale line id).</summary>
    [MaxLength(100)]
    public string ExpectedProductSymbol { get; set; } = "";

    /// <summary>The product the line moves to, with the same quantity and net price.</summary>
    [MaxLength(100)]
    public string NewProductSymbol { get; set; } = "";

    /// <summary>False (default): a dry run, the change is discarded.</summary>
    public bool Apply { get; set; }
}

/// <summary>POST /api/warehouse-documents/{id}/receipt-date: date a saved PZ on the day its goods entered stock.</summary>
public class ReceiptDateRequest
{
    /// <summary>The new issue date of the PZ: the date of its stock receipts (<c>Przychody.Data</c>), same month.</summary>
    public DateTime Date { get; set; }

    /// <summary>False (default): a dry run, the change is discarded.</summary>
    public bool Apply { get; set; }
}
