using System.Globalization;
using System.Text.RegularExpressions;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>The kind of document <c>POST /api/documents/shop-sale</c> issues.</summary>
public enum ShopSaleDocumentType
{
    /// <summary>FS, a sales invoice for a named buyer.</summary>
    Invoice,

    /// <summary>PA, a receipt without a buyer.</summary>
    Receipt,
}

/// <summary>One line of a validated shop sale, in request order (<see cref="Lp"/> starts at 1).</summary>
public sealed record ShopSaleLine(int Lp, int ProductId, decimal Quantity, decimal PriceGross, string? ItemRef)
{
    /// <summary>The gross value the shop charged for the line, rounded to 0.01.</summary>
    public decimal ValueGross => ShopSaleRules.Money(PriceGross * Quantity);
}

/// <summary>The payment of a validated shop sale: immediate (<see cref="Paid"/>) or deferred to <see cref="DueDate"/>.</summary>
public sealed record ShopSalePayment(int MethodId, bool Paid, DateTime? DueDate);

/// <summary>A shop sale after <see cref="ShopSaleRules.Validate"/>: typed values only, nothing left to parse.</summary>
public sealed record ShopSale(
    string ReferenceKey,
    ShopSaleDocumentType Type,
    int? CustomerId,
    string WarehouseSymbol,
    DateTime SaleDate,
    IReadOnlyList<ShopSaleLine> Lines,
    ShopSalePayment Payment,
    string? InvoiceForm,
    string? ExternalNumber,
    string? Notes)
{
    /// <summary>The Nexo symbol of the document type: <c>FS</c> or <c>PA</c>.</summary>
    public string Symbol => ShopSaleRules.SymbolOf(Type);

    /// <summary>The gross total the shop charged: the sum of the line values.</summary>
    public decimal TotalGross => Lines.Sum(line => line.ValueGross);
}

/// <summary>What to do with a request whose key may already be on a document.</summary>
public enum ShopSaleDecision
{
    /// <summary>No document has the key: create one.</summary>
    Create,

    /// <summary>The one document with the key is of the same type for the same buyer: return it, create nothing.</summary>
    Replay,

    /// <summary>The key is on another type or buyer, or on several documents: refuse, create nothing.</summary>
    Conflict,
}

/// <summary>
/// The rules of <c>POST /api/documents/shop-sale</c> that need no SDK: request validation (400), the decision on an
/// existing key, and the comparisons that refuse a document Nexo built differently from the request (422).
/// </summary>
/// <remarks>
/// The SDK side (<see cref="ShopSaleCreator"/>) only reads values from Nexo and hands them here, so every refusal is
/// tested without a database. Money is compared to the grosz (0.01, <see cref="MidpointRounding.AwayFromZero"/>): a
/// different rounding in Nexo ends in a false 422 (a manual document), never in a document with another amount.
/// </remarks>
public static class ShopSaleRules
{
    /// <summary>Most lines in one request.</summary>
    public const int MaxItems = 500;

    /// <summary>Length of <c>Dokument.NumerReferencyjny</c> and <c>PozycjaDokumentu.NumerReferencyjny</c> (nvarchar(50)).</summary>
    public const int MaxReferenceLength = 50;

    /// <summary>Length of <c>Dokument.NumerZewnetrzny</c> (nvarchar(64)).</summary>
    public const int MaxExternalNumberLength = 64;

    /// <summary>Length of <c>Dokument.Uwagi</c> (nvarchar(4000)).</summary>
    public const int MaxNotesLength = 4000;

    public const string Paid = "paid";
    public const string Due = "due";

    private static readonly Regex Reference = new($"^[A-Za-z0-9:_-]{{1,{MaxReferenceLength}}}$", RegexOptions.CultureInvariant);
    private static readonly Regex QuantityText = new(@"^\d{1,9}(\.\d{1,4})?$", RegexOptions.CultureInvariant);
    private static readonly Regex PriceText = new(@"^\d{1,9}(\.\d{1,2})?$", RegexOptions.CultureInvariant);

    public static string SymbolOf(ShopSaleDocumentType type) => type == ShopSaleDocumentType.Invoice ? "FS" : "PA";

    /// <summary>Rounded to the grosz, half away from zero.</summary>
    public static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>True for a key (or line reference) this bridge stores: 1 to 50 of <c>A-Z a-z 0-9 : _ -</c>.</summary>
    public static bool IsReference(string? value) => value != null && Reference.IsMatch(value);

    /// <summary>
    /// Validates the request shape without the SDK. Returns one message per problem (prefixed with the JSON path), or
    /// the typed sale when there is none. <paramref name="today"/> is the host's calendar day.
    /// </summary>
    public static (List<string> Errors, ShopSale? Sale) Validate(ShopSaleRequest? request, DateTime today)
    {
        var errors = new List<string>();
        if (request == null)
        {
            errors.Add("body: the request is required.");
            return (errors, null);
        }

        if (!IsReference(request.ReferenceKey))
        {
            errors.Add($"referenceKey: required, 1 to {MaxReferenceLength} of A-Z a-z 0-9 : _ -.");
        }

        ShopSaleDocumentType? type = request.DocumentType?.Trim().ToUpperInvariant() switch
        {
            "FS" => ShopSaleDocumentType.Invoice,
            "PA" => ShopSaleDocumentType.Receipt,
            _ => null,
        };
        if (type == null)
        {
            errors.Add("documentType: required, FS or PA.");
        }
        else if (type == ShopSaleDocumentType.Invoice && request.CustomerId is not > 0)
        {
            errors.Add("customerId: required for FS (a Nexo contractor id).");
        }
        else if (type == ShopSaleDocumentType.Receipt && request.CustomerId != null)
        {
            errors.Add("customerId: not allowed for PA (a receipt has no buyer).");
        }

        if (string.IsNullOrWhiteSpace(request.WarehouseSymbol))
        {
            errors.Add("warehouseSymbol: required.");
        }

        DateTime saleDate = default;
        if (!StockAtDate.TryParseDay(request.SaleDate, out saleDate))
        {
            errors.Add($"saleDate: required, {StockAtDate.DateFormat}.");
        }
        else if (saleDate > today.Date)
        {
            errors.Add($"saleDate: {saleDate:yyyy-MM-dd} is after today ({today:yyyy-MM-dd}).");
        }

        if (request.IssueDate is { ValueKind: not System.Text.Json.JsonValueKind.Null })
        {
            errors.Add("issueDate: not accepted; the issue date is the day the document is saved.");
        }

        if (request.InvoiceForm != null)
        {
            if (type == ShopSaleDocumentType.Receipt)
            {
                errors.Add($"{InvoiceForm.Field}: not allowed for PA (only an invoice has a form).");
            }
            else if (InvoiceForm.CheckRequest(request.InvoiceForm) is string formError)
            {
                errors.Add(formError + ".");
            }
        }

        if (request.ExternalNumber is { Length: > MaxExternalNumberLength })
        {
            errors.Add($"externalNumber: at most {MaxExternalNumberLength} characters.");
        }

        if (request.Notes is { Length: > MaxNotesLength })
        {
            errors.Add($"notes: at most {MaxNotesLength} characters.");
        }

        var lines = ValidateItems(request.Items, errors);
        var payment = ValidatePayment(request.Payment, errors, saleDate);

        if (errors.Count > 0)
        {
            return (errors, null);
        }

        return (errors, new ShopSale(
            request.ReferenceKey!,
            type!.Value,
            type == ShopSaleDocumentType.Invoice ? request.CustomerId : null,
            request.WarehouseSymbol!.Trim(),
            saleDate,
            lines,
            payment!,
            request.InvoiceForm?.Trim(),
            string.IsNullOrEmpty(request.ExternalNumber) ? null : request.ExternalNumber,
            string.IsNullOrEmpty(request.Notes) ? null : request.Notes));
    }

    private static List<ShopSaleLine> ValidateItems(List<ShopSaleItemRequest>? items, List<string> errors)
    {
        var lines = new List<ShopSaleLine>();
        if (items == null || items.Count == 0)
        {
            errors.Add("items: at least one item is required.");
            return lines;
        }

        if (items.Count > MaxItems)
        {
            errors.Add($"items: at most {MaxItems} items per request, got {items.Count}.");
            return lines;
        }

        var itemRefs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item == null)
            {
                errors.Add($"items[{i}]: the item is empty.");
                continue;
            }

            var valid = true;
            if (item.ProductId is not > 0)
            {
                errors.Add($"items[{i}].productId: required (a Nexo product id).");
                valid = false;
            }

            if (!TryParseDecimal(item.Quantity, QuantityText, out var quantity) || quantity <= 0)
            {
                errors.Add($"items[{i}].quantity: a decimal string greater than 0 with at most 4 decimal places, such as \"2\" or \"1.5\".");
                valid = false;
            }

            if (!TryParseDecimal(item.PriceGross, PriceText, out var price))
            {
                errors.Add($"items[{i}].priceGross: a decimal string of 0 or more with at most 2 decimal places, such as \"12.30\".");
                valid = false;
            }

            if (item.ItemRef != null)
            {
                if (!IsReference(item.ItemRef))
                {
                    errors.Add($"items[{i}].itemRef: 1 to {MaxReferenceLength} of A-Z a-z 0-9 : _ -.");
                    valid = false;
                }
                else if (!itemRefs.Add(item.ItemRef))
                {
                    errors.Add($"items[{i}].itemRef: {item.ItemRef} is already on another item.");
                    valid = false;
                }
            }

            if (valid)
            {
                lines.Add(new ShopSaleLine(i + 1, item.ProductId!.Value, quantity, price, item.ItemRef));
            }
        }

        return lines;
    }

    private static ShopSalePayment? ValidatePayment(ShopSalePaymentRequest? payment, List<string> errors, DateTime saleDate)
    {
        if (payment == null)
        {
            errors.Add("payment: required (methodId and status).");
            return null;
        }

        var valid = true;
        if (payment.MethodId is not > 0)
        {
            errors.Add("payment.methodId: required (a Nexo payment form id).");
            valid = false;
        }

        var status = payment.Status?.Trim().ToLowerInvariant();
        if (status != Paid && status != Due)
        {
            errors.Add($"payment.status: required, {Paid} or {Due}.");
            return null;
        }

        DateTime? dueDate = null;
        if (status == Paid && payment.DueDate != null)
        {
            errors.Add("payment.dueDate: not allowed for a paid sale.");
            valid = false;
        }
        else if (status == Due)
        {
            if (!StockAtDate.TryParseDay(payment.DueDate, out var parsed))
            {
                errors.Add($"payment.dueDate: required for a due sale, {StockAtDate.DateFormat}.");
                valid = false;
            }
            else if (saleDate != default && parsed < saleDate)
            {
                errors.Add($"payment.dueDate: {parsed:yyyy-MM-dd} is before the sale date ({saleDate:yyyy-MM-dd}).");
                valid = false;
            }
            else
            {
                dueDate = parsed;
            }
        }

        return valid ? new ShopSalePayment(payment.MethodId!.Value, status == Paid, dueDate) : null;
    }

    private static bool TryParseDecimal(string? text, Regex shape, out decimal value)
    {
        value = 0;
        return text != null && shape.IsMatch(text)
            && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// The decision on the documents that already carry the key. One document with exactly this key (the database
    /// compares keys without case), the same type and the same buyer is a replay; a PA request names no buyer, so the PA
    /// must have none either. Anything else is a conflict.
    /// </summary>
    public static ShopSaleDecision Decide(IReadOnlyList<ShopSaleExistingDocumentDto> existing, ShopSale sale)
    {
        if (existing.Count == 0)
        {
            return ShopSaleDecision.Create;
        }

        if (existing.Count > 1)
        {
            return ShopSaleDecision.Conflict;
        }

        var document = existing[0];
        var sameKey = string.Equals(document.ReferenceKey, sale.ReferenceKey, StringComparison.Ordinal);
        var sameType = string.Equals(document.Symbol?.Trim(), sale.Symbol, StringComparison.OrdinalIgnoreCase);
        return sameKey && sameType && document.CustomerId == sale.CustomerId
            ? ShopSaleDecision.Replay
            : ShopSaleDecision.Conflict;
    }

    /// <summary>
    /// The lines Nexo priced differently from the request after <c>Przelicz()</c>: the unit gross price after discount
    /// (<c>Cena.BruttoPoRabacie</c>) and the line gross value after discount (<c>Wartosc.BruttoPoRabacie</c>), each to the
    /// grosz. A customer discount, a promotion or a fixed price list price shows here.
    /// </summary>
    public static List<string> PriceMismatches(IEnumerable<(ShopSaleLine Line, decimal UnitGross, decimal ValueGross)> priced)
    {
        var reasons = new List<string>();
        foreach (var (line, unitGross, valueGross) in priced)
        {
            if (Money(unitGross) != line.PriceGross || Money(valueGross) != line.ValueGross)
            {
                reasons.Add($"items[{line.Lp - 1}]: Nexo priced the line at {Format(unitGross)} gross ({Format(valueGross)} for the line), " +
                            $"the request at {Format(line.PriceGross)} ({Format(line.ValueGross)}); a discount, a promotion or a fixed price list price changes it.");
            }
        }

        return reasons;
    }

    /// <summary>The document totals that differ from what the shop charged: gross after discount and the amount to pay.</summary>
    public static List<string> TotalMismatches(decimal requestedTotal, decimal documentGross, decimal amountToPay)
    {
        var reasons = new List<string>();
        if (Money(documentGross) != Money(requestedTotal))
        {
            reasons.Add($"total: Nexo totals the document at {Format(documentGross)} gross, the request at {Format(requestedTotal)}.");
        }

        if (Money(amountToPay) != Money(requestedTotal))
        {
            reasons.Add($"total: Nexo asks {Format(amountToPay)} to pay, the request {Format(requestedTotal)}.");
        }

        return reasons;
    }

    /// <summary>The quantity of each stock product the sale takes, summed over its lines; service products are left out.</summary>
    public static Dictionary<int, decimal> GoodsDemand(IEnumerable<ShopSaleLine> lines, IReadOnlySet<int> serviceProductIds) =>
        lines.Where(line => !serviceProductIds.Contains(line.ProductId))
            .GroupBy(line => line.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity));

    /// <summary>
    /// The products whose demand is above their free stock (<c>IMagazynier.IloscWolna</c>), in the wording of the existing
    /// stock pre-check. A product missing from <paramref name="free"/> counts as 0.
    /// </summary>
    public static List<string> StockShortages(
        IReadOnlyDictionary<int, decimal> demand,
        IReadOnlyDictionary<int, decimal> free,
        IReadOnlyDictionary<int, string> symbols)
    {
        var reasons = new List<string>();
        foreach (var (productId, requested) in demand.OrderBy(entry => entry.Key))
        {
            var available = free.TryGetValue(productId, out var quantity) ? quantity : 0m;
            if (requested > available)
            {
                var label = symbols.TryGetValue(productId, out var symbol) ? symbol : productId.ToString(CultureInfo.InvariantCulture);
                reasons.Add($"Insufficient stock for '{label}': requested {Format(requested)}, available {Format(available)}.");
            }
        }

        return reasons;
    }

    /// <summary>
    /// A payment form that does not fit the status: a <c>paid</c> sale needs an immediate form, a <c>due</c> sale a
    /// deferred one (<c>TypPlatnosci.Odroczony</c>). Null when they fit.
    /// </summary>
    public static string? PaymentKindMismatch(ShopSalePayment payment, bool deferredForm) =>
        payment.Paid == deferredForm
            ? $"payment.methodId: payment form {payment.MethodId} is {(deferredForm ? "deferred" : "immediate")}, " +
              $"the status asks for {(payment.Paid ? "an immediate (paid)" : "a deferred (due)")} payment."
            : null;

    /// <summary>
    /// The payments on the document before the save must be exactly one, of the requested form, for the whole amount
    /// (to the grosz), and a deferred one due on the requested day. A default payment Nexo put there from the buyer's card
    /// shows here as a second payment.
    /// </summary>
    public static List<string> PaymentMismatches(
        IReadOnlyList<(int? MethodId, decimal Amount, DateTime? DueDate)> payments, ShopSalePayment payment, decimal requestedTotal)
    {
        if (payments.Count != 1)
        {
            return new List<string>
            {
                $"payment: the document has {payments.Count} payments, expected exactly one of form {payment.MethodId}" +
                (payments.Count == 0
                    ? "."
                    : $" ({string.Join(", ", payments.Select(p => $"form {p.MethodId?.ToString(CultureInfo.InvariantCulture) ?? "none"}: {Format(p.Amount)}"))})."),
            };
        }

        var reasons = new List<string>();
        var (methodId, amount, dueDate) = payments[0];
        if (methodId != payment.MethodId)
        {
            reasons.Add($"payment: Nexo put form {methodId?.ToString(CultureInfo.InvariantCulture) ?? "none"} on the document, the request form {payment.MethodId}.");
        }

        if (Money(amount) != Money(requestedTotal))
        {
            reasons.Add($"payment: the payment is {Format(amount)}, the request total {Format(requestedTotal)}.");
        }

        if (!payment.Paid && dueDate?.Date != payment.DueDate?.Date)
        {
            reasons.Add($"payment.dueDate: Nexo set {dueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "no due date"}, " +
                        $"the request {payment.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.");
        }

        return reasons;
    }

    private static string Format(decimal value) => value.ToString("0.00##", CultureInfo.InvariantCulture);
}
