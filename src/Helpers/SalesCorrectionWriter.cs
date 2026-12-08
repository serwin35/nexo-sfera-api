using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed correction of an existing sales document: an invoice correction (KFS) of an FS, or a receipt return (ZW) of a
/// PA, through <c>IKorektyDokumentowSprzedazy</c> and <c>IPozycjeKorektDokumentu.SprobujKorygowacPozycjeWedlugId</c>.
/// </summary>
/// <remarks>
/// <para>
/// All-or-nothing, fails loudly: every line names a position of the corrected document and Nexo must accept every
/// line, the issue date must stay where it was set, and a refused <c>Zapisz()</c> returns its validation errors. A field
/// this path cannot apply (correction reason, unit, price, buyer, warehouse, document number, number reservation) is
/// refused with its name, never ignored; a stated product (symbol or id) must be the product of the position.
/// </para>
/// <para>
/// A line states the quantity change (<c>quantityCorrection</c>); the quantity after the correction is the original
/// quantity plus the change and must not go below zero. ILUO keeps a correction line as the state after the correction,
/// so a full return is <c>quantityCorrection = -originalQuantity</c>.
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class SalesCorrectionWriter
{
    public enum Kind
    {
        InvoiceCorrection,
        ReceiptReturn,
    }

    /// <summary>A position of the corrected document; <paramref name="ProductId"/> is its <c>AsortymentAktualny.Id</c>.</summary>
    public sealed record OriginalLine(int Id, decimal Quantity, string? Symbol, int? ProductId = null);

    /// <summary>
    /// The old dynamic path (no <c>originalDocumentId</c>) needs a reason, as the request model required one before it
    /// became optional for the typed path (#67). Returns the error, or null when the request may go on.
    /// </summary>
    public static string? MissingReason(CreateCorrectionRequest request) =>
        string.IsNullOrWhiteSpace(request.CorrectionReason) ? ReasonRequired : null;

    /// <summary>The model's own wording before #67, so clients keep seeing the same refusal.</summary>
    public const string ReasonRequired = "The CorrectionReason field is required.";

    /// <summary>A position to correct and its quantity after the correction.</summary>
    public sealed record PlannedLine(int OriginalPositionId, decimal QuantityAfter);

    /// <summary>
    /// A line of the correction as Nexo holds it before the save: the position it corrects (of the corrected document)
    /// and the quantity before and after the correction.
    /// </summary>
    public sealed record CorrectionLine(int? OriginalPositionId, decimal QuantityBefore, decimal QuantityAfter);

    /// <summary>
    /// The correction must change exactly the planned positions: each to its planned quantity, every other one not at
    /// all. Checked before the save on what Nexo holds, not on what was asked: a receipt return starts as a return of the
    /// whole receipt (ILUO ZPA 24/08/000003 returned one position of PA 24/07/000024, ZW 2024/08/3 took back all three).
    /// Returns the reasons it does not (empty when it does).
    /// </summary>
    public static List<string> LineErrors(IReadOnlyCollection<PlannedLine> plan, IReadOnlyCollection<CorrectionLine> held)
    {
        var errors = new List<string>();
        var planned = plan.ToDictionary(l => l.OriginalPositionId, l => l.QuantityAfter);
        foreach (var lines in held.GroupBy(l => l.OriginalPositionId))
        {
            if (lines.Key == null)
            {
                errors.Add("a correction line names no corrected position");
                continue;
            }

            if (lines.Count() > 1)
            {
                errors.Add($"position {lines.Key}: Nexo holds {lines.Count()} correction lines for it");
                continue;
            }

            var line = lines.Single();
            if (planned.TryGetValue(lines.Key.Value, out var after))
            {
                if (line.QuantityAfter != after)
                {
                    errors.Add($"position {lines.Key}: Nexo has {line.QuantityAfter:0.######} after the correction, the request {after:0.######}");
                }
            }
            else if (line.QuantityAfter != line.QuantityBefore)
            {
                errors.Add($"position {lines.Key}: not in the request, but Nexo takes it from {line.QuantityBefore:0.######} " +
                           $"to {line.QuantityAfter:0.######}");
            }
        }

        foreach (var id in planned.Keys.Where(id => held.All(l => l.OriginalPositionId != id)))
        {
            errors.Add($"position {id}: Nexo holds no correction line for it");
        }

        return errors;
    }

    /// <summary>The quantity a held correction line must end with: the requested one, else the quantity before (no change).</summary>
    public static decimal TargetQuantity(int? positionId, decimal quantityBefore, IReadOnlyDictionary<int, decimal> planned) =>
        positionId.HasValue && planned.TryGetValue(positionId.Value, out var after) ? after : quantityBefore;

    /// <summary>The refusal of the path without an original document, which has no dry run.</summary>
    public const string DryRunNeedsOriginal = "dryRun: applies to a correction of an existing document (originalDocumentId) only";

    private static int? CorrectedPositionId(PozycjaKorekty line) => line.PozycjaOryginalna?.Id ?? line.PozycjaKorygowana?.Id;

    /// <summary>One step of the correction for the trace: every line (corrected position, product, before -> after).</summary>
    private static string Snapshot(string step, DokumentKDS dane)
    {
        var lines = dane.Pozycje.Select(p => p is PozycjaKorekty line
            ? $"{CorrectedPositionId(line)?.ToString() ?? "?"} {line.AsortymentAktualny?.Symbol} {line.IloscOryginalna:0.######}->{line.Ilosc:0.######}"
            : $"not a correction line: {p.AsortymentAktualny?.Symbol} {p.Ilosc:0.######}");
        return $"{step}: {string.Join("; ", lines)} | to pay {dane.KwotaDoZaplaty:0.00}";
    }

    /// <summary>Result of <see cref="Create"/>.</summary>
    public sealed class Outcome
    {
        public bool NotFound { get; init; }
        public bool DryRun { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();

        /// <summary>The correction lines after each step (see <see cref="CreateCorrectionRequest.DryRun"/>).</summary>
        public List<string> Trace { get; } = new();

        public dynamic? Document { get; init; }
        public bool Success => (DryRun || Document != null) && Errors.Count == 0;
    }

    /// <summary>Document symbols each kind corrects.</summary>
    public static string CorrectedSymbol(Kind kind) => kind == Kind.ReceiptReturn ? "PA" : "FS";

    /// <summary>
    /// Checks that need no SDK: there are lines, each names one position, and no line asks for a field this path
    /// cannot apply. Returns the errors (empty when the request may go on).
    /// </summary>
    public static List<string> CheckRequest(CreateCorrectionRequest request, Kind? kind = null)
    {
        var errors = new List<string>();
        if (kind == Kind.InvoiceCorrection && request.RefundPaymentMethodId.HasValue)
        {
            errors.Add("refundPaymentMethodId: applies to a receipt return (ZW) only");
        }

        if (!string.IsNullOrWhiteSpace(request.CorrectionReason))
        {
            errors.Add("correctionReason: not applied to a correction of an existing document yet; leave it empty");
        }

        // The corrected document fixes these; a value here would be ignored, so it is refused by name.
        const string ignored = "not applied to a correction of an existing document; the corrected document sets it";
        if (!string.IsNullOrWhiteSpace(request.OriginalDocumentNumber))
        {
            errors.Add($"originalDocumentNumber: {ignored} (originalDocumentId names it)");
        }

        if (request.CustomerId.HasValue)
        {
            errors.Add($"customerId: {ignored}");
        }

        if (!string.IsNullOrWhiteSpace(request.CustomerNIP))
        {
            errors.Add($"customerNIP: {ignored}");
        }

        if (!string.IsNullOrWhiteSpace(request.WarehouseSymbol))
        {
            errors.Add($"warehouseSymbol: {ignored}");
        }

        if (request.ReserveNumber)
        {
            errors.Add("reserveNumber: not applied to a correction of an existing document; Nexo numbers it on save");
        }

        if (request.Items == null || request.Items.Count == 0)
        {
            errors.Add("items: at least one corrected line is required");
            return errors;
        }

        var seen = new HashSet<int>();
        for (var i = 0; i < request.Items.Count; i++)
        {
            var item = request.Items[i];
            if (!item.OriginalPositionId.HasValue)
            {
                errors.Add($"items[{i}].originalPositionId is required for a correction of an existing document");
            }
            else if (!seen.Add(item.OriginalPositionId.Value))
            {
                errors.Add($"items[{i}].originalPositionId {item.OriginalPositionId} is corrected twice");
            }

            if (item.QuantityCorrection == 0)
            {
                errors.Add($"items[{i}].quantityCorrection is 0: the line changes nothing");
            }

            if (item.PriceNetCorrection.HasValue)
            {
                errors.Add($"items[{i}].priceNetCorrection: price corrections are not applied yet");
            }

            if (!string.IsNullOrWhiteSpace(item.Unit))
            {
                errors.Add($"items[{i}].unit: the unit of a corrected line cannot change here");
            }

            if (!string.IsNullOrWhiteSpace(item.ItemCorrectionReason))
            {
                errors.Add($"items[{i}].itemCorrectionReason: not applied yet; leave it empty");
            }
        }

        return errors;
    }

    /// <summary>
    /// Plans the lines against the positions of the corrected document (no SDK). A line must name a position of that
    /// document, match its product when it states one, and must not take the quantity below zero.
    /// </summary>
    public static (List<PlannedLine> Plan, List<string> Errors) Plan(IReadOnlyCollection<OriginalLine> originals,
        IReadOnlyList<CreateCorrectionItemRequest> items)
    {
        var byId = originals.ToDictionary(l => l.Id);
        var plan = new List<PlannedLine>();
        var errors = new List<string>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.OriginalPositionId.HasValue || !byId.TryGetValue(item.OriginalPositionId.Value, out var original))
            {
                errors.Add($"items[{i}].originalPositionId {item.OriginalPositionId} is not a position of the corrected document");
                continue;
            }

            var symbol = item.ProductSymbol?.Trim();
            if (!string.IsNullOrEmpty(symbol) && !string.Equals(symbol, original.Symbol, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"items[{i}].productSymbol {symbol} differs from position {original.Id} ({original.Symbol})");
                continue;
            }

            if (item.ProductId.HasValue && item.ProductId != original.ProductId)
            {
                errors.Add($"items[{i}].productId {item.ProductId} differs from position {original.Id} " +
                           $"({(original.ProductId.HasValue ? $"product {original.ProductId}" : "no product")})");
                continue;
            }

            var after = original.Quantity + item.QuantityCorrection;
            if (after < 0)
            {
                errors.Add($"items[{i}]: position {original.Id} has {original.Quantity}, a change of {item.QuantityCorrection} goes below zero");
                continue;
            }

            plan.Add(new PlannedLine(original.Id, after));
        }

        return (plan, errors);
    }

    /// <summary>
    /// The payment form a receipt return refunds by: the stated one, else the one form the receipt was paid with
    /// (ILUO ZPA 24/04/000001 = ZW 2024/04/1 went back by Przelewy24, like PA 2024/02/23). Returns the form id, or why
    /// none can be chosen.
    /// </summary>
    public static (int? FormId, string? Error) RefundForm(IReadOnlyCollection<int> receiptFormIds, int? requested)
    {
        if (requested.HasValue)
        {
            return (requested, null);
        }

        var forms = receiptFormIds.Distinct().ToList();
        return forms.Count switch
        {
            1 => (forms[0], null),
            0 => (null, "refundPaymentMethodId: the corrected receipt has no payment form; name the refund's"),
            _ => (null, $"refundPaymentMethodId: the corrected receipt was paid by {forms.Count} payment forms " +
                        $"({string.Join(", ", forms)}); name the refund's"),
        };
    }

    /// <summary>A payment of the corrected invoice: its form and whether it is deferred (<c>RodzajPlatnosci</c> 3).</summary>
    public sealed record OriginalPayment(int FormId, bool Deferred);

    /// <summary>
    /// The payment form an invoice correction's refund is deferred by, or null when none is needed. Nexo does not always
    /// add it: KFS 24/10/000001 (ILUO) of FS 2024/01/9 (Przelew, deferred, unpaid) was refused with "Suma płatności
    /// (0,00 PLN) nie jest równa kwocie do zwrotu (2 500,00 PLN)". Only the case that mirrors the invoice is handled: one
    /// deferred form on the invoice and no payment on the correction yet; anything else is refused, not guessed.
    /// </summary>
    public static (int? FormId, string? Error) InvoiceRefundForm(decimal toRefund, decimal paid,
        IReadOnlyCollection<OriginalPayment> originalPayments)
    {
        if (toRefund == 0m || RefundMismatch(paid, toRefund) == null)
        {
            return (null, null);
        }

        if (paid != 0m)
        {
            return (null, $"refund: Nexo set payments of {Math.Abs(paid):0.00} for an amount to refund of " +
                          $"{Math.Abs(toRefund):0.00}; not completed by the bridge");
        }

        var forms = originalPayments.Select(p => p.FormId).Distinct().ToList();
        if (forms.Count != 1)
        {
            return (null, $"refund: the corrected invoice has {forms.Count} payment forms; the refund's cannot be chosen");
        }

        if (!originalPayments.All(p => p.Deferred))
        {
            return (null, "refund: the corrected invoice was not paid by a deferred payment; only a deferred refund is " +
                          "added by the bridge");
        }

        return (forms[0], null);
    }

    /// <summary>
    /// The refund must equal the amount to refund: Nexo refuses the save otherwise ("Suma płatności (0,00 PLN) nie jest
    /// równa kwocie do zwrotu"). Compared without sign, as the SDK may keep either sign on a return. Null when it does.
    /// </summary>
    public static string? RefundMismatch(decimal paid, decimal toRefund)
    {
        if (toRefund == 0m)
        {
            return "refund: the receipt return has nothing to refund before the save";
        }

        return Math.Abs(Math.Abs(paid) - Math.Abs(toRefund)) < 0.005m
            ? null
            : $"refund: payments {Math.Abs(paid):0.00} differ from the amount to refund {Math.Abs(toRefund):0.00}";
    }

    /// <summary>
    /// The issue, entry and warehouse dates must stay on the stated day: the entry date sets the number's period, the
    /// warehouse date the day of the KWZ. Returns the reasons they did not (empty when all did).
    /// </summary>
    public static List<string> DateErrors(DateTime requested, DateTime? issued, DateTime? entered, DateTime? warehouse)
    {
        var errors = new List<string>();
        if (issued?.Date != requested.Date)
        {
            errors.Add($"issueDate: Nexo moved the issue date to {issued:yyyy-MM-dd}");
        }

        if (entered?.Date != requested.Date)
        {
            errors.Add($"issueDate: Nexo moved the entry date to {entered:yyyy-MM-dd}; the number would take that period");
        }

        if (warehouse?.Date != requested.Date)
        {
            errors.Add($"issueDate: Nexo moved the warehouse date to {warehouse:yyyy-MM-dd}; the KWZ would take that day");
        }

        return errors;
    }

    /// <summary>Creates and saves the correction; nothing is saved unless every step succeeded.</summary>
    public static Outcome Create(Uchwyt sfera, Kind kind, CreateCorrectionRequest request, ILogger logger)
    {
        var expected = CorrectedSymbol(kind);
        var id = request.OriginalDocumentId!.Value;
        var original = sfera.DokumentySprzedazy().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (original == null)
        {
            return new Outcome { NotFound = true, Message = $"Original document with ID {id} not found" };
        }

        if (!string.Equals(original.Symbol, expected, StringComparison.OrdinalIgnoreCase))
        {
            var refused = new Outcome { Message = $"Document {id} is {original.Symbol}; this endpoint corrects {expected}" };
            refused.Errors.Add($"originalDocumentId: {original.Symbol} cannot be corrected here");
            return refused;
        }

        var originals = original.Pozycje
            .Select(p => new OriginalLine(p.Id, p.Ilosc, p.AsortymentAktualny?.Symbol, p.AsortymentAktualny?.Id))
            .ToList();
        var (plan, planErrors) = Plan(originals, request.Items);
        if (planErrors.Count > 0)
        {
            var refused = new Outcome { Message = "The correction lines do not fit the corrected document" };
            refused.Errors.AddRange(planErrors);
            return refused;
        }

        var korekty = sfera.KorektyDokumentowSprzedazy();
        using var korekta = kind == Kind.ReceiptReturn
            ? korekty.UtworzZwrotDoParagonu(original)
            : korekty.UtworzKorekteFakturySprzedazy(original);
        var dane = korekta.Dane;
        var tag = kind == Kind.ReceiptReturn ? "ZW" : "KFS";

        if (request.IssueDate.HasValue)
        {
            dane.DataWydaniaWystawienia = request.IssueDate.Value;

            // Nexo numbers by the entry date: without it ILUO ZPA 24/06/000001 (17.06.2024) became ZW 2026/12/1, entered
            // and paid on the day of the transfer. The PA path sets it the same way.
            dane.DataWprowadzenia = request.IssueDate.Value;

            // The warehouse correction (KWZ) Nexo makes on save takes the warehouse date, which a correction inherits
            // from the corrected document: the KWZ of ZW 2026/12/1 took the goods back on 18.04.2024, the PA's day,
            // not on the day of the return. ZW 2024/04/1 (entered in Subiekt) has its KWZ on the return day.
            dane.SynchronizacjaDatyMagazynowej = (byte)SposobSynchronizacjiDatyMagazynowej.Brak;
            dane.DataMagazynowa = request.IssueDate.Value;
        }

        if (!string.IsNullOrEmpty(request.Notes))
        {
            dane.Uwagi = request.Notes;
        }

        // Nexo starts a correction with lines of its own: a receipt return as a return of the whole receipt (ZW 2024/08/3
        // took back all three positions of the PA when the request named one). Adding a line for a position that already
        // has one changes nothing (ZPA 24/09/000001: after WycofajKorekty the requested returns stayed at 1), so every
        // held line is set to its target - the requested quantity, else unchanged - and only a requested position with
        // no line is added.
        var trace = new List<string> { Snapshot("created", dane) };
        var planned = plan.ToDictionary(l => l.OriginalPositionId, l => l.QuantityAfter);
        var heldIds = new HashSet<int>();
        foreach (var line in dane.Pozycje.OfType<PozycjaKorekty>().ToList())
        {
            var positionId = CorrectedPositionId(line);
            if (positionId.HasValue)
            {
                heldIds.Add(positionId.Value);
            }

            var target = TargetQuantity(positionId, line.IloscOryginalna, planned);
            if (line.Ilosc != target)
            {
                line.Ilosc = target;
            }
        }

        var errors = new List<string>();
        foreach (var line in plan.Where(l => !heldIds.Contains(l.OriginalPositionId)))
        {
            var wynik = korekta.Pozycje.SprobujKorygowacPozycjeWedlugId(line.OriginalPositionId, line.QuantityAfter, out PozycjaKorekty _);
            if (wynik == null || !wynik.Wynik)
            {
                errors.Add($"position {line.OriginalPositionId}: {wynik?.Komunikat ?? "Nexo did not correct the position"}");
            }
        }

        (korekta as IPrzelicz)?.Przelicz();
        trace.Add(Snapshot("corrected", dane));

        if (errors.Count == 0)
        {
            var held = dane.Pozycje.OfType<PozycjaKorekty>()
                .Select(p => new CorrectionLine(CorrectedPositionId(p), p.IloscOryginalna, p.Ilosc))
                .ToList();
            errors.AddRange(LineErrors(plan, held));
        }

        if (request.IssueDate.HasValue)
        {
            errors.AddRange(DateErrors(request.IssueDate.Value, dane.DataWydaniaWystawienia, dane.DataWprowadzenia, dane.DataMagazynowa));
        }

        if (kind == Kind.ReceiptReturn && errors.Count == 0)
        {
            errors.AddRange(AddRefund(sfera, korekta, original, request.RefundPaymentMethodId));
            trace.Add(Snapshot("refund", dane));
        }

        if (kind == Kind.InvoiceCorrection && errors.Count == 0)
        {
            errors.AddRange(AddDeferredRefund(korekta, original));
            trace.Add(Snapshot("refund", dane));
        }

        // A KFS of a paper (non-KSeF) invoice stays paper: the SDK does not document that a correction takes the form of
        // the corrected invoice, so it is set here, guarded and read back like invoiceForm on sales-invoice.
        string? carriedForm = kind == Kind.InvoiceCorrection ? InvoiceForm.CarriedToCorrection(original.FormaFaktury) : null;
        if (carriedForm != null)
        {
            string? formError = InvoiceForm.Apply(dane, carriedForm);
            if (formError != null)
            {
                errors.Add(formError);
            }
        }

        // Nexo puts the correction in the corrected document's branch (DokumentPart.PrzepiszDoKorekty); anywhere else refuses it.
        if (RequestBranch.CheckInherited(dane, original, tag) is { } branchError)
        {
            errors.Add(branchError);
        }

        if (errors.Count > 0)
        {
            var refused = new Outcome { Message = $"The {tag} was not saved" };
            refused.Errors.AddRange(errors);
            refused.Trace.AddRange(trace);
            return refused;
        }

        if (request.DryRun)
        {
            var checkedOnly = new Outcome { DryRun = true, Message = $"Dry run: the {tag} passes every check; nothing was saved" };
            checkedOnly.Trace.AddRange(trace);
            return checkedOnly;
        }

        if (!korekta.Zapisz())
        {
            var refused = new Outcome { Message = $"Nexo refused the {tag}" };
            refused.Errors.AddRange(SdkErrors.Of(korekta));
            if (refused.Errors.Count == 0)
            {
                refused.Errors.Add("Nexo refused the save without naming a reason");
            }

            return refused;
        }

        logger.LogInformation("[{Tag}] Created a correction of document {OriginalId}, {Lines} line(s)", tag, id, plan.Count);
        return new Outcome { Document = dane, Message = $"{tag} created successfully" };
    }

    /// <summary>
    /// Pays the refund of a receipt return at once, by <see cref="RefundForm"/>, and checks it covers the amount to
    /// refund. Returns the reasons it could not (empty when the refund is in place).
    /// </summary>
    private static List<string> AddRefund(Uchwyt sfera, IKorektaDokumentuSprzedazy korekta, DokumentDS original, int? requested)
    {
        var receiptForms = original.PlatnosciDokumentow
            .Select(p => SdkMember.Read(() => p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id, null))
            .Where(formId => formId.HasValue)
            .Select(formId => formId!.Value)
            .ToList();
        var (chosen, error) = RefundForm(receiptForms, requested);
        if (error != null)
        {
            return new List<string> { error };
        }

        var form = sfera.FormyPlatnosci().Dane.Wszystkie().FirstOrDefault(f => f.Id == chosen);
        if (form == null)
        {
            return new List<string> { $"refundPaymentMethodId: payment form {chosen} not found" };
        }

        if (!korekta.Platnosci.CzyMoznaDodacPlatnosc(form))
        {
            return new List<string> { $"refundPaymentMethodId: Nexo does not allow payment form {form.Nazwa} ({form.Id}) on this receipt return" };
        }

        // Totals first, so the payment (no amount given) takes the whole amount to refund.
        (korekta as IPrzelicz)?.Przelicz();
        var added = korekta.Platnosci.DodajPlatnoscNatychmiastowa(form);

        // Read back like ShopSaleCreator: the collection may not list the new payment before the save.
        var payments = korekta.Dane.PlatnosciDokumentow.Concat(new[] { added }).Distinct().ToList();
        var mismatch = RefundMismatch(payments.Sum(p => p.KwotaDokumentu), korekta.Dane.KwotaDoZaplaty);
        return mismatch == null ? new List<string>() : new List<string> { mismatch };
    }

    /// <summary>
    /// Defers the refund of an invoice correction by the corrected invoice's deferred payment form when Nexo left the
    /// correction without payments (<see cref="InvoiceRefundForm"/>), and checks it covers the amount to refund. Returns
    /// the reasons it could not (empty when the payments are in place or none is needed).
    /// </summary>
    private static List<string> AddDeferredRefund(IKorektaDokumentuSprzedazy korekta, DokumentDS original)
    {
        (korekta as IPrzelicz)?.Przelicz();
        var originalPayments = original.PlatnosciDokumentow
            .Select(p => new
            {
                FormId = SdkMember.Read(() => p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id, null),
                Deferred = SdkMember.Read(() => (int)p.RodzajPlatnosci == 3, false),
            })
            .Where(p => p.FormId.HasValue)
            .Select(p => new OriginalPayment(p.FormId!.Value, p.Deferred))
            .ToList();
        var paid = korekta.Dane.PlatnosciDokumentow.Sum(p => p.KwotaDokumentu);
        var (formId, error) = InvoiceRefundForm(korekta.Dane.KwotaDoZaplaty, paid, originalPayments);
        if (error != null)
        {
            return new List<string> { error };
        }

        if (formId == null)
        {
            return new List<string>();
        }

        var form = original.PlatnosciDokumentow.Select(p => p.FormaPlatnosci).First(f => f != null && f.Id == formId);
        if (!korekta.Platnosci.CzyMoznaDodacPlatnosc(form))
        {
            return new List<string> { $"refund: Nexo does not allow payment form {form.Nazwa} ({form.Id}) on this correction" };
        }

        var added = korekta.Platnosci.DodajPlatnoscOdroczona(form);
        var payments = korekta.Dane.PlatnosciDokumentow.Concat(added).Distinct().ToList();
        var mismatch = RefundMismatch(payments.Sum(p => p.KwotaDokumentu), korekta.Dane.KwotaDoZaplaty);
        return mismatch == null ? new List<string>() : new List<string> { mismatch };
    }
}
