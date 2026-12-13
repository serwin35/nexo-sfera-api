using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Stock of every product of one warehouse at the end of a day (<c>GET /api/inventory/stock-history</c>), counted from
/// Nexo's stock movements as Nexo's own "Remanent na dzień" report counts them. Read only.
/// </summary>
public class StockHistoryDto
{
    /// <summary>The day asked for, yyyy-MM-dd; the stock is the one at the end of that day.</summary>
    public string Date { get; set; } = string.Empty;

    /// <summary>
    /// Exclusive bound: movements (and delivery costs) dated before this moment count, i.e. the whole <see cref="Date"/>
    /// whatever time of day Nexo stored (ISO 8601, no zone, as Nexo stores dates).
    /// </summary>
    public string MovementsBefore { get; set; } = string.Empty;

    public string WarehouseSymbol { get; set; } = string.Empty;
    public string? WarehouseName { get; set; }

    /// <summary>The date fields that decide whether a movement counts.</summary>
    public string DateField { get; set; } = string.Empty;

    /// <summary>The rule in one sentence (what counts, what does not); the README and docs/stock-history.md detail it.</summary>
    public string Rule { get; set; } = string.Empty;

    /// <summary><c>documentSymbol</c> when the items carry a breakdown by document type; absent otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupBy { get; set; }

    /// <summary>
    /// With <see cref="GroupBy"/>: the first day of the breakdown, yyyy-MM-dd; null = from the first movement. The
    /// breakdown covers movements dated from this day to the end of <see cref="Date"/>; the stock figures always count
    /// from the first movement.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BreakdownFrom { get; set; }

    /// <summary>
    /// When the figures were read from Nexo. Every page reads them again, so pages of one listing taken while documents
    /// dated up to the day are saved (a backdated migration) may not add up.
    /// </summary>
    public DateTimeOffset ReadAt { get; set; }

    public int Page { get; set; }
    public int PageSize { get; set; }

    /// <summary>Products in the answer (after <c>onlyNonZero</c>), over all pages.</summary>
    public int TotalCount { get; set; }

    public int TotalPages { get; set; }

    /// <summary>Sums over all <see cref="TotalCount"/> products, not only this page.</summary>
    public StockHistoryTotalsDto Totals { get; set; } = new();

    /// <summary>Movements of cancelled documents Nexo still holds; counted in every figure, listed as a warning.</summary>
    public StockHistoryCancelledDto CancelledDocumentMovements { get; set; } = new();

    /// <summary>Things to look at before trusting the figures (empty when there are none).</summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>The page of products, by symbol (ordinal), then id.</summary>
    public List<StockHistoryItemDto> Items { get; set; } = new();
}

/// <summary>One product's movements up to the end of the day; quantities in its warehouse (base) unit.</summary>
public class StockHistoryItemDto
{
    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? ProductName { get; set; }

    /// <summary>
    /// Symbol of the unit stock is kept in (<c>Asortyment.JednostkaMagazynowa</c>, else the base unit); null when Nexo
    /// has neither.
    /// </summary>
    public string? Unit { get; set; }

    /// <summary>Σ <c>Przychody.Ilosc</c> dated up to the day: deliveries, returns and transfers in.</summary>
    public decimal ReceivedQuantity { get; set; }

    /// <summary>Σ <c>Rozchody.Ilosc</c> of real issues (<c>Wydanie</c> set) dated up to the day, taken from those receipts.</summary>
    public decimal IssuedQuantity { get; set; }

    /// <summary><see cref="ReceivedQuantity"/> − <see cref="IssuedQuantity"/>.</summary>
    public decimal StockQuantity { get; set; }

    /// <summary>
    /// Receipts at their delivery's unit cost on the day (PLN, 2 decimals): the delivery's last cost correction dated up
    /// to the day, else its original cost, plus its additional costs dated up to the day per unit.
    /// </summary>
    public decimal ReceivedValue { get; set; }

    /// <summary>Issues at the unit cost of the delivery each one took, on the day (PLN, 2 decimals).</summary>
    public decimal IssuedCost { get; set; }

    /// <summary>
    /// <see cref="ReceivedValue"/> − <see cref="IssuedCost"/> before rounding: the stock at Nexo's warehouse cost on the
    /// day, as "Remanent na dzień" values it (PLN, 2 decimals).
    /// </summary>
    public decimal StockValue { get; set; }

    /// <summary>Receipt rows (<c>Przychody</c>) counted.</summary>
    public int ReceiptRows { get; set; }

    /// <summary>Issue rows (<c>Rozchody</c>) counted.</summary>
    public int IssueRows { get; set; }

    /// <summary>With <c>groupBy</c>: quantity received in the breakdown period (receipts dated in it).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PeriodReceivedQuantity { get; set; }

    /// <summary>With <c>groupBy</c>: quantity issued in the breakdown period (issues dated in it).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PeriodIssuedQuantity { get; set; }

    /// <summary>
    /// With <c>groupBy</c>: the period's movements by the type symbol of the document each belongs to
    /// (<c>Dokument.Symbol</c>), <c>unknown</c> when Nexo links the movement to no document line.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<StockHistoryDocumentSymbolDto>? ByDocumentSymbol { get; set; }

    /// <summary>
    /// With <c>groupBy</c>: whether <see cref="ByDocumentSymbol"/> adds up to <see cref="PeriodReceivedQuantity"/> and
    /// <see cref="PeriodIssuedQuantity"/>, which are counted without the documents. False: a movement came back linked to
    /// more than one document line; that breakdown is not reliable (see the warnings).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BreakdownAddsUp { get; set; }
}

/// <summary>Movements of one product (or of all, in the totals) in the breakdown period, of one document type.</summary>
public class StockHistoryDocumentSymbolDto
{
    /// <summary>
    /// <c>Dokument.Symbol</c> (the symbol of Nexo's built-in configuration, e.g. PZ, WZ, MMW, MMP, KWZ) of the document
    /// line that holds the movement; <c>unknown</c> when there is none.
    /// </summary>
    public string DocumentSymbol { get; set; } = string.Empty;

    public decimal ReceivedQuantity { get; set; }
    public decimal IssuedQuantity { get; set; }
    public int ReceiptRows { get; set; }
    public int IssueRows { get; set; }
}

/// <summary>Sums over every product of the answer.</summary>
public class StockHistoryTotalsDto
{
    public int ProductCount { get; set; }

    /// <summary>Quantities of different units added up: a sanity figure only.</summary>
    public decimal ReceivedQuantity { get; set; }

    /// <summary>Quantities of different units added up: a sanity figure only.</summary>
    public decimal IssuedQuantity { get; set; }

    /// <summary>Quantities of different units added up: a sanity figure only.</summary>
    public decimal StockQuantity { get; set; }

    /// <summary>Rounded once from the exact sum; the items' rounded values may add up to a few grosze more or less.</summary>
    public decimal ReceivedValue { get; set; }

    public decimal IssuedCost { get; set; }
    public decimal StockValue { get; set; }
    public int ReceiptRows { get; set; }
    public int IssueRows { get; set; }

    /// <summary>
    /// Receipt rows without a delivery (<c>Przychody.Partia</c> or its <c>Przyjecie</c> missing): counted in quantities,
    /// valued at 0, as Nexo's report does.
    /// </summary>
    public int ReceiptRowsWithoutDelivery { get; set; }

    /// <summary>Receipt rows whose date carries a time of day (not 00:00:00); see the warnings.</summary>
    public int ReceiptRowsWithTimeOfDay { get; set; }

    /// <summary>Issue rows counted whose date carries a time of day (not 00:00:00); see the warnings.</summary>
    public int IssueRowsWithTimeOfDay { get; set; }

    /// <summary>Products whose stock on the day is below zero.</summary>
    public int ProductsWithNegativeStock { get; set; }

    /// <summary>With <c>groupBy</c>: quantity received in the breakdown period, all products.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PeriodReceivedQuantity { get; set; }

    /// <summary>With <c>groupBy</c>: quantity issued in the breakdown period, all products.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PeriodIssuedQuantity { get; set; }

    /// <summary>
    /// With <c>groupBy</c>: the breakdown summed over the products whose breakdown adds up (quantities of different units
    /// added up). Products whose breakdown does not add up are in <see cref="UnreliableByDocumentSymbol"/> instead.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<StockHistoryDocumentSymbolDto>? ByDocumentSymbol { get; set; }

    /// <summary>
    /// With <c>groupBy</c>: whether every product's breakdown adds up. False: <see cref="ByDocumentSymbol"/> leaves
    /// <see cref="ProductsWithUnreliableBreakdown"/> products out, so it does not add up to the period quantities.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BreakdownAddsUp { get; set; }

    /// <summary>With <c>groupBy</c>: products whose breakdown does not add up (<see cref="StockHistoryItemDto.BreakdownAddsUp"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ProductsWithUnreliableBreakdown { get; set; }

    /// <summary>
    /// With <c>groupBy</c>: the breakdown of those products alone, reported apart and not to be used (a movement came
    /// back linked to more than one document line). Empty when every breakdown adds up.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<StockHistoryDocumentSymbolDto>? UnreliableByDocumentSymbol { get; set; }
}

/// <summary>
/// Movements Nexo still holds for documents whose status cancels them (<c>StatusDokumentu.Uniewazniony</c>). Setting
/// such a status gives the document the status's stock effect, normally none, and Nexo withdraws the movements, so these
/// lists are expected to be empty. What they hold counts in every figure, as in Nexo's own report (which has no status
/// filter); it is listed here as a warning.
/// </summary>
public class StockHistoryCancelledDto
{
    /// <summary>Receipt rows counted (the cancelled line's own delivery or its returns).</summary>
    public int ReceiptRows { get; set; }

    /// <summary>Issue rows counted (the cancelled line's <c>Wydanie.Rozchody</c>).</summary>
    public int IssueRows { get; set; }

    /// <summary>The products those rows belong to, with their quantities, by symbol (ordinal).</summary>
    public List<StockHistoryCancelledProductDto> Products { get; set; } = new();

    /// <summary>The cancelled documents, in branches the API key was granted, or without a unit.</summary>
    public List<StockHistoryDocumentDto> Documents { get; set; } = new();

    /// <summary>Cancelled documents in branches the key was not granted: counted, not named.</summary>
    public int DocumentsInOtherBranches { get; set; }
}

/// <summary>One product's quantities held for cancelled documents; in its warehouse unit, counted in its figures.</summary>
public class StockHistoryCancelledProductDto
{
    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public decimal ReceivedQuantity { get; set; }
    public decimal IssuedQuantity { get; set; }
}

/// <summary>A document named in a stock answer.</summary>
public class StockHistoryDocumentDto
{
    public int DocumentId { get; set; }
    public string? Symbol { get; set; }
    public string? Number { get; set; }
    public string? Branch { get; set; }
}
