using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Dto;

/// <summary>
/// A document issued for a shop sale (<c>POST /api/documents/shop-sale</c>) or found by its key
/// (<c>GET /api/documents/by-reference/{key}</c>).
/// </summary>
public sealed class ShopSaleDocumentDto
{
    public int Id { get; set; }

    /// <summary>The full number, for example <c>FS 2026/12/24</c> (<c>NumerWewnetrzny.PelnaSygnatura</c>).</summary>
    public string? FullNumber { get; set; }

    /// <summary>The Nexo document type symbol (<c>Dokument.Symbol</c>): <c>FS</c> or <c>PA</c> for documents of this endpoint.</summary>
    public string? Symbol { get; set; }

    /// <summary>The key as stored, <c>Dokument.NumerReferencyjny</c>.</summary>
    public string? ReferenceKey { get; set; }

    /// <summary>The buyer (<c>Dokument.PodmiotId</c>); null on a receipt without a buyer.</summary>
    public int? CustomerId { get; set; }

    /// <summary>Issue date, <c>yyyy-MM-dd</c>.</summary>
    public string? IssueDate { get; set; }

    /// <summary>Sale date (<c>DokumentHandlowy.DataSprzedazy</c>), <c>yyyy-MM-dd</c>.</summary>
    public string? SaleDate { get; set; }

    public string? ExternalNumber { get; set; }

    public decimal TotalNet { get; set; }

    public decimal TotalGross { get; set; }

    public decimal AmountToPay { get; set; }

    /// <summary>The form of an invoice (<c>Papierowa</c>, <c>KSEF</c>, ...), null when the document has none.</summary>
    public string? InvoiceForm { get; set; }

    /// <summary>
    /// True when the document is invalidated (<c>StatusDokumentu.Uniewazniony</c>). A replayed, cancelled document is not an
    /// issued sale.
    /// </summary>
    public bool? IsCanceled { get; set; }

    /// <summary>
    /// <c>POST</c> only: true when the key was already on this document and nothing was created; false for a new document.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Replayed { get; set; }

    public List<ShopSaleDocumentItemDto> Items { get; set; } = new();
}

public sealed class ShopSaleDocumentItemDto
{
    public int Id { get; set; }

    /// <summary>The line number on the document; lines are added in request order.</summary>
    public int Lp { get; set; }

    /// <summary>The line reference from the request (<c>PozycjaDokumentu.NumerReferencyjny</c>), null when none was sent.</summary>
    public string? ItemRef { get; set; }

    public int? ProductId { get; set; }

    public decimal Quantity { get; set; }

    /// <summary>Unit gross price after discount (<c>Cena.BruttoPoRabacie</c>).</summary>
    public decimal PriceGross { get; set; }

    /// <summary>Line gross value after discount (<c>Wartosc.BruttoPoRabacie</c>).</summary>
    public decimal ValueGross { get; set; }
}

/// <summary>A document that already carries the key, listed in a 409.</summary>
public sealed class ShopSaleExistingDocumentDto
{
    public int Id { get; set; }

    public string? FullNumber { get; set; }

    /// <summary>The Nexo document type symbol (<c>Dokument.Symbol</c>).</summary>
    public string? Symbol { get; set; }

    /// <summary>
    /// The key as stored. The database compares it without case, so it can differ in case from the requested key; such a
    /// document is a conflict, never a replay.
    /// </summary>
    public string? ReferenceKey { get; set; }

    public int? CustomerId { get; set; }

    public bool? IsCanceled { get; set; }
}
