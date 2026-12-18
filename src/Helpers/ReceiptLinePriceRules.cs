using System.Globalization;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The rules of <c>POST /api/warehouse-documents/{id}/line-price</c> (<see cref="ReceiptLinePrice"/>), without Nexo:
/// which request and which line are accepted, and what may change. All or nothing: only the named line's price and
/// value, and the document's totals by the same amount, may change; anything else refuses the save.
/// </summary>
public static class ReceiptLinePriceRules
{
    /// <summary>The only document handled: an internal receipt.</summary>
    public const string InternalReceiptSymbol = "PW";

    /// <summary>
    /// How far Nexo's result may lie from the request and still be Nexo's own rounding: half a grosz. Nexo rounds a line
    /// price to the document's price precision and a value to the currency's (<c>KalkulatorCenowy.ZaokraglijDoPrecyzji</c>),
    /// both at least 2 decimals in PLN, so a rounded figure is never farther than this. A figure farther away is not
    /// rounding: something else set it.
    /// </summary>
    public const decimal RoundingTolerance = 0.005m;

    /// <summary>Which member of the line the request sets.</summary>
    public enum Target
    {
        Price,
        Value,
    }

    /// <summary>One PW line as compared before and after the change.</summary>
    public sealed record LineState(int Id, string? Symbol, decimal Quantity, decimal PriceNet, decimal ValueNet, decimal ValueGross);

    /// <summary>The PW header fields that must not move with a line price.</summary>
    public sealed record HeaderState(string? Number, DateTime? IssueDate, DateTime? EntryDate, string? Warehouse, int? StatusId, string? Notes);

    /// <summary>The member the request sets: <c>priceNet</c> or <c>valueNet</c>; null when it names neither.</summary>
    public static Target? TargetOf(ReceiptLinePriceRequest request) =>
        request.PriceNet != null ? Target.Price : request.ValueNet != null ? Target.Value : null;

    /// <summary>Refusals of the request itself, before the document is opened.</summary>
    public static List<string> RequestErrors(ReceiptLinePriceRequest request)
    {
        var errors = new List<string>();
        if (request.LineId <= 0)
        {
            errors.Add("lineId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedProductSymbol))
        {
            errors.Add("expectedProductSymbol is required: the product the line holds now.");
        }

        if (request.ExpectedQuantity is not > 0m)
        {
            errors.Add("expectedQuantity is required: the line's quantity now, above 0.");
        }

        if (request.ExpectedPriceNet is not >= 0m)
        {
            errors.Add("expectedPriceNet is required: the line's net unit price now, 0 or more.");
        }

        if ((request.PriceNet == null) == (request.ValueNet == null))
        {
            errors.Add("Send exactly one of priceNet (the new net unit price) and valueNet (the new net value of the line).");
        }
        else if (request.PriceNet is { } price && price <= 0m)
        {
            errors.Add("priceNet must be above 0.");
        }
        else if (request.ValueNet is { } value && value <= 0m)
        {
            errors.Add("valueNet must be above 0.");
        }
        else if (request.PriceNet is { } samePrice && request.ExpectedPriceNet == samePrice)
        {
            errors.Add("The line already has that price.");
        }

        return errors;
    }

    /// <summary>
    /// Null for an internal receipt (PW); else the refusal, with the way to correct that kind of document.
    /// </summary>
    public static string? DocumentTypeRefusal(string? symbol) => symbol switch
    {
        InternalReceiptSymbol => null,
        "PZ" => "Only an internal receipt (PW) is handled here, this is a PZ: a saved PZ is corrected by a KPZ "
            + "(POST /api/warehouse-documents/pz-correction), or through the purchase invoice that realizes it (KFZ).",
        "FZ" => "Only an internal receipt (PW) is handled here, this is an FZ: a purchase invoice is corrected by a KFZ "
            + "(POST /api/documents/purchase-invoice-correction).",
        _ => $"Only an internal receipt (PW) is handled here, this is {(string.IsNullOrWhiteSpace(symbol) ? "a document without a symbol" : symbol)}.",
    };

    /// <summary>
    /// Refusals for the line as it is now: another product, quantity or price than the request expects (a stale request),
    /// a discount, or the requested value already there.
    /// </summary>
    public static List<string> LineErrors(LineState line, decimal discountPercent, decimal discountValue, ReceiptLinePriceRequest request)
    {
        var errors = new List<string>();
        if (line.Symbol != request.ExpectedProductSymbol)
        {
            errors.Add($"Line {line.Id} holds {line.Symbol ?? "no product"}, not {request.ExpectedProductSymbol}; nothing changed.");
        }

        if (line.Quantity != request.ExpectedQuantity)
        {
            errors.Add($"Line {line.Id} has quantity {Number(line.Quantity)}, not {Number(request.ExpectedQuantity)}; nothing changed.");
        }

        if (line.PriceNet != request.ExpectedPriceNet)
        {
            errors.Add($"Line {line.Id} has net price {Number(line.PriceNet)}, not {Number(request.ExpectedPriceNet)}; nothing changed.");
        }

        if (discountPercent != 0m || discountValue != 0m)
        {
            errors.Add($"Line {line.Id} has a discount ({Number(discountPercent * 100m)}%, {Number(discountValue)}); only an undiscounted line is changed.");
        }

        if (request.ValueNet is { } value && line.ValueNet == value)
        {
            errors.Add("The line already has that value.");
        }

        return errors;
    }

    /// <summary>
    /// What else changed besides the named line's price and value, and whether Nexo set what the request asked for (to
    /// within <see cref="RoundingTolerance"/>).
    /// </summary>
    public static List<string> ChangeErrors(IReadOnlyList<LineState> before, IReadOnlyList<LineState> after, ReceiptLinePriceRequest request)
    {
        var errors = new List<string>();
        var target = TargetOf(request);
        var old = before.FirstOrDefault(l => l.Id == request.LineId);
        var now = after.FirstOrDefault(l => l.Id == request.LineId);
        if (old == null || now == null || target == null)
        {
            errors.Add($"Line {request.LineId} is not on the receipt before and after the change.");
            return errors;
        }

        if (now.Symbol != old.Symbol || now.Quantity != old.Quantity)
        {
            errors.Add($"Line {old.Id} would change more than its price: {Describe(old)} -> {Describe(now)}.");
        }

        var requested = target == Target.Price ? request.PriceNet!.Value : request.ValueNet!.Value;
        var (label, was, set) = target == Target.Price
            ? ("price", old.PriceNet, now.PriceNet)
            : ("value", old.ValueNet, now.ValueNet);
        if (set == was)
        {
            errors.Add($"Nexo kept the net {label} {Number(was)} of line {old.Id}; nothing changed.");
        }
        else if (Math.Abs(set - requested) > RoundingTolerance)
        {
            errors.Add($"Nexo set the net {label} of line {old.Id} to {Number(set)}, not {Number(requested)}.");
        }

        foreach (var kept in before.Where(l => l.Id != request.LineId))
        {
            var same = after.FirstOrDefault(l => l.Id == kept.Id);
            if (same == null)
            {
                errors.Add($"Line {kept.Id} ({kept.Symbol}) would disappear.");
            }
            else if (same != kept)
            {
                errors.Add($"Line {kept.Id} would change: {Describe(kept)} -> {Describe(same)}.");
            }
        }

        var beforeIds = before.Select(l => l.Id).ToHashSet();
        foreach (var added in after.Where(l => !beforeIds.Contains(l.Id)))
        {
            errors.Add($"A line would be added: {Describe(added)}.");
        }

        return errors;
    }

    /// <summary>The header fields that would change; none may.</summary>
    public static List<string> HeaderErrors(HeaderState before, HeaderState after)
    {
        var errors = new List<string>();
        Compare(errors, "number", before.Number, after.Number);
        Compare(errors, "issue date", before.IssueDate, after.IssueDate);
        Compare(errors, "entry date", before.EntryDate, after.EntryDate);
        Compare(errors, "warehouse", before.Warehouse, after.Warehouse);
        Compare(errors, "status", before.StatusId, after.StatusId);
        Compare(errors, "notes", before.Notes, after.Notes);
        return errors;
    }

    /// <summary>
    /// The document's net and gross totals must move by exactly the line's net and gross change: no other value moves.
    /// </summary>
    public static List<string> TotalErrors(
        decimal netBefore, decimal netAfter, decimal grossBefore, decimal grossAfter, LineState lineBefore, LineState lineAfter)
    {
        var errors = new List<string>();
        if (netAfter - netBefore != lineAfter.ValueNet - lineBefore.ValueNet)
        {
            errors.Add($"The net total would move by {Number(netAfter - netBefore)} ({Number(netBefore)} -> {Number(netAfter)}), "
                + $"the line by {Number(lineAfter.ValueNet - lineBefore.ValueNet)}.");
        }

        if (grossAfter - grossBefore != lineAfter.ValueGross - lineBefore.ValueGross)
        {
            errors.Add($"The gross total would move by {Number(grossAfter - grossBefore)} ({Number(grossBefore)} -> {Number(grossAfter)}), "
                + $"the line by {Number(lineAfter.ValueGross - lineBefore.ValueGross)}.");
        }

        return errors;
    }

    /// <summary>Whether Nexo's figure differs from the requested one (its rounding to the document's precision).</summary>
    public static bool RoundedByNexo(LineState after, ReceiptLinePriceRequest request) => TargetOf(request) switch
    {
        Target.Price => after.PriceNet != request.PriceNet,
        Target.Value => after.ValueNet != request.ValueNet,
        _ => false,
    };

    /// <summary>
    /// The date range a warehouse cost correction (KK) needs so the issues that took the line's receipt follow its new
    /// cost: from the day the receipt entered stock (or the first issue, if earlier or unknown) to the last issue. Null
    /// when nothing was issued from it.
    /// </summary>
    public static (DateTime From, DateTime To)? CostCorrectionRange(DateTime? receiptDay, IReadOnlyCollection<DateTime> issueDays)
    {
        if (issueDays.Count == 0)
        {
            return null;
        }

        var firstIssue = issueDays.Min().Date;
        var from = receiptDay is { } day && day.Date < firstIssue ? day.Date : firstIssue;
        return (from, issueDays.Max().Date);
    }

    /// <summary>A line as listed in the response: id, product, quantity x net price = net / gross value.</summary>
    public static string Describe(LineState line) =>
        $"{line.Id} {line.Symbol} {Number(line.Quantity)} x {Number(line.PriceNet)} = {Number(line.ValueNet)} net / {Number(line.ValueGross)} gross";

    private static void Compare<T>(List<string> errors, string field, T before, T after)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after))
        {
            errors.Add($"The receipt's {field} would change: {Text(before)} -> {Text(after)}.");
        }
    }

    private static string Text<T>(T value) => value switch
    {
        null => "none",
        DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "none",
    };

    private static string Number(decimal? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? "none";
}
