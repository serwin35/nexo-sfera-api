using System.Globalization;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The rules of <c>POST /api/warehouse-documents/mm</c> (<see cref="InterWarehouseTransfer"/>), without Nexo: which
/// request is accepted, how a line Nexo would not add is reported, and when the saved pair differs from the request.
/// All or nothing: a refused request or line saves nothing, and no line is ever skipped.
/// </summary>
public static class InterWarehouseTransferRules
{
    /// <summary>The longest notes Nexo keeps (<c>Dokumenty.Uwagi</c>, nvarchar(4000)).</summary>
    public const int NotesMaxLength = 4000;

    /// <summary>A line of the request or of a saved document, by product symbol.</summary>
    public sealed record Line(string Symbol, decimal Quantity);

    /// <summary>
    /// A request line Nexo did not add: its position in <c>items</c> (from 0), the product as the request named it, and
    /// why. The bridge log has Nexo's own message; the reason here never carries it.
    /// </summary>
    public sealed record ItemFailure(int Index, string Key, string Reason);

    /// <summary>Refusals of the request itself, before anything reaches Nexo.</summary>
    public static List<string> RequestErrors(string? warehouseSymbol, string? targetWarehouseSymbol, string? notes)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(warehouseSymbol))
        {
            errors.Add("warehouseSymbol is required for MM: the warehouse the goods leave.");
        }

        if (string.IsNullOrWhiteSpace(targetWarehouseSymbol))
        {
            errors.Add("targetWarehouseSymbol is required for MM: the warehouse the goods reach.");
        }

        if (!string.IsNullOrWhiteSpace(warehouseSymbol) && string.Equals(warehouseSymbol, targetWarehouseSymbol, StringComparison.Ordinal))
        {
            errors.Add($"warehouseSymbol and targetWarehouseSymbol are both '{warehouseSymbol}': an MM moves goods between two warehouses.");
        }

        if (notes != null && notes.Length > NotesMaxLength)
        {
            errors.Add($"notes: {notes.Length} characters, Nexo keeps at most {NotesMaxLength} (Dokumenty.Uwagi).");
        }

        return errors;
    }

    /// <summary>A warehouse symbol Nexo does not hold; never replaced by the warehouse of the default configuration.</summary>
    public static string UnknownWarehouse(string field, string symbol) =>
        $"{field} '{symbol}': Nexo has no warehouse with this symbol.";

    /// <summary>One refusal per line Nexo did not add, in request order.</summary>
    public static List<string> ItemErrors(IEnumerable<ItemFailure> failures) => failures
        .OrderBy(f => f.Index)
        .Select(f => $"items[{f.Index}] ({f.Key}): {f.Reason}")
        .ToList();

    /// <summary>
    /// The differences between two sets of lines, as the quantity per product symbol (exact symbols, summed over lines):
    /// a symbol on one side only, or another total. Empty when they match.
    /// </summary>
    public static List<string> LineDifferences(IEnumerable<Line> expected, IEnumerable<Line> actual, string expectedName, string actualName)
    {
        var want = Totals(expected);
        var have = Totals(actual);
        var differences = new List<string>();
        foreach (var symbol in want.Keys.Union(have.Keys, StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal))
        {
            want.TryGetValue(symbol, out var wanted);
            have.TryGetValue(symbol, out var had);
            if (wanted != had)
            {
                differences.Add($"{symbol}: {expectedName} {Format(wanted)}, {actualName} {Format(had)}");
            }
        }

        return differences;
    }

    /// <summary>Null when the saved notes are the requested ones (none and empty are the same), else the difference.</summary>
    public static string? NotesDifference(string? requested, string? saved, string document) =>
        string.Equals(requested ?? string.Empty, saved ?? string.Empty, StringComparison.Ordinal)
            ? null
            : $"{document} notes: requested {Quote(requested)}, saved {Quote(saved)}";

    /// <summary>
    /// Null when no date was requested or the saved one falls on the requested day; otherwise the difference, naming the
    /// document and the field.
    /// </summary>
    public static string? DateDifference(DateTime? requested, DateTime? saved, string document, string field) =>
        requested == null || saved?.Date == requested.Value.Date
            ? null
            : $"{document} {field}: requested {requested.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, saved {(saved.HasValue ? saved.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "(none)")}";

    /// <summary>
    /// The requested <c>issueDate</c> against both dates of one document. <c>DataWprowadzenia</c> is the date Nexo issues,
    /// numbers and books a document the user makes by (SDK 63 <c>InsERT.Moria.ModelDanych.XML</c>);
    /// <c>DataWydaniaWystawienia</c> is the date of an outside original. The request sets both, so each is checked:
    /// matching only the second would confirm a date Nexo does not number or book the document by. Empty when no date
    /// was requested or both fall on the requested day.
    /// </summary>
    public static List<string> DateDifferences(DateTime? requested, DateTime? entryDate, DateTime? issueDate, string document)
    {
        var differences = new List<string>();
        if (DateDifference(requested, entryDate, document, "entry date (DataWprowadzenia)") is { } entry)
        {
            differences.Add(entry);
        }

        if (DateDifference(requested, issueDate, document, "issue date (DataWydaniaWystawienia)") is { } issue)
        {
            differences.Add(issue);
        }

        return differences;
    }

    /// <summary>
    /// Null when the receipt (MMP) and the issue (MMW) form one one-step transfer: the MMP has its MMW and is marked
    /// one-step (<c>DokumentMMP.PrzesuniecieJednokrokowe</c>). Otherwise why not.
    /// </summary>
    public static string? PairError(bool oneStep, bool hasIssue)
    {
        if (!hasIssue)
        {
            return "The MMP has no MMW: the goods would not leave the source warehouse.";
        }

        return oneStep
            ? null
            : "The MMP has an MMW but is not a one-step transfer (DokumentMMP.PrzesuniecieJednokrokowe is false).";
    }

    /// <summary>The warehouses of the pair against the request: MMW from the source to the target, MMP into the target.</summary>
    public static List<string> WarehouseDifferences(
        string source, string target, string? issueWarehouse, string? issueTargetWarehouse, string? receiptWarehouse)
    {
        var differences = new List<string>();
        if (!string.Equals(issueWarehouse, source, StringComparison.Ordinal))
        {
            differences.Add($"MMW warehouse: requested {source}, Nexo holds {issueWarehouse ?? "(none)"}");
        }

        if (!string.Equals(issueTargetWarehouse, target, StringComparison.Ordinal))
        {
            differences.Add($"MMW target warehouse: requested {target}, Nexo holds {issueTargetWarehouse ?? "(none)"}");
        }

        if (!string.Equals(receiptWarehouse, target, StringComparison.Ordinal))
        {
            differences.Add($"MMP warehouse: requested {target}, Nexo holds {receiptWarehouse ?? "(none)"}");
        }

        return differences;
    }

    private static Dictionary<string, decimal> Totals(IEnumerable<Line> lines)
    {
        var totals = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            totals[line.Symbol] = (totals.TryGetValue(line.Symbol, out var sum) ? sum : 0m) + line.Quantity;
        }

        return totals;
    }

    private static string Format(decimal quantity) => quantity.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Quote(string? text) => string.IsNullOrEmpty(text) ? "(none)" : $"\"{text}\"";
}
