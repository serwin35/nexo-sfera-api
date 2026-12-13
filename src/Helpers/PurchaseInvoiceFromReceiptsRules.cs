using System.Globalization;
using InsERT.Moria.Dokumenty.Logistyka;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Pure rules of <c>POST /api/documents/purchase-invoice/from-receipts</c>: a purchase invoice (FZ) realizing saved external
/// receipts (PZ). <see cref="PurchaseInvoiceFromReceipts"/> reads Nexo, fills the invoice and saves it.
/// </summary>
/// <remarks>
/// Every check here runs before <c>Zapisz()</c>; any refusal saves nothing. The invoice must realize every line of every
/// requested PZ and nothing else, in the PZ's branch, for the PZ's supplier, with the one deferred payment asked for.
/// </remarks>
public static class PurchaseInvoiceFromReceiptsRules
{
    /// <summary>The endpoint, relative to <c>/api/documents</c>; <c>GET /api/documents/capabilities</c> → <c>purchaseInvoiceFromReceipts</c>.</summary>
    public const string Endpoint = "purchase-invoice/from-receipts";

    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { Endpoint };

    /// <summary>Optional request fields, so a client can tell this bridge applies them.</summary>
    public static readonly IReadOnlyList<string> SupportedOptions = new[]
    {
        "mainReceiptId", "entryDate", "saleDate", "tradeTransactionSymbol", "additionalItems", "expectedTotalGross",
        "expectedAmountToPay", "tolerance", "notes", "validateOnly"
    };

    public const int MaxReceipts = 50;
    public const int MaxAdditionalItems = 50;
    public const int MaxExternalNumberLength = 64;
    public const int MaxDueDays = 3650;
    public const decimal MaxTolerance = 10.00m;

    /// <summary>The only currency handled: the PZ moved from ILUO are in PLN, and the bridge checks no exchange rates.</summary>
    public const string Currency = "PLN";

    private const string ReceiptSymbol = "PZ";

    /// <summary>A document linked to a PZ.</summary>
    public sealed record LinkedDocument(int Id, string? Symbol, string? Number);

    /// <summary>
    /// One line of a PZ: the line, its product, its quantity in the line's unit and in the product's base unit
    /// (<c>IloscWJednostceBazowej</c>; null: unknown).
    /// </summary>
    public sealed record ReceiptPosition(int Id, int? ProductId, decimal Quantity, decimal? BaseQuantity = null);

    /// <summary>
    /// A requested PZ as Nexo holds it, read in SQL. <see cref="Linked"/>: its <c>DokumentPowiazany</c> (the fill sets it
    /// on the PZ it invoices and skips a PZ that has one). <see cref="Associated"/>: documents associated with it
    /// (<c>Skojarzenie</c>, either end). <see cref="Corrections"/>: its corrections (KPZ, <c>DokumentKorygowanyId</c>).
    /// <see cref="InvoicingDeadline"/>: <c>DokumentPZ.TerminFakturowania</c>; null means Nexo will not invoice it.
    /// </summary>
    public sealed record ReceiptFacts(
        int Id,
        string? Symbol,
        string? Number,
        DateTime? IssueDate,
        string? ExternalNumber,
        int? SupplierId,
        string? SupplierName,
        int? WarehouseId,
        string? WarehouseSymbol,
        string? Branch,
        string? Currency,
        decimal TotalNet,
        decimal TotalGross,
        IReadOnlyList<ReceiptPosition> Positions,
        IReadOnlyList<LinkedDocument> RealizedBy,
        IReadOnlyList<LinkedDocument> Related,
        LinkedDocument? Linked = null,
        IReadOnlyList<LinkedDocument>? Associated = null,
        IReadOnlyList<LinkedDocument>? Corrections = null,
        DateTime? InvoicingDeadline = null);

    /// <summary>An FZ of the supplier, for the duplicate check by the supplier's invoice number.</summary>
    public sealed record SupplierInvoice(int Id, string? Number, string? ExternalNumber);

    /// <summary>
    /// One realization record of an invoice line (<c>PozycjaDokumentu.PozycjeRealizowane</c> holds
    /// <c>RealizacjaPozycji</c> records, not lines): the realized line by its navigation, else by its key, and the quantity
    /// the record holds (<c>RealizacjaPozycji.Ilosc</c>, base unit).
    /// </summary>
    /// <remarks>
    /// SDK 62.0.0.9537: on a PZ→FZ realization the record's quantity is 0 before <c>Zapisz()</c>. The fill creates the
    /// record through <c>KreatorRealizacji.Utworz</c>, which hands the quantity to the strategy;
    /// <c>StrategiaRealizacjiPrzyjeciaDoDZ.ObsluzDodawanieOverride</c> only adds the document links and never calls the
    /// base override that sets <c>Ilosc</c>. The quantity is therefore never evidence of coverage before the save.
    /// Production confirms it stays 0 after the save too: FZ 2023/01/2 (id 120677) for PZ MG/2023/01/2, 13.12.2026,
    /// <c>recordQuantity</c> 0.0 on every line.
    /// </remarks>
    public sealed record RealizationRef(int? RealizedLineId, int RealizedLineKey, decimal Quantity = 0m);

    /// <summary>
    /// A receipt line an invoice line realizes, with the quantity its records hold together (0 before the save on a PZ→FZ
    /// realization, see <see cref="RealizationRef"/>).
    /// </summary>
    public sealed record RealizedLine(int LineId, decimal Quantity);

    /// <summary>
    /// After the save, one requested PZ line as Nexo stored its realization by the new invoice: the line's quantity in the
    /// base unit, the invoice lines realizing it, the base-unit quantity of the invoice line when that line realizes only
    /// it, and what its realization records hold (<c>RealizacjaPozycji.Ilosc</c> added up).
    /// </summary>
    public sealed record SavedRealizationRow(
        int ReceiptId,
        int ReceiptLineId,
        decimal? BaseQuantity,
        IReadOnlyList<int> InvoiceLines,
        decimal? InvoicedBaseQuantity,
        decimal RecordQuantity);

    /// <summary>An FZ issued on the invoice's date, for the same-supplier, same-day, same-gross warning.</summary>
    public sealed record InvoiceOnDate(int Id, string? Number, string? SupplierNip, decimal Gross);

    /// <summary>A payment form as Nexo holds it; null flags are unknown.</summary>
    public sealed record PurchaseForm(int Id, string? Name, bool Active, bool? Deferred, bool? Purchase, string? Currency);

    /// <summary>A product named in <c>additionalItems</c>; <see cref="KeepsStock"/> is <c>RodzajAsortymentu.StanyMagazynowe</c>.</summary>
    public sealed record ProductFacts(int Id, string? Symbol, string? Name, bool? KeepsStock);

    /// <summary>
    /// One line of the invoice: what it realizes (<c>PozycjeRealizowane</c>), whether it was added, and its quantity in the
    /// product's base unit (<c>PozycjaDokumentu.IloscWJednostceBazowej</c>; null: unknown). Nexo sets the base-unit
    /// quantity as soon as the line's quantity or unit is set (<c>PozycjaDokumentuPart.PrzeliczIloscNaJednostkeBazowa</c>),
    /// so it is right before the save.
    /// </summary>
    public sealed record LineFacts(
        int LineNumber,
        int? ProductId,
        string? ProductSymbol,
        decimal Quantity,
        IReadOnlyList<RealizedLine> Realized,
        bool Additional,
        decimal? BaseQuantity = null);

    /// <summary>The filled invoice's header before the save.</summary>
    public sealed record HeaderFacts(
        string? Branch,
        int? SupplierId,
        int? WarehouseId,
        string? Currency,
        string? TradeTransactionSymbol,
        string? ExternalNumber,
        DateTime? IssueDate,
        DateTime? EntryDate,
        DateTime? SaleDate);

    /// <summary>
    /// Checks of the request alone, before Nexo is read. Empty when it is consistent. <paramref name="today"/>: the bridge
    /// host's date; an invoice cannot be issued after it.
    /// </summary>
    public static List<string> CheckRequest(PurchaseInvoiceFromReceiptsRequest request, DateTime today)
    {
        var errors = new List<string>();
        errors.AddRange(Unknown(request.UnknownFields, string.Empty));

        var ids = request.ReceiptIds ?? new List<int>();
        if (ids.Count == 0)
        {
            errors.Add("receiptIds: name at least one PZ.");
        }
        else if (ids.Count > MaxReceipts)
        {
            errors.Add($"receiptIds: at most {MaxReceipts} PZ in one invoice.");
        }

        if (ids.Any(id => id <= 0))
        {
            errors.Add("receiptIds: every id must be greater than 0.");
        }

        var repeated = ids.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).OrderBy(id => id).ToList();
        if (repeated.Count > 0)
        {
            errors.Add($"receiptIds: {string.Join(", ", repeated)} named more than once.");
        }

        if (request.MainReceiptId is int main && !ids.Contains(main))
        {
            errors.Add($"mainReceiptId: {main} is not one of receiptIds.");
        }

        if (request.IssueDate is not DateTime issue)
        {
            errors.Add("issueDate: required (the supplier's invoice date).");
        }
        else
        {
            CheckDate(errors, "issueDate", issue);
            NotAfterToday(errors, "issueDate", issue, today);
        }

        if (request.EntryDate is DateTime entry)
        {
            CheckDate(errors, "entryDate", entry);
            NotAfterToday(errors, "entryDate", entry, today);
            if (request.IssueDate is DateTime issued && entry.Date < issued.Date)
            {
                errors.Add($"entryDate: {Day(entry)} is before the issue date {Day(issued)}; an invoice is entered on or after its date.");
            }
        }

        if (request.SaleDate is DateTime sale)
        {
            CheckDate(errors, "saleDate", sale);
            NotAfterToday(errors, "saleDate", sale, today);
        }

        if (request.ExternalNumber == null)
        {
            if (!request.ValidateOnly)
            {
                errors.Add("externalNumber: required to save (the supplier's invoice number; a second FZ with it is refused).");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.ExternalNumber))
            {
                errors.Add("externalNumber: must not be empty (leave it out to keep Nexo's).");
            }
            else if (request.ExternalNumber.Trim().Length > MaxExternalNumberLength)
            {
                errors.Add($"externalNumber: at most {MaxExternalNumberLength} characters (Dokument.NumerZewnetrzny).");
            }
        }

        var byName = request.PaymentMethod != null;
        if (request.PaymentMethodId.HasValue == byName)
        {
            errors.Add("paymentMethodId, paymentMethod: send one of them (a deferred purchase form, e.g. Przelew).");
        }
        else if (request.PaymentMethodId is <= 0)
        {
            errors.Add("paymentMethodId: must be greater than 0.");
        }
        else if (byName && string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            errors.Add("paymentMethod: must not be empty.");
        }

        if (request.DueDate.HasValue == request.DueDays.HasValue)
        {
            errors.Add("dueDate, dueDays: send one of them.");
        }
        else if (request.DueDays is int days && (days < 0 || days > MaxDueDays))
        {
            errors.Add($"dueDays: must be between 0 and {MaxDueDays}.");
        }
        else if (request.DueDate is DateTime due)
        {
            CheckDate(errors, "dueDate", due);
        }

        if (request.TradeTransactionSymbol != null && string.IsNullOrWhiteSpace(request.TradeTransactionSymbol))
        {
            errors.Add("tradeTransactionSymbol: must not be empty (leave it out to keep Nexo's).");
        }

        var items = request.AdditionalItems ?? new List<PurchaseInvoiceAdditionalItem>();
        if (items.Count > MaxAdditionalItems)
        {
            errors.Add($"additionalItems: at most {MaxAdditionalItems}.");
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var name = $"additionalItems[{i}]";
            if (item == null)
            {
                errors.Add($"{name}: must not be null.");
                continue;
            }

            errors.AddRange(Unknown(item.UnknownFields, name + "."));
            if (item.ProductId.HasValue == (item.ProductSymbol != null))
            {
                errors.Add($"{name}.productId, {name}.productSymbol: send one of them.");
            }
            else if (item.ProductId is <= 0)
            {
                errors.Add($"{name}.productId: must be greater than 0.");
            }
            else if (item.ProductSymbol != null && string.IsNullOrWhiteSpace(item.ProductSymbol))
            {
                errors.Add($"{name}.productSymbol: must not be empty.");
            }

            if (item.Quantity <= 0)
            {
                errors.Add($"{name}.quantity: must be greater than 0.");
            }

            if (item.PriceNet is not decimal price)
            {
                errors.Add($"{name}.priceNet: required (net unit price).");
            }
            else if (price < 0)
            {
                errors.Add($"{name}.priceNet: must be 0 or more.");
            }
            else if (price != Math.Round(price, 2))
            {
                errors.Add($"{name}.priceNet: at most 2 decimal places.");
            }

            if (string.IsNullOrWhiteSpace(item.VatRate))
            {
                errors.Add($"{name}.vatRate: required (\"23\", \"8\", \"5\", \"0\", \"zw\", \"np\").");
            }
        }

        if (request.ExpectedTotalGross is decimal expected && expected != Math.Round(expected, 2))
        {
            errors.Add("expectedTotalGross: at most 2 decimal places.");
        }

        if (request.ExpectedAmountToPay is decimal toPay && toPay != Math.Round(toPay, 2))
        {
            errors.Add("expectedAmountToPay: at most 2 decimal places.");
        }

        var expectsAmount = request.ExpectedTotalGross.HasValue || request.ExpectedAmountToPay.HasValue;
        if (!expectsAmount && !request.ValidateOnly)
        {
            errors.Add("expectedTotalGross, expectedAmountToPay: send at least one to save (the invoice's gross, or the amount " +
                       "to pay, which differs from the gross for WNT); validateOnly may leave both out.");
        }

        if (request.Tolerance is decimal tolerance)
        {
            if (!expectsAmount)
            {
                errors.Add("tolerance: applies only with expectedTotalGross or expectedAmountToPay.");
            }
            else if (tolerance < 0 || tolerance > MaxTolerance)
            {
                errors.Add($"tolerance: must be between 0.00 and {Money(MaxTolerance)}.");
            }
            else if (tolerance != Math.Round(tolerance, 2))
            {
                errors.Add("tolerance: at most 2 decimal places.");
            }
        }

        return errors;
    }

    /// <summary>
    /// The PZ as Nexo holds them, against the request. A requested PZ that is missing or outside the API key's branches
    /// (<see cref="RequestBranch.Grants"/>) is answered exactly as a missing one (<see cref="RequestBranch.NotAccessible"/>),
    /// first and alone: <c>NotAccessible</c> is set and nothing else is said of it.
    /// </summary>
    public static (string? NotAccessible, List<string> Errors) CheckReceipts(
        IReadOnlyList<int> requestedIds,
        IReadOnlyCollection<ReceiptFacts> found,
        IReadOnlyCollection<string> grantedBranches)
    {
        var errors = new List<string>();
        var byId = found.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var id in requestedIds)
        {
            if (!byId.TryGetValue(id, out var receipt) || !RequestBranch.Grants(grantedBranches, receipt.Branch))
            {
                return (RequestBranch.NotAccessible("receiptIds", id), errors);
            }
        }

        var receipts = requestedIds.Select(id => byId[id]).ToList();
        foreach (var receipt in receipts)
        {
            var name = Name(receipt);
            if (!string.Equals(receipt.Symbol, ReceiptSymbol, StringComparison.Ordinal))
            {
                errors.Add($"receiptIds: {name} is not an external receipt (PZ).");
                continue;
            }

            if (receipt.RealizedBy.Count > 0)
            {
                errors.Add($"receiptIds: {name} is already realized by {Describe(receipt.RealizedBy)}.");
            }

            var invoices = receipt.Related.Concat(receipt.Associated ?? Array.Empty<LinkedDocument>())
                .Where(IsPurchaseInvoice)
                .Where(d => receipt.RealizedBy.All(r => r.Id != d.Id))
                .GroupBy(d => d.Id)
                .Select(g => g.First())
                .ToList();
            if (invoices.Count > 0)
            {
                errors.Add($"receiptIds: {name} is already linked to {Describe(invoices)}; a second invoice would count the purchase twice.");
            }

            if (receipt.Linked is { } linked)
            {
                errors.Add($"receiptIds: {name} is already linked to another document ({Describe(new[] { linked })}, " +
                           "DokumentPowiazany); refused as a precaution, so it is not invoiced twice.");
            }

            if (receipt.Corrections is { Count: > 0 } corrections)
            {
                errors.Add($"receiptIds: {name} is corrected by {Describe(corrections)}; corrected PZ are not supported yet " +
                           "(Nexo would realize the correction's lines, not the PZ's).");
            }

            if (receipt.InvoicingDeadline == null)
            {
                errors.Add($"receiptIds: {name} has no invoicing deadline (DokumentPZ.TerminFakturowania), so Nexo refuses to " +
                           "invoice it (DokumentNiePodlegaFakturowaniu); this endpoint does not set it.");
            }

            if (receipt.SupplierId == null)
            {
                errors.Add($"receiptIds: {name} has no supplier.");
            }

            if (!string.Equals(receipt.Currency ?? Currency, Currency, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"receiptIds: {name} is in {receipt.Currency}; only {Currency} receipts are handled (no exchange rates are checked).");
            }

            if (receipt.Positions.Count == 0)
            {
                errors.Add($"receiptIds: {name} has no lines.");
            }
        }

        Same(errors, receipts, r => r.SupplierId?.ToString(CultureInfo.InvariantCulture), r => r.SupplierName, "suppliers", "one invoice is for one supplier");
        Same(errors, receipts, r => r.WarehouseId?.ToString(CultureInfo.InvariantCulture), r => r.WarehouseSymbol, "warehouses", "one invoice is for one warehouse");
        Same(errors, receipts, r => r.Branch, r => r.Branch, "branches", "the invoice is entered in the branch of its receipts");
        return (null, errors);
    }

    /// <summary>
    /// The requested form among Nexo's forms: by id, or by exact name (case and outer spaces ignored). Several forms with that
    /// name: the only active one, else a refusal naming their ids.
    /// </summary>
    public static (PurchaseForm? Form, string? Refusal) ResolveForm(IReadOnlyCollection<PurchaseForm> forms, int? id, string? name)
    {
        if (id is int formId)
        {
            var byId = forms.FirstOrDefault(f => f.Id == formId);
            return byId == null
                ? (null, $"paymentMethodId: no payment form {formId} in Nexo (GET /api/dictionary/payment-methods).")
                : (byId, null);
        }

        var wanted = (name ?? string.Empty).Trim();
        var named = forms.Where(f => string.Equals(f.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0)
        {
            return (null, $"paymentMethod: no payment form named \"{wanted}\" in Nexo; send paymentMethodId (GET /api/dictionary/payment-methods).");
        }

        if (named.Count == 1)
        {
            return (named[0], null);
        }

        var active = named.Where(f => f.Active).ToList();
        return active.Count == 1
            ? (active[0], null)
            : (null, $"paymentMethod: {named.Count} payment forms are named \"{wanted}\" " +
                     $"(ids {string.Join(", ", named.Select(f => f.Id).OrderBy(x => x))}); send paymentMethodId.");
    }

    /// <summary>Whether the form can pay a purchase invoice later: active, deferred, for purchases, in PLN.</summary>
    public static List<string> CheckForm(PurchaseForm form)
    {
        var errors = new List<string>();
        var name = Label(form);
        if (!form.Active) errors.Add($"paymentMethod: {name} is inactive in Nexo.");
        if (form.Deferred != true)
        {
            errors.Add($"paymentMethod: {name} is not a deferred payment type in Nexo (TypPlatnosci.Odroczony); choose e.g. Przelew.");
        }

        if (form.Purchase == false) errors.Add($"paymentMethod: {name} is not for purchase documents in Nexo (TypPlatnosci.Zakupu).");
        if (form.Currency != null && !string.Equals(form.Currency, Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"paymentMethod: {name} is in {form.Currency}, the invoice in {Currency}.");
        }

        return errors;
    }

    /// <summary>"payment form 2 (Przelew)".</summary>
    public static string Label(PurchaseForm form) => $"payment form {form.Id} ({form.Name ?? "?"})";

    /// <summary>
    /// The form as <see cref="RequestedPaymentRules.CheckBeforeSave"/> takes it, to check the payment before the save the
    /// same way the sales endpoints do.
    /// </summary>
    public static RequestedPaymentRules.Form PaymentForm(PurchaseForm form) =>
        new(form.Id, form.Name ?? string.Empty, form.Active, form.Deferred, false);

    /// <summary>The payment fields of the request, for <see cref="RequestedPaymentRules.CheckBeforeSave"/>.</summary>
    public static RequestedPaymentRules.Request PaymentRequest(PurchaseInvoiceFromReceiptsRequest request) =>
        new(request.PaymentMethodId, request.PaymentMethod, true, request.DueDate, request.DueDays);

    /// <summary>
    /// The product of one additional line: found, keeping no stock. <paramref name="rateFound"/>: Nexo has the VAT rate.
    /// </summary>
    public static List<string> CheckAdditionalItem(int index, PurchaseInvoiceAdditionalItem item, ProductFacts? product, bool rateFound)
    {
        var errors = new List<string>();
        var name = $"additionalItems[{index}]";
        if (product == null)
        {
            errors.Add(item.ProductId is int id
                ? $"{name}.productId: no product {id} in Nexo."
                : $"{name}.productSymbol: no product \"{item.ProductSymbol}\" in Nexo.");
        }
        else if (product.KeepsStock != false)
        {
            errors.Add($"{name}: {product.Symbol} ({product.Id}) " +
                       (product.KeepsStock == true
                           ? "keeps stock; stock comes on the invoice only through a PZ. Only services and other non-stock products are added here."
                           : "has no known product kind, so it cannot be shown to keep no stock."));
        }

        if (!rateFound)
        {
            errors.Add($"{name}.vatRate: VAT rate \"{item.VatRate}\" not found in Nexo.");
        }

        return errors;
    }

    /// <summary>
    /// An FZ of the same supplier with the same invoice number (case and every whitespace ignored: "FV1/2023" is
    /// "fv 1/2023") already in Nexo: the refusal naming it, else null. <paramref name="externalNumber"/>: the requested
    /// number, else the one the fill set.
    /// </summary>
    public static string? DuplicateInvoice(IEnumerable<SupplierInvoice> supplierInvoices, string? externalNumber)
    {
        var wanted = NormalizeNumber(externalNumber);
        if (wanted.Length == 0)
        {
            return null;
        }

        var duplicates = supplierInvoices.Where(i => NormalizeNumber(i.ExternalNumber) == wanted).OrderBy(i => i.Id).ToList();
        return duplicates.Count == 0
            ? null
            : $"externalNumber: the supplier already has {string.Join(", ", duplicates.Select(d => $"{d.Number ?? "an FZ"} (id {d.Id})"))} " +
              $"with invoice number \"{externalNumber!.Trim()}\"; nothing was saved.";
    }

    /// <summary>
    /// A warning, not a refusal, when an FZ issued the same day for the same gross belongs to a supplier with the same NIP
    /// (any supplier card): possibly the same invoice under another number. Null when there is none or no NIP to compare.
    /// </summary>
    public static string? SameDayAndGross(IEnumerable<InvoiceOnDate> invoicesThatDay, string? supplierNip, DateTime issueDate, decimal gross)
    {
        var nip = Digits(supplierNip);
        if (nip.Length == 0)
        {
            return null;
        }

        var matches = invoicesThatDay
            .Where(i => Digits(i.SupplierNip) == nip && Money2(i.Gross) == Money2(gross))
            .OrderBy(i => i.Id)
            .ToList();
        return matches.Count == 0
            ? null
            : $"An FZ of a supplier with NIP {nip} issued {Day(issueDate)} for {Money(gross)} gross already exists: " +
              $"{string.Join(", ", matches.Select(m => $"{m.Number ?? "FZ"} (id {m.Id})"))}; check it is not the same invoice.";
    }

    /// <summary>
    /// The receipt lines an invoice line realizes, with the quantity: each realization record's realized line (as
    /// <see cref="RealizedLineIds"/>), the quantities of records naming the same line added up.
    /// </summary>
    public static List<RealizedLine> Realizations(IEnumerable<RealizationRef> records) =>
        records.Select(r => (Id: r.RealizedLineId ?? r.RealizedLineKey, r.Quantity))
            .Where(r => r.Id > 0)
            .GroupBy(r => r.Id)
            .Select(g => new RealizedLine(g.Key, g.Sum(r => r.Quantity)))
            .OrderBy(r => r.LineId)
            .ToList();

    /// <summary>
    /// The receipt lines an invoice line realizes: each realization record's realized line, by its navigation
    /// (<c>RealizacjaPozycji.PozycjaRealizowana</c>) when loaded, else by its key (<c>PozycjaRealizowanaId</c>). The
    /// record's own id is never a line id. Unset keys (0) are left out.
    /// </summary>
    public static List<int> RealizedLineIds(IEnumerable<RealizationRef> records) =>
        records.Select(r => r.RealizedLineId ?? r.RealizedLineKey).Where(id => id > 0).Distinct().OrderBy(id => id).ToList();

    /// <summary>
    /// Whether the filled lines realize exactly the requested PZ: every PZ line by one invoice line and for its whole
    /// quantity, nothing else, and the additional lines nothing. A line from the receipts without a realization record is
    /// an anomaly and refuses: an FZ saved without the links would not be seen by the realized-PZ guard, and a retry would
    /// invoice the PZ again. A partial realization refuses too: the invoice always covers its PZ in full.
    /// </summary>
    /// <remarks>
    /// The quantity covered is the invoice line's quantity in the base unit (<see cref="LineFacts.BaseQuantity"/>) against
    /// the PZ lines it realizes, never the realization records' quantity, which Nexo leaves at 0 before the save (see
    /// <see cref="RealizationRef"/>).
    /// </remarks>
    public static List<string> CheckRealization(
        IReadOnlyCollection<ReceiptFacts> receipts,
        IReadOnlyList<LineFacts> lines,
        int additionalRequested)
    {
        var errors = new List<string>();
        var additional = lines.Where(l => l.Additional).ToList();
        if (additional.Count != additionalRequested)
        {
            errors.Add($"lines: {additional.Count} additional line(s) on the invoice, {additionalRequested} requested.");
        }

        foreach (var line in additional.Where(l => l.Realized.Count > 0))
        {
            errors.Add($"lines: additional line {line.LineNumber} ({line.ProductSymbol}) realizes a receipt line.");
        }

        errors.AddRange(Coverage(receipts, lines.Where(l => !l.Additional).ToList(), beforeSave: true).Select(fact => $"lines: {fact}."));
        return errors;
    }

    /// <summary>
    /// After the save: the requested PZ against the saved invoice's lines and realization records, read back in SQL. Each
    /// statement means the saved invoice does not realize its PZ in full (<c>notKept</c>, 500): a PZ line it does not
    /// realize, one it realizes twice or for less or more than the line in the base unit, or records holding a quantity
    /// other than the line's base-unit quantity (<c>RealizacjaPozycji.Ilosc</c> is in the base unit, never in the line's
    /// unit; a line whose base-unit quantity is unknown is never covered by one). Records holding no quantity (0) are
    /// what Nexo keeps on a PZ→FZ realization (see <see cref="RealizationRef"/>) and pass. Lines without records are
    /// taken as the additional lines. <paramref name="saved"/>: "Saved FZ 2023/01/2 (id 123)".
    /// </summary>
    public static List<string> NotKeptRealization(string saved, IReadOnlyCollection<ReceiptFacts> receipts, IReadOnlyList<LineFacts> savedLines)
    {
        var linked = savedLines.Where(l => l.Realized.Count > 0).ToList();
        var facts = Coverage(receipts, linked, beforeSave: false);
        foreach (var (receipt, position) in receipts.SelectMany(r => r.Positions.Select(p => (r, p))).OrderBy(p => p.p.Id))
        {
            var held = linked.SelectMany(l => l.Realized.Where(r => r.LineId == position.Id)).Sum(r => r.Quantity);
            var baseQuantity = KnownBaseQuantity(position);
            if (held != 0m && !SameQuantity(held, baseQuantity))
            {
                facts.Add($"the realization records of line {position.Id} of {Name(receipt)} hold {Quantity(held)} of " +
                          $"{(baseQuantity is decimal known ? Quantity(known) : "an unknown base-unit quantity")} (RealizacjaPozycji.Ilosc)");
            }
        }

        return facts.Select(fact => $"{saved}, but {fact}.").ToList();
    }

    /// <summary>The <c>notKept</c> statement when the realization cannot be read back after the save.</summary>
    public static string RealizationReadBackFailed(string saved, int documentId) =>
        $"{saved}, but reading back how it realizes the receipts failed (see the bridge log); check GET /api/documents/{documentId} " +
        "(relatedDocuments) and the PZ in Subiekt before going on.";

    /// <summary>
    /// After the save: each requested PZ line, in the order of the request, with how the saved invoice realizes it (see
    /// <see cref="SavedRealizationRow"/>).
    /// </summary>
    public static List<SavedRealizationRow> SavedRealization(IReadOnlyList<ReceiptFacts> receipts, IReadOnlyList<LineFacts> savedLines) =>
        receipts.SelectMany(receipt => receipt.Positions.OrderBy(p => p.Id).Select(position =>
            {
                var on = savedLines.Where(l => l.Realized.Any(r => r.LineId == position.Id)).ToList();
                var invoiced = on.Count == 1 && on[0].Realized.Count == 1 ? on[0].BaseQuantity : null;
                var held = on.SelectMany(l => l.Realized.Where(r => r.LineId == position.Id)).Sum(r => r.Quantity);
                return new SavedRealizationRow(receipt.Id, position.Id, position.BaseQuantity, on.Select(l => l.LineNumber).ToList(), invoiced, held);
            }))
            .ToList();

    /// <summary>
    /// How the invoice lines taken from the receipts cover the requested PZ lines, as statements (empty: exactly). Each such
    /// line realizes requested PZ lines only, each PZ line is on exactly one invoice line, and the invoice line's quantity in
    /// the base unit equals the base-unit quantities of the PZ lines it realizes added up (one PZ line per invoice line
    /// without consolidation). A quantity that cannot be read, or a PZ line's base-unit quantity that is not positive
    /// while its quantity is (<see cref="KnownBaseQuantity"/>), refuses: coverage that cannot be shown is not assumed.
    /// </summary>
    private static List<string> Coverage(IReadOnlyCollection<ReceiptFacts> receipts, IReadOnlyList<LineFacts> fromReceipts, bool beforeSave)
    {
        var facts = new List<string>();
        var byPosition = receipts.SelectMany(r => r.Positions.Select(p => (Receipt: r, Position: p))).ToDictionary(p => p.Position.Id, p => p);
        var realizedBy = new Dictionary<int, List<int>>();
        foreach (var line in fromReceipts)
        {
            if (line.Realized.Count == 0)
            {
                facts.Add($"line {line.LineNumber} ({line.ProductSymbol}) realizes no receipt line");
            }

            foreach (var realized in line.Realized)
            {
                if (!byPosition.ContainsKey(realized.LineId))
                {
                    facts.Add($"line {line.LineNumber} ({line.ProductSymbol}) realizes line {realized.LineId} of a document that was not requested");
                    continue;
                }

                if (!realizedBy.TryGetValue(realized.LineId, out var list)) realizedBy[realized.LineId] = list = new List<int>();
                list.Add(line.LineNumber);
            }
        }

        foreach (var (positionId, entry) in byPosition.OrderBy(p => p.Key))
        {
            if (!realizedBy.TryGetValue(positionId, out var list))
            {
                facts.Add($"line {positionId} of {Name(entry.Receipt)} is not on the invoice");
            }
            else if (list.Count > 1)
            {
                facts.Add($"line {positionId} of {Name(entry.Receipt)} is on invoice lines {string.Join(", ", list)}");
            }
        }

        // The quantity of an invoice line against the PZ lines only it realizes; lines already refused above are not weighed.
        foreach (var line in fromReceipts)
        {
            var ids = line.Realized.Select(r => r.LineId).Distinct().OrderBy(id => id).ToList();
            if (ids.Count == 0 || ids.Any(id => !byPosition.ContainsKey(id) || realizedBy[id].Count > 1))
            {
                continue;
            }

            var covered = ids.Select(id => byPosition[id]).ToList();
            var what = covered.Count == 1
                ? $"line {ids[0]} of {Name(covered[0].Receipt)}"
                : $"lines {string.Join(", ", ids)} of {string.Join(", ", covered.Select(c => c.Receipt).Distinct().Select(Name))}";
            var bases = covered.Select(c => KnownBaseQuantity(c.Position)).ToList();
            var received = bases.All(b => b.HasValue) ? bases.Sum(b => b!.Value) : (decimal?)null;
            if (line.BaseQuantity is not decimal invoiced || received is not decimal expected)
            {
                facts.Add($"{what}: the base-unit quantity of {(received == null ? "the receipt line" : $"invoice line {line.LineNumber} ({line.ProductSymbol})")} " +
                          "is unknown, so its full realization cannot be shown");
            }
            else if (!SameQuantity(invoiced, expected))
            {
                var how = $"{what} {(covered.Count == 1 ? "is" : "are")} invoiced for {Quantity(invoiced)} of {Quantity(expected)} in the base unit " +
                          $"(invoice line {line.LineNumber})";
                facts.Add(invoiced < expected
                    ? $"{how}{(beforeSave ? "; a partial realization is refused" : ": a partial realization")}"
                    : $"{how}{(beforeSave ? "; an invoice for more than the PZ is refused" : ": more than the PZ")}");
            }
        }

        return facts;
    }

    /// <summary>
    /// Two quantities are the same when they round to the same value at the 6 decimal places Nexo stores (<c>Ilosc</c>,
    /// <c>IloscWJednostceBazowej</c>: decimal, scale 6; half away from zero, as SQL Server rounds a decimal to a smaller
    /// scale): a base-unit quantity computed in memory may carry more. Two stored values a millionth apart are two
    /// quantities. Null (unknown) is never the same.
    /// </summary>
    private static bool SameQuantity(decimal a, decimal? b) =>
        b is decimal other && Stored(a) == Stored(other);

    private static decimal Stored(decimal quantity) => Math.Round(quantity, 6, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The PZ line's base-unit quantity when it can stand for the line: null when it was not read, or when it is 0 or
    /// less while the line's own quantity is positive (a unit conversion Nexo did not finish, never a match for an invoice
    /// line of 0).
    /// </summary>
    private static decimal? KnownBaseQuantity(ReceiptPosition position) =>
        position.BaseQuantity is decimal value && (value > 0m || position.Quantity <= 0m) ? value : null;

    /// <summary>
    /// The header of the filled invoice against the request and the PZ: their branch, supplier, warehouse and currency,
    /// the requested trade transaction, external number and dates. A sale date the request left to Nexo must not be after
    /// <paramref name="today"/>. Empty when they match.
    /// </summary>
    public static List<string> CheckHeader(HeaderFacts header, PurchaseInvoiceFromReceiptsRequest request, ReceiptFacts main, DateTime today)
    {
        var errors = new List<string>();
        if (!string.IsNullOrEmpty(main.Branch) && !string.Equals(header.Branch, main.Branch, StringComparison.Ordinal))
        {
            errors.Add($"branch: Nexo put the invoice in branch {header.Branch ?? "(none)"}, its receipts are in branch {main.Branch}.");
        }

        if (header.SupplierId != main.SupplierId)
        {
            errors.Add($"supplier: the invoice is for supplier {header.SupplierId?.ToString(CultureInfo.InvariantCulture) ?? "(none)"}, " +
                       $"its receipts for {main.SupplierId?.ToString(CultureInfo.InvariantCulture) ?? "(none)"}.");
        }

        if (header.WarehouseId != main.WarehouseId)
        {
            errors.Add($"warehouse: the invoice is in warehouse {header.WarehouseId?.ToString(CultureInfo.InvariantCulture) ?? "(none)"}, " +
                       $"its receipts in {main.WarehouseSymbol ?? "(none)"} ({main.WarehouseId?.ToString(CultureInfo.InvariantCulture) ?? "none"}).");
        }

        if (!string.Equals(header.Currency ?? Currency, Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"currency: the invoice is in {header.Currency}, only {Currency} is handled.");
        }

        if (request.TradeTransactionSymbol is { } transaction && !string.Equals(header.TradeTransactionSymbol, transaction.Trim(), StringComparison.Ordinal))
        {
            errors.Add($"tradeTransactionSymbol: Nexo holds {header.TradeTransactionSymbol ?? "no transaction"}, the request {transaction.Trim()}.");
        }

        if (request.ExternalNumber is { } external && !string.Equals(header.ExternalNumber, external.Trim(), StringComparison.Ordinal))
        {
            errors.Add($"externalNumber: Nexo holds \"{header.ExternalNumber}\", the request \"{external.Trim()}\".");
        }

        Date(errors, "issueDate", header.IssueDate, request.IssueDate);
        Date(errors, "entryDate", header.EntryDate, request.EntryDate ?? request.IssueDate);
        if (request.SaleDate.HasValue)
        {
            Date(errors, "saleDate", header.SaleDate, request.SaleDate);
        }
        else if (header.SaleDate is DateTime filled && filled.Date > today.Date)
        {
            errors.Add($"saleDate: Nexo filled {Day(filled)}, after today ({Day(today)}); send saleDate.");
        }

        return errors;
    }

    /// <summary>
    /// One amount of the invoice against the expected one within the tolerance (default 0.00): the difference (Nexo minus
    /// expected) and the refusal, or (null, null) when nothing was expected. <paramref name="field"/> names the request
    /// field, <paramref name="what"/> the amount ("gross", "to pay").
    /// </summary>
    public static (decimal? Difference, string? Refusal) CheckAmount(string field, string what, decimal? expected, decimal? tolerance, decimal actual)
    {
        if (expected is not decimal wanted)
        {
            return (null, null);
        }

        var difference = Money2(actual) - Money2(wanted);
        var allowed = tolerance ?? 0m;
        return Math.Abs(difference) <= allowed
            ? (difference, null)
            : (difference, $"{field}: Nexo's invoice comes to {Money(actual)} {what}, expected {Money(wanted)} " +
                           $"(difference {Money(difference)}, tolerance {Money(allowed)}); nothing was saved. Lines from the PZ keep " +
                           "the PZ prices and cannot be changed here; transport or services missing from the PZ go in additionalItems. " +
                           "Corrected PZ (KPZ) are not supported yet.");
    }

    /// <summary>Warnings on totals that do not refuse: the lines from the PZ against the PZ totals.</summary>
    public static List<string> TotalWarnings(decimal receiptsNet, decimal receiptsGross, decimal linesNet, decimal linesGross)
    {
        var warnings = new List<string>();
        if (Money2(receiptsNet) != Money2(linesNet))
        {
            warnings.Add($"The lines from the receipts come to {Money(linesNet)} net, the receipts to {Money(receiptsNet)} net.");
        }

        if (Money2(receiptsGross) != Money2(linesGross))
        {
            warnings.Add($"The lines from the receipts come to {Money(linesGross)} gross, the receipts to {Money(receiptsGross)} gross " +
                         "(VAT counted on the invoice's totals, not line by line).");
        }

        return warnings;
    }

    /// <summary>
    /// A document the saved invoice realizes (<c>Dokument.DokumentyRealizowane</c>), with its type
    /// (<c>Konfiguracja.TypDokumentu</c>) and symbol, read back in SQL; the type is null when it could not be read.
    /// </summary>
    public sealed record RealizedDocument(int Id, int? DocumentType, string? Symbol);

    /// <summary>
    /// After the save: the documents Nexo says the invoice realizes, against the request. <c>NotKept</c> (500, saved, the
    /// id), as a line-level miss is: a requested PZ missing (the realized-PZ guard reads this link, so a retry would
    /// invoice the PZ again), an extra receipt (PZ or KPZ by type) or an extra document whose type cannot be read (fail
    /// closed). <c>Warnings</c>: an extra document of another type, such as the supplier order (ZD) behind a PZ.
    /// <paramref name="saved"/>: "Saved FZ 2023/01/2 (id 123)".
    /// </summary>
    public static (List<string> NotKept, List<string> Warnings) CheckSavedRealization(
        string saved, IReadOnlyCollection<int> requested, IReadOnlyCollection<RealizedDocument> realized)
    {
        var missing = requested.Except(realized.Select(r => r.Id)).OrderBy(id => id).ToList();
        var extra = realized.Where(r => !requested.Contains(r.Id)).OrderBy(r => r.Id).ToList();
        var receipts = extra.Where(r => IsReceiptType(r.DocumentType)).ToList();
        var unknown = extra.Where(r => r.DocumentType == null).ToList();
        var others = extra.Except(receipts).Except(unknown).ToList();
        var notKept = new List<string>();
        var warnings = new List<string>();
        if (missing.Count > 0)
        {
            notKept.Add($"{saved}, but Nexo does not show it realizing receipt(s) {string.Join(", ", missing)} (DokumentyRealizowane).");
        }

        if (receipts.Count > 0)
        {
            notKept.Add($"{saved}, but Nexo shows it realizing receipt(s) {string.Join(", ", receipts.Select(r => r.Id))} that were not " +
                        "requested (DokumentyRealizowane).");
        }

        if (unknown.Count > 0)
        {
            notKept.Add($"{saved}, but Nexo shows it realizing document(s) {string.Join(", ", unknown.Select(r => r.Id))} of a type that " +
                        "could not be read (DokumentyRealizowane).");
        }

        if (others.Count > 0)
        {
            warnings.Add($"{saved}; Nexo also shows it realizing document(s) " +
                         $"{string.Join(", ", others.Select(r => $"{r.Id} ({r.Symbol ?? "?"})"))} that are not receipts " +
                         "(DokumentyRealizowane), e.g. the supplier order behind a PZ; check it in Subiekt.");
        }

        return (notKept, warnings);
    }

    /// <summary>A PZ or KPZ by document type (<c>TypDokumentu.PrzyjecieZewnetrzne</c>, <c>KorektaPrzyjeciaZewnetrznego</c>).</summary>
    private static bool IsReceiptType(int? documentType) =>
        documentType == (int)TypDokumentu.PrzyjecieZewnetrzne || documentType == (int)TypDokumentu.KorektaPrzyjeciaZewnetrznego;

    /// <summary>The <c>notKept</c> statement when the documents the saved invoice realizes cannot be read back.</summary>
    public static string DocumentLinksReadBackFailed(string saved, int documentId) =>
        $"{saved}, but reading back the receipts it realizes (DokumentyRealizowane) failed (see the bridge log); check " +
        $"GET /api/documents/{documentId} (relatedDocuments) and the PZ in Subiekt before going on.";

    /// <summary>"PZ MG/2023/12/146 (id 103210)".</summary>
    public static string Name(ReceiptFacts receipt) =>
        string.IsNullOrEmpty(receipt.Number) ? $"document {receipt.Id}" : $"{receipt.Number} (id {receipt.Id})";

    private static bool IsPurchaseInvoice(LinkedDocument document) =>
        document.Symbol != null && document.Symbol.StartsWith("FZ", StringComparison.Ordinal);

    private static string Describe(IEnumerable<LinkedDocument> documents) =>
        string.Join(", ", documents.Select(d => $"{d.Number ?? d.Symbol ?? "a document"} (id {d.Id})"));

    private static void Same(
        List<string> errors,
        IReadOnlyCollection<ReceiptFacts> receipts,
        Func<ReceiptFacts, string?> key,
        Func<ReceiptFacts, string?> label,
        string what,
        string why)
    {
        var groups = receipts.GroupBy(r => key(r) ?? string.Empty).ToList();
        if (groups.Count > 1)
        {
            errors.Add($"receiptIds: the receipts have different {what} " +
                       $"({string.Join("; ", groups.Select(g => $"{label(g.First()) ?? "none"}: {string.Join(", ", g.Select(r => r.Id))}"))}); {why}.");
        }
    }

    private static void CheckDate(List<string> errors, string field, DateTime value)
    {
        if (value.Year < 2000 || value.Year > 2099)
        {
            errors.Add($"{field}: must be a date between 2000 and 2099.");
        }
    }

    private static void NotAfterToday(List<string> errors, string field, DateTime value, DateTime today)
    {
        if (value.Date > today.Date)
        {
            errors.Add($"{field}: {Day(value)} is after today ({Day(today)}).");
        }
    }

    private static string NormalizeNumber(string? number) =>
        new string((number ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    private static string Digits(string? value) => new string((value ?? string.Empty).Where(char.IsDigit).ToArray());

    private static string Quantity(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static void Date(List<string> errors, string field, DateTime? held, DateTime? requested)
    {
        if (requested is DateTime wanted && held?.Date != wanted.Date)
        {
            errors.Add($"{field}: Nexo holds {(held.HasValue ? Day(held.Value) : "no date")}, the request {Day(wanted)}.");
        }
    }

    private static IEnumerable<string> Unknown(Dictionary<string, System.Text.Json.JsonElement>? fields, string prefix) =>
        (fields ?? new Dictionary<string, System.Text.Json.JsonElement>()).Keys
        .OrderBy(key => key, StringComparer.Ordinal)
        .Select(key => $"{prefix}{key}: not applied by this endpoint.");

    private static decimal Money2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Money(decimal value) => Money2(value).ToString("0.00", CultureInfo.InvariantCulture);

    private static string Day(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
