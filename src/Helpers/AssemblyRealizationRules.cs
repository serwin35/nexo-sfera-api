using System.Globalization;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Decisions of <c>POST /api/assembly/realize</c> (assembly order realized into an RW of the components and a PW of the
/// kit), kept free of the SDK so they run without Nexo. <see cref="AssemblyRealization"/> feeds them what it read.
/// </summary>
public static class AssemblyRealizationRules
{
    /// <summary>
    /// "Przyjęty towar": the status of ZM MG/2024/11/1 (id 117570), whose save made RW MG/2024/11/8 and PW MG/2024/11/8,
    /// and of the other assembly orders in production (5.12.2026).
    /// </summary>
    public const int DefaultStatusId = 35;

    /// <summary><c>SkutekMagazynowy.SkutekMagazynowy</c>: the status moves stock (0 none, 1 and 2 reserve only).</summary>
    public const byte StockEffect = 3;

    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>Stock rows are compared to 4 decimals, the precision Nexo shows on documents.</summary>
    private const int QuantityDecimals = 4;

    /// <summary>
    /// One component's total need and its free stock on the day before the order was built, both in the base unit.
    /// <see cref="Free"/> is null when it was not read.
    /// </summary>
    public sealed record ComponentNeed(string Symbol, decimal Needed, decimal? Free);

    /// <summary>A product and its quantity in the base unit, as planned or as read from a saved document.</summary>
    public sealed record Line(string Symbol, decimal Quantity);

    /// <summary>The request on its own: kit, positive quantity, warehouse, and an issue date not after today.</summary>
    public static List<string> RequestRefusals(string? kitSymbol, decimal quantity, string? warehouseSymbol, DateTime? issueDate, DateTime today)
    {
        var refusals = new List<string>();
        if (string.IsNullOrWhiteSpace(kitSymbol))
        {
            refusals.Add("kitSymbol is required.");
        }

        if (quantity <= 0)
        {
            refusals.Add("quantity must be greater than 0.");
        }

        if (string.IsNullOrWhiteSpace(warehouseSymbol))
        {
            refusals.Add("warehouseSymbol is required.");
        }

        if (issueDate == null)
        {
            refusals.Add("issueDate is required: the RW and PW take it as their date.");
        }
        else if (issueDate.Value.Date > today.Date)
        {
            refusals.Add($"issueDate {Day(issueDate.Value)} is after today ({Day(today)}).");
        }

        return refusals;
    }

    /// <summary>
    /// A kit has components in its definition (<c>Asortyment.SkladnikiKompletu</c>) and <c>Montuj</c> fills them in.
    /// Null is a count not known (yet): the definition when it could not be read, the filled lines before <c>Montuj</c>.
    /// </summary>
    public static string? KitRefusal(string symbol, int? definitionComponents, int? filledComponents)
    {
        if (definitionComponents == 0)
        {
            return $"{symbol} is not a kit: its card has no components.";
        }

        return filledComponents == 0
            ? $"Nexo filled no components for {symbol} (the kit definition has {definitionComponents?.ToString(CultureInfo.InvariantCulture) ?? "an unknown number of"})."
            : null;
    }

    /// <summary>
    /// The order's status is what realizes it: on save Nexo makes the automatic RW and PW, as the owner's ZPM did. A status
    /// without automatic documents saves an order and nothing else; one that names a receipt or issue effect other than a
    /// stock movement would at best reserve.
    /// </summary>
    public static string? StatusRefusal(int id, string? name, bool? createsAutomaticDocuments, byte? receiptEffect, byte? issueEffect)
    {
        var label = $"Status {id} '{name}'";
        if (createsAutomaticDocuments != true)
        {
            return $"{label} creates no automatic documents, so saving the order would make no RW and no PW.";
        }

        if (receiptEffect != null && receiptEffect != StockEffect)
        {
            return $"{label} has receipt effect {receiptEffect}, not a stock movement ({StockEffect}): no PW of the kit.";
        }

        if (issueEffect != null && issueEffect != StockEffect)
        {
            return $"{label} has issue effect {issueEffect}, not a stock movement ({StockEffect}): no RW of the components.";
        }

        return null;
    }

    /// <summary>
    /// A component line's total (<c>IloscSumaryczna</c>, in the line's unit) in the base unit, by the line's own ratio of
    /// <c>IloscWJednostceBazowej</c> to <c>Ilosc</c> (both per kit). Without both per-kit quantities there is no ratio and
    /// the total is taken 1:1, never as 0 (a 0 would hide a shortage).
    /// </summary>
    public static decimal TotalInBaseUnit(decimal perKit, decimal perKitInBaseUnit, decimal total) =>
        perKit == 0 || perKitInBaseUnit == 0 ? total : total * perKitInBaseUnit / perKit;

    /// <summary>
    /// After the kit quantity is set Nexo scales each component: its total must be its per-kit quantity times the kits.
    /// A total left unscaled would make the RW issue another quantity than the kits need.
    /// </summary>
    public static List<string> ComponentTotalErrors(IEnumerable<(string Symbol, decimal PerKit, decimal Total)> components, decimal kits) =>
        components
            .Where(c => Round(c.PerKit * kits) != Round(c.Total))
            .Select(c => $"{c.Symbol}: total {Number(c.Total)}, but {Number(c.PerKit)} per kit x {Number(kits)} kits is {Number(c.PerKit * kits)}.")
            .ToList();

    /// <summary>
    /// Components whose free stock on the day is below what the RW issues, or was not read. One product listed twice in a kit
    /// counts once, with both needs added.
    /// </summary>
    public static List<string> Shortages(IEnumerable<ComponentNeed> needs, DateTime day) => needs
        .GroupBy(n => n.Symbol, StringComparer.OrdinalIgnoreCase)
        .Select(g => new { Symbol = g.First().Symbol, Needed = g.Sum(n => n.Needed), Free = g.First().Free })
        .Where(n => n.Free is not decimal free || Round(free) < Round(n.Needed))
        .Select(n => n.Free is decimal free
            ? $"{n.Symbol}: needed {Number(n.Needed)}, free {Number(free)} on {Day(day)}"
            : $"{n.Symbol}: needed {Number(n.Needed)}, free stock on {Day(day)} was not read")
        .ToList();

    /// <summary>Each named date that is missing or falls on another day than the requested one.</summary>
    public static List<string> DateErrors(string document, DateTime requested, params (string Name, DateTime? Value)[] dates) => dates
        .Where(d => d.Value?.Date != requested.Date)
        .Select(d => $"{document} {d.Name} is {(d.Value == null ? "empty" : Day(d.Value.Value))}, not {Day(requested)}.")
        .ToList();

    /// <summary>The days of a document's stock rows (receipts of the PW, issues of the RW): exactly the requested one.</summary>
    public static List<string> StockDateErrors(string document, DateTime requested, IReadOnlyCollection<DateTime> stockDays)
    {
        if (stockDays.Count == 0)
        {
            return new List<string> { $"{document} has no stock rows, so its stock date cannot be checked." };
        }

        return stockDays
            .Select(d => d.Date)
            .Distinct()
            .Where(d => d != requested.Date)
            .OrderBy(d => d)
            .Select(d => $"{document} moved stock on {Day(d)}, not {Day(requested)}.")
            .ToList();
    }

    /// <summary>
    /// A saved document's lines against the plan, per product in the base unit: a planned product missing, a quantity
    /// that differs, or a product nobody planned.
    /// </summary>
    public static List<string> LineErrors(string document, IEnumerable<Line> expected, IEnumerable<Line> actual)
    {
        var planned = Sum(expected);
        var held = Sum(actual);
        var errors = new List<string>();
        foreach (var (symbol, quantity) in planned)
        {
            if (!held.TryGetValue(symbol, out var got))
            {
                errors.Add($"{document} has no line of {symbol} (planned {Number(quantity)}).");
            }
            else if (Round(got) != Round(quantity))
            {
                errors.Add($"{document} {symbol}: {Number(got)}, planned {Number(quantity)}.");
            }
        }

        errors.AddRange(held.Keys
            .Where(symbol => !planned.ContainsKey(symbol))
            .Select(symbol => $"{document} has a line nobody planned: {symbol} x{Number(held[symbol])}."));
        return errors;
    }

    /// <summary>
    /// What a run left in Nexo: <c>nothingSaved</c>, <c>realized</c> (order, RW and PW saved and read back as planned),
    /// <c>savedWithDifferences</c> (all three saved, a read-back differs), or the order saved without its RW and/or PW.
    /// </summary>
    public static string State(bool orderSaved, bool hasIssue, bool hasReceipt, int readBackErrors)
    {
        if (!orderSaved)
        {
            return "nothingSaved";
        }

        if (!hasIssue && !hasReceipt)
        {
            return "orderWithoutRwAndPw";
        }

        if (!hasIssue)
        {
            return "orderWithoutRw";
        }

        if (!hasReceipt)
        {
            return "orderWithoutPw";
        }

        return readBackErrors > 0 ? "savedWithDifferences" : "realized";
    }

    public static string Day(DateTime day) => day.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static Dictionary<string, decimal> Sum(IEnumerable<Line> lines) => lines
        .GroupBy(l => l.Symbol, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.First().Symbol, g => g.Sum(l => l.Quantity), StringComparer.OrdinalIgnoreCase);

    private static decimal Round(decimal value) => Math.Round(value, QuantityDecimals, MidpointRounding.AwayFromZero);

    private static string Number(decimal value) => Round(value).ToString("0.####", CultureInfo.InvariantCulture);
}
