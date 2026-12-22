using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The rules of <c>PUT /api/warehouse-documents/{id}/receipt-lines</c> (<see cref="ReceiptLinesWriter"/>) that need no
/// SDK: the request, the receipt's state as read before anything is opened, the plan of the operations against its lines,
/// the receipt as Nexo holds it after the change and before the save, and what Nexo kept after the save. Any refusal saves
/// nothing.
/// </summary>
/// <remarks>
/// <para>
/// What Nexo does with a line whose delivery was already issued (SDK 63.0.0.9652, <c>InsERT.Moria.Logistyka</c> IL and
/// resources, and production): it does not recalculate the issues' cost, it refuses the edit.
/// <c>WspolneOgraniczeniaEdycjiDokumentow.BlokujPrzyjecieRozchodowane_Pozycje_Cenowe</c> blocks a price change when the
/// line's delivery is issued (<c>CzyRozchodowane(Przyjecie)</c>) and its cost is derived (<c>MetodaWyznaczaniaKosztuPozycji</c>
/// other than <c>WpisanyRecznie</c>), with "Nie można edytować, jeśli przyjęcie pozycji jest już rozchodowane."
/// (<c>NieMoznaZmienicGdyPozycjaJestRozchodowana</c>): PW MG/2026/12/39 was refused so on 18.12.2026 and changed only after
/// its issue was moved to another delivery. <c>DyspozytorPrzyjec.UsunPrzyjecia</c> refuses removing a line with issues
/// (<c>NieMoznaUsunacPrzyjeciaZRozchodami</c>). What is issued of a line is Nexo's own figure:
/// <c>IDokumentPrzyjmujacy.PodajIloscNierozchodowana</c> → <c>DyspozycjeHelper</c>: the receipts of its delivery minus
/// every quantity taken from them (issues and dispositions).
/// </para>
/// <para>
/// So the bridge refuses before Nexo: a price change on a line with anything taken from its delivery, a line removed
/// with anything taken, a quantity below what was taken. A price moves on such a line only after its issues were moved to
/// another delivery (<c>POST /api/inventory/lot-swap</c>); their cost then follows through
/// <c>POST /api/inventory/cost-correction</c>. Prices have at most 2 decimals, as Nexo stores them.
/// </para>
/// </remarks>
public static class ReceiptLinesRules
{
    /// <summary>The endpoint, as <c>GET /api/documents/capabilities</c> lists it.</summary>
    public const string Endpoint = "/api/warehouse-documents/{id}/receipt-lines";

    /// <summary>The document symbols this endpoint changes; <c>capabilities</c> → <c>receiptLineEdit</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedSymbols = new[] { "PZ" };

    /// <summary><c>op</c> values.</summary>
    public const string Change = "change";

    /// <inheritdoc cref="Change"/>
    public const string Add = "add";

    /// <inheritdoc cref="Change"/>
    public const string Remove = "remove";

    /// <summary>The operations; <c>capabilities</c> → <c>receiptLineEditOperations</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedOperations = new[] { Change, Add, Remove };

    /// <summary>The body fields; <c>capabilities</c> → <c>receiptLineEditFields</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedFields = new[] { "expectedNumber", "expectedLines", "operations", "validateOnly" };

    /// <summary>The fields of one operation.</summary>
    public static readonly IReadOnlyList<string> OperationFields = new[] { "op", "lineId", "quantity", "priceNet", "productSymbol", "productId", "unit" };

    /// <summary>The fields of one expected line.</summary>
    public static readonly IReadOnlyList<string> SnapshotFields = new[] { "lineId", "productSymbol", "quantity", "priceNet" };

    /// <summary>Most operations in one request.</summary>
    public const int MaxOperations = 200;

    /// <summary>Most expected lines in one request.</summary>
    public const int MaxExpectedLines = 1000;

    /// <summary>Longest <c>expectedNumber</c> (<c>Sygnatura.PelnaSygnatura</c> is nvarchar(64)).</summary>
    public const int MaxNumberLength = 64;

    /// <summary>Longest product symbol or unit accepted.</summary>
    public const int MaxSymbolLength = 100;

    /// <summary>Decimals of a net unit price: Nexo keeps 2 on warehouse documents in PLN.</summary>
    public const int PriceDecimals = 2;

    /// <summary>Decimals of a quantity accepted; Nexo refuses more than the unit allows.</summary>
    public const int QuantityDecimals = 4;

    /// <summary>
    /// How far a line's net value may lie from quantity × price: half a grosz, Nexo's rounding to the currency's 2 decimals.
    /// </summary>
    public const decimal RoundingTolerance = 0.005m;

    /// <summary>The only currency handled (prices and values compared as PLN).</summary>
    public const string Currency = "PLN";

    /// <summary>How a linked document bears on the receipt's lines.</summary>
    public enum LinkKind
    {
        /// <summary>A purchase invoice or its correction, in any relation: the receipt is changed through it.</summary>
        Invoice,

        /// <summary>Line realization either way (e.g. a supplier order, ZD): its quantities would no longer match.</summary>
        Realization,

        /// <summary>An automatic document (an FZ's automatic PZ, or the trade document of one).</summary>
        Automatic,

        /// <summary>The receipt adds cost to another document's line.</summary>
        CostLine,

        /// <summary>Anything else: an association ("Dokumenty skojarzone"), a related or warehouse document. Listed, not refused.</summary>
        Other,
    }

    /// <summary>A document linked with the receipt; <paramref name="Visible"/>: in a branch the API key may see.</summary>
    public sealed record Linked(int Id, string? Symbol, string? Number, string Relation, LinkKind Kind, bool Visible = true);

    /// <summary>
    /// The receipt as read before anything is opened. <paramref name="Links"/>: null when they could not be read (refused).
    /// <paramref name="Payments"/>, <paramref name="Settlements"/>: null when unreadable (refused).
    /// </summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        bool Canceled,
        string? Currency,
        bool GrossCalculation,
        byte? BookingStatus,
        bool BookingLocked,
        IReadOnlyList<Linked> Corrections,
        IReadOnlyList<Linked>? Links,
        int? Payments,
        int? Settlements);

    /// <summary>
    /// One line as read before the change. <paramref name="BaseQuantity"/>: its quantity in the card's base unit
    /// (<c>IloscWJednostceBazowej</c>). <paramref name="Taken"/>: what was taken from its delivery (issues and
    /// dispositions), in the base unit, the larger of Nexo's own figure and the SQL sum; null when unreadable (an operation
    /// on the line is refused). <paramref name="Issues"/>: issues (with a <c>Wydanie</c>) from its delivery, for the
    /// response. <paramref name="RealizationLinks"/>: line realization records either way.
    /// </summary>
    public sealed record LineFacts(
        int Id,
        int Position,
        int? ProductId,
        string? Symbol,
        decimal Quantity,
        decimal BaseQuantity,
        string? Unit,
        string? Vat,
        decimal PriceNet,
        decimal DiscountPercent,
        decimal DiscountValue,
        decimal ValueNet,
        decimal ValueGross,
        decimal? Taken,
        int Issues,
        int RealizationLinks)
    {
        /// <summary>What the line's own receipts brought into stock (returns aside), base unit; 0 when not in stock.</summary>
        public decimal Received { get; init; }
    }

    /// <summary>
    /// One line as Nexo holds it after the change (on its copy, <paramref name="Id"/> null for a new line) or after the
    /// save (read back).
    /// </summary>
    public sealed record LineState(int? Id, string? Symbol, decimal Quantity, string? Unit, string? Vat, decimal PriceNet, decimal ValueNet, decimal ValueGross);

    /// <summary>The receipt's header fields that must not move with its lines.</summary>
    public sealed record HeaderState(string? Number, DateTime? IssueDate, DateTime? EntryDate, string? Warehouse, int? StatusId, int? SupplierId, string? Currency);

    /// <summary>A planned change of a line: its quantity and net price after it (either may be the current one).</summary>
    public sealed record PlannedChange(int LineId, decimal Quantity, decimal PriceNet, bool QuantityChanges, bool PriceChanges);

    /// <summary>
    /// A planned new line; <paramref name="Index"/>: the operation's index in the request. Once the product is found,
    /// <paramref name="ProductSymbol"/> and <paramref name="Unit"/> are the card's symbol and the unit symbol the line takes.
    /// </summary>
    public sealed record PlannedAdd(int Index, int? ProductId, string? ProductSymbol, decimal Quantity, decimal PriceNet, string? Unit);

    /// <summary>The operations as a plan against the receipt's current lines.</summary>
    public sealed record Plan(IReadOnlyList<PlannedChange> Changes, IReadOnlyList<int> Removed, IReadOnlyList<PlannedAdd> Adds)
    {
        /// <summary>Line ids the plan touches.</summary>
        public IEnumerable<int> TouchedLines => Changes.Select(c => c.LineId).Concat(Removed);
    }

    /// <summary>
    /// The product of a new line, as Nexo's card holds it; <paramref name="Unit"/>: the unit the line takes, null when the
    /// card lacks the one requested; <paramref name="Units"/>: the card's units, for the message.
    /// </summary>
    public sealed record ProductFacts(int Id, string? Symbol, bool KeepsStock, bool InRecycleBin, string? Unit, IReadOnlyList<string> Units);

    /// <summary>
    /// One product whose stock the change takes out (lines lowered or removed, less lines of it added), in the base unit,
    /// against its free quantity on the receipt's day and now and its quantity reservations now.
    /// </summary>
    public sealed record StockNeed(string? Symbol, decimal TakenOut, decimal? FreeOnDay, decimal? FreeNow, decimal? ReservedNow);

    /// <summary>Refusals of the request itself, before anything is read.</summary>
    public static List<string> CheckRequest(ReceiptLinesRequest request)
    {
        var errors = new List<string>();
        errors.AddRange(Unknown(request.UnknownFields, string.Empty, SupportedFields));

        if (request.ExpectedNumber is { } number)
        {
            if (string.IsNullOrWhiteSpace(number))
            {
                errors.Add("expectedNumber: must not be blank.");
            }
            else if (number.Length > MaxNumberLength)
            {
                errors.Add($"expectedNumber: at most {MaxNumberLength} characters.");
            }
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedNumber: required to save (the receipt's current full number); optional with validateOnly.");
        }

        if (request.ExpectedLines is { } expected)
        {
            errors.AddRange(CheckSnapshot(expected));
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedLines: required to save (every line of the receipt now: lineId, productSymbol, quantity, priceNet; " +
                       "a validateOnly response lists them); optional with validateOnly.");
        }

        var operations = request.Operations;
        if (operations == null || operations.Count == 0)
        {
            errors.Add($"operations: required, 1 to {MaxOperations} (op: {string.Join(", ", SupportedOperations)}).");
            return errors;
        }

        if (operations.Count > MaxOperations)
        {
            errors.Add($"operations: at most {MaxOperations}.");
            return errors;
        }

        var named = new Dictionary<int, int>();
        for (var i = 0; i < operations.Count; i++)
        {
            var operation = operations[i];
            var at = $"operations[{i}]";
            if (operation == null)
            {
                errors.Add($"{at}: must be an object.");
                continue;
            }

            errors.AddRange(Unknown(operation.UnknownFields, at + ".", OperationFields));
            switch (OpOf(operation))
            {
                case Change:
                    errors.AddRange(CheckLineId(operation, at));
                    Refuse(errors, at, operation.ProductSymbol != null, "productSymbol",
                        "a line's product is not changed here (POST /api/warehouse-documents/{id}/line-product moves a line to another card)");
                    Refuse(errors, at, operation.ProductId != null, "productId",
                        "a line's product is not changed here (POST /api/warehouse-documents/{id}/line-product moves a line to another card)");
                    Refuse(errors, at, operation.Unit != null, "unit", "a line's unit is not changed; remove the line and add it in the other unit");
                    if (operation.Quantity == null && operation.PriceNet == null)
                    {
                        errors.Add($"{at}: change needs quantity, priceNet or both.");
                    }

                    errors.AddRange(CheckQuantity(operation.Quantity, at, required: false));
                    errors.AddRange(CheckPrice(operation.PriceNet, at, required: false));
                    break;
                case Add:
                    Refuse(errors, at, operation.LineId != null, "lineId", "a new line has no id yet");
                    if ((operation.ProductId == null) == string.IsNullOrWhiteSpace(operation.ProductSymbol))
                    {
                        errors.Add($"{at}.productSymbol: add needs exactly one of productSymbol and productId.");
                    }
                    else if (operation.ProductId is <= 0)
                    {
                        errors.Add($"{at}.productId: must be a product id (above 0).");
                    }
                    else if (operation.ProductSymbol is { Length: > MaxSymbolLength })
                    {
                        errors.Add($"{at}.productSymbol: at most {MaxSymbolLength} characters.");
                    }

                    if (operation.Unit != null && (string.IsNullOrWhiteSpace(operation.Unit) || operation.Unit.Length > MaxSymbolLength))
                    {
                        errors.Add($"{at}.unit: a unit symbol or name of the product's card, 1 to {MaxSymbolLength} characters; leave it out for the base unit.");
                    }

                    errors.AddRange(CheckQuantity(operation.Quantity, at, required: true));
                    errors.AddRange(CheckPrice(operation.PriceNet, at, required: true));
                    break;
                case Remove:
                    errors.AddRange(CheckLineId(operation, at));
                    Refuse(errors, at, operation.Quantity != null, "quantity", "remove takes the whole line");
                    Refuse(errors, at, operation.PriceNet != null, "priceNet", "remove takes the whole line");
                    Refuse(errors, at, operation.ProductSymbol != null, "productSymbol", "remove names the line by lineId only");
                    Refuse(errors, at, operation.ProductId != null, "productId", "remove names the line by lineId only");
                    Refuse(errors, at, operation.Unit != null, "unit", "remove names the line by lineId only");
                    break;
                default:
                    errors.Add($"{at}.op: {(operation.Op == null ? "required" : $"\"{operation.Op}\" is not an operation")}; " +
                               $"one of {string.Join(", ", SupportedOperations)}.");
                    continue;
            }

            if (operation.LineId is int lineId && OpOf(operation) != Add)
            {
                if (named.TryGetValue(lineId, out var first))
                {
                    errors.Add($"{at}.lineId: line {lineId} is already named by operations[{first}]; one operation per line.");
                }
                else
                {
                    named[lineId] = i;
                }
            }
        }

        return errors;
    }

    /// <summary>The operation's <c>op</c>, trimmed and lower case; null when missing.</summary>
    public static string? OpOf(ReceiptLineOperation operation) =>
        string.IsNullOrWhiteSpace(operation.Op) ? null : operation.Op.Trim().ToLowerInvariant();

    /// <summary>
    /// Null for an external receipt (PZ); else the refusal, with the way that kind of document is changed.
    /// </summary>
    public static string? DocumentTypeRefusal(int id, string? symbol) => symbol switch
    {
        "PZ" => null,
        "PW" => $"Document {id} is a PW; the net price or value of one PW line is changed by POST /api/warehouse-documents/{id}/line-price.",
        "FZ" => $"Document {id} is an FZ; a purchase invoice is corrected by a KFZ (POST /api/documents/purchase-invoice-correction).",
        "KPZ" => $"Document {id} is a KPZ; a correction is not edited here.",
        _ => $"Document {id} is {(string.IsNullOrWhiteSpace(symbol) ? "of an unknown type" : symbol)}; only an external receipt (PZ) is changed here.",
    };

    /// <summary>"PZ MG/2026/09/82 (114778)".</summary>
    public static string Name(int id, string? number) => $"{number ?? "PZ"} ({id})";

    /// <summary>Two full numbers compare equal ignoring letter case and every whitespace ("PZ MG/2026/9/82" ≠ "PZ MG/2026/09/82").</summary>
    public static bool SameNumber(string? left, string? right) =>
        left != null && right != null
        && string.Equals(Regex.Replace(left, @"\s+", string.Empty), Regex.Replace(right, @"\s+", string.Empty),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>409 when the receipt does not have the expected number; null when it does or none was stated.</summary>
    public static string? CheckExpectedNumber(string? expected, int id, string? number) =>
        expected == null || SameNumber(expected, number)
            ? null
            : $"expectedNumber: {Name(id, number)} has number {number ?? "(none)"}, the request expects {expected.Trim()}; nothing was opened.";

    /// <summary>
    /// 409 reasons when <paramref name="expected"/> is not exactly the receipt's lines now (each line once, same product,
    /// quantity and net price; none missing, none extra). Empty when none were stated.
    /// </summary>
    public static List<string> CheckExpectedLines(IReadOnlyList<ReceiptLineSnapshot>? expected, IReadOnlyList<LineFacts> lines, string name)
    {
        var errors = new List<string>();
        if (expected == null)
        {
            return errors;
        }

        var byId = lines.ToDictionary(l => l.Id);
        foreach (var line in expected.Where(e => e?.LineId != null))
        {
            if (!byId.TryGetValue(line.LineId!.Value, out var now))
            {
                errors.Add($"expectedLines: {name} has no line {line.LineId}.");
                continue;
            }

            if (!string.Equals(line.ProductSymbol?.Trim(), now.Symbol, StringComparison.Ordinal)
                || line.Quantity != now.Quantity || line.PriceNet != now.PriceNet)
            {
                errors.Add($"expectedLines: line {now.Id} is {Describe(now)}, the request expects {line.ProductSymbol} " +
                           $"{Number(line.Quantity)} x {Number(line.PriceNet)}.");
            }
        }

        var stated = expected.Where(e => e?.LineId != null).Select(e => e.LineId!.Value).ToHashSet();
        foreach (var missing in lines.Where(l => !stated.Contains(l.Id)))
        {
            errors.Add($"expectedLines: line {missing.Id} ({Describe(missing)}) is on {name} but not in the request.");
        }

        return errors;
    }

    /// <summary>The receipt's refusals before Nexo opens it: state, currency, booking, corrections, links, payments.</summary>
    public static List<string> CheckDocument(DocumentFacts document)
    {
        var name = Name(document.Id, document.Number);
        var errors = new List<string>();
        if (document.Canceled)
        {
            errors.Add($"{name} is cancelled.");
        }

        if (!string.Equals(document.Currency, Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name} is in {document.Currency ?? "an unknown currency"}; only {Currency} receipts are changed here.");
        }

        if (document.GrossCalculation)
        {
            errors.Add($"{name} is calculated from gross; only a receipt calculated from net is changed here (prices are net).");
        }

        if (document.BookingLocked)
        {
            errors.Add($"{name}'s accounting status is {document.BookingStatus} (DokumentDoKsiegowania.StatusKsiegowy: being booked, " +
                       "approved or booked); the accountant changes a booked receipt in Nexo.");
        }

        if (document.Corrections.Count > 0)
        {
            errors.Add($"{name} has a correction ({List(document.Corrections)}); its lines are the state before the KPZ, so they are " +
                       "not edited. Correct it further with a KPZ (POST /api/warehouse-documents/pz-correction) or in Nexo.");
        }

        if (document.Links == null)
        {
            errors.Add($"The documents linked with {name} could not be read, so whether an invoice realizes it cannot be checked; nothing was opened.");
        }
        else
        {
            var invoices = document.Links.Where(l => l.Kind == LinkKind.Invoice).ToList();
            if (invoices.Count > 0)
            {
                errors.Add($"{name} is linked with a purchase invoice or its correction ({List(invoices)}); an invoiced PZ is changed " +
                           "through its invoice (Nexo: \"Nie można edytować dokumentu magazynowego powiązanego z dokumentem handlowym\"): " +
                           "a KFZ (POST /api/documents/purchase-invoice-correction).");
            }

            var blocking = document.Links.Where(l => l.Kind is LinkKind.Realization or LinkKind.Automatic or LinkKind.CostLine).ToList();
            if (blocking.Count > 0)
            {
                errors.Add($"{name} realizes or is realized by, is automatic with, or adds cost to other documents ({List(blocking)}); " +
                           "their quantities and values would no longer match its lines. Change it in Nexo.");
            }
        }

        if (document.Payments == null || document.Settlements == null)
        {
            errors.Add($"The payments and settlements of {name} could not be read; nothing was opened.");
        }
        else if (document.Payments > 0 || document.Settlements > 0)
        {
            errors.Add($"{name} has {document.Payments} payment(s) and {document.Settlements} settlement(s); a receipt that is paid " +
                       "or settled is changed through its invoice or in Nexo, not here.");
        }

        return errors;
    }

    /// <summary>
    /// The operations as a plan against the receipt's lines, with every refusal: a line that is not there, a discount on a
    /// changed price, a change that changes nothing, a quantity below what was taken from the line's delivery, a price change
    /// or removal of a line something was taken from (Nexo refuses both; the issues would keep their cost), a line whose
    /// taken quantity could not be read, a line in a realization, and a receipt left without lines.
    /// </summary>
    public static (Plan Plan, List<string> Errors) MakePlan(IReadOnlyList<ReceiptLineOperation> operations, IReadOnlyList<LineFacts> lines, string name)
    {
        var errors = new List<string>();
        var changes = new List<PlannedChange>();
        var removed = new List<int>();
        var adds = new List<PlannedAdd>();
        var byId = lines.ToDictionary(l => l.Id);
        for (var i = 0; i < operations.Count; i++)
        {
            var operation = operations[i];
            var at = $"operations[{i}]";
            var op = OpOf(operation);
            if (op == Add)
            {
                adds.Add(new PlannedAdd(i, operation.ProductId, operation.ProductSymbol?.Trim(), operation.Quantity!.Value,
                    operation.PriceNet!.Value, string.IsNullOrWhiteSpace(operation.Unit) ? null : operation.Unit.Trim()));
                continue;
            }

            if (operation.LineId is not int lineId || !byId.TryGetValue(lineId, out var line))
            {
                errors.Add($"{at}.lineId: {name} has no line {operation.LineId}.");
                continue;
            }

            var lineName = $"line {line.Id} ({line.Symbol ?? "no product"}, {Number(line.Quantity)} {line.Unit} x {Number(line.PriceNet)})";
            if (line.RealizationLinks > 0)
            {
                errors.Add($"{at}: {lineName} realizes or is realized by another document's line ({line.RealizationLinks} record(s)); " +
                           "its quantity and price are changed in Nexo.");
                continue;
            }

            if (line.Taken is not decimal taken)
            {
                errors.Add($"{at}: what was taken from the delivery of {lineName} could not be read; nothing was saved.");
                continue;
            }

            if (op == Remove)
            {
                if (taken > 0m)
                {
                    errors.Add($"{at}: {lineName} cannot be removed: {Number(taken)} of it was already taken from its delivery " +
                               $"({line.Issues} issue(s) listed under linesBefore[].issues). Nexo refuses it too (\"Nie można usunąć " +
                               "przyjęcia z rozchodami\"). Move the issues to another delivery first (POST /api/inventory/lot-swap).");
                    continue;
                }

                removed.Add(line.Id);
                continue;
            }

            var quantity = operation.Quantity ?? line.Quantity;
            var price = operation.PriceNet ?? line.PriceNet;
            var quantityChanges = quantity != line.Quantity;
            var priceChanges = price != line.PriceNet;
            if (!quantityChanges && !priceChanges)
            {
                errors.Add($"{at}: {lineName} already has quantity {Number(quantity)} and price {Number(price)}; nothing would change.");
                continue;
            }

            var refused = false;
            if (priceChanges && (line.DiscountPercent != 0m || line.DiscountValue != 0m))
            {
                errors.Add($"{at}: {lineName} has a discount ({Number(line.DiscountPercent)}%, {Number(line.DiscountValue)}); only the price " +
                           "of an undiscounted line is changed.");
                refused = true;
            }

            if (priceChanges && taken > 0m)
            {
                errors.Add($"{at}: the price of {lineName} cannot change: {Number(taken)} of it was already taken from its delivery " +
                           $"({line.Issues} issue(s) listed under linesBefore[].issues). Nexo refuses a price change on a delivery that was " +
                           "issued (\"Nie można edytować, jeśli przyjęcie pozycji jest już rozchodowane.\") and does not recalculate the " +
                           "issues' cost. Move the issues to another delivery (POST /api/inventory/lot-swap, e.g. onto a new PZ dated on " +
                           "or before them), change the price, then run POST /api/inventory/cost-correction over the issue days.");
                refused = true;
            }

            if (quantityChanges && BaseQuantity(line, quantity) is var newBase && newBase < taken)
            {
                errors.Add($"{at}: {lineName} cannot go down to {Number(quantity)}{BaseNote(line, newBase)}: {Number(taken)} of it " +
                           "was already taken from its delivery (issues and dispositions, in the base unit). Move the issues to another " +
                           "delivery first (POST /api/inventory/lot-swap).");
                refused = true;
            }

            if (!refused)
            {
                changes.Add(new PlannedChange(line.Id, quantity, price, quantityChanges, priceChanges));
            }
        }

        if (errors.Count == 0 && removed.Count == lines.Count && adds.Count == 0)
        {
            errors.Add($"The operations would leave {name} without lines; a receipt is deleted, not emptied.");
        }

        return (new Plan(changes, removed, adds), errors);
    }

    /// <summary>Refusals of a new line's product: not found, a product without stock (a service), a unit the card lacks.</summary>
    public static List<string> CheckProduct(PlannedAdd add, ProductFacts? product)
    {
        var at = $"operations[{add.Index}]";
        var named = add.ProductSymbol ?? add.ProductId?.ToString(CultureInfo.InvariantCulture) ?? "?";
        if (product == null)
        {
            return new List<string> { $"{at}: product {named} not found." };
        }

        var errors = new List<string>();
        if (product.InRecycleBin)
        {
            errors.Add($"{at}: {product.Symbol} is in Nexo's recycle bin.");
        }

        if (!product.KeepsStock)
        {
            errors.Add($"{at}: {product.Symbol} keeps no stock (a service); a PZ receives goods.");
        }

        if (product.Unit == null)
        {
            errors.Add($"{at}.unit: {product.Symbol} has no unit '{add.Unit}' (its units: {string.Join(", ", product.Units)}).");
        }

        return errors;
    }

    /// <summary>
    /// What Nexo holds after the change, before the save, against the plan: every untouched line exactly as it was, each
    /// changed line with the planned quantity and price and a value Nexo computed from them, each removed line gone, one new
    /// line per add with its product, quantity, unit and price, and nothing else. <paramref name="after"/> lists the lines
    /// on Nexo's copy, new ones (no id yet) in the order they were added.
    /// </summary>
    public static List<string> CheckResult(Plan plan, IReadOnlyList<LineFacts> before, IReadOnlyList<LineState> after)
    {
        var errors = new List<string>();
        var afterById = after.Where(l => l.Id is > 0).ToDictionary(l => l.Id!.Value);
        var changes = plan.Changes.ToDictionary(c => c.LineId);
        foreach (var line in before)
        {
            afterById.TryGetValue(line.Id, out var now);
            if (plan.Removed.Contains(line.Id))
            {
                if (now != null)
                {
                    errors.Add($"Line {line.Id} ({line.Symbol}) is still on the receipt after its removal.");
                }

                continue;
            }

            if (now == null)
            {
                errors.Add($"Line {line.Id} ({line.Symbol}) would disappear.");
                continue;
            }

            if (changes.TryGetValue(line.Id, out var change))
            {
                if (now.Symbol != line.Symbol || now.Unit != line.Unit || now.Vat != line.Vat)
                {
                    errors.Add($"Line {line.Id} would change more than its quantity and price: {Describe(line)} -> {Describe(now)}.");
                }

                if (now.Quantity != change.Quantity)
                {
                    errors.Add($"Nexo set the quantity of line {line.Id} to {Number(now.Quantity)}, not {Number(change.Quantity)}.");
                }

                if (now.PriceNet != change.PriceNet)
                {
                    errors.Add($"Nexo set the net price of line {line.Id} to {Number(now.PriceNet)}, not {Number(change.PriceNet)}.");
                }

                errors.AddRange(ValueErrors(now, $"line {line.Id}"));
                continue;
            }

            if (now != StateOf(line))
            {
                errors.Add($"Line {line.Id} would change: {Describe(line)} -> {Describe(now)}.");
            }
        }

        var beforeIds = before.Select(l => l.Id).ToHashSet();
        var unknown = after.Where(l => l.Id is > 0 && !beforeIds.Contains(l.Id.Value)).ToList();
        foreach (var line in unknown)
        {
            errors.Add($"A line that was not on the receipt appeared: {Describe(line)}.");
        }

        var added = after.Where(l => l.Id is null or <= 0).ToList();
        if (added.Count != plan.Adds.Count)
        {
            errors.Add($"Expected {plan.Adds.Count} new line(s), Nexo holds {added.Count}: {string.Join("; ", added.Select(Describe))}.");
            return errors;
        }

        for (var i = 0; i < added.Count; i++)
        {
            var planned = plan.Adds[i];
            var line = added[i];
            var at = $"operations[{planned.Index}]";
            if (planned.ProductSymbol != null && !string.Equals(line.Symbol, planned.ProductSymbol, StringComparison.Ordinal))
            {
                errors.Add($"{at}: the new line holds {line.Symbol ?? "no product"}, not {planned.ProductSymbol}.");
            }

            if (planned.Unit != null && !string.Equals(line.Unit, planned.Unit, StringComparison.Ordinal))
            {
                errors.Add($"{at}: the new line is in {line.Unit ?? "no unit"}, not {planned.Unit}.");
            }

            if (line.Quantity != planned.Quantity)
            {
                errors.Add($"{at}: Nexo set the new line's quantity to {Number(line.Quantity)}, not {Number(planned.Quantity)}.");
            }

            if (line.PriceNet != planned.PriceNet)
            {
                errors.Add($"{at}: Nexo set the new line's net price to {Number(line.PriceNet)}, not {Number(planned.PriceNet)}.");
            }

            errors.AddRange(ValueErrors(line, $"{at}: the new line"));
        }

        return errors;
    }

    /// <summary>The header fields that would change with the lines; none may.</summary>
    public static List<string> HeaderErrors(HeaderState before, HeaderState after)
    {
        var errors = new List<string>();
        Compare(errors, "number", before.Number, after.Number);
        Compare(errors, "issue date", before.IssueDate, after.IssueDate);
        Compare(errors, "entry date", before.EntryDate, after.EntryDate);
        Compare(errors, "warehouse", before.Warehouse, after.Warehouse);
        Compare(errors, "status", before.StatusId, after.StatusId);
        Compare(errors, "supplier", before.SupplierId, after.SupplierId);
        Compare(errors, "currency", before.Currency, after.Currency);
        return errors;
    }

    /// <summary>The receipt's net total must be the sum of its lines' net values (Nexo's own summary, <c>Podsumuj</c>).</summary>
    public static string? TotalError(decimal netTotal, IReadOnlyList<LineState> lines)
    {
        var sum = lines.Sum(l => l.ValueNet);
        return netTotal == sum
            ? null
            : $"The receipt's net total would be {Number(netTotal)}, its lines add up to {Number(sum)}.";
    }

    /// <summary>
    /// Products the change takes out of stock beyond what is free: on the receipt's day (<c>IloscWolna</c> at its end) and
    /// now, and now beyond the quantity reservations (<c>IloscZarezerwowanaIlosciowo</c>), which <c>IloscWolna</c> does not
    /// subtract. A figure that could not be read refuses.
    /// </summary>
    public static List<string> CheckStock(IEnumerable<StockNeed> needs, DateTime? day)
    {
        var errors = new List<string>();
        foreach (var need in needs.Where(n => n.TakenOut > 0m))
        {
            var product = need.Symbol ?? "a product";
            if (need.FreeOnDay is not decimal onDay || need.FreeNow is not decimal now || need.ReservedNow is not decimal reserved)
            {
                errors.Add($"{product}: the change takes {Number(need.TakenOut)} out of stock, but its free quantity could not be read; nothing was saved.");
                continue;
            }

            var free = Math.Min(onDay, now);
            if (need.TakenOut > free)
            {
                errors.Add($"{product}: the change takes {Number(need.TakenOut)} out of stock, but only {Number(free)} is free " +
                           $"(on {Day(day)} {Number(onDay)}, now {Number(now)}); issues not taken from this receipt would lose their stock.");
            }
            else if (now - need.TakenOut < reserved)
            {
                errors.Add($"{product}: the change takes {Number(need.TakenOut)} out of stock and leaves {Number(now - need.TakenOut)} " +
                           $"free now for {Number(reserved)} reserved by quantity; the reservation would lose its stock.");
            }
        }

        return errors;
    }

    /// <summary>
    /// What Nexo saved against what was checked before the save (<paramref name="planned"/>, the lines on its copy): the same
    /// lines by id, the new ones (ids Nexo gave them now) with the planned product, quantity, unit, price and values, the
    /// same totals.
    /// </summary>
    public static List<string> CheckSaved(
        IReadOnlyList<LineState> planned, decimal plannedNet, decimal plannedGross,
        IReadOnlyList<LineState> saved, decimal savedNet, decimal savedGross, IReadOnlyCollection<int> idsBefore)
    {
        var errors = new List<string>();
        var savedById = saved.Where(l => l.Id != null).ToDictionary(l => l.Id!.Value);
        foreach (var line in planned.Where(l => l.Id is > 0))
        {
            if (!savedById.TryGetValue(line.Id!.Value, out var now))
            {
                errors.Add($"Line {line.Id} ({line.Symbol}) was checked but is not on the saved receipt.");
            }
            else if (now != line)
            {
                errors.Add($"Line {line.Id} was checked as {Describe(line)}, Nexo saved {Describe(now)}.");
            }
        }

        var plannedIds = planned.Where(l => l.Id is > 0).Select(l => l.Id!.Value).ToHashSet();
        var newSaved = saved.Where(l => l.Id is int id && !plannedIds.Contains(id)).ToList();
        foreach (var gone in saved.Where(l => l.Id is int id && idsBefore.Contains(id) && !plannedIds.Contains(id)))
        {
            errors.Add($"Line {gone.Id} ({Describe(gone)}) was to be removed but is on the saved receipt.");
        }

        var newPlanned = planned.Where(l => l.Id is null or <= 0).Select(l => l with { Id = null }).ToList();
        var newKept = newSaved.Where(l => !idsBefore.Contains(l.Id!.Value)).Select(l => l with { Id = null }).ToList();
        foreach (var line in newPlanned)
        {
            var index = newKept.IndexOf(line);
            if (index < 0)
            {
                errors.Add($"The new line {Describe(line)} is not on the saved receipt as checked.");
            }
            else
            {
                newKept.RemoveAt(index);
            }
        }

        foreach (var extra in newKept)
        {
            errors.Add($"A line that was not checked is on the saved receipt: {Describe(extra)}.");
        }

        if (savedNet != plannedNet || savedGross != plannedGross)
        {
            errors.Add($"Totals were checked as {Number(plannedNet)} net / {Number(plannedGross)} gross, Nexo saved " +
                       $"{Number(savedNet)} net / {Number(savedGross)} gross.");
        }

        return errors;
    }

    /// <summary>A line as listed in messages: id, product, quantity, unit x net price = net / gross value, VAT.</summary>
    public static string Describe(LineState line) =>
        $"{(line.Id is > 0 ? line.Id.Value.ToString(CultureInfo.InvariantCulture) : "new")} {line.Symbol} {Number(line.Quantity)} {line.Unit} " +
        $"x {Number(line.PriceNet)} = {Number(line.ValueNet)} net / {Number(line.ValueGross)} gross, VAT {line.Vat ?? "?"}";

    /// <inheritdoc cref="Describe(LineState)"/>
    public static string Describe(LineFacts line) => Describe(StateOf(line));

    /// <summary>The line's state before the change.</summary>
    public static LineState StateOf(LineFacts line) =>
        new(line.Id, line.Symbol, line.Quantity, line.Unit, line.Vat, line.PriceNet, line.ValueNet, line.ValueGross);

    /// <summary>
    /// A quantity in the line's unit converted to the card's base unit at the line's own ratio
    /// (<c>IloscWJednostceBazowej / Ilosc</c>); the quantity itself when the line is in the base unit or has none.
    /// </summary>
    public static decimal BaseQuantity(LineFacts line, decimal quantity) =>
        line.Quantity == 0m || line.BaseQuantity == line.Quantity ? quantity : quantity * line.BaseQuantity / line.Quantity;

    /// <summary>A quantity or amount as in messages: invariant, trailing zeros dropped (4.000000 → 4).</summary>
    public static string Number(decimal? value) =>
        value is decimal number ? number.ToString("0.######", CultureInfo.InvariantCulture) : "none";

    /// <summary>"2026-09-28", or "the receipt's day".</summary>
    public static string Day(DateTime? day) =>
        day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "the receipt's day";

    private static List<string> CheckSnapshot(IReadOnlyList<ReceiptLineSnapshot> expected)
    {
        var errors = new List<string>();
        if (expected.Count > MaxExpectedLines)
        {
            errors.Add($"expectedLines: at most {MaxExpectedLines}.");
            return errors;
        }

        var seen = new HashSet<int>();
        for (var i = 0; i < expected.Count; i++)
        {
            var line = expected[i];
            var at = $"expectedLines[{i}]";
            if (line == null)
            {
                errors.Add($"{at}: must be an object.");
                continue;
            }

            errors.AddRange(Unknown(line.UnknownFields, at + ".", SnapshotFields));
            if (line.LineId is not > 0)
            {
                errors.Add($"{at}.lineId: required, a line id (above 0).");
            }
            else if (!seen.Add(line.LineId.Value))
            {
                errors.Add($"{at}.lineId: line {line.LineId} is listed twice.");
            }

            if (string.IsNullOrWhiteSpace(line.ProductSymbol))
            {
                errors.Add($"{at}.productSymbol: required.");
            }

            if (line.Quantity == null)
            {
                errors.Add($"{at}.quantity: required.");
            }

            if (line.PriceNet == null)
            {
                errors.Add($"{at}.priceNet: required.");
            }
        }

        return errors;
    }

    private static string BaseNote(LineFacts line, decimal baseQuantity) =>
        line.BaseQuantity == line.Quantity ? string.Empty : $" ({Number(baseQuantity)} in the base unit)";

    private static List<string> CheckLineId(ReceiptLineOperation operation, string at) =>
        operation.LineId is > 0 ? new List<string>() : new List<string> { $"{at}.lineId: required, a line id (above 0)." };

    private static List<string> CheckQuantity(decimal? quantity, string at, bool required)
    {
        if (quantity is not decimal value)
        {
            return required ? new List<string> { $"{at}.quantity: required, above 0." } : new List<string>();
        }

        if (value <= 0m)
        {
            return new List<string> { $"{at}.quantity: must be above 0; a line is taken off with op remove." };
        }

        return Decimals(value) > QuantityDecimals
            ? new List<string> { $"{at}.quantity: at most {QuantityDecimals} decimals." }
            : new List<string>();
    }

    private static List<string> CheckPrice(decimal? price, string at, bool required)
    {
        if (price is not decimal value)
        {
            return required ? new List<string> { $"{at}.priceNet: required, the net unit price, above 0." } : new List<string>();
        }

        if (value <= 0m)
        {
            return new List<string> { $"{at}.priceNet: must be above 0." };
        }

        return Decimals(value) > PriceDecimals
            ? new List<string>
            {
                $"{at}.priceNet: {Number(value)} has more than {PriceDecimals} decimals; Nexo keeps {PriceDecimals} on a receipt line " +
                "and would round it. Round it yourself, or receive a cheap item in its package unit (unit, quantity in packages, " +
                "price per package)."
            }
            : new List<string>();
    }

    /// <summary>A line's net value must be quantity × price to Nexo's rounding.</summary>
    private static List<string> ValueErrors(LineState line, string what) =>
        Math.Abs(line.ValueNet - line.Quantity * line.PriceNet) > RoundingTolerance
            ? new List<string> { $"Nexo values {what} at {Number(line.ValueNet)} net, not {Number(line.Quantity)} x {Number(line.PriceNet)}." }
            : new List<string>();

    private static int Decimals(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        var dot = text.IndexOf('.');
        return dot < 0 ? 0 : text.TrimEnd('0').Length - dot - 1;
    }

    private static IEnumerable<string> Unknown(Dictionary<string, JsonElement>? fields, string prefix, IReadOnlyList<string> known) =>
        (fields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => $"{prefix}{key}: not applied by this endpoint (fields: {string.Join(", ", known)}).");

    private static void Refuse(List<string> errors, string at, bool sent, string field, string why)
    {
        if (sent)
        {
            errors.Add($"{at}.{field}: {why}.");
        }
    }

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

    private static string List(IEnumerable<Linked> documents) =>
        string.Join(", ", documents.Select(d => d.Visible
            ? $"{d.Number ?? d.Symbol ?? "?"} ({d.Id}, {d.Relation})"
            : $"a document in another branch ({d.Relation})"));
}
