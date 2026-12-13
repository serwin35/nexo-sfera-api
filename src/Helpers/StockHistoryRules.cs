using System.Globalization;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The pure part of <c>GET /api/inventory/stock-history</c>: the request checks, the warehouse's branch check, and the
/// shaping of the per-product sums <see cref="StockHistory"/> reads in SQL into the answer (stock, values, totals, the
/// <c>onlyNonZero</c> filter, order, paging, warnings, cancelled documents). No SDK call; unit-tested.
/// </summary>
/// <remarks>
/// <para>
/// The movement rule (what counts) lives in the SQL of <see cref="StockHistory.MovementsByProduct"/>, which the tests run
/// on in-memory entities: receipts (<c>Przychody</c>) of the warehouse dated before the end of the day, returns and
/// transfers in included, minus the issues taken from them (<c>Rozchody</c> with <c>Wydanie</c>) dated before it.
/// Reservations and dispositions (<c>Rozchody</c> without <c>Wydanie</c>) never count. That is how Nexo's own "Remanent na
/// dzień" counts (<c>InsERT.Moria.Asortymenty.RaportRemanentuNaDzien.PobierzDaneWstepneZoptymalizowane</c>, IL, goods shown
/// in the warehouse, the default). The report has no status filter, so movements Nexo still holds for documents whose status
/// cancels them (<c>StatusDokumentu.Uniewazniony</c>) count here too, and are listed with their quantities per product as a
/// warning. Leaving them out would not match Nexo: a cancelled receipt's valid issues would still be subtracted.
/// </para>
/// <para>
/// Values follow the same report: a receipt's unit cost on the day is its delivery's (<c>Partia.Przyjecie</c>) last cost
/// correction dated up to the day (highest <c>KosztPrzyjecia.Lp</c>), else its original cost (<c>KosztPierwotny</c>), as
/// <c>Wartosc × Kurs / Ilosc</c> (0 when <c>Ilosc</c> is 0), plus its additional costs dated up to the day
/// (<c>Σ KosztDodatkowy.Wartosc × Kurs</c>) per unit of the delivery (<c>Przyjecie.Ilosc</c>, 0 when 0). Receipts and
/// issues are valued at the unit cost of the receipt they belong to; the difference is the stock at warehouse cost.
/// </para>
/// </remarks>
public static class StockHistoryRules
{
    /// <summary>Largest page; every page reads all products again, so a caller wanting everything asks for big pages.</summary>
    public const int MaxPageSize = 20000;

    /// <summary>Products per page when the request names none: the largest page, so one call answers the whole warehouse.</summary>
    public const int DefaultPageSize = MaxPageSize;

    /// <summary>The only <c>groupBy</c>: the breakdown by the type symbol of each movement's document.</summary>
    public const string GroupByDocumentSymbol = "documentSymbol";

    /// <summary>The breakdown's symbol for a movement Nexo links to no document line.</summary>
    public const string UnknownDocument = "unknown";

    /// <summary>Most product symbols a warning names.</summary>
    public const int MaxNamedProducts = 20;

    /// <summary>The date fields that decide whether a movement or a cost counts.</summary>
    public const string DateField =
        "Przychody.Data (receipt), Rozchody.Data (issue); costs: KosztyZakupu.Data (cost corrections), KosztyDodatkowe.Data";

    /// <summary>The rule in one sentence, returned with every answer.</summary>
    public const string Rule =
        "Receipts (Przychody) of the warehouse dated before movementsBefore, returns and transfers in included, minus the " +
        "issues taken from them (Rozchody with Wydanie) dated before it; reservations and dispositions (Rozchody without " +
        "Wydanie) never count; movements Nexo still holds for cancelled documents (StatusDokumentu.Uniewazniony) count " +
        "and are listed. Nexo's \"Remanent na dzień\" counts the same way. Values at the delivery's cost on the day.";

    /// <summary>
    /// A checked request. <paramref name="ByDocumentSymbol"/>: <c>groupBy=documentSymbol</c>; <paramref name="From"/>: the
    /// first day of that breakdown (null: from the first movement).
    /// </summary>
    public sealed record Request(
        DateTime Day,
        string WarehouseSymbol,
        string? ProductSymbol,
        int Page,
        int PageSize,
        bool OnlyNonZero,
        DateTime? From = null,
        bool ByDocumentSymbol = false)
    {
        /// <summary>Movements and costs dated before this moment count: the whole <see cref="Day"/>, any time of day.</summary>
        public DateTime Before => Day.AddDays(1);
    }

    /// <summary>
    /// One product's sums, read in SQL (<see cref="StockHistory.MovementsByProduct"/>); values unrounded, in PLN.
    /// </summary>
    public sealed record ProductMovements(
        int ProductId,
        string? Symbol,
        string? Name,
        string? Unit,
        decimal ReceivedQuantity,
        decimal ReceivedValue,
        decimal IssuedQuantity,
        decimal IssuedCost,
        int ReceiptRows,
        int IssueRows,
        int ReceiptRowsWithoutDelivery = 0,
        int ReceiptRowsWithTimeOfDay = 0,
        int IssueRowsWithTimeOfDay = 0,
        decimal? PeriodReceivedQuantity = null,
        decimal? PeriodIssuedQuantity = null);

    /// <summary>
    /// One product's movements in the breakdown period that belong to documents of one type symbol (null: no document
    /// line), read in SQL (<see cref="StockHistory.ReceiptsByDocumentSymbol"/>, <see cref="StockHistory.IssuesByDocumentSymbol"/>).
    /// </summary>
    public sealed record DocumentMovements(
        int ProductId,
        string? DocumentSymbol,
        decimal ReceivedQuantity,
        decimal IssuedQuantity,
        int ReceiptRows,
        int IssueRows);

    /// <summary>The product <c>productSymbol</c> names, answered with zeros when it has no movement up to the day.</summary>
    public sealed record ProductFacts(int ProductId, string? Symbol, string? Name, string? Unit);

    /// <summary>Which kind of row a cancelled document still holds.</summary>
    public enum MovementKind
    {
        Receipt,
        Issue,
    }

    /// <summary>
    /// A movement row of the warehouse held for a line of a cancelled document, counted in the figures as Nexo counts it.
    /// <paramref name="Quantity"/> in the product's warehouse unit; <paramref name="HasUnit"/>: the document has an
    /// organization unit (<c>Dokument.MiejsceWprowadzenia</c>), <paramref name="Branch"/> is its symbol.
    /// </summary>
    public sealed record CancelledMovement(
        MovementKind Kind,
        int MovementId,
        int DocumentId,
        string? Symbol,
        string? Number,
        string? Branch,
        int ProductId,
        string? ProductSymbol,
        decimal Quantity,
        bool HasUnit = true);

    /// <summary>
    /// Every reason the request cannot be answered, in one list (empty: fine). <paramref name="request"/> is set only
    /// when the list is empty.
    /// </summary>
    public static List<string> CheckRequest(
        string? date,
        string? warehouse,
        string? productSymbol,
        int page,
        int pageSize,
        bool onlyNonZero,
        string? from,
        string? groupBy,
        out Request? request)
    {
        request = null;
        var errors = new List<string>();
        var dateValid = StockAtDate.TryParseDay(date, out var day);
        if (!dateValid)
        {
            errors.Add($"date is required as {StockAtDate.DateFormat}");
        }
        else if (day >= DateTime.MaxValue.Date)
        {
            errors.Add("date must be before 9999-12-31");
        }

        var byDocumentSymbol = false;
        if (!string.IsNullOrWhiteSpace(groupBy))
        {
            if (string.Equals(groupBy.Trim(), GroupByDocumentSymbol, StringComparison.OrdinalIgnoreCase))
            {
                byDocumentSymbol = true;
            }
            else
            {
                errors.Add($"groupBy must be {GroupByDocumentSymbol}");
            }
        }

        DateTime? fromDay = null;
        if (!string.IsNullOrWhiteSpace(from))
        {
            if (!StockAtDate.TryParseDay(from.Trim(), out var parsedFrom))
            {
                errors.Add($"from must be a day as {StockAtDate.DateFormat}");
            }
            else if (dateValid && parsedFrom > day)
            {
                errors.Add("from must not be after date");
            }
            else
            {
                fromDay = parsedFrom;
            }

            if (!byDocumentSymbol && string.IsNullOrWhiteSpace(groupBy))
            {
                errors.Add($"from bounds the breakdown only; it needs groupBy={GroupByDocumentSymbol}");
            }
        }

        if (page < 1)
        {
            errors.Add("page must be at least 1");
        }

        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            errors.Add($"pageSize must be between 1 and {MaxPageSize}");
        }
        else if (page >= 1 && (long)(page - 1) * pageSize > int.MaxValue)
        {
            errors.Add("page is past any warehouse's last product");
        }

        if (errors.Count == 0)
        {
            request = new Request(
                day,
                string.IsNullOrWhiteSpace(warehouse) ? StockAtDate.DefaultWarehouse : warehouse.Trim(),
                string.IsNullOrWhiteSpace(productSymbol) ? null : productSymbol.Trim(),
                page,
                pageSize,
                onlyNonZero,
                fromDay,
                byDocumentSymbol);
        }

        return errors;
    }

    /// <summary>
    /// Whether a key granted <paramref name="granted"/> (<see cref="RequestBranch.Granted"/>; empty: no limit) may read a
    /// warehouse used by the organization units <paramref name="unitSymbols"/> (<c>Magazyn.JednostkiOrganizacyjne</c>):
    /// no unit uses it (it belongs to no branch, so every key reads it), or the key was granted one of them. A unit whose
    /// symbol is empty matches no granted branch (fail closed). The same read rule as the document reads of #126: a
    /// limited key must not lose sight of what no branch owns.
    /// </summary>
    public static bool WarehouseVisible(IReadOnlyCollection<string> granted, IReadOnlyCollection<string?> unitSymbols) =>
        granted.Count == 0
        || unitSymbols.Count == 0
        || unitSymbols.Any(symbol => RequestBranch.Grants(granted, OrganizationUnits.Symbol(symbol)));

    /// <summary>
    /// Whether a key granted <paramref name="granted"/> may see the id and number of a document: it has no unit (it
    /// belongs to no branch), or the key was granted the unit's symbol. Reads only, as #126's document reads.
    /// </summary>
    public static bool DocumentReadable(IReadOnlyCollection<string> granted, bool hasUnit, string? branch) =>
        !hasUnit || RequestBranch.Grants(granted, OrganizationUnits.Symbol(branch));

    /// <summary>The one 404 for a warehouse Nexo does not hold and for one outside the key's branches.</summary>
    public static string WarehouseNotAccessible(string symbol) =>
        $"Warehouse '{symbol}': not found, or not in a branch this API key was granted.";

    /// <summary>The 404 for a <c>productSymbol</c> no card has.</summary>
    public static string ProductNotFound(string symbol) => $"Product '{symbol}' not found.";

    /// <summary>
    /// Each movement row once: a row reached through two lines of cancelled documents comes back twice from SQL; the first
    /// one read is kept.
    /// </summary>
    public static List<CancelledMovement> DistinctMovements(IEnumerable<CancelledMovement> cancelled) =>
        cancelled.GroupBy(m => (m.Kind, m.MovementId)).Select(g => g.First()).ToList();

    /// <summary>Money as Nexo prints it: 2 decimals, halves away from zero.</summary>
    public static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>The answer: one page of products, with totals and warnings over all of them.</summary>
    public static StockHistoryDto Build(
        Request request,
        string warehouseSymbol,
        string? warehouseName,
        IReadOnlyCollection<ProductMovements> products,
        ProductFacts? requestedProduct,
        IReadOnlyCollection<CancelledMovement> cancelled,
        IReadOnlyCollection<string> grantedBranches,
        DateTimeOffset readAt,
        IReadOnlyCollection<DocumentMovements>? breakdown = null)
    {
        var all = products.ToList();
        if (requestedProduct != null && all.All(p => p.ProductId != requestedProduct.ProductId))
        {
            all.Add(new ProductMovements(
                requestedProduct.ProductId, requestedProduct.Symbol, requestedProduct.Name, requestedProduct.Unit, 0m, 0m, 0m, 0m, 0, 0));
        }

        var listed = all
            .Where(p => !request.OnlyNonZero || p.ReceivedQuantity - p.IssuedQuantity != 0m)
            .OrderBy(p => p.Symbol ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(p => p.ProductId)
            .ToList();

        var dto = new StockHistoryDto
        {
            Date = request.Day.ToString(StockAtDate.DateFormat, CultureInfo.InvariantCulture),
            MovementsBefore = request.Before.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            WarehouseSymbol = warehouseSymbol,
            WarehouseName = warehouseName,
            DateField = DateField,
            Rule = Rule,
            ReadAt = readAt,
            Page = request.Page,
            PageSize = request.PageSize,
            TotalCount = listed.Count,
            TotalPages = (int)((listed.Count + (long)request.PageSize - 1) / request.PageSize),
            Totals = Totals(listed),
            CancelledDocumentMovements = Cancelled(cancelled, grantedBranches),
            Items = listed
                .Skip((request.Page - 1) * request.PageSize)
                .Take(request.PageSize)
                .Select(Item)
                .ToList(),
        };
        dto.Warnings = Warnings(dto.Totals, dto.CancelledDocumentMovements);
        if (request.ByDocumentSymbol)
        {
            AddBreakdown(dto, request, listed, breakdown ?? Array.Empty<DocumentMovements>());
        }

        return dto;
    }

    /// <summary>
    /// The breakdown by document type symbol, per item of the page and over all listed products, checked against each
    /// product's period movements counted without the documents. The totals' breakdown sums only the products whose
    /// breakdown adds up; the others are summed apart (<see cref="StockHistoryTotalsDto.UnreliableByDocumentSymbol"/>).
    /// </summary>
    private static void AddBreakdown(
        StockHistoryDto dto,
        Request request,
        IReadOnlyCollection<ProductMovements> listed,
        IReadOnlyCollection<DocumentMovements> breakdown)
    {
        var byProduct = breakdown.GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => g.ToList());
        IReadOnlyList<DocumentMovements> Of(int productId) =>
            byProduct.TryGetValue(productId, out var rows) ? rows : Array.Empty<DocumentMovements>();

        dto.GroupBy = GroupByDocumentSymbol;
        dto.BreakdownFrom = request.From?.ToString(StockAtDate.DateFormat, CultureInfo.InvariantCulture);

        var listedById = listed.ToDictionary(p => p.ProductId);
        var addsUp = listed.ToDictionary(p => p.ProductId, p => AddsUp(p, Of(p.ProductId)));
        var unreliable = listed.Where(p => !addsUp[p.ProductId]).ToList();
        foreach (var item in dto.Items)
        {
            var product = listedById[item.ProductId];
            item.PeriodReceivedQuantity = PeriodReceived(product);
            item.PeriodIssuedQuantity = PeriodIssued(product);
            item.ByDocumentSymbol = BySymbol(Of(item.ProductId));
            item.BreakdownAddsUp = addsUp[item.ProductId];
        }

        var all = breakdown.Where(b => listedById.ContainsKey(b.ProductId)).ToList();
        dto.Totals.PeriodReceivedQuantity = listed.Sum(PeriodReceived);
        dto.Totals.PeriodIssuedQuantity = listed.Sum(PeriodIssued);
        dto.Totals.ByDocumentSymbol = BySymbol(all.Where(b => addsUp[b.ProductId]));
        dto.Totals.BreakdownAddsUp = unreliable.Count == 0;
        dto.Totals.ProductsWithUnreliableBreakdown = unreliable.Count;
        dto.Totals.UnreliableByDocumentSymbol = BySymbol(all.Where(b => !addsUp[b.ProductId]));

        var unknown = BySymbol(all).FirstOrDefault(s => s.DocumentSymbol == UnknownDocument);
        if (unknown != null)
        {
            dto.Warnings.Add(
                $"{unknown.ReceiptRows} receipt and {unknown.IssueRows} issue rows of the period have no document the " +
                $"bridge can attribute (documentSymbol {UnknownDocument}).");
        }

        if (unreliable.Count > 0)
        {
            var named = unreliable.Take(MaxNamedProducts).Select(p => p.Symbol ?? p.ProductId.ToString(CultureInfo.InvariantCulture));
            dto.Warnings.Add(
                $"{unreliable.Count} products have a breakdown by document that does not add up to their movements in the " +
                "period (a movement came back linked to more than one document line); their breakdown is not reliable and " +
                "is left out of totals.byDocumentSymbol (totals.unreliableByDocumentSymbol): " +
                string.Join(", ", named) + (unreliable.Count > MaxNamedProducts ? ", …" : string.Empty) + ".");
        }
    }

    private static decimal PeriodReceived(ProductMovements p) => p.PeriodReceivedQuantity ?? p.ReceivedQuantity;

    private static decimal PeriodIssued(ProductMovements p) => p.PeriodIssuedQuantity ?? p.IssuedQuantity;

    private static bool AddsUp(ProductMovements p, IReadOnlyCollection<DocumentMovements> rows) =>
        rows.Sum(r => r.ReceivedQuantity) == PeriodReceived(p) && rows.Sum(r => r.IssuedQuantity) == PeriodIssued(p);

    /// <summary>Rows merged per symbol (no symbol: <see cref="UnknownDocument"/>), by symbol, <c>unknown</c> last.</summary>
    private static List<StockHistoryDocumentSymbolDto> BySymbol(IEnumerable<DocumentMovements> rows) =>
        rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.DocumentSymbol) ? UnknownDocument : r.DocumentSymbol.Trim(), StringComparer.Ordinal)
            .Select(g => new StockHistoryDocumentSymbolDto
            {
                DocumentSymbol = g.Key,
                ReceivedQuantity = g.Sum(r => r.ReceivedQuantity),
                IssuedQuantity = g.Sum(r => r.IssuedQuantity),
                ReceiptRows = g.Sum(r => r.ReceiptRows),
                IssueRows = g.Sum(r => r.IssueRows),
            })
            .OrderBy(s => s.DocumentSymbol == UnknownDocument)
            .ThenBy(s => s.DocumentSymbol, StringComparer.Ordinal)
            .ToList();

    private static StockHistoryItemDto Item(ProductMovements p) => new()
    {
        ProductId = p.ProductId,
        ProductSymbol = p.Symbol,
        ProductName = p.Name,
        Unit = p.Unit,
        ReceivedQuantity = p.ReceivedQuantity,
        IssuedQuantity = p.IssuedQuantity,
        StockQuantity = p.ReceivedQuantity - p.IssuedQuantity,
        ReceivedValue = Money(p.ReceivedValue),
        IssuedCost = Money(p.IssuedCost),
        StockValue = Money(p.ReceivedValue - p.IssuedCost),
        ReceiptRows = p.ReceiptRows,
        IssueRows = p.IssueRows,
    };

    private static StockHistoryTotalsDto Totals(IReadOnlyCollection<ProductMovements> listed)
    {
        var receivedValue = listed.Sum(p => p.ReceivedValue);
        var issuedCost = listed.Sum(p => p.IssuedCost);
        var received = listed.Sum(p => p.ReceivedQuantity);
        var issued = listed.Sum(p => p.IssuedQuantity);
        return new StockHistoryTotalsDto
        {
            ProductCount = listed.Count,
            ReceivedQuantity = received,
            IssuedQuantity = issued,
            StockQuantity = received - issued,
            ReceivedValue = Money(receivedValue),
            IssuedCost = Money(issuedCost),
            StockValue = Money(receivedValue - issuedCost),
            ReceiptRows = listed.Sum(p => p.ReceiptRows),
            IssueRows = listed.Sum(p => p.IssueRows),
            ReceiptRowsWithoutDelivery = listed.Sum(p => p.ReceiptRowsWithoutDelivery),
            ReceiptRowsWithTimeOfDay = listed.Sum(p => p.ReceiptRowsWithTimeOfDay),
            IssueRowsWithTimeOfDay = listed.Sum(p => p.IssueRowsWithTimeOfDay),
            ProductsWithNegativeStock = listed.Count(p => p.ReceivedQuantity - p.IssuedQuantity < 0m),
        };
    }

    private static StockHistoryCancelledDto Cancelled(
        IReadOnlyCollection<CancelledMovement> cancelled,
        IReadOnlyCollection<string> grantedBranches)
    {
        var rows = DistinctMovements(cancelled);
        var documents = rows
            .GroupBy(m => m.DocumentId)
            .Select(g => g.First())
            .OrderBy(m => m.DocumentId)
            .ToList();
        var visible = documents
            .Where(m => DocumentReadable(grantedBranches, m.HasUnit, m.Branch))
            .ToList();
        return new StockHistoryCancelledDto
        {
            ReceiptRows = rows.Count(m => m.Kind == MovementKind.Receipt),
            IssueRows = rows.Count(m => m.Kind == MovementKind.Issue),
            Products = rows
                .GroupBy(m => m.ProductId)
                .Select(g => new StockHistoryCancelledProductDto
                {
                    ProductId = g.Key,
                    ProductSymbol = g.First().ProductSymbol,
                    ReceivedQuantity = g.Where(m => m.Kind == MovementKind.Receipt).Sum(m => m.Quantity),
                    IssuedQuantity = g.Where(m => m.Kind == MovementKind.Issue).Sum(m => m.Quantity),
                })
                .OrderBy(p => p.ProductSymbol ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(p => p.ProductId)
                .ToList(),
            Documents = visible
                .Select(m => new StockHistoryDocumentDto { DocumentId = m.DocumentId, Symbol = m.Symbol, Number = m.Number, Branch = m.Branch })
                .ToList(),
            DocumentsInOtherBranches = documents.Count - visible.Count,
        };
    }

    private static List<string> Warnings(StockHistoryTotalsDto totals, StockHistoryCancelledDto cancelled)
    {
        var warnings = new List<string>();
        if (cancelled.ReceiptRows + cancelled.IssueRows > 0)
        {
            warnings.Add(
                $"{cancelled.ReceiptRows} receipt and {cancelled.IssueRows} issue rows of " +
                $"{cancelled.Documents.Count + cancelled.DocumentsInOtherBranches} cancelled documents are still held by " +
                $"Nexo and count, as in Nexo's own report; {cancelled.Products.Count} products are affected " +
                "(cancelledDocumentMovements.products).");
        }

        if (totals.ReceiptRowsWithTimeOfDay + totals.IssueRowsWithTimeOfDay > 0)
        {
            warnings.Add(
                $"{totals.ReceiptRowsWithTimeOfDay} receipt and {totals.IssueRowsWithTimeOfDay} issue rows carry a time of " +
                "day; they count here for the whole day, while Nexo's report compares dates with the day it is run for: " +
                "check such a product against Nexo's report before using the figures.");
        }

        if (totals.ReceiptRowsWithoutDelivery > 0)
        {
            warnings.Add(
                $"{totals.ReceiptRowsWithoutDelivery} receipt rows have no delivery (Przychody.Partia.Przyjecie); their " +
                "quantity counts and their value is 0, as in Nexo's report.");
        }

        if (totals.ProductsWithNegativeStock > 0)
        {
            warnings.Add($"{totals.ProductsWithNegativeStock} products have negative stock on the day.");
        }

        return warnings;
    }
}
