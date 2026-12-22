using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>PUT /api/warehouse-documents/{id}/receipt-lines</c>: line operations on one saved external receipt (PZ),
/// applied together in one save, e.g. a placeholder PZ turned into the supplier's real delivery. Every field the endpoint
/// cannot apply is refused by name (400), never ignored.
/// </summary>
public class ReceiptLinesRequest
{
    /// <summary>
    /// The receipt's current full number, e.g. "PZ MG/2026/09/82" (spaces and letter case ignored). Required to save,
    /// optional with <see cref="ValidateOnly"/>; another number answers 409 and nothing is opened.
    /// </summary>
    public string? ExpectedNumber { get; set; }

    /// <summary>
    /// Every line of the receipt as it is now (line id, product, quantity, net price). Required to save, optional with
    /// <see cref="ValidateOnly"/>; a line missing, added or different answers 409 and nothing is opened. The response of a
    /// <see cref="ValidateOnly"/> call lists the lines in this shape (<c>expectedLines</c>).
    /// </summary>
    public List<ReceiptLineSnapshot>? ExpectedLines { get; set; }

    /// <summary>The operations, 1 to 200, applied in this order on Nexo's copy of the receipt and saved together.</summary>
    public List<ReceiptLineOperation>? Operations { get; set; }

    /// <summary>
    /// True: everything is checked and Nexo recalculates the receipt in memory, nothing is saved. False (default) saves,
    /// and then needs <see cref="ExpectedNumber"/> and <see cref="ExpectedLines"/>.
    /// </summary>
    public bool ValidateOnly { get; set; }

    /// <summary>Any other field: refused by name.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}

/// <summary>One line of the receipt as the client expects it now.</summary>
public class ReceiptLineSnapshot
{
    /// <summary>The line (<c>PozycjaDokumentu.Id</c>).</summary>
    public int? LineId { get; set; }

    /// <summary>The product the line holds (<c>AsortymentAktualny.Symbol</c>).</summary>
    public string? ProductSymbol { get; set; }

    /// <summary>The line's quantity in its own unit (<c>Ilosc</c>).</summary>
    public decimal? Quantity { get; set; }

    /// <summary>The line's net unit price (<c>Cena.NettoPrzedRabatem</c>).</summary>
    public decimal? PriceNet { get; set; }

    /// <summary>Any other field: refused by name.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}

/// <summary>
/// One operation: <c>change</c> a line's quantity and/or net price, <c>add</c> a line, or <c>remove</c> a line. A line
/// is named by at most one operation.
/// </summary>
public class ReceiptLineOperation
{
    /// <summary><c>change</c>, <c>add</c> or <c>remove</c>.</summary>
    public string? Op { get; set; }

    /// <summary><c>change</c> and <c>remove</c>: the line (<c>PozycjaDokumentu.Id</c>). Refused on <c>add</c>.</summary>
    public int? LineId { get; set; }

    /// <summary>
    /// <c>change</c>: the new quantity in the line's unit, above 0 and not below what was issued from its delivery (null:
    /// unchanged). <c>add</c>: required, above 0.
    /// </summary>
    public decimal? Quantity { get; set; }

    /// <summary>
    /// <c>change</c>: the new net unit price, above 0, at most 2 decimals (null: unchanged); refused on a line whose
    /// delivery was issued. <c>add</c>: required.
    /// </summary>
    public decimal? PriceNet { get; set; }

    /// <summary><c>add</c>: the product's symbol, or <see cref="ProductId"/>.</summary>
    public string? ProductSymbol { get; set; }

    /// <summary><c>add</c>: the product (<c>Asortyment.Id</c>), or <see cref="ProductSymbol"/>.</summary>
    public int? ProductId { get; set; }

    /// <summary><c>add</c>: a unit of the product's card, by symbol or name; null: the card's base unit.</summary>
    public string? Unit { get; set; }

    /// <summary>Any other field: refused by name.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
