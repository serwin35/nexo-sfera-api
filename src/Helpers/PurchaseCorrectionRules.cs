using System.Globalization;
using System.Text.Json;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Rules of the typed purchase corrections that need no SDK: the request, the line plan, the corrected document, the
/// period lock, stock and the read-back of what Nexo calculated. <see cref="PurchaseCorrectionWriter"/> applies them.
/// </summary>
/// <remarks>
/// A KFZ corrects a saved FZ (<c>IKorektyDokumentowZakupu.UtworzKorekteFakturyZakupu(DokumentDZ)</c>), a KPZ a saved PZ
/// that no FZ realizes (<c>IKorektyPrzyjecZewnetrznych.UtworzKorektePrzyjeciaZewnetrznego(DokumentPZ)</c>): Nexo refuses a
/// KPZ of an invoiced PZ (<c>KorektaPrzyjeciaZewnetrznegoBO.SprawdzBlokujPowiazanyZHandlowym</c>, "Nie można edytować
/// dokumentu magazynowego powiązanego z dokumentem handlowym"), so the bridge refuses it first.
/// </remarks>
public static class PurchaseCorrectionRules
{
    public enum Kind
    {
        /// <summary>KFZ of an FZ.</summary>
        InvoiceCorrection,

        /// <summary>KPZ of a PZ no FZ realizes.</summary>
        ReceiptCorrection,
    }

    public const string InvoiceEndpoint = "/api/documents/purchase-invoice-correction";
    public const string ReceiptEndpoint = "/api/warehouse-documents/pz-correction";

    /// <summary><c>GET /api/documents/capabilities</c> → <c>purchaseCorrection</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { InvoiceEndpoint, ReceiptEndpoint };

    /// <summary>Body fields of both endpoints; <c>GET /api/documents/capabilities</c> → <c>purchaseCorrectionFields</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedFields = new[]
    {
        "originalDocumentId", "expectedNumber", "externalNumber", "issueDate", "receiptDate", "warehouseDate", "notes",
        "expectedGrossChange", "expectedNetChange", "tolerance", "validateOnly", "items"
    };

    /// <summary>Fields of one line.</summary>
    public static readonly IReadOnlyList<string> SupportedItemFields = new[]
    {
        "originalPositionId", "quantityCorrection", "priceNetCorrection", "productId", "productSymbol", "replacesPositionId"
    };

    public const int MaxItems = 200;
    public const int MaxExternalNumberLength = 64;
    public const int MaxNumberLength = 64;
    public const int MaxNotesLength = 1000;
    public const decimal MaxTolerance = 10.00m;
    public const string Currency = "PLN";

    /// <summary>Fields of the old dynamic request shape, refused with the reason they are not applied.</summary>
    private static readonly IReadOnlyDictionary<string, string> RetiredFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["customerId"] = "a correction without a corrected document is not supported; name the corrected document in originalDocumentId",
        ["customerNIP"] = "a correction without a corrected document is not supported; name the corrected document in originalDocumentId",
        ["originalDocumentNumber"] = "the corrected document is named by originalDocumentId; send its number in expectedNumber",
        ["warehouseSymbol"] = "a line keeps the warehouse of the corrected position",
        ["branchSymbol"] = "a correction takes the branch of the document it corrects",
        ["correctionReason"] = "Nexo keeps no reason on a purchase correction's header (only per line, a dictionary entry, " +
                               "PozycjaKorekty.PrzyczynaKorekty, which the bridge does not set); put it in notes",
        ["refundPaymentMethodId"] = "the correction's payment is left as Nexo sets it",
        ["reserveNumber"] = "the correction takes Nexo's next number; validateOnly shows it",
        ["dryRun"] = "replaced by validateOnly",
    };

    private static readonly IReadOnlyDictionary<string, string> RetiredItemFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["unit"] = "a line keeps the unit of the corrected position",
        ["itemCorrectionReason"] = "per-line reasons (PozycjaKorekty.PrzyczynaKorekty, a dictionary entry) are not set by the bridge",
    };

    /// <summary>The correction's symbol.</summary>
    public static string Tag(Kind kind) => kind == Kind.InvoiceCorrection ? "KFZ" : "KPZ";

    /// <summary>The symbol of the document it corrects.</summary>
    public static string CorrectedSymbol(Kind kind) => kind == Kind.InvoiceCorrection ? "FZ" : "PZ";

    /// <summary>
    /// Checks of the request that need no SDK, one message per problem, prefixed with the field. <paramref name="today"/>:
    /// the bridge host's date.
    /// </summary>
    public static List<string> CheckRequest(PurchaseCorrectionRequest request, Kind kind, DateTime today)
    {
        var errors = new List<string>();
        errors.AddRange(Unknown(request.UnknownFields, string.Empty, RetiredFields, SupportedFields));

        if (request.OriginalDocumentId is not int id)
        {
            errors.Add($"originalDocumentId: required (the {CorrectedSymbol(kind)} to correct).");
        }
        else if (id <= 0)
        {
            errors.Add("originalDocumentId: must be greater than 0.");
        }

        if (request.ExpectedNumber != null && string.IsNullOrWhiteSpace(request.ExpectedNumber))
        {
            errors.Add("expectedNumber: must not be empty.");
        }
        else if (request.ExpectedNumber is { Length: > MaxNumberLength })
        {
            errors.Add($"expectedNumber: at most {MaxNumberLength} characters.");
        }
        else if (request.ExpectedNumber == null && !request.ValidateOnly)
        {
            errors.Add($"expectedNumber: required to save; send the {CorrectedSymbol(kind)}'s current number, or validateOnly: true.");
        }

        if (request.IssueDate is not DateTime issue)
        {
            errors.Add(kind == Kind.InvoiceCorrection
                ? "issueDate: required (the date of the supplier's correcting invoice)."
                : "issueDate: required (the correction's date).");
        }
        else
        {
            CheckDate(errors, "issueDate", issue, today);
        }

        if (kind == Kind.InvoiceCorrection)
        {
            CheckInvoiceFields(errors, request, today);
        }
        else
        {
            CheckReceiptFields(errors, request);
        }

        if (request.Tolerance is decimal tolerance && (tolerance < 0m || tolerance > MaxTolerance))
        {
            errors.Add($"tolerance: between 0.00 and {Money(MaxTolerance)}.");
        }

        if (request.Notes is { Length: > MaxNotesLength })
        {
            errors.Add($"notes: at most {MaxNotesLength} characters.");
        }

        errors.AddRange(CheckItems(request.Items));
        return errors;
    }

    private static void CheckInvoiceFields(List<string> errors, PurchaseCorrectionRequest request, DateTime today)
    {
        if (request.ExternalNumber == null || string.IsNullOrWhiteSpace(request.ExternalNumber))
        {
            errors.Add("externalNumber: required (the supplier's correcting invoice number); a KFZ is a VAT document.");
        }
        else if (request.ExternalNumber.Trim().Length > MaxExternalNumberLength)
        {
            errors.Add($"externalNumber: at most {MaxExternalNumberLength} characters (Dokument.NumerZewnetrzny).");
        }

        if (request.ReceiptDate is not DateTime receipt)
        {
            errors.Add("receiptDate: required (the day the correcting invoice was received; the KFZ number takes its month).");
        }
        else
        {
            CheckDate(errors, "receiptDate", receipt, today);
            if (request.IssueDate is DateTime issued && receipt.Date < issued.Date)
            {
                errors.Add($"receiptDate: {Day(receipt)} is before issueDate {Day(issued)}; an invoice is received on or after its date.");
            }
        }

        if (request.WarehouseDate is DateTime warehouse)
        {
            CheckDate(errors, "warehouseDate", warehouse, today);
        }

        if (request.ExpectedNetChange.HasValue)
        {
            errors.Add("expectedNetChange: a KPZ field; a KFZ states expectedGrossChange.");
        }

        if (request.ExpectedGrossChange == null && !request.ValidateOnly)
        {
            errors.Add("expectedGrossChange: required to save (the gross change on the supplier's correction, negative when " +
                       "the supplier owes us), or validateOnly: true.");
        }
    }

    private static void CheckReceiptFields(List<string> errors, PurchaseCorrectionRequest request)
    {
        if (request.ExternalNumber != null)
        {
            errors.Add("externalNumber: a KFZ field; a KPZ is a warehouse document and carries no supplier invoice number.");
        }

        if (request.ReceiptDate.HasValue)
        {
            errors.Add("receiptDate: a KFZ field; a KPZ is entered on its issueDate.");
        }

        if (request.WarehouseDate.HasValue)
        {
            errors.Add("warehouseDate: a KFZ field; a KPZ moves stock on its own date.");
        }

        if (request.ExpectedGrossChange.HasValue)
        {
            errors.Add("expectedGrossChange: a KFZ field; a KPZ states expectedNetChange.");
        }

        if (request.ExpectedNetChange == null && !request.ValidateOnly)
        {
            errors.Add("expectedNetChange: required to save (the net value change of the receipt, negative when goods or " +
                       "value go out), or validateOnly: true.");
        }
    }

    private static List<string> CheckItems(List<PurchaseCorrectionItemRequest>? items)
    {
        var errors = new List<string>();
        if (items == null || items.Count == 0)
        {
            errors.Add("items: name at least one position to correct.");
            return errors;
        }

        if (items.Count > MaxItems)
        {
            errors.Add($"items: at most {MaxItems} lines.");
            return errors;
        }

        var corrected = new HashSet<int>();
        var newProducts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var name = $"items[{index}]";
            if (item == null)
            {
                errors.Add($"{name}: empty line.");
                continue;
            }

            errors.AddRange(Unknown(item.UnknownFields, name + ".", RetiredItemFields, SupportedItemFields));

            if (item.OriginalPositionId.HasValue == item.ReplacesPositionId.HasValue)
            {
                errors.Add($"{name}: name originalPositionId (a corrected position) or replacesPositionId (a new line of a " +
                           "product swap), one of them.");
                continue;
            }

            if (item.OriginalPositionId is int position)
            {
                if (position <= 0)
                {
                    errors.Add($"{name}.originalPositionId: must be greater than 0.");
                }
                else if (!corrected.Add(position))
                {
                    errors.Add($"{name}.originalPositionId: position {position} is named more than once.");
                }

                if (item.ProductId.HasValue)
                {
                    errors.Add($"{name}.productId: only for a new line (replacesPositionId); a corrected position keeps its product.");
                }

                if ((item.QuantityCorrection ?? 0m) == 0m && item.PriceNetCorrection == null)
                {
                    errors.Add($"{name}: send quantityCorrection (not 0) or priceNetCorrection; nothing to correct.");
                }

                if (item.PriceNetCorrection is < 0m)
                {
                    errors.Add($"{name}.priceNetCorrection: must not be negative.");
                }

                continue;
            }

            var replaced = item.ReplacesPositionId!.Value;
            if (replaced <= 0)
            {
                errors.Add($"{name}.replacesPositionId: must be greater than 0.");
            }

            if (item.ProductId.HasValue == !string.IsNullOrWhiteSpace(item.ProductSymbol))
            {
                errors.Add($"{name}: a new line names its product by productId or productSymbol, one of them.");
            }
            else if (item.ProductId is <= 0)
            {
                errors.Add($"{name}.productId: must be greater than 0.");
            }
            else
            {
                var key = item.ProductId?.ToString(CultureInfo.InvariantCulture) ?? item.ProductSymbol!.Trim();
                if (!newProducts.Add(key))
                {
                    errors.Add($"{name}: product {key} has a new line already; one new line per product.");
                }
            }

            if (item.QuantityCorrection is not > 0m)
            {
                errors.Add($"{name}.quantityCorrection: a new line's quantity, greater than 0.");
            }

            if (item.PriceNetCorrection is not decimal price)
            {
                errors.Add($"{name}.priceNetCorrection: required on a new line (its net unit price).");
            }
            else if (price < 0m)
            {
                errors.Add($"{name}.priceNetCorrection: must not be negative.");
            }
        }

        foreach (var (item, index) in items.Select((item, index) => (item, index)))
        {
            if (item?.ReplacesPositionId is int replaced && replaced > 0 && !corrected.Contains(replaced))
            {
                errors.Add($"items[{index}].replacesPositionId: position {replaced} must be corrected to 0 in the same request " +
                           "(a line with originalPositionId and quantityCorrection of minus its quantity).");
            }
        }

        return errors;
    }

    /// <summary>
    /// A position of the corrected document. <paramref name="Discounted"/>: a discount on the line
    /// (<c>Cena.RabatProcent</c> or <c>Cena.RabatWartosc</c>), where the bridge does not change the price.
    /// </summary>
    public sealed record OriginalLine(
        int Id,
        decimal Quantity,
        decimal PriceNet,
        bool Discounted,
        int? ProductId,
        string? ProductSymbol,
        string? Unit,
        string? VatRate,
        string? Warehouse,
        bool KeepsStock);

    /// <summary>A corrected position: its quantity after the correction and its net price after (null: unchanged).</summary>
    public sealed record PlannedLine(int OriginalPositionId, decimal QuantityAfter, decimal? PriceNetAfter);

    /// <summary>A new line of a product swap, replacing <paramref name="ReplacesPositionId"/>.</summary>
    public sealed record NewLine(int ReplacesPositionId, int? ProductId, string? ProductSymbol, decimal Quantity, decimal PriceNet);

    /// <summary>What the correction must do.</summary>
    public sealed record LinePlan(IReadOnlyList<PlannedLine> Lines, IReadOnlyList<NewLine> NewLines);

    /// <summary>
    /// The plan of a valid request (<see cref="CheckRequest"/>) against the corrected document's positions, or the reasons
    /// it does not fit. <paramref name="grossDocument"/>: the document is calculated from gross, where the bridge does not
    /// change prices (it states net prices only).
    /// </summary>
    public static (LinePlan Plan, List<string> Errors) Plan(
        IReadOnlyCollection<OriginalLine> originals,
        IReadOnlyList<PurchaseCorrectionItemRequest> items,
        bool grossDocument)
    {
        var errors = new List<string>();
        var byId = originals.GroupBy(o => o.Id).ToDictionary(g => g.Key, g => g.First());
        var lines = new List<PlannedLine>();
        var newLines = new List<NewLine>();

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var name = $"items[{index}]";
            if (item.OriginalPositionId is not int position)
            {
                continue;
            }

            if (!byId.TryGetValue(position, out var original))
            {
                errors.Add($"{name}.originalPositionId: {position} is not a position of the corrected document.");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(item.ProductSymbol)
                && !string.Equals(item.ProductSymbol.Trim(), original.ProductSymbol, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{name}.productSymbol: position {position} holds {original.ProductSymbol ?? "no product"}, " +
                           $"not {item.ProductSymbol.Trim()}.");
                continue;
            }

            var after = original.Quantity + (item.QuantityCorrection ?? 0m);
            if (after < 0m)
            {
                errors.Add($"{name}.quantityCorrection: position {position} holds {Quantity(original.Quantity)}; " +
                           $"{Quantity(item.QuantityCorrection ?? 0m)} would take it below 0.");
                continue;
            }

            decimal? price = item.PriceNetCorrection;
            if (price is decimal requested && requested == original.PriceNet)
            {
                price = null;
            }

            if (price.HasValue && grossDocument)
            {
                errors.Add($"{name}.priceNetCorrection: the corrected document is calculated from gross; the bridge changes " +
                           "net prices only. Correct the price in Nexo.");
                continue;
            }

            if (price.HasValue && original.Discounted)
            {
                errors.Add($"{name}.priceNetCorrection: position {position} has a discount; the bridge does not change the " +
                           "price of a discounted line. Correct it in Nexo.");
                continue;
            }

            if (after == original.Quantity && price == null)
            {
                errors.Add($"{name}: position {position} would stay as it is; nothing to correct.");
                continue;
            }

            lines.Add(new PlannedLine(position, after, price));
        }

        var planned = lines.ToDictionary(l => l.OriginalPositionId);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.ReplacesPositionId is not int replaced)
            {
                continue;
            }

            var name = $"items[{index}]";
            if (!byId.TryGetValue(replaced, out var original))
            {
                errors.Add($"{name}.replacesPositionId: {replaced} is not a position of the corrected document.");
                continue;
            }

            if (planned.TryGetValue(replaced, out var replacedLine) && replacedLine.QuantityAfter != 0m)
            {
                errors.Add($"{name}.replacesPositionId: position {replaced} goes to {Quantity(replacedLine.QuantityAfter)}, " +
                           "not 0; a swap takes the replaced position out whole.");
                continue;
            }

            var sameProduct = item.ProductId.HasValue
                ? item.ProductId == original.ProductId
                : string.Equals(item.ProductSymbol?.Trim(), original.ProductSymbol, StringComparison.OrdinalIgnoreCase);
            if (sameProduct)
            {
                errors.Add($"{name}: the new line has the product of position {replaced}; correct that position's quantity instead.");
                continue;
            }

            newLines.Add(new NewLine(replaced, item.ProductId, item.ProductSymbol?.Trim(), item.QuantityCorrection!.Value,
                item.PriceNetCorrection!.Value));
        }

        return (new LinePlan(lines, newLines), errors);
    }

    /// <summary>The product of a new line, as Nexo holds it.</summary>
    public sealed record ProductFacts(int Id, string? Symbol, string? BaseUnit, bool KeepsStock, bool Deleted);

    /// <summary>
    /// A new line's product against the position it replaces: found, not in the recycle bin, and with the replaced line's
    /// unit and stock kind. Returns the reasons it does not fit.
    /// </summary>
    public static List<string> CheckNewProduct(NewLine line, ProductFacts? product, OriginalLine replaced)
    {
        var name = $"new line for position {line.ReplacesPositionId}";
        if (product == null)
        {
            return new List<string> { $"{name}: product {line.ProductId?.ToString(CultureInfo.InvariantCulture) ?? line.ProductSymbol} not found." };
        }

        var errors = new List<string>();
        if (product.Deleted)
        {
            errors.Add($"{name}: product {product.Symbol} is in the recycle bin.");
        }

        if (!string.Equals(product.BaseUnit, replaced.Unit, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: product {product.Symbol} is kept in {product.BaseUnit ?? "no unit"}, position " +
                       $"{replaced.Id} in {replaced.Unit ?? "no unit"}; a swap keeps the unit.");
        }

        if (product.KeepsStock != replaced.KeepsStock)
        {
            errors.Add($"{name}: product {product.Symbol} {(product.KeepsStock ? "keeps" : "does not keep")} stock, position " +
                       $"{replaced.Id}'s product {(replaced.KeepsStock ? "does" : "does not")}; a swap keeps the kind.");
        }

        return errors;
    }

    /// <summary>A document linked to the corrected one.</summary>
    public sealed record LinkedDocument(int Id, string? Symbol, string? Number);

    /// <summary>
    /// The corrected document as read before anything is opened. <paramref name="Invoices"/>: for a PZ, the purchase
    /// invoices and their corrections it is linked with (Nexo's <c>PodajPowiazaneDokumenty</c> of types
    /// <c>DokumentZakupu</c>/<c>KorektaDokumentuZakupu</c>, and <c>DokumentPowiazany</c>); for an FZ, the KPZ of the
    /// receipts it realizes; null when the links could not be read (refused). <paramref name="Corrections"/>: corrections
    /// it already has.
    /// </summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        DateTime? IssueDate,
        DateTime EntryDate,
        DateTime? WarehouseDate,
        bool Canceled,
        string? Currency,
        string? Branch,
        string? KsefNumber,
        byte? BookingStatus,
        bool GrossCalculation,
        int? SupplierId,
        IReadOnlyList<LinkedDocument> Corrections,
        IReadOnlyList<LinkedDocument>? Invoices);

    /// <summary>"FZ 2924/11/1 (113535)".</summary>
    public static string Name(DocumentFacts document) => $"{document.Number ?? document.Symbol ?? "document"} ({document.Id})";

    /// <summary>
    /// 409 when the corrected document does not have the expected number; null when it does or none was stated.
    /// </summary>
    public static string? CheckExpected(PurchaseCorrectionRequest request, DocumentFacts document) =>
        request.ExpectedNumber == null || DocumentDatesRules.SameNumber(request.ExpectedNumber, document.Number)
            ? null
            : $"expectedNumber: {Name(document)} has number {document.Number ?? "(none)"}, the request expects " +
              $"{request.ExpectedNumber.Trim()}; nothing was opened.";

    /// <summary>The corrected document's refusals: type, state, booking, chains and, for a PZ, an invoice.</summary>
    public static List<string> CheckDocument(Kind kind, DocumentFacts document)
    {
        var name = Name(document);
        var expected = CorrectedSymbol(kind);
        if (!string.Equals(document.Symbol, expected, StringComparison.OrdinalIgnoreCase))
        {
            return new List<string>
            {
                $"originalDocumentId: {name} is {document.Symbol ?? "of an unknown type"}; this endpoint corrects {expected}."
            };
        }

        var errors = new List<string>();
        if (document.Canceled)
        {
            errors.Add($"originalDocumentId: {name} is cancelled.");
        }

        if (!string.Equals(document.Currency, Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"originalDocumentId: {name} is in {document.Currency ?? "an unknown currency"}; only {Currency} " +
                       "documents are corrected here.");
        }

        if (document.BookingStatus is byte status && DocumentDatesRules.LockingBookingStatuses.Contains(status))
        {
            errors.Add($"originalDocumentId: {name}'s accounting status is {DocumentDatesRules.BookingStatusName(status)} " +
                       $"(DokumentDoKsiegowania.StatusKsiegowy {status}); a document the accountant is booking or has booked is " +
                       "corrected in Nexo by the accountant.");
        }

        if (document.Corrections.Count > 0)
        {
            errors.Add($"originalDocumentId: {name} already has a correction ({List(document.Corrections)}); a further " +
                       "correction corrects the state after it and is not supported here. Enter it in Nexo.");
        }

        if (document.Invoices == null)
        {
            errors.Add($"originalDocumentId: the documents linked with {name} could not be read, so whether it is invoiced or " +
                       "has a KPZ cannot be checked; nothing was opened.");
        }
        else if (kind == Kind.ReceiptCorrection && document.Invoices.Count > 0)
        {
            errors.Add($"originalDocumentId: {name} is invoiced ({List(document.Invoices)}); Nexo refuses a KPZ of it " +
                       "(\"Nie można edytować dokumentu magazynowego powiązanego z dokumentem handlowym\"). Correct the " +
                       $"invoice instead: POST {InvoiceEndpoint}.");
        }

        else if (kind == Kind.InvoiceCorrection && document.Invoices.Count > 0)
        {
            errors.Add($"originalDocumentId: a receipt of {name} has a KPZ ({List(document.Invoices)}); a KFZ filled from a " +
                       "KPZ (WypelnijNaPodstawieKPZ) is not supported here. Enter it in Nexo.");
        }

        return errors;
    }

    /// <summary>
    /// The period lock against the corrected document (<paramref name="corrected"/>) or the new correction: the date the
    /// lock follows (<see cref="PeriodLock.State.Field"/>) on or before <c>DoSubiekt</c> refuses. A lock that cannot be read
    /// refuses; when the date it follows cannot be read (an unsaved correction may not give its configuration), both dates
    /// are checked.
    /// </summary>
    public static List<string> CheckLock(string name, PeriodLock.State state, DateTime? issueDate, DateTime? entryDate, bool corrected)
    {
        var errors = new List<string>();
        if (state.Unreadable)
        {
            errors.Add($"{name}: Nexo's period lock (BlokadaOkresowObrachunkowych) could not be read; nothing was saved.");
            return errors;
        }

        if (state.Subiekt is not DateTime locked)
        {
            return errors;
        }

        var unknownField = state.SettingUnreadable || state.Field == null;
        var dates = new List<(string Field, DateTime? Date)>();
        if (unknownField || state.Field == DocumentDatesRules.IssueField) dates.Add(("issue date", issueDate));
        if (unknownField || state.Field == DocumentDatesRules.EntryField) dates.Add(("receipt date", entryDate));
        var why = unknownField
            ? " (Nexo's setting for the date the lock follows, RodzajDatyDlaBlokadyOkresu, could not be read, so both dates are checked)"
            : string.Empty;
        foreach (var (field, date) in dates)
        {
            if (date is DateTime dated && dated.Date <= locked.Date)
            {
                errors.Add(corrected
                    ? $"{name}: its {field} {Day(dated)} is in a locked period (Nexo's period lock is {Day(locked)}){why}; the " +
                      "bridge does not correct documents of a closed period. Enter the correction in Nexo with the accountant."
                    : $"{name}: the {field} {Day(dated)} is in a locked period (Nexo's period lock is {Day(locked)}){why}; " +
                      "unlock it in Nexo first.");
            }
        }

        return errors;
    }

    /// <summary>The correction's dates against the corrected document's: not before them.</summary>
    public static List<string> CheckDates(Kind kind, PurchaseCorrectionRequest request, DocumentFacts document)
    {
        var errors = new List<string>();
        var name = Name(document);
        if (request.IssueDate is DateTime issue && document.IssueDate is DateTime corrected && issue.Date < corrected.Date)
        {
            errors.Add($"issueDate: {Day(issue)} is before {name}'s date {Day(corrected)}.");
        }

        if (kind == Kind.InvoiceCorrection && WarehouseDay(request) is DateTime warehouse
            && document.WarehouseDate is DateTime correctedWarehouse && warehouse.Date < correctedWarehouse.Date)
        {
            errors.Add($"warehouseDate: {Day(warehouse)} is before {name}'s warehouse date {Day(correctedWarehouse)}.");
        }

        return errors;
    }

    /// <summary>The day a KFZ moves stock: <c>warehouseDate</c>, else <c>receiptDate</c>; a KPZ's issue date.</summary>
    public static DateTime? WarehouseDay(PurchaseCorrectionRequest request) =>
        (request.WarehouseDate ?? request.ReceiptDate ?? request.IssueDate)?.Date;

    /// <summary>
    /// A correction line as Nexo holds it after <c>Przelicz()</c>. <paramref name="OriginalPositionId"/>: the corrected
    /// position, null for a new line.
    /// </summary>
    public sealed record HeldLine(
        int? OriginalPositionId,
        int? ProductId,
        string? ProductSymbol,
        decimal QuantityBefore,
        decimal QuantityAfter,
        decimal PriceNetBefore,
        decimal PriceNetAfter,
        string? Unit,
        string? VatRate,
        string? Warehouse);

    /// <summary>
    /// Read-back: every planned position holds its quantity and price, every other position is unchanged, every new line
    /// holds its product, quantity and price with the replaced position's unit, VAT rate and warehouse, and Nexo added no
    /// line of its own. Returns the differences (empty when the correction is what the request asked).
    /// </summary>
    public static List<string> LineErrors(LinePlan plan, IReadOnlyCollection<HeldLine> held, IReadOnlyCollection<OriginalLine> originals)
    {
        var errors = new List<string>();
        var planned = plan.Lines.ToDictionary(l => l.OriginalPositionId);
        var byId = originals.GroupBy(o => o.Id).ToDictionary(g => g.Key, g => g.First());
        var seen = new HashSet<int>();

        foreach (var line in held.Where(l => l.OriginalPositionId.HasValue))
        {
            var position = line.OriginalPositionId!.Value;
            if (!seen.Add(position))
            {
                errors.Add($"position {position}: Nexo holds more than one correction line for it.");
                continue;
            }

            if (planned.TryGetValue(position, out var wanted))
            {
                if (line.QuantityAfter != wanted.QuantityAfter)
                {
                    errors.Add($"position {position}: Nexo holds quantity {Quantity(line.QuantityAfter)}, the request " +
                               $"{Quantity(wanted.QuantityAfter)}.");
                }

                var price = wanted.PriceNetAfter ?? line.PriceNetBefore;
                if (line.PriceNetAfter != price)
                {
                    errors.Add($"position {position}: Nexo holds net price {Price(line.PriceNetAfter)}, the request {Price(price)}.");
                }
            }
            else if (line.QuantityAfter != line.QuantityBefore || line.PriceNetAfter != line.PriceNetBefore)
            {
                errors.Add($"position {position}: not in the request, but Nexo changed it ({Quantity(line.QuantityBefore)} → " +
                           $"{Quantity(line.QuantityAfter)}, {Price(line.PriceNetBefore)} → {Price(line.PriceNetAfter)}).");
            }
        }

        foreach (var missing in plan.Lines.Where(l => !seen.Contains(l.OriginalPositionId)))
        {
            errors.Add($"position {missing.OriginalPositionId}: Nexo holds no correction line for it.");
        }

        var added = held.Where(l => !l.OriginalPositionId.HasValue).ToList();
        var matched = new HashSet<HeldLine>();
        foreach (var line in plan.NewLines)
        {
            var name = $"new line for position {line.ReplacesPositionId}";
            var found = added.FirstOrDefault(h => !matched.Contains(h) && (line.ProductId.HasValue
                ? h.ProductId == line.ProductId
                : string.Equals(h.ProductSymbol, line.ProductSymbol, StringComparison.OrdinalIgnoreCase)));
            if (found == null)
            {
                errors.Add($"{name}: Nexo holds no line of product {line.ProductId?.ToString(CultureInfo.InvariantCulture) ?? line.ProductSymbol}.");
                continue;
            }

            matched.Add(found);
            if (found.QuantityAfter != line.Quantity)
            {
                errors.Add($"{name}: Nexo holds quantity {Quantity(found.QuantityAfter)}, the request {Quantity(line.Quantity)}.");
            }

            if (found.PriceNetAfter != line.PriceNet)
            {
                errors.Add($"{name}: Nexo holds net price {Price(found.PriceNetAfter)}, the request {Price(line.PriceNet)}.");
            }

            if (byId.TryGetValue(line.ReplacesPositionId, out var replaced))
            {
                Same(errors, name, "unit", found.Unit, replaced.Unit);
                Same(errors, name, "VAT rate", found.VatRate, replaced.VatRate);
                Same(errors, name, "warehouse", found.Warehouse, replaced.Warehouse);
            }
        }

        foreach (var extra in added.Where(h => !matched.Contains(h)))
        {
            errors.Add($"Nexo added a line the request did not ask for (product {extra.ProductSymbol ?? "?"}, quantity " +
                       $"{Quantity(extra.QuantityAfter)}).");
        }

        return errors;
    }

    /// <summary>Free stock of one product the correction takes out, base unit.</summary>
    public sealed record StockNeed(int ProductId, string? ProductSymbol, string? Warehouse, decimal TakenOut, decimal FreeOnDay, decimal FreeAnyDay);

    /// <summary>
    /// Goods the correction takes out must be free on its warehouse day and after it (<c>IloscWolna</c> at the end of the
    /// day and with no date; the lower counts). Returns the shortages.
    /// </summary>
    public static List<string> CheckStock(IEnumerable<StockNeed> needs, DateTime? day) =>
        needs.Where(n => n.TakenOut > Math.Min(n.FreeOnDay, n.FreeAnyDay))
            .Select(n => $"stock: the correction takes {Quantity(n.TakenOut)} of {n.ProductSymbol ?? n.ProductId.ToString(CultureInfo.InvariantCulture)} " +
                         $"out of {n.Warehouse ?? "the warehouse"} on {Day(day)}, but only {Quantity(Math.Min(n.FreeOnDay, n.FreeAnyDay))} " +
                         $"is free (on the day {Quantity(n.FreeOnDay)}, any day {Quantity(n.FreeAnyDay)}); the goods were issued. " +
                         "Nothing was saved.")
            .ToList();

    /// <summary>
    /// The change Nexo calculated against the expected one within the tolerance (default 0.00): the difference (Nexo minus
    /// expected) and the refusal, or (null, null) when nothing was expected.
    /// </summary>
    public static (decimal? Difference, string? Refusal) CheckChange(string field, string what, decimal? expected, decimal? tolerance, decimal actual)
    {
        if (expected is not decimal wanted)
        {
            return (null, null);
        }

        var difference = Money2(actual) - Money2(wanted);
        var allowed = tolerance ?? 0m;
        return Math.Abs(difference) <= allowed
            ? (difference, null)
            : (difference, $"{field}: Nexo's correction comes to {Money(actual)} {what}, expected {Money(wanted)} " +
                           $"(difference {Money(difference)}, tolerance {Money(allowed)}); nothing was saved.");
    }

    /// <summary>A duplicate supplier correction number of the same supplier, among the KFZ the key may see.</summary>
    public sealed record SupplierCorrection(int Id, string? Number, string? ExternalNumber, bool Canceled, bool Visible);

    /// <summary>
    /// A KFZ with the same supplier correction number (spaces and case ignored, cancelled ones skipped) refuses: named when
    /// the key may see it, otherwise only said to exist. Null when there is none.
    /// </summary>
    public static string? DuplicateCorrection(IEnumerable<SupplierCorrection> corrections, string? externalNumber)
    {
        var wanted = NormalizeNumber(externalNumber);
        if (wanted.Length == 0)
        {
            return null;
        }

        var matches = corrections.Where(c => !c.Canceled && NormalizeNumber(c.ExternalNumber) == wanted).ToList();
        if (matches.Count == 0)
        {
            return null;
        }

        var visible = matches.Where(m => m.Visible).ToList();
        return visible.Count > 0
            ? $"externalNumber: the supplier's correction {externalNumber!.Trim()} is already in Nexo as " +
              $"{string.Join(", ", visible.Select(m => $"{m.Number ?? "KFZ"} ({m.Id})"))}; nothing was saved."
            : "externalNumber: a purchase correction with this supplier number exists in a branch this API key cannot access; " +
              "nothing was saved.";
    }

    /// <summary>Warnings that do not refuse.</summary>
    public static List<string> Warnings(Kind kind, DocumentFacts document, decimal grossChange, decimal? amountToPay)
    {
        var warnings = new List<string>();
        if (kind == Kind.InvoiceCorrection && document.KsefNumber != null)
        {
            warnings.Add($"{Name(document)} came from KSeF ({document.KsefNumber}); the supplier's correction is likely in " +
                         "KSeF as well. Importing it from KSeF in Nexo later would duplicate this KFZ.");
        }

        if (kind == Kind.InvoiceCorrection && amountToPay is decimal toPay && Money2(Math.Abs(toPay)) != Money2(Math.Abs(grossChange)))
        {
            warnings.Add($"Nexo's amount to pay on the correction ({Money(toPay)}) differs from the gross change of the lines " +
                         $"({Money(grossChange)}).");
        }

        return warnings;
    }

    private static string List(IEnumerable<LinkedDocument> documents) =>
        string.Join(", ", documents.Select(d => $"{d.Number ?? d.Symbol ?? "document"} ({d.Id})"));

    private static void Same(List<string> errors, string name, string what, string? held, string? replaced)
    {
        if (!string.Equals(held, replaced, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: Nexo gave it {what} {held ?? "(none)"}, the replaced position has {replaced ?? "(none)"}; " +
                       "the bridge does not set it.");
        }
    }

    private static IEnumerable<string> Unknown(
        Dictionary<string, JsonElement>? fields,
        string prefix,
        IReadOnlyDictionary<string, string> retired,
        IReadOnlyList<string> supported) =>
        (fields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => retired.TryGetValue(key, out var reason)
                ? $"{prefix}{key}: not applied: {reason}."
                : $"{prefix}{key}: not applied by this endpoint (fields: {string.Join(", ", supported)}).");

    private static void CheckDate(List<string> errors, string field, DateTime value, DateTime today)
    {
        if (value.Year < 2000 || value.Year > 2099)
        {
            errors.Add($"{field}: must be a date between 2000 and 2099.");
        }
        else if (value.Date > today.Date)
        {
            errors.Add($"{field}: {Day(value)} is after today ({Day(today)}).");
        }
        else if (value.TimeOfDay != TimeSpan.Zero)
        {
            errors.Add($"{field}: a day without a time (yyyy-MM-dd).");
        }
    }

    private static string NormalizeNumber(string? number) =>
        new string((number ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    private static decimal Money2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Money(decimal value) => Money2(value).ToString("0.00", CultureInfo.InvariantCulture);

    private static string Price(decimal value) => value.ToString("0.00##", CultureInfo.InvariantCulture);

    private static string Quantity(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Day(DateTime? value) => DocumentDatesRules.Day(value);
}
