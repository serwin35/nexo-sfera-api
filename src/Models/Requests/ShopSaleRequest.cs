using System.Text.Json;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/documents/shop-sale</c>: one FS or PA for one shop order, without a ZK in Nexo.
/// </summary>
/// <remarks>
/// Every field is nullable so that <c>ShopSaleRules.Validate</c> names each missing or malformed field in one 400,
/// instead of the model binder stopping at the first. Numbers that end up on the document (quantity, gross price) are
/// decimal strings ("2", "12.30"), so no JSON floating point is involved.
/// </remarks>
public sealed class ShopSaleRequest
{
    /// <summary>Idempotency key, stored in <c>Dokument.NumerReferencyjny</c>: up to 50 of <c>A-Z a-z 0-9 : _ -</c>.</summary>
    public string? ReferenceKey { get; set; }

    /// <summary><c>FS</c> (sales invoice) or <c>PA</c> (receipt).</summary>
    public string? DocumentType { get; set; }

    /// <summary>Nexo contractor id of the buyer: required for FS, refused for PA.</summary>
    public int? CustomerId { get; set; }

    /// <summary>Symbol of the Nexo warehouse the goods leave (for example <c>MG</c>).</summary>
    public string? WarehouseSymbol { get; set; }

    /// <summary>Sale date (<c>DokumentHandlowy.DataSprzedazy</c>), <c>yyyy-MM-dd</c>, not after today.</summary>
    public string? SaleDate { get; set; }

    public List<ShopSaleItemRequest>? Items { get; set; }

    public ShopSalePaymentRequest? Payment { get; set; }

    /// <summary><c>Papierowa</c> or <c>KSEF</c>, FS only; absent or null leaves the Nexo default.</summary>
    public string? InvoiceForm { get; set; }

    /// <summary>Shop order reference, stored in <c>Dokument.NumerZewnetrzny</c> (up to 64 characters).</summary>
    public string? ExternalNumber { get; set; }

    /// <summary>Document remarks (<c>Dokument.Uwagi</c>, up to 4000 characters).</summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Refused when present: the issue date is the day of the save. Bound only to detect the field, which model binding
    /// would otherwise drop without a word.
    /// </summary>
    public JsonElement? IssueDate { get; set; }
}

public sealed class ShopSaleItemRequest
{
    /// <summary>Nexo product id (<c>Asortyment.Id</c>).</summary>
    public int? ProductId { get; set; }

    /// <summary>Quantity in the base unit of the Nexo card, a decimal string greater than 0 (up to 4 decimal places).</summary>
    public string? Quantity { get; set; }

    /// <summary>Gross unit price after discount, a decimal string with at most 2 decimal places.</summary>
    public string? PriceGross { get; set; }

    /// <summary>Optional line reference, stored in <c>PozycjaDokumentu.NumerReferencyjny</c>; same rules as the key.</summary>
    public string? ItemRef { get; set; }
}

public sealed class ShopSalePaymentRequest
{
    /// <summary>Nexo payment form id (<c>FormaPlatnosci.Id</c>).</summary>
    public int? MethodId { get; set; }

    /// <summary><c>paid</c> (immediate payment) or <c>due</c> (deferred payment with <see cref="DueDate"/>).</summary>
    public string? Status { get; set; }

    /// <summary>Due date of a <c>due</c> payment, <c>yyyy-MM-dd</c>, not before the sale date; refused with <c>paid</c>.</summary>
    public string? DueDate { get; set; }
}
