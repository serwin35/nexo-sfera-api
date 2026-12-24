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
/// that no FZ realizes (<c>IKorektyPrzyjecZewnetrznych.UtworzKorektePrzyjeciaZewnetrznego(DokumentPZ)</c>). Nexo locks
/// editing a KPZ linked with a purchase invoice or its correction (<c>KorektaPrzyjeciaZewnetrznegoBO.ZablokujJesliJestHandlowy</c>
/// and the field rule <c>SprawdzBlokujPowiazanyZHandlowym</c>, "Nie można edytować dokumentu magazynowego powiązanego z
/// dokumentem handlowym"); an invoiced PZ is corrected through its invoice. The bridge refuses a KPZ of any PZ linked with an
/// FZ or KFZ, which is stricter than that lock.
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
        "originalDocumentId", "expectedNumber", "externalNumber", "ksefNumber", "outsideKsefReason", "issueDate", "receiptDate",
        "warehouseDate", "notes", "expectedGrossChange", "expectedNetChange", "tolerance", "validateOnly", "items"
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
    public const int MaxKsefNumberLength = 64;
    public const int MaxOutsideKsefReasonLength = 500;

    /// <summary>
    /// Reasons a supplier's correction can be outside KSeF, as the bridge states them (the accountant confirms the list). A
    /// domestic supplier under KSeF issues the correction in KSeF even when the corrected invoice was outside it.
    /// </summary>
    public const string OutsideKsefReasons = "a foreign supplier; a correction issued before the supplier's KSeF obligation " +
                                             "date (historical documents); a supplier exempt until 2027-01-01; a total KSeF " +
                                             "failure. The accountant confirms the list";

    /// <summary>From this day KSeF binds every domestic VAT taxpayer but the ones exempt until 2027-01-01.</summary>
    public static readonly DateTime KsefMandatoryFrom = new(2026, 4, 1);

    /// <summary>The most the expected change may be off: grosz rounding, not a different amount.</summary>
    public const decimal MaxTolerance = 0.05m;

    /// <summary>
    /// How far Nexo's VAT table may be from the sum of the line differences at least; above it a grosz per changed line
    /// and per VAT rate (each line and each rate of the table rounds once), whichever is more
    /// (<see cref="CheckDocumentChange"/>).
    /// </summary>
    public const decimal MaxRounding = 0.05m;

    /// <summary><c>PurchaseCorrectionDto.ChangeSource</c>: the change comes from Nexo's VAT table.</summary>
    public const string VatTableSource = "TabeleVat";

    /// <summary><c>PurchaseCorrectionDto.ChangeSource</c>: Nexo holds no VAT table (a KPZ); the change is the lines' sum.</summary>
    public const string LinesSource = "lines";

    /// <summary>A KFZ with no VAT table after Nexo's calculation: the VAT register's change cannot be checked.</summary>
    public const string NoVatTable = "Nexo calculated no VAT table (Dokument.TabeleVat) for the KFZ, so the change the VAT " +
                                     "register takes cannot be checked; nothing was saved.";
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
        ["refundPaymentMethodId"] = "the correction's payment is the one Nexo sets, else the corrected invoice's deferred payment form; it cannot be chosen",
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
        CheckKsefFields(errors, request);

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

    /// <summary>
    /// A KFZ states whether the supplier's correction is in KSeF: its <c>ksefNumber</c> (then it is refused and imported from
    /// KSeF) or <c>outsideKsefReason</c>, one of them.
    /// </summary>
    private static void CheckKsefFields(List<string> errors, PurchaseCorrectionRequest request)
    {
        var ksef = request.KsefNumber;
        var outside = request.OutsideKsefReason;
        if (ksef != null && outside != null)
        {
            errors.Add("ksefNumber, outsideKsefReason: one of them; the supplier's correction is in KSeF (ksefNumber) or it is " +
                       "not (outsideKsefReason).");
        }
        else if (ksef == null && outside == null)
        {
            errors.Add("ksefNumber or outsideKsefReason: required on a KFZ. A supplier's correction in KSeF is imported from " +
                       "KSeF, not entered here (send its ksefNumber to see where it is in Nexo); one outside KSeF states why in " +
                       $"outsideKsefReason ({OutsideKsefReasons}).");
        }
        else if (ksef != null && string.IsNullOrWhiteSpace(ksef))
        {
            errors.Add("ksefNumber: must not be empty.");
        }
        else if (ksef != null && ksef.Trim().Length > MaxKsefNumberLength)
        {
            errors.Add($"ksefNumber: at most {MaxKsefNumberLength} characters.");
        }
        else if (outside != null && string.IsNullOrWhiteSpace(outside))
        {
            errors.Add("outsideKsefReason: must not be empty; state why the supplier's correction is not in KSeF.");
        }
        else if (outside != null && outside.Trim().Length > MaxOutsideKsefReasonLength)
        {
            errors.Add($"outsideKsefReason: at most {MaxOutsideKsefReasonLength} characters.");
        }
    }

    private static void CheckReceiptFields(List<string> errors, PurchaseCorrectionRequest request)
    {
        if (request.KsefNumber != null)
        {
            errors.Add("ksefNumber: a KFZ field; a KPZ is a warehouse document and is not in KSeF.");
        }

        if (request.OutsideKsefReason != null)
        {
            errors.Add("outsideKsefReason: a KFZ field; a KPZ is a warehouse document and is not in KSeF.");
        }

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

    /// <summary>
    /// A document linked to the corrected one. <paramref name="Visible"/>: in a branch the API key may see; otherwise a
    /// refusal says only that one exists.
    /// </summary>
    public sealed record LinkedDocument(int Id, string? Symbol, string? Number, bool Visible = true);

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
            errors.Add($"originalDocumentId: {name} is linked with a purchase invoice or its correction ({List(document.Invoices)}); " +
                       "an invoiced PZ is corrected through its invoice (Nexo locks a KPZ linked with one: \"Nie można edytować " +
                       $"dokumentu magazynowego powiązanego z dokumentem handlowym\"). Correct the invoice instead: POST {InvoiceEndpoint}.");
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
    /// are checked. With <paramref name="accounting"/> the accounting lock (<c>Do</c>) refuses too: the later of the two counts.
    /// </summary>
    public static List<string> CheckLock(
        string name, PeriodLock.State state, DateTime? issueDate, DateTime? entryDate, bool corrected, bool accounting = false)
    {
        var errors = new List<string>();
        if (state.Unreadable)
        {
            errors.Add($"{name}: Nexo's period lock (BlokadaOkresowObrachunkowych) could not be read; nothing was saved.");
            return errors;
        }

        var byAccounting = accounting && state.Accounting != null && (state.Subiekt == null || state.Accounting > state.Subiekt);
        if ((byAccounting ? state.Accounting : state.Subiekt) is not DateTime locked)
        {
            return errors;
        }

        var lockName = byAccounting ? "accounting lock" : "period lock";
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
                    ? $"{name}: its {field} {Day(dated)} is in a locked period (Nexo's {lockName} is {Day(locked)}){why}; the " +
                      "bridge does not correct documents of a closed period. Enter the correction in Nexo with the accountant."
                    : $"{name}: the {field} {Day(dated)} is in a locked period (Nexo's {lockName} is {Day(locked)}){why}; " +
                      "unlock it in Nexo first.");
            }
        }

        return errors;
    }

    /// <summary>
    /// A KFZ's warehouse day on or before Nexo's lock date (<c>DoSubiekt</c>) refuses: the stock it moves would be dated in a
    /// closed period. Null when it is after the lock, there is none, or the lock could not be read (refused by
    /// <see cref="CheckLock"/>).
    /// </summary>
    public static string? CheckWarehouseLock(PeriodLock.State state, DateTime? warehouseDay) =>
        state.Unreadable || state.Subiekt is not DateTime locked || warehouseDay is not DateTime day || day.Date > locked.Date
            ? null
            : $"warehouseDate: {Day(day)} is on or before Nexo's period lock {Day(locked)}; the stock the KFZ moves would be " +
              "dated in a closed period. Send a later warehouseDate (by default the receiptDate), or unlock the period in Nexo first.";

    /// <summary>A payment of the unsaved correction as Nexo holds it.</summary>
    public sealed record HeldPayment(string? Form, int? FormId, decimal Amount, DateTime? DueDate);

    /// <summary>
    /// The trace step of a KFZ's payment: each payment's form, amount and due date (Nexo sets the date) and the correction's
    /// amount to pay, so that whoever approves a <c>validateOnly</c> sees what the save would settle.
    /// </summary>
    public static string PaymentTrace(IReadOnlyList<HeldPayment> payments, decimal amountToPay) =>
        $"payment: {payments.Count} payment(s) [" +
        string.Join(", ", payments.Select(p => $"{p.Form ?? "?"} ({p.FormId?.ToString() ?? "no form"}) " +
            $"{p.Amount.ToString("0.00", CultureInfo.InvariantCulture)} due {(p.DueDate is DateTime due ? Day(due) : "(no date)")}")) +
        $"], amount to pay {amountToPay.ToString("0.00", CultureInfo.InvariantCulture)}";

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
    /// What is left of the delivery a line's goods came from, base unit: the sum over its lots of <c>IloscWolna</c> at the
    /// end of the warehouse day (<paramref name="FreeOnDay"/>) and with no date (<paramref name="FreeAnyDay"/>; receipts up
    /// to the day, issues and reservations of any day), and <c>IloscDostepna</c> of the delivery at the end of the day and
    /// after every movement. Null: not read (no lots, or Nexo did not answer), which refuses.
    /// </summary>
    public sealed record DeliveryStock(int DeliveryId, decimal? FreeOnDay, decimal? FreeAnyDay, decimal? LeftOnDay, decimal? Left)
    {
        /// <summary>The lowest of the four; null unless all four were read (fail closed).</summary>
        public decimal? Lowest =>
            FreeOnDay is decimal freeOnDay && FreeAnyDay is decimal freeAnyDay && LeftOnDay is decimal leftOnDay && Left is decimal left
                ? Math.Min(Math.Min(freeOnDay, freeAnyDay), Math.Min(leftOnDay, left))
                : null;
    }

    /// <summary>
    /// A corrected line that takes goods out (base unit) and the deliveries its goods came from. <paramref name="UnreadableLinks"/>:
    /// lines linked with it whose delivery (<c>PozycjaDokumentu.Przyjecie</c>, or the link collections themselves) could
    /// not be read; any refuses, since the deliveries found may then not be all of them.
    /// </summary>
    public sealed record DeliveryNeed(
        int PositionId,
        string? ProductSymbol,
        string? Warehouse,
        decimal TakenOut,
        IReadOnlyList<DeliveryStock> Deliveries,
        int UnreadableLinks = 0);

    /// <summary>
    /// A line Nexo's realization records link with the corrected position: whether it is a PZ line, and its delivery
    /// (<c>PozycjaDokumentu.Przyjecie</c>), null when it has none.
    /// </summary>
    public sealed record RealizationLink(bool ReceiptLine, int? DeliveryId);

    /// <summary>
    /// The deliveries a corrected position's goods came from, without repeats: its own (a PZ line), those of the lines it
    /// realizes (<c>PozycjeRealizowane</c>: the PZ lines an FZ line was made from) and those of the PZ lines that realize it
    /// (<c>PozycjeRealizujace</c>: an FZ entered first and its PZ issued from it). Realizing lines of other documents count
    /// for nothing.
    /// </summary>
    public static List<int> DeliveryIds(int? ownDelivery, IEnumerable<RealizationLink> realized, IEnumerable<RealizationLink> realizing)
    {
        var ids = new List<int>();
        void Add(int? delivery)
        {
            if (delivery is int id && !ids.Contains(id))
            {
                ids.Add(id);
            }
        }

        Add(ownDelivery);
        foreach (var line in realized)
        {
            Add(line.DeliveryId);
        }

        foreach (var line in realizing.Where(l => l.ReceiptLine))
        {
            Add(line.DeliveryId);
        }

        return ids;
    }

    /// <summary>
    /// Goods a line takes out leave the delivery they came from: exactly one delivery must be found and what is left of it,
    /// on the warehouse day and after it, must cover them. Otherwise Nexo would move earlier issues to other deliveries.
    /// Lines that share a delivery are also checked together. A linked line whose delivery could not be read refuses (fail
    /// closed). Returns the refusals.
    /// </summary>
    public static List<string> CheckDeliveries(IReadOnlyCollection<DeliveryNeed> needs, DateTime? day)
    {
        var errors = new List<string>();
        foreach (var need in needs)
        {
            var name = $"stock: position {need.PositionId} ({need.ProductSymbol ?? "?"})";
            var taken = Quantity(need.TakenOut);
            if (need.UnreadableLinks > 0)
            {
                errors.Add($"{name}: the delivery of {need.UnreadableLinks} {(need.UnreadableLinks == 1 ? "line" : "lines")} linked " +
                           "with it (PozycjaDokumentu.Przyjecie) could not be read, so the bridge cannot tell which delivery the " +
                           $"{taken} taken out leave; nothing was saved. Correct it in Nexo.");
                continue;
            }

            if (need.Deliveries.Count == 0)
            {
                errors.Add($"{name}: the delivery its goods came from (the PZ line's Przyjecie) was not found, so the bridge cannot " +
                           $"check that the {taken} taken out are still there; nothing was saved. Correct it in Nexo.");
                continue;
            }

            if (need.Deliveries.Count > 1)
            {
                errors.Add($"{name}: its goods came in {need.Deliveries.Count} deliveries " +
                           $"({string.Join(", ", need.Deliveries.Select(d => d.DeliveryId.ToString(CultureInfo.InvariantCulture)))}); which " +
                           $"one Nexo takes the {taken} from is not known; nothing was saved. Correct it in Nexo.");
                continue;
            }

            var delivery = need.Deliveries[0];
            if (delivery.Lowest is not decimal lowest)
            {
                errors.Add($"{name}: what is left of delivery {delivery.DeliveryId} could not be read in full (free on the day " +
                           $"{Maybe(delivery.FreeOnDay)}, any day {Maybe(delivery.FreeAnyDay)}, left on the day " +
                           $"{Maybe(delivery.LeftOnDay)}, left {Maybe(delivery.Left)}; a delivery with no lots gives no free " +
                           "quantity), so the bridge cannot check the goods taken out; nothing was saved.");
            }
            else if (need.TakenOut > lowest)
            {
                errors.Add($"{name}: the correction takes {taken} out of delivery {delivery.DeliveryId} in " +
                           $"{need.Warehouse ?? "the warehouse"} on {Day(day)}, but only {Quantity(lowest)} of it is left to take " +
                           $"(free on the day {Maybe(delivery.FreeOnDay)}, any day {Maybe(delivery.FreeAnyDay)}, left on the day " +
                           $"{Maybe(delivery.LeftOnDay)}, left {Maybe(delivery.Left)}); the rest was issued, and Nexo would move " +
                           "those issues to other deliveries. Nothing was saved.");
            }
        }

        // Each line above fits on its own; lines that share a delivery must fit together (the stock was read once, before them).
        if (errors.Count == 0)
        {
            foreach (var shared in needs.GroupBy(n => n.Deliveries[0].DeliveryId).Where(g => g.Count() > 1))
            {
                var taken = shared.Sum(n => n.TakenOut);
                var lowest = shared.Min(n => n.Deliveries[0].Lowest!.Value);
                if (taken > lowest)
                {
                    errors.Add($"stock: positions {string.Join(", ", shared.Select(n => n.PositionId.ToString(CultureInfo.InvariantCulture)))} " +
                               $"together take {Quantity(taken)} out of delivery {shared.Key} on {Day(day)}, but only {Quantity(lowest)} of it " +
                               "is left to take. Nothing was saved.");
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// The document's change (Nexo's VAT table, what the VAT register takes) against the sum of the line differences: more
    /// than max(<see cref="MaxRounding"/>, 0.01 × (changed lines + VAT rates)) apart refuses, since which one Nexo books is
    /// then not clear. Each changed line rounds once and each rate of the VAT table once more. Null when they agree.
    /// </summary>
    public static string? CheckDocumentChange(string what, decimal linesChange, decimal documentChange, int changedLines, int vatRates)
    {
        var allowed = Math.Max(MaxRounding, 0.01m * (Math.Max(changedLines, 0) + Math.Max(vatRates, 0)));
        return Math.Abs(Money2(documentChange) - Money2(linesChange)) <= allowed
            ? null
            : $"Nexo's VAT table puts the {what} change at {Money(documentChange)}, its lines at {Money(linesChange)}: more than " +
              $"{Money(allowed)} apart ({changedLines} changed line(s), {vatRates} VAT rate(s)), so which one the VAT register " +
              "takes is not clear. Nothing was saved.";
    }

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

    /// <summary>An e-invoice in Nexo's KSeF buffer (<c>DokumentElektroniczny</c> of the imported kind).</summary>
    public sealed record KsefBufferEntry(int Id, string? KsefNumber, string? Number, byte ProcessingStatus, int? DocumentId, bool Visible);

    /// <summary>
    /// A KFZ whose correction is in KSeF is never entered by hand: the refusal says where Nexo holds the number (a document,
    /// the KSeF buffer; others' branches only said to exist) and points to Nexo's KSeF import. Null lists: not readable.
    /// </summary>
    public static string KsefRefusal(string ksefNumber, IReadOnlyList<LinkedDocument>? inNexo, IReadOnlyList<KsefBufferEntry>? inBuffer)
    {
        var found = new List<string>();
        if (inNexo is { Count: > 0 })
        {
            found.Add($"Nexo already holds a document with this KSeF number: {List(inNexo)}");
        }

        if (inBuffer is { Count: > 0 })
        {
            var shown = inBuffer.Where(e => e.Visible)
                .Select(e => $"e-invoice {e.Id} ({ProcessingName(e.ProcessingStatus)}" +
                             $"{(e.DocumentId is int document ? $", linked with document {document}" : string.Empty)})")
                .ToList();
            var hidden = inBuffer.Count(e => !e.Visible);
            if (hidden > 0)
            {
                shown.Add(hidden == 1 ? "one in a branch this API key cannot access" : $"{hidden} in branches this API key cannot access");
            }

            found.Add($"it is in Nexo's KSeF buffer: {string.Join(", ", shown)}");
        }

        if (inNexo == null || inBuffer == null)
        {
            found.Add("where it is in Nexo could not be fully read");
        }

        var where = found.Count == 0
            ? "It is not in Nexo yet: receive it from KSeF first (Subiekt, or POST /api/ksef/receive/{ksefNumber})."
            : string.Join("; ", found) + ".";
        return $"ksefNumber: the supplier's correction {ksefNumber} is in KSeF, and the bridge does not enter it by hand: a KFZ " +
               "entered by hand carries no KSeF number for JPK, and Nexo's KSeF import would later make a second KFZ. Import it " +
               $"from Nexo's KSeF buffer instead (Subiekt, or POST /api/ksef/inbox/{{id}}/import). {where} Nothing was opened.";
    }

    /// <summary>
    /// With <c>outsideKsefReason</c>: an e-invoice of the supplier in Nexo's KSeF buffer with the same number (spaces and case
    /// ignored) refuses; named only when the key may see its branch. A buffer that cannot be read refuses as well (fail
    /// closed). Null when the buffer holds no such e-invoice.
    /// </summary>
    public static string? KsefBufferDuplicate(IReadOnlyList<KsefBufferEntry>? supplierEntries, string? externalNumber)
    {
        if (supplierEntries == null)
        {
            return "outsideKsefReason: Nexo's KSeF buffer could not be read, so whether the supplier's correction is in KSeF " +
                   "cannot be checked; nothing was opened.";
        }

        var wanted = NormalizeNumber(externalNumber);
        var matches = wanted.Length == 0
            ? new List<KsefBufferEntry>()
            : supplierEntries.Where(e => NormalizeNumber(e.Number) == wanted).ToList();
        if (matches.Count == 0)
        {
            return null;
        }

        var visible = matches.Where(m => m.Visible).ToList();
        return visible.Count > 0
            ? $"outsideKsefReason: the supplier's correction {externalNumber!.Trim()} is in Nexo's KSeF buffer " +
              $"({string.Join(", ", visible.Select(e => $"e-invoice {e.Id}, KSeF {e.KsefNumber ?? "?"}"))}); import it from KSeF " +
              "instead of entering it by hand. Nothing was opened."
            : "outsideKsefReason: an e-invoice of the supplier with this number is in Nexo's KSeF buffer in a branch this API " +
              "key cannot access; import it from KSeF instead of entering it by hand. Nothing was opened.";
    }

    /// <summary>
    /// A correction said to be outside KSeF from a supplier with a Polish NIP (<see cref="IsPolishNip"/>), dated (issue or
    /// receipt) on or after <see cref="KsefMandatoryFrom"/>: a warning, since such a supplier issues its corrections in KSeF
    /// unless exempt or KSeF failed. Null otherwise. <paramref name="registeredInPoland"/>: from
    /// <c>Podmiot.PanstwoRejestracji</c> (<see cref="RegisteredInPoland"/>), null when Nexo holds no country.
    /// </summary>
    public static string? KsefDateWarning(string? supplierNip, DateTime? issueDate, DateTime? receiptDate, bool? registeredInPoland = null)
    {
        var dated = new[] { issueDate, receiptDate }.Where(d => d.HasValue).Select(d => d!.Value.Date).ToList();
        if (!IsPolishNip(supplierNip, registeredInPoland) || !dated.Any(d => d >= KsefMandatoryFrom))
        {
            return null;
        }

        return $"The supplier has a Polish NIP and the correction is dated on or after {Day(KsefMandatoryFrom)}, when KSeF binds " +
               "domestic suppliers: it should be in KSeF unless the supplier is exempt until 2027-01-01 or KSeF failed. Check " +
               "outsideKsefReason with the accountant.";
    }

    /// <summary>
    /// A Polish NIP: ten digits, optionally prefixed "PL" (spaces and dashes ignored; another country prefix is not). Ten
    /// digits alone do not decide, since a foreign tax number can have ten digits too: the supplier's registration country
    /// decides when Nexo holds one (<paramref name="registeredInPoland"/>: Poland → yes, another country → no), else the
    /// check digit (mod 11, weights 6,5,7,2,3,4,5,6,7; <see cref="CustomerCreator.IsValidPolishNip"/>).
    /// </summary>
    public static bool IsPolishNip(string? nip, bool? registeredInPoland = null)
    {
        var key = new string((nip ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        if (key.StartsWith("PL", StringComparison.Ordinal))
        {
            key = key[2..];
        }

        if (key.Length != 10 || !key.All(char.IsAsciiDigit))
        {
            return false;
        }

        return registeredInPoland ?? CustomerCreator.IsValidPolishNip(key);
    }

    /// <summary>
    /// Whether the supplier's registration country (<c>Podmiot.PanstwoRejestracji</c>) is Poland: by its EU code
    /// (<c>Panstwo.KodPanstwaUE</c>, ISO 3166, null outside the EU) or else its name (<c>Panstwo.Nazwa</c>). Null when
    /// neither is held (no country, or one that could not be read).
    /// </summary>
    public static bool? RegisteredInPoland(string? euCode, string? name)
    {
        if (!string.IsNullOrWhiteSpace(euCode))
        {
            return string.Equals(euCode.Trim(), "PL", StringComparison.OrdinalIgnoreCase);
        }

        return string.IsNullOrWhiteSpace(name) ? null : string.Equals(name.Trim(), "Polska", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Warnings that do not refuse.</summary>
    public static List<string> Warnings(Kind kind, DocumentFacts document, decimal grossChange, decimal? amountToPay, string? outsideKsefReason = null)
    {
        var warnings = new List<string>();
        if (kind == Kind.InvoiceCorrection && document.KsefNumber != null)
        {
            warnings.Add($"{Name(document)} came from KSeF ({document.KsefNumber}), but the request says the supplier's correction " +
                         $"is not in KSeF ({outsideKsefReason?.Trim() ?? "no reason given"}); if it reaches KSeF later, importing it in " +
                         "Nexo would duplicate this KFZ.");
        }

        if (kind == Kind.InvoiceCorrection && amountToPay is decimal toPay && Money2(Math.Abs(toPay)) != Money2(Math.Abs(grossChange)))
        {
            warnings.Add($"Nexo's amount to pay on the correction ({Money(toPay)}) differs from the gross change of the lines " +
                         $"({Money(grossChange)}).");
        }

        return warnings;
    }

    /// <summary>The documents the key may see by number and id; the others only counted.</summary>
    private static string List(IEnumerable<LinkedDocument> documents)
    {
        var all = documents.ToList();
        var shown = all.Where(d => d.Visible).Select(d => $"{d.Number ?? d.Symbol ?? "document"} ({d.Id})").ToList();
        var hidden = all.Count - shown.Count;
        if (hidden > 0)
        {
            shown.Add(hidden == 1 ? "one in a branch this API key cannot access" : $"{hidden} in branches this API key cannot access");
        }

        return string.Join(", ", shown);
    }

    private static string ProcessingName(byte status) => status switch
    {
        1 => "to process in accounting",
        2 => "to process in Subiekt",
        3 => "processed",
        4 => "processed by hand",
        6 => "rejected",
        _ => $"status {status}",
    };

    private static string Maybe(decimal? value) => value is decimal known ? Quantity(known) : "not read";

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
