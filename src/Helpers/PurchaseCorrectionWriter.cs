using System.Linq.Expressions;
using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Numeracja;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.PurchaseCorrectionRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed purchase corrections: a KFZ of a saved FZ and a KPZ of a saved PZ that no FZ realizes. All or nothing, with a
/// read-back of every line before the save and of the saved lines after it.
/// </summary>
/// <remarks>
/// <para>
/// SDK 62.0.0.9537 members: <c>KorektyDokumentowZakupu().UtworzKorekteFakturyZakupu(DokumentDZ)</c> →
/// <c>IKorektaDokumentuZakupu</c>; <c>KorektyPrzyjecZewnetrznych().UtworzKorektePrzyjeciaZewnetrznego(DokumentPZ)</c> →
/// <c>IKorektaPrzyjeciaZewnetrznego</c>; both carry <c>Pozycje</c> (<c>IPozycjeKorektDokumentu</c>:
/// <c>SprobujKorygowacPozycjeWedlugId(int, decimal, out PozycjaKorekty)</c> and, with a new price,
/// <c>SprobujKorygowacPozycjeWedlugId(int, string, decimal?, decimal, out PozycjaKorekty)</c>, <c>Dodaj(Asortyment, decimal,
/// JednostkaMiaryAsortymentu)</c>), <c>Braki</c>, <c>IPrzelicz.Przelicz()</c>, <c>IObiektNumerowany</c>,
/// <c>MoznaZapisac</c>/<c>Bledy</c>/<c>Zapisz()</c>. A line of a correction holds the state after it (<c>Ilosc</c>,
/// <c>Cena</c>, <c>Wartosc</c>) next to the state before (<c>IloscOryginalna</c>, <c>CenaOryginalna</c>,
/// <c>WartoscOryginalna</c>) and the change (<c>WartoscRoznica</c>).
/// </para>
/// <para>
/// The product swap (a new line, <c>Dodaj</c>, next to the replaced position taken to 0) is [unverified] on a real FZ/PZ:
/// Nexo has a message for fields that cannot change on a line the corrected document did not have
/// (<c>ZablokowaneGdyNowaPozycjaNaKorekcie</c>) and blocks new lines only on collective corrections, so the price, unit,
/// VAT rate and warehouse of the new line are read back and anything Nexo did not keep refuses the save.
/// </para>
/// <para>
/// The number before the save is predicted (<c>ZrodloNumerowRezerwujace.PodajPrzewidywanyNumer</c>); nothing here
/// reserves one. Must run on the SDK thread.
/// </para>
/// </remarks>
public static class PurchaseCorrectionWriter
{
    /// <summary>How a request ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>Saved (201), or checked without saving (200).</summary>
        Ok,

        /// <summary>The corrected document is missing or outside the API key's branches (404).</summary>
        NotFound,

        /// <summary>The corrected document does not have <c>expectedNumber</c> (409).</summary>
        NotAsExpected,

        /// <summary>Refused, nothing saved (400).</summary>
        Refused,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>Saved, but the saved lines differ from the request or could not be read back (500).</summary>
        NotKept,
    }

    /// <summary>Result of <see cref="Create"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public PurchaseCorrectionDto? Result { get; init; }
    }

    /// <summary>The corrected document as read, with its entity and positions.</summary>
    private sealed record Corrected(Rules.DocumentFacts Facts, Dokument Entity, List<PozycjaDokumentu> Positions);

    /// <summary>The opened correction, whichever its kind.</summary>
    private sealed class Opened : IDisposable
    {
        public required IObiektBiznesowy BusinessObject { get; init; }
        public required IPozycjeKorektDokumentu Lines { get; init; }
        public required Dokument Header { get; init; }
        public required IBraki Shortages { get; init; }

        /// <summary>The payments of a KFZ; a KPZ has none.</summary>
        public IPlatnosciNaDokumencie? Payments { get; init; }

        public void Dispose() => (BusinessObject as IDisposable)?.Dispose();
    }

    /// <summary>
    /// Checks, calculates and (unless <c>validateOnly</c>) saves the correction. <paramref name="grantedBranches"/>: the
    /// API key's branches (<see cref="RequestBranch.Granted"/>); a document outside them answers as one Nexo does not hold.
    /// </summary>
    public static Outcome Create(
        Uchwyt sfera,
        Rules.Kind kind,
        PurchaseCorrectionRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var id = request.OriginalDocumentId!.Value;
        var tag = Rules.Tag(kind);
        var result = new PurchaseCorrectionDto { Kind = tag, ValidateOnly = request.ValidateOnly, CorrectedDocumentId = id };

        var corrected = kind == Rules.Kind.InvoiceCorrection ? ReadInvoice(sfera, id, grantedBranches) : ReadReceipt(sfera, id, grantedBranches);
        if (corrected == null)
        {
            return OtherDocument(sfera, kind, id, grantedBranches, result);
        }

        var facts = corrected.Facts;
        if (!RequestBranch.Grants(grantedBranches, facts.Branch))
        {
            return NotAccessible(id);
        }

        result.CorrectedDocumentNumber = facts.Number;
        result.CorrectedDocumentSymbol = facts.Symbol;
        result.SupplierId = facts.SupplierId;
        result.SupplierName = SdkMember.Text(() => corrected.Entity.Podmiot?.NazwaSkrocona);
        result.BranchSymbol = facts.Branch;
        result.Booking = new DocumentBookingDto { Status = facts.BookingStatus };

        if (Rules.CheckExpected(request, facts) is { } notExpected)
        {
            var outcome = new Outcome { Status = Status.NotAsExpected, Message = $"{Rules.Name(facts)} does not have the expected number; nothing was opened", Result = result };
            outcome.Errors.Add(notExpected);
            return outcome;
        }

        var checks = new List<string>();
        checks.AddRange(Rules.CheckDocument(kind, facts));
        checks.AddRange(Rules.CheckDates(kind, request, facts));
        var correctedLock = PeriodLock.Read(sfera, corrected.Entity);
        result.PeriodLock = LockDto(correctedLock);
        checks.AddRange(Rules.CheckLock($"originalDocumentId: {Rules.Name(facts)}", correctedLock, facts.IssueDate, facts.EntryDate, corrected: true));
        if (kind == Rules.Kind.InvoiceCorrection
            && Rules.DuplicateCorrection(SupplierCorrections(sfera, facts.SupplierId, grantedBranches), request.ExternalNumber) is { } duplicate)
        {
            checks.Add(duplicate);
        }

        if (kind == Rules.Kind.InvoiceCorrection)
        {
            if (Rules.CheckWarehouseLock(correctedLock, Rules.WarehouseDay(request)) is { } warehouseLocked)
            {
                checks.Add(warehouseLocked);
            }

            checks.AddRange(KsefChecks(sfera, request, corrected, grantedBranches, result));
        }

        if (checks.Count > 0)
        {
            return Refused($"The {tag} cannot be made; nothing was opened", checks, result);
        }

        var originals = corrected.Positions.Select(p => Original(p, corrected.Entity)).ToList();
        var items = request.Items!;
        var (plan, planErrors) = Rules.Plan(originals, items, facts.GrossCalculation);
        if (planErrors.Count > 0)
        {
            return Refused($"The {tag} lines do not fit {Rules.Name(facts)}; nothing was opened", planErrors, result);
        }

        var byId = originals.ToDictionary(o => o.Id);
        var products = new Dictionary<Rules.NewLine, Asortyment>();
        var productErrors = new List<string>();
        foreach (var line in plan.NewLines)
        {
            var product = FindProduct(sfera, line);
            productErrors.AddRange(Rules.CheckNewProduct(line, product == null ? null : ProductFacts(product), byId[line.ReplacesPositionId]));
            if (product != null)
            {
                products[line] = product;
            }
        }

        if (productErrors.Count > 0)
        {
            return Refused($"The {tag} lines do not fit {Rules.Name(facts)}; nothing was opened", productErrors, result);
        }

        Opened opened;
        try
        {
            opened = Open(sfera, kind, corrected.Entity);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[{Tag}] Opening a correction of {Id} failed", tag, id);
            return Refused($"Nexo refused to start a {tag} of {Rules.Name(facts)}; nothing was saved",
                new List<string> { SdkRejection.Text(ex, logger, $"[{tag}] Opening a correction of {id}") }, result);
        }

        using (opened)
        {
            return Correct(sfera, kind, request, corrected, opened, plan, originals, products, result, logger);
        }
    }

    private static Outcome Correct(
        Uchwyt sfera,
        Rules.Kind kind,
        PurchaseCorrectionRequest request,
        Corrected corrected,
        Opened opened,
        Rules.LinePlan plan,
        List<Rules.OriginalLine> originals,
        Dictionary<Rules.NewLine, Asortyment> products,
        PurchaseCorrectionDto result,
        ILogger logger)
    {
        var tag = Rules.Tag(kind);
        var header = opened.Header;
        try
        {
            if (Check(sfera, kind, request, corrected, opened, plan, originals, products, result, logger) is { } refused)
            {
                return refused;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Before Zapisz(): whatever threw (Przelicz, a read), nothing was saved.
            logger.LogWarning(ex, "[{Tag}] Calculating a correction of {Id} failed", tag, corrected.Facts.Id);
            return Refused($"Nexo failed while calculating the {tag}; nothing was saved",
                new List<string> { SdkRejection.Text(ex, logger, $"[{tag}] Calculating a correction of {corrected.Facts.Id}") }, result);
        }

        if (request.ValidateOnly)
        {
            return new Outcome
            {
                Status = Status.Ok,
                Message = $"Validate only: the {tag} passes every check; nothing was saved and no number was taken",
                Result = result,
            };
        }

        bool saved;
        try
        {
            saved = opened.BusinessObject.Zapisz();
        }
        catch (Exception ex)
        {
            // Not retried: a fiscal write. The client reads the corrected document before trying again.
            var failed = new Outcome
            {
                Status = Status.SaveFailed,
                Message = $"Saving the {tag} failed; read GET /api/documents/{corrected.Facts.Id} (relatedDocuments) before trying again",
                Result = result,
            };
            failed.Errors.Add("Zapisz() threw: " +
                ServerError.Logged(logger, ex, $"[{tag}] Zapisz() threw for a correction of {corrected.Facts.Id}"));
            return failed;
        }

        if (!saved)
        {
            var reasons = SdkErrors.Of(opened.BusinessObject);
            if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
            return Refused($"Nexo refused to save the {tag}; nothing was saved", reasons, result);
        }

        result.Saved = true;
        result.DocumentId = header.Id;
        result.Number = SdkMember.Text(() => header.NumerWewnetrzny?.PelnaSygnatura);
        result.NumberIsPreview = false;
        logger.LogInformation("[{Tag}] Created {Number} ({SavedId}) correcting {Id}, {Lines} line(s), {Added} new; outside KSeF: {Reason}",
            tag, result.Number, header.Id, corrected.Facts.Id, plan.Lines.Count, plan.NewLines.Count, result.OutsideKsefReason ?? "-");

        var notKept = ReadBack(sfera, header.Id, plan, originals, logger);
        if (notKept.Count > 0)
        {
            var outcome = new Outcome
            {
                Status = Status.NotKept,
                Message = $"{tag} {result.Number} ({header.Id}) was saved, but its saved lines differ from the request; check it in Nexo",
                Result = result,
            };
            outcome.Errors.AddRange(notKept);
            return outcome;
        }

        return new Outcome { Status = Status.Ok, Message = $"{tag} {result.Number} created", Result = result };
    }

    /// <summary>
    /// Sets the correction, lets Nexo calculate it and checks it against the request. Returns the refusal, or null when it
    /// may be saved. Nothing here saves.
    /// </summary>
    private static Outcome? Check(
        Uchwyt sfera,
        Rules.Kind kind,
        PurchaseCorrectionRequest request,
        Corrected corrected,
        Opened opened,
        Rules.LinePlan plan,
        List<Rules.OriginalLine> originals,
        Dictionary<Rules.NewLine, Asortyment> products,
        PurchaseCorrectionDto result,
        ILogger logger)
    {
        var tag = Rules.Tag(kind);
        var header = opened.Header;
        result.Trace.Add(Snapshot("created", header));

        try
        {
            SetHeader(kind, request, header);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[{Tag}] Setting the header failed", tag);
            return Refused($"Nexo refused the {tag}'s dates or numbers; nothing was saved",
                new List<string> { SdkRejection.Text(ex, logger, $"[{tag}] Setting the header") }, result);
        }

        var errors = new List<string>();
        errors.AddRange(Rules.CheckLock(tag, PeriodLock.Read(sfera, header), header.DataWydaniaWystawienia, header.DataWprowadzenia, corrected: false));
        var warehouseDay = Rules.WarehouseDay(request);
        var stockBefore = ReadStockBefore(sfera, corrected, plan, warehouseDay);
        errors.AddRange(SetLines(opened, plan, products, logger));
        (opened.BusinessObject as IPrzelicz)?.Przelicz();
        result.Trace.Add(Snapshot("corrected", header));

        var held = header.Pozycje.OfType<PozycjaKorekty>().ToList();
        Fill(result, kind, header, held, plan);
        if (errors.Count == 0)
        {
            errors.AddRange(Rules.LineErrors(plan, held.Select(Held).ToList(), originals));
            errors.AddRange(DateErrors(kind, request, header));
        }

        if (kind == Rules.Kind.InvoiceCorrection && result.ChangeSource != Rules.VatTableSource)
        {
            errors.Add(Rules.NoVatTable);
        }
        else if (result.ChangeSource == Rules.VatTableSource && (kind == Rules.Kind.InvoiceCorrection
                     ? Rules.CheckDocumentChange("gross", result.LinesGrossChange, result.GrossChange, ChangedLines(result), result.Vat.Count)
                     : Rules.CheckDocumentChange("net", result.LinesNetChange, result.NetChange, ChangedLines(result), result.Vat.Count)) is { } apart)
        {
            errors.Add(apart);
        }

        if (errors.Count == 0)
        {
            var (needs, deliveries) = StockNeeds(corrected, held, stockBefore, result);
            errors.AddRange(Rules.CheckStock(needs, warehouseDay));
            errors.AddRange(Rules.CheckDeliveries(deliveries, warehouseDay));
            result.Shortages.AddRange(Shortages(opened.Shortages));
            if (result.Shortages.Count > 0)
            {
                errors.Add($"stock: Nexo reports goods missing for the {tag}: {string.Join("; ", result.Shortages)}.");
            }
        }

        var (difference, changeRefusal) = kind == Rules.Kind.InvoiceCorrection
            ? Rules.CheckChange("expectedGrossChange", "gross", request.ExpectedGrossChange, request.Tolerance, result.GrossChange)
            : Rules.CheckChange("expectedNetChange", "net", request.ExpectedNetChange, request.Tolerance, result.NetChange);
        result.ChangeDifference = difference;
        if (changeRefusal != null)
        {
            errors.Add(changeRefusal);
        }

        result.Warnings.AddRange(Rules.Warnings(kind, corrected.Facts, result.GrossChange, result.AmountToPay, request.OutsideKsefReason));

        // Nexo puts the correction in the corrected document's branch (DokumentPart.PrzepiszDoKorekty); anywhere else refuses it.
        if (RequestBranch.CheckInherited(header, corrected.Entity, tag) is { } branchError)
        {
            errors.Add(branchError);
        }

        if (errors.Count == 0 && opened.Payments != null)
        {
            errors.AddRange(AddDeferredPayment(opened.Payments, header, corrected.Entity, out var heldPayments));
            result.Trace.Add(Rules.PaymentTrace(
                heldPayments.Select(p => new Rules.HeldPayment(p.FormaPlatnosci?.Nazwa, p.FormaPlatnosci?.Id, p.KwotaDokumentu, p.Termin)).ToList(),
                header.KwotaDoZaplaty));
        }

        // What Nexo holds before its whole validation; a refusal carries it as before.
        result.NexoMessages.AddRange(SdkErrors.Of(opened.BusinessObject));
        result.Number = SdkMember.Text(() => (opened.BusinessObject as IObiektNumerowany)?.ZrodloNumerowRezerwujace?.PodajPrzewidywanyNumer(header)?.ToString());
        result.NumberIsPreview = true;

        if (errors.Count > 0)
        {
            return Refused($"The {tag} does not match the request; nothing was saved", errors, result);
        }

        if (SdkMember.Read<bool?>(() => opened.BusinessObject.MoznaZapisac, null) == false)
        {
            var pending = SdkErrors.Of(opened.BusinessObject);
            if (pending.Count == 0) pending.Add($"Nexo says the {tag} cannot be saved without naming a reason.");
            return Refused($"Nexo reports errors on the {tag}; nothing was saved", pending, result);
        }

        // Nexo's info and warnings, read from the entities: Bledy holds only entities with an error.
        result.NexoMessages.AddRange(SdkErrors.Notes(opened.BusinessObject).Except(result.NexoMessages).ToList());
        return null;
    }

    /// <summary>
    /// Defers the amount of the KFZ by the corrected FZ's deferred payment form when Nexo left the correction without
    /// payments, as <see cref="SalesCorrectionWriter"/> does for a KFS: Nexo refuses the save otherwise ("Suma płatności
    /// (0,00 PLN) nie jest równa kwocie do zwrotu"). Returns the reasons it could not (empty when the payments are in
    /// place or none is needed); <paramref name="held"/>: the correction's payments after it, for the trace.
    /// </summary>
    private static List<string> AddDeferredPayment(
        IPlatnosciNaDokumencie payments, Dokument header, Dokument original, out List<PlatnoscDokumentu> held)
    {
        held = header.PlatnosciDokumentow.ToList();
        var originalPayments = original.PlatnosciDokumentow
            .Where(p => p.FormaPlatnosci != null)
            .Select(p => new SalesCorrectionWriter.OriginalPayment(p.FormaPlatnosci.Id, (int)p.RodzajPlatnosci == 3))
            .ToList();
        var paid = header.PlatnosciDokumentow.Sum(p => p.KwotaDokumentu);
        var (formId, error) = SalesCorrectionWriter.InvoiceRefundForm(header.KwotaDoZaplaty, paid, originalPayments);
        if (error != null)
        {
            return new List<string> { error };
        }

        if (formId == null)
        {
            return new List<string>();
        }

        var form = original.PlatnosciDokumentow.Select(p => p.FormaPlatnosci).First(f => f != null && f.Id == formId);
        if (!payments.CzyMoznaDodacPlatnosc(form))
        {
            return new List<string> { $"refund: Nexo does not allow payment form {form.Nazwa} ({form.Id}) on this correction" };
        }

        // Read back with the added ones: the collection may not list a new payment before the save.
        var added = payments.DodajPlatnoscOdroczona(form);
        held = header.PlatnosciDokumentow.Concat(added).Distinct().ToList();
        var mismatch = SalesCorrectionWriter.RefundMismatch(held.Sum(p => p.KwotaDokumentu), header.KwotaDoZaplaty);
        return mismatch == null ? new List<string>() : new List<string> { mismatch };
    }

    private static Opened Open(Uchwyt sfera, Rules.Kind kind, Dokument entity)
    {
        if (kind == Rules.Kind.InvoiceCorrection)
        {
            var invoice = sfera.KorektyDokumentowZakupu().UtworzKorekteFakturyZakupu((DokumentDZ)entity);
            try
            {
                return new Opened { BusinessObject = invoice, Lines = invoice.Pozycje, Header = invoice.Dane, Shortages = invoice.Braki, Payments = invoice.Platnosci };
            }
            catch
            {
                (invoice as IDisposable)?.Dispose();
                throw;
            }
        }

        var receipt = sfera.KorektyPrzyjecZewnetrznych().UtworzKorektePrzyjeciaZewnetrznego((DokumentPZ)entity);
        try
        {
            return new Opened { BusinessObject = receipt, Lines = receipt.Pozycje, Header = receipt.Dane, Shortages = receipt.Braki };
        }
        catch
        {
            (receipt as IDisposable)?.Dispose();
            throw;
        }
    }

    private static void SetHeader(Rules.Kind kind, PurchaseCorrectionRequest request, Dokument header)
    {
        var issue = request.IssueDate!.Value.Date;
        header.DataWydaniaWystawienia = issue;
        if (kind == Rules.Kind.InvoiceCorrection)
        {
            var invoice = (DokumentKDZ)header;

            // The receipt date numbers the KFZ (KFZ yyyy/MM/n) and is the date Nexo's lock follows when so configured.
            invoice.DataWprowadzenia = request.ReceiptDate!.Value.Date;

            // A correction inherits the corrected document's warehouse date: the stock it moves would take the FZ's day
            // (as KFS did before #67). The day is stated, as SalesCorrectionWriter does.
            invoice.SynchronizacjaDatyMagazynowej = (byte)SposobSynchronizacjiDatyMagazynowej.Brak;
            invoice.DataMagazynowa = Rules.WarehouseDay(request)!.Value;
            invoice.NumerZewnetrzny = request.ExternalNumber!.Trim();
        }
        else
        {
            header.DataWprowadzenia = issue;
        }

        if (!string.IsNullOrWhiteSpace(request.Notes))
        {
            header.Uwagi = request.Notes.Trim();
        }
    }

    /// <summary>
    /// Every line Nexo started the correction with is set to its target (the plan, else unchanged), a planned position
    /// with no line is added by id (with a new price through the documented overload that takes it), and the new lines of a
    /// swap are added. Returns what Nexo refused.
    /// </summary>
    private static List<string> SetLines(
        Opened opened, Rules.LinePlan plan, Dictionary<Rules.NewLine, Asortyment> products, ILogger logger)
    {
        var errors = new List<string>();
        var planned = plan.Lines.ToDictionary(l => l.OriginalPositionId);
        var heldIds = new HashSet<int>();
        try
        {
            foreach (var line in opened.Header.Pozycje.OfType<PozycjaKorekty>().ToList())
            {
                var positionId = CorrectedPositionId(line);
                if (positionId is not int position)
                {
                    continue;
                }

                heldIds.Add(position);
                var target = planned.TryGetValue(position, out var wanted) ? wanted.QuantityAfter : line.IloscOryginalna;
                if (line.Ilosc != target)
                {
                    line.Ilosc = target;
                }

                // A line Nexo created itself cannot take the price through SprobujKorygowacPozycjeWedlugId without a second
                // line for the position; the price is set on it [unverified] and the read-back checks what Nexo kept.
                if (wanted?.PriceNetAfter is decimal price && line.Cena.NettoPrzedRabatem != price)
                {
                    line.Cena.NettoPrzedRabatem = price;
                }
            }

            foreach (var line in plan.Lines.Where(l => !heldIds.Contains(l.OriginalPositionId)))
            {
                // With a price: "Cena na pozycji po korekcie", net or gross by the document's calculation; the plan refuses
                // a price on a document calculated from gross, so it is the net price. Null unit: the position's.
                var wynik = line.PriceNetAfter is decimal price
                    ? opened.Lines.SprobujKorygowacPozycjeWedlugId(line.OriginalPositionId, null, line.QuantityAfter, price, out PozycjaKorekty _)
                    : opened.Lines.SprobujKorygowacPozycjeWedlugId(line.OriginalPositionId, line.QuantityAfter, out PozycjaKorekty _);
                if (wynik == null || !wynik.Wynik)
                {
                    errors.Add($"position {line.OriginalPositionId}: {wynik?.Komunikat ?? "Nexo did not correct the position"}");
                }
            }

            foreach (var line in plan.NewLines)
            {
                var product = products[line];
                var added = opened.Lines.Dodaj(product, line.Quantity, product.PodstawowaJednostkaMiaryAsortymentu);
                added.Cena.NettoPrzedRabatem = line.PriceNet;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add($"Nexo refused a line: {SdkRejection.Text(ex, logger, "Setting the lines of the purchase correction")}");
        }

        return errors;
    }

    private static List<string> DateErrors(Rules.Kind kind, PurchaseCorrectionRequest request, Dokument header)
    {
        var errors = new List<string>();
        if (header.DataWydaniaWystawienia?.Date != request.IssueDate!.Value.Date)
        {
            errors.Add($"issueDate: Nexo moved it to {DocumentDatesRules.Day(header.DataWydaniaWystawienia)}.");
        }

        var entry = kind == Rules.Kind.InvoiceCorrection ? request.ReceiptDate!.Value.Date : request.IssueDate.Value.Date;
        if (header.DataWprowadzenia.Date != entry)
        {
            errors.Add($"{(kind == Rules.Kind.InvoiceCorrection ? "receiptDate" : "issueDate")}: Nexo moved the entry date to " +
                       $"{DocumentDatesRules.Day(header.DataWprowadzenia)}; the number would take that period.");
        }

        if (header is DokumentKDZ invoice && invoice.DataMagazynowa?.Date != Rules.WarehouseDay(request))
        {
            errors.Add($"warehouseDate: Nexo moved it to {DocumentDatesRules.Day(invoice.DataMagazynowa)}.");
        }

        if (header is DokumentKDZ numbered && !string.Equals(numbered.NumerZewnetrzny?.Trim(), request.ExternalNumber!.Trim(), StringComparison.Ordinal))
        {
            errors.Add($"externalNumber: Nexo holds {numbered.NumerZewnetrzny ?? "(none)"}.");
        }

        return errors;
    }

    /// <summary>
    /// Stock read before the correction's lines are set: free quantity per product and warehouse, and per corrected position
    /// what is left of the deliveries its goods came from (with the count of links that could not be read).
    /// </summary>
    private sealed record StockBefore(
        IReadOnlyDictionary<(int Product, int? Warehouse), (decimal OnDay, decimal AnyDay)> Free,
        IReadOnlyDictionary<int, (IReadOnlyList<Rules.DeliveryStock> Deliveries, int Unreadable)> Deliveries);

    /// <summary>
    /// Reads the stock of every position the plan lowers. Call it before <see cref="SetLines"/>: Nexo disposes a line's
    /// stock as soon as its quantity goes down, so <c>IloscWolna</c> read after that already lacks what the correction takes
    /// out and the check would take it off twice (as with RW, see <see cref="QuantityReservationBypass.ReadStockToday"/>).
    /// </summary>
    private static StockBefore ReadStockBefore(Uchwyt sfera, Corrected corrected, Rules.LinePlan plan, DateTime? day)
    {
        var free = new Dictionary<(int Product, int? Warehouse), (decimal OnDay, decimal AnyDay)>();
        var deliveries = new Dictionary<int, (IReadOnlyList<Rules.DeliveryStock> Deliveries, int Unreadable)>();
        var positions = corrected.Positions.ToDictionary(p => p.Id);
        IMagazynier? magazynier = null;
        var at = day.HasValue ? StockAtDate.EndOfDay(day.Value) : (DateTime?)null;
        foreach (var line in plan.Lines)
        {
            if (!positions.TryGetValue(line.OriginalPositionId, out var original) || line.QuantityAfter >= original.Ilosc)
            {
                continue;
            }

            var product = original.AsortymentAktualny;
            if (product == null || !SdkMember.Read(() => product.Rodzaj.StanyMagazynowe, true))
            {
                continue;
            }

            var stock = magazynier ??= sfera.PodajObiektTypu<IMagazynier>();
            var warehouse = original.Magazyn ?? corrected.Entity.Magazyn;
            var key = (product.Id, warehouse?.Id);
            if (!free.ContainsKey(key))
            {
                free[key] = (StockAtDate.Free(stock, at, product, warehouse), StockAtDate.Free(stock, null, product, warehouse));
            }

            var (found, unreadable) = DeliveriesOf(original);
            deliveries[original.Id] = (found.Select(d => DeliveryStockOf(stock, at, d.Delivery, d.Warehouse)).ToList(), unreadable);
        }

        return new StockBefore(free, deliveries);
    }

    /// <summary>
    /// What the correction takes out of stock (base unit, positions of stock-kept products whose quantity goes down): per
    /// product and warehouse against free stock on the warehouse day and on any day, and per line against the delivery its
    /// goods came from. The stock is <paramref name="before"/>, read before the lines were set; a position missing there
    /// counts as nothing free and an unreadable delivery (fail closed).
    /// </summary>
    private static (List<Rules.StockNeed> Products, List<Rules.DeliveryNeed> Deliveries) StockNeeds(
        Corrected corrected,
        IEnumerable<PozycjaKorekty> held,
        StockBefore before,
        PurchaseCorrectionDto result)
    {
        var positions = corrected.Positions.ToDictionary(p => p.Id);
        var takenOut = new Dictionary<(int Product, int? Warehouse), (Asortyment Product, Magazyn? Warehouse, decimal Quantity)>();
        var lines = new List<(PozycjaDokumentu Original, Asortyment Product, Magazyn? Warehouse, decimal Quantity)>();
        foreach (var line in held)
        {
            if (CorrectedPositionId(line) is not int position || !positions.TryGetValue(position, out var original))
            {
                continue;
            }

            var product = original.AsortymentAktualny;
            if (product == null || !SdkMember.Read(() => product.Rodzaj.StanyMagazynowe, true))
            {
                continue;
            }

            var down = line.IloscOryginalna - line.Ilosc;
            if (down <= 0m)
            {
                continue;
            }

            var factor = original.Ilosc == 0m ? 1m : original.IloscWJednostceBazowej / original.Ilosc;
            var warehouse = original.Magazyn ?? corrected.Entity.Magazyn;
            var key = (product.Id, warehouse?.Id);
            var sum = takenOut.TryGetValue(key, out var known) ? known.Quantity : 0m;
            takenOut[key] = (product, warehouse, sum + down * factor);
            lines.Add((original, product, warehouse, down * factor));
        }

        if (takenOut.Count == 0)
        {
            return (new List<Rules.StockNeed>(), new List<Rules.DeliveryNeed>());
        }

        var needs = new List<Rules.StockNeed>();
        foreach (var (product, warehouse, quantity) in takenOut.Values)
        {
            var (onDay, anyDay) = before.Free.TryGetValue((product.Id, warehouse?.Id), out var read) ? read : (0m, 0m);
            var need = new Rules.StockNeed(product.Id, product.Symbol, warehouse?.Symbol, quantity, onDay, anyDay);
            needs.Add(need);
            result.Stock.Add(new PurchaseCorrectionStockDto
            {
                ProductId = need.ProductId,
                ProductSymbol = need.ProductSymbol,
                WarehouseSymbol = need.Warehouse,
                TakenOut = need.TakenOut,
                FreeOnDay = need.FreeOnDay,
                FreeAnyDay = need.FreeAnyDay,
            });
        }

        var deliveryNeeds = new List<Rules.DeliveryNeed>();
        foreach (var (original, product, warehouse, quantity) in lines)
        {
            var (stock, unreadable) = before.Deliveries.TryGetValue(original.Id, out var read)
                ? read
                : (new List<Rules.DeliveryStock>(), 1);
            deliveryNeeds.Add(new Rules.DeliveryNeed(original.Id, product.Symbol, warehouse?.Symbol, quantity, stock, unreadable));
            if (stock.Count == 0)
            {
                result.Deliveries.Add(new PurchaseCorrectionDeliveryDto
                {
                    PositionId = original.Id, ProductSymbol = product.Symbol, WarehouseSymbol = warehouse?.Symbol, TakenOut = quantity,
                });
            }

            result.Deliveries.AddRange(stock.Select(d => new PurchaseCorrectionDeliveryDto
            {
                PositionId = original.Id,
                DeliveryId = d.DeliveryId,
                ProductSymbol = product.Symbol,
                WarehouseSymbol = warehouse?.Symbol,
                TakenOut = quantity,
                FreeOnDay = d.FreeOnDay,
                FreeAnyDay = d.FreeAnyDay,
                LeftOnDay = d.LeftOnDay,
                Left = d.Left,
            }));
        }

        return (needs, deliveryNeeds);
    }

    /// <summary>Lines whose value the correction changes (a grosz of rounding each between the VAT table and the lines).</summary>
    private static int ChangedLines(PurchaseCorrectionDto result) => result.Lines.Count(l => l.GrossChange != 0m || l.NetChange != 0m);

    /// <summary>
    /// The deliveries a corrected position's goods came from (<c>PozycjaDokumentu.Przyjecie</c>), each with its line's
    /// warehouse: its own (a PZ line), those of the lines it realizes (<c>PozycjeRealizowane</c>: the PZ lines an FZ line
    /// was made from) and those of the PZ lines that realize it (<c>PozycjeRealizujace</c>: an FZ entered first, its PZ
    /// issued from it). Which ones count is <see cref="Rules.DeliveryIds"/>. <c>Unreadable</c>: link collections and lines
    /// whose delivery could not be read (a read that throws is not "no delivery"); any refuses in
    /// <see cref="Rules.CheckDeliveries"/>.
    /// </summary>
    private static (List<(Przyjecie Delivery, Magazyn? Warehouse)> Deliveries, int Unreadable) DeliveriesOf(PozycjaDokumentu original)
    {
        var realized = SdkMember.Read(
            () => original.PozycjeRealizowane.Select(r => r.PozycjaRealizowana).Where(p => p != null).ToList(),
            (List<PozycjaDokumentu>?)null);
        var realizing = SdkMember.Read(
            () => original.PozycjeRealizujace.Select(r => r.PozycjaRealizujaca).Where(p => p != null).ToList(),
            (List<PozycjaDokumentu>?)null);
        var unreadable = (realized == null ? 1 : 0) + (realizing == null ? 1 : 0);
        realized ??= new List<PozycjaDokumentu>();
        realizing ??= new List<PozycjaDokumentu>();

        var lines = new List<PozycjaDokumentu> { original };
        lines.AddRange(realized);
        lines.AddRange(realizing);
        var read = lines
            .Select(p => (Line: p, Read: SdkMember.Read(() => (Ok: true, Delivery: p.Przyjecie), (Ok: false, Delivery: (Przyjecie?)null))))
            .ToList();
        unreadable += read.Count(r => !r.Read.Ok);
        var found = read.Select(r => (r.Line, r.Read.Delivery)).ToList();
        int? DeliveryOf(PozycjaDokumentu line) => found.First(f => ReferenceEquals(f.Line, line)).Delivery?.Id;
        Rules.RealizationLink Link(PozycjaDokumentu line) => new(
            SdkMember.Text(() => line.Dokument.Symbol) == Rules.CorrectedSymbol(Rules.Kind.ReceiptCorrection),
            DeliveryOf(line));

        var ids = Rules.DeliveryIds(DeliveryOf(original), realized.Select(Link), realizing.Select(Link));
        var deliveries = ids
            .Select(id => found.First(f => f.Delivery?.Id == id))
            .Select(f => (f.Delivery!, SdkMember.Read(() => f.Line.Magazyn ?? f.Line.Dokument.Magazyn, (Magazyn?)null)))
            .ToList();
        return (deliveries, unreadable);
    }

    /// <summary>What is left of one delivery: its lots' <c>IloscWolna</c> and its own <c>IloscDostepna</c>, on the day and any day.</summary>
    private static Rules.DeliveryStock DeliveryStockOf(IMagazynier magazynier, DateTime? at, Przyjecie delivery, Magazyn? warehouse)
    {
        var lots = SdkMember.Read(() => delivery.Partie.ToList(), new List<Partia>());
        decimal? FreeOfLots(DateTime? when) => lots.Count == 0
            ? null
            : SdkMember.Read<decimal?>(() => lots.Sum(lot => StockAtDate.FreeOfLot(magazynier, when, lot, warehouse)), null);

        return new Rules.DeliveryStock(
            delivery.Id,
            FreeOfLots(at),
            FreeOfLots(null),
            SdkMember.Read<decimal?>(() => StockAtDate.LeftOfDelivery(magazynier, at, delivery, warehouse), null),
            SdkMember.Read<decimal?>(() => StockAtDate.LeftOfDelivery(magazynier, null, delivery, warehouse), null));
    }

    private static List<string> Shortages(IBraki shortages)
    {
        if (!SdkMember.Read(() => shortages.PosiadaBraki, false))
        {
            return new List<string>();
        }

        return SdkMember.Read(() => shortages.Lista
            .Select(s => $"{SdkMember.Text(() => s.Pozycja.AsortymentAktualny.Symbol) ?? "?"} short by {s.IloscBrakujaca:0.######}")
            .ToList(), new List<string> { "Nexo reports shortages it could not list" });
    }

    /// <summary>The lines, totals and VAT of the correction as Nexo calculated them.</summary>
    private static void Fill(PurchaseCorrectionDto result, Rules.Kind kind, Dokument header, List<PozycjaKorekty> held, Rules.LinePlan plan)
    {
        var requested = plan.Lines.Select(l => l.OriginalPositionId).ToHashSet();
        var replaced = plan.NewLines.ToList();
        result.Lines.Clear();
        result.Vat.Clear();
        foreach (var line in held)
        {
            var position = CorrectedPositionId(line);
            var productId = SdkMember.Read<int?>(() => line.AsortymentAktualny?.Id, null);
            var newLine = position == null
                ? replaced.FirstOrDefault(n => n.ProductId.HasValue ? n.ProductId == productId
                    : string.Equals(n.ProductSymbol, SdkMember.Text(() => line.AsortymentAktualny?.Symbol), StringComparison.OrdinalIgnoreCase))
                : null;
            result.Lines.Add(new PurchaseCorrectionLineDto
            {
                OriginalPositionId = position,
                ReplacesPositionId = newLine?.ReplacesPositionId,
                Requested = position is int id ? requested.Contains(id) : newLine != null,
                ProductId = productId,
                ProductSymbol = SdkMember.Text(() => line.AsortymentAktualny?.Symbol),
                Unit = SdkMember.Text(() => line.JednostkaMiaryAs?.JednostkaMiary?.Symbol),
                VatRate = SdkMember.Text(() => line.StawkaVat?.Symbol),
                WarehouseSymbol = SdkMember.Text(() => line.Magazyn?.Symbol),
                QuantityBefore = line.IloscOryginalna,
                QuantityAfter = line.Ilosc,
                QuantityChange = line.Ilosc - line.IloscOryginalna,
                PriceNetBefore = SdkMember.Read(() => line.CenaOryginalna?.NettoPoRabacie ?? 0m, 0m),
                PriceNetAfter = SdkMember.Read(() => line.Cena.NettoPoRabacie, 0m),
                NetBefore = SdkMember.Read(() => line.WartoscOryginalna?.NettoPoRabacie ?? 0m, 0m),
                NetAfter = SdkMember.Read(() => line.Wartosc.NettoPoRabacie, 0m),
                NetChange = SdkMember.Read(() => line.WartoscRoznica?.NettoPoRabacie ?? 0m, 0m),
                VatChange = SdkMember.Read(() => line.WartoscRoznica?.VatPoRabacie ?? 0m, 0m),
                GrossBefore = SdkMember.Read(() => line.WartoscOryginalna?.BruttoPoRabacie ?? 0m, 0m),
                GrossAfter = SdkMember.Read(() => line.Wartosc.BruttoPoRabacie, 0m),
                GrossChange = SdkMember.Read(() => line.WartoscRoznica?.BruttoPoRabacie ?? 0m, 0m),
            });
        }

        result.NetBefore = result.Lines.Sum(l => l.NetBefore);
        result.NetAfter = result.Lines.Sum(l => l.NetAfter);
        result.GrossBefore = result.Lines.Sum(l => l.GrossBefore);
        result.GrossAfter = result.Lines.Sum(l => l.GrossAfter);
        result.LinesNetChange = result.Lines.Sum(l => l.NetChange);
        result.LinesVatChange = result.Lines.Sum(l => l.VatChange);
        result.LinesGrossChange = result.Lines.Sum(l => l.GrossChange);

        // The VAT register takes the document's VAT table, which rounds per rate and can differ from the lines by grosze.
        var tables = SdkMember.Read(() => header.TabeleVat
            .Select(t => new PurchaseCorrectionVatDto
            {
                Rate = t.StawkaVat == null ? null : t.StawkaVat.Symbol,
                NetChange = t.WartoscNetto,
                VatChange = t.WartoscVat,
                GrossChange = t.WartoscBrutto,
            })
            .ToList(), (List<PurchaseCorrectionVatDto>?)null);
        var fromTables = tables is { Count: > 0 };
        var rows = fromTables
            ? tables!
            : result.Lines.Select(l => new PurchaseCorrectionVatDto { Rate = l.VatRate, NetChange = l.NetChange, VatChange = l.VatChange, GrossChange = l.GrossChange }).ToList();
        result.ChangeSource = fromTables ? Rules.VatTableSource : Rules.LinesSource;
        result.Vat.AddRange(rows
            .GroupBy(r => r.Rate)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new PurchaseCorrectionVatDto
            {
                Rate = g.Key,
                NetChange = g.Sum(r => r.NetChange),
                VatChange = g.Sum(r => r.VatChange),
                GrossChange = g.Sum(r => r.GrossChange),
            }));
        result.NetChange = result.Vat.Sum(v => v.NetChange);
        result.VatChange = result.Vat.Sum(v => v.VatChange);
        result.GrossChange = result.Vat.Sum(v => v.GrossChange);

        result.IssueDate = header.DataWydaniaWystawienia;
        result.EntryDate = header.DataWprowadzenia;
        result.WarehouseSymbol = SdkMember.Text(() => header.Magazyn?.Symbol);
        result.AmountToPay = SdkMember.Read<decimal?>(() => header.KwotaDoZaplaty, null);
        if (kind == Rules.Kind.InvoiceCorrection && header is DokumentKDZ invoice)
        {
            result.WarehouseDate = invoice.DataMagazynowa;
            result.ExternalNumber = SdkMember.Text(() => invoice.NumerZewnetrzny);
            result.RecognitionDate = SdkMember.Read(() => invoice.DaneKorygowanego?.DataUjeciaKorekty, null);
            result.RecognitionDateKind = SdkMember.Read(() => invoice.DaneKorygowanego?.RodzajDatyUjeciaKorekty, null);
        }
    }

    /// <summary>
    /// The saved correction's lines read back from the database (a projection, not the cached entities), against the plan.
    /// Returns the differences; a read that fails is one.
    /// </summary>
    private static List<string> ReadBack(
        Uchwyt sfera, int savedId, Rules.LinePlan plan, List<Rules.OriginalLine> originals, ILogger logger)
    {
        try
        {
            var rows = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == savedId)
                .SelectMany(d => d.Pozycje)
                .OfType<PozycjaKorekty>()
                .Select(p => new
                {
                    OriginalId = p.PozycjaOryginalnaId,
                    CorrectedId = p.PozycjaKorygowana == null ? (int?)null : p.PozycjaKorygowana.Id,
                    ProductId = p.AsortymentAktualny == null ? (int?)null : p.AsortymentAktualny.Id,
                    ProductSymbol = p.AsortymentAktualny == null ? null : p.AsortymentAktualny.Symbol,
                    p.IloscOryginalna,
                    p.Ilosc,
                    // A new line has no CenaOryginalna: a nullable projection, not a failed cast (and a false NotKept).
                    PriceBefore = (decimal?)p.CenaOryginalna.NettoPoRabacie,
                    PriceAfter = (decimal?)p.Cena.NettoPoRabacie,
                    Unit = p.JednostkaMiaryAs == null ? null : p.JednostkaMiaryAs.JednostkaMiary.Symbol,
                    VatRate = p.StawkaVat == null ? null : p.StawkaVat.Symbol,
                    Warehouse = p.Magazyn == null ? null : p.Magazyn.Symbol,
                })
                .ToList();
            if (rows.Count == 0)
            {
                return new List<string> { $"The saved correction {savedId} has no lines in the database." };
            }

            var held = rows
                .Select(r => new Rules.HeldLine(r.OriginalId ?? r.CorrectedId, r.ProductId, r.ProductSymbol, r.IloscOryginalna, r.Ilosc,
                    r.PriceBefore ?? 0m, r.PriceAfter ?? 0m, r.Unit, r.VatRate, r.Warehouse))
                .ToList();
            return Rules.LineErrors(plan, held, originals).Select(e => "saved: " + e).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new List<string> { $"The saved correction {savedId} could not be read back: " +
                ServerError.Logged(logger, ex, $"Reading back correction {savedId}") };
        }
    }

    private static Rules.HeldLine Held(PozycjaKorekty line) => new(
        CorrectedPositionId(line),
        SdkMember.Read<int?>(() => line.AsortymentAktualny?.Id, null),
        SdkMember.Text(() => line.AsortymentAktualny?.Symbol),
        line.IloscOryginalna,
        line.Ilosc,
        SdkMember.Read(() => line.CenaOryginalna?.NettoPoRabacie ?? 0m, 0m),
        SdkMember.Read(() => line.Cena.NettoPoRabacie, 0m),
        SdkMember.Text(() => line.JednostkaMiaryAs?.JednostkaMiary?.Symbol),
        SdkMember.Text(() => line.StawkaVat?.Symbol),
        SdkMember.Text(() => line.Magazyn?.Symbol));

    private static int? CorrectedPositionId(PozycjaKorekty line) => line.PozycjaOryginalna?.Id ?? line.PozycjaKorygowana?.Id;

    private static Rules.OriginalLine Original(PozycjaDokumentu position, Dokument document) => new(
        position.Id,
        position.Ilosc,
        SdkMember.Read(() => position.Cena.NettoPoRabacie, 0m),
        SdkMember.Read(() => position.Cena.RabatProcent != 0m || position.Cena.RabatWartosc != 0m, true),
        SdkMember.Read<int?>(() => position.AsortymentAktualny?.Id, null),
        SdkMember.Text(() => position.AsortymentAktualny?.Symbol),
        SdkMember.Text(() => position.JednostkaMiaryAs?.JednostkaMiary?.Symbol),
        SdkMember.Text(() => position.StawkaVat?.Symbol),
        SdkMember.Text(() => (position.Magazyn ?? document.Magazyn)?.Symbol),
        SdkMember.Read(() => position.AsortymentAktualny?.Rodzaj?.StanyMagazynowe ?? false, false));

    private static Rules.ProductFacts ProductFacts(Asortyment product) => new(
        product.Id,
        product.Symbol,
        SdkMember.Text(() => product.PodstawowaJednostkaMiaryAsortymentu?.JednostkaMiary?.Symbol),
        SdkMember.Read(() => product.Rodzaj?.StanyMagazynowe ?? false, false),
        SdkMember.Read(() => product.IsInRecycleBin, false));

    private static Asortyment? FindProduct(Uchwyt sfera, Rules.NewLine line)
    {
        var products = sfera.Asortymenty().Dane.Wszystkie();
        if (line.ProductId is int productId)
        {
            return products.FirstOrDefault(a => a.Id == productId);
        }

        var symbol = line.ProductSymbol;
        var matches = products.Where(a => a.Symbol == symbol).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static Corrected? ReadInvoice(Uchwyt sfera, int id, IReadOnlyCollection<string> grantedBranches)
    {
        var row = sfera.DokumentyZakupu().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                d.Id,
                d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                d.DataWydaniaWystawienia,
                d.DataWprowadzenia,
                d.DataMagazynowa,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                KsefNumber = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                d.OperacjePrzeliczaniaPozycji,
                d.PodmiotId,
                Corrections = d.KorektyDokumentuZakupu.Select(k => new
                {
                    k.Id,
                    k.Symbol,
                    Number = k.NumerWewnetrzny.PelnaSygnatura,
                    Branch = k.MiejsceWprowadzenia == null ? null : k.MiejsceWprowadzenia.Symbol,
                }),
            })
            .FirstOrDefault();
        if (row == null)
        {
            return null;
        }

        var entity = sfera.DokumentyZakupu().Dane.Wszystkie().First(d => d.Id == id);

        // The KPZ of the receipts the invoice realizes: a KFZ filled from a KPZ is not supported here.
        var receiptCorrections = SdkMember.Read(() => entity.DokumentyRealizowane
            .Concat(entity.DokumentyRealizujace)
            .OfType<DokumentPZ>()
            .SelectMany(p => p.DokumentyKPZ)
            .Select(k => new Rules.LinkedDocument(k.Id, k.Symbol, k.NumerWewnetrzny?.PelnaSygnatura,
                Visible(grantedBranches, k.MiejsceWprowadzenia?.Symbol)))
            .GroupBy(k => k.Id)
            .Select(g => g.First())
            .ToList(), (List<Rules.LinkedDocument>?)null);

        var facts = new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, row.DataWydaniaWystawienia, row.DataWprowadzenia, row.DataMagazynowa, row.Canceled,
            row.Currency, OrganizationUnits.Symbol(row.Branch),
            string.IsNullOrWhiteSpace(row.KsefNumber) ? null : row.KsefNumber, row.BookingStatus,
            row.OperacjePrzeliczaniaPozycji == OperacjePrzeliczaniaPozycji.Brutto_ID, row.PodmiotId,
            row.Corrections.Select(k => new Rules.LinkedDocument(k.Id, k.Symbol, k.Number, Visible(grantedBranches, k.Branch))).ToList(),
            receiptCorrections);
        return new Corrected(facts, entity, entity.Pozycje.ToList());
    }

    private static Corrected? ReadReceipt(Uchwyt sfera, int id, IReadOnlyCollection<string> grantedBranches)
    {
        var row = sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                d.Id,
                d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                d.DataWydaniaWystawienia,
                d.DataWprowadzenia,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                d.OperacjePrzeliczaniaPozycji,
                d.PodmiotId,
                Corrections = d.DokumentyKPZ.Select(k => new
                {
                    k.Id,
                    k.Symbol,
                    Number = k.NumerWewnetrzny.PelnaSygnatura,
                    Branch = k.MiejsceWprowadzenia == null ? null : k.MiejsceWprowadzenia.Symbol,
                }),
            })
            .FirstOrDefault();
        if (row == null)
        {
            return null;
        }

        var entity = sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie().First(d => d.Id == id);

        // The links Nexo's KPZ lock looks at (KorektaPrzyjeciaZewnetrznegoBO.ZablokujJesliJestHandlowy: PodajPowiazaneDokumenty
        // of types DokumentZakupu/KorektaDokumentuZakupu), here on the PZ: a purchase invoice or its correction realizing or
        // realized by it, or a purchase invoice as its DokumentPowiazany. Stricter than Nexo's lock on the KPZ itself.
        var invoices = SdkMember.Read(() => entity.DokumentyRealizujace
            .Concat(entity.DokumentyRealizowane)
            .Concat(entity.DokumentPowiazany is DokumentDZ linked ? new Dokument[] { linked } : Array.Empty<Dokument>())
            .Where(d => d is DokumentDZ || d is DokumentKDZ)
            .Select(d => new Rules.LinkedDocument(d.Id, d.Symbol, d.NumerWewnetrzny?.PelnaSygnatura,
                Visible(grantedBranches, d.MiejsceWprowadzenia?.Symbol)))
            .GroupBy(d => d.Id)
            .Select(g => g.First())
            .ToList(), (List<Rules.LinkedDocument>?)null);

        var facts = new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, row.DataWydaniaWystawienia, row.DataWprowadzenia, null, row.Canceled,
            row.Currency, OrganizationUnits.Symbol(row.Branch), null, row.BookingStatus,
            row.OperacjePrzeliczaniaPozycji == OperacjePrzeliczaniaPozycji.Brutto_ID, row.PodmiotId,
            row.Corrections.Select(k => new Rules.LinkedDocument(k.Id, k.Symbol, k.Number, Visible(grantedBranches, k.Branch))).ToList(),
            invoices);
        return new Corrected(facts, entity, entity.Pozycje.ToList());
    }

    /// <summary>
    /// The id is not an FZ (or PZ): 404 when Nexo does not hold it or it is outside the key's branches, otherwise a refusal
    /// naming its type.
    /// </summary>
    private static Outcome OtherDocument(Uchwyt sfera, Rules.Kind kind, int id, IReadOnlyCollection<string> grantedBranches, PurchaseCorrectionDto result)
    {
        var other = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { d.Symbol, Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol })
            .FirstOrDefault();
        if (other == null || !RequestBranch.Grants(grantedBranches, OrganizationUnits.Symbol(other.Branch)))
        {
            return NotAccessible(id);
        }

        return Refused($"Document {id} is not {Rules.CorrectedSymbol(kind)}; nothing was opened",
            new List<string> { $"originalDocumentId: {id} is {other.Symbol ?? "of an unknown type"}; this endpoint corrects {Rules.CorrectedSymbol(kind)}." },
            result);
    }

    /// <summary>The supplier's KFZ, each marked visible when the key may see its branch.</summary>
    private static List<Rules.SupplierCorrection> SupplierCorrections(Uchwyt sfera, int? supplierId, IReadOnlyCollection<string> grantedBranches)
    {
        if (supplierId is not int supplier)
        {
            return new List<Rules.SupplierCorrection>();
        }

        return sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Symbol == "KFZ" && d.PodmiotId == supplier && d.NumerZewnetrzny != null)
            .Select(d => new
            {
                d.Id,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                d.NumerZewnetrzny,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            })
            .ToList()
            .Select(d => new Rules.SupplierCorrection(d.Id, d.Number, d.NumerZewnetrzny, d.Canceled, Visible(grantedBranches, d.Branch)))
            .ToList();
    }

    /// <summary>
    /// KFZ: a correction in KSeF (<c>ksefNumber</c>) is refused with where Nexo holds it; one said to be outside KSeF is
    /// refused when the supplier's e-invoice with the same number is in Nexo's KSeF buffer.
    /// </summary>
    private static List<string> KsefChecks(
        Uchwyt sfera,
        PurchaseCorrectionRequest request,
        Corrected corrected,
        IReadOnlyCollection<string> grantedBranches,
        PurchaseCorrectionDto result)
    {
        var checks = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.KsefNumber))
        {
            // Nexo 63 stores a KSeF number normalised (other dashes → '-', trimmed); look it up the same way.
            var ksef = WalidatorNumeruKsef.NormalizujNumerKsef(request.KsefNumber);
            checks.Add(Rules.KsefRefusal(ksef, DocumentsWithKsefNumber(sfera, ksef, grantedBranches),
                KsefBuffer(sfera, grantedBranches, e => e.NumerKSeF == ksef)));
            return checks;
        }

        result.OutsideKsefReason = request.OutsideKsefReason?.Trim();
        var supplierId = corrected.Facts.SupplierId;
        var nip = SdkMember.Text(() => corrected.Entity.Podmiot?.NIP);
        var digits = nip == null ? null : new string(nip.Where(char.IsDigit).ToArray());
        var hasNip = !string.IsNullOrEmpty(digits);
        var entries = supplierId == null && !hasNip
            ? new List<Rules.KsefBufferEntry>()
            : KsefBuffer(sfera, grantedBranches, e => (supplierId != null && e.PodmiotId == supplierId)
                                                      || (hasNip && (e.NIPSprzedawcy == digits || e.NIPSprzedawcy == nip)));
        if (Rules.KsefBufferDuplicate(entries, request.ExternalNumber) is { } refusal)
        {
            checks.Add(refusal);
        }

        var country = SdkMember.Read(() => corrected.Entity.Podmiot?.PanstwoRejestracji, (Panstwo?)null);
        var registeredInPoland = country == null
            ? null
            : Rules.RegisteredInPoland(SdkMember.Text(() => country.KodPanstwaUE), SdkMember.Text(() => country.Nazwa));
        if (Rules.KsefDateWarning(nip, request.IssueDate, request.ReceiptDate, registeredInPoland) is { } dated)
        {
            result.Warnings.Add(dated);
        }

        return checks;
    }

    /// <summary>Documents carrying a KSeF number (<c>NumerKSeFDokumentu.Numer</c>); null when they could not be read.</summary>
    private static List<Rules.LinkedDocument>? DocumentsWithKsefNumber(Uchwyt sfera, string ksefNumber, IReadOnlyCollection<string> grantedBranches)
    {
        try
        {
            return sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.NumerKSeFDokumentu != null && d.NumerKSeFDokumentu.Numer == ksefNumber)
                .Select(d => new
                {
                    d.Id,
                    d.Symbol,
                    Number = d.NumerWewnetrzny.PelnaSygnatura,
                    Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                })
                .ToList()
                .Select(d => new Rules.LinkedDocument(d.Id, d.Symbol, d.Number, Visible(grantedBranches, d.Branch)))
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// E-invoices received from KSeF (<c>DokumentElektroniczny</c>, <c>RodzajDokumentuElektronicznego.Importowany</c>) that
    /// match <paramref name="filter"/>; null when the buffer could not be read.
    /// </summary>
    private static List<Rules.KsefBufferEntry>? KsefBuffer(
        Uchwyt sfera,
        IReadOnlyCollection<string> grantedBranches,
        Expression<Func<DokumentElektroniczny, bool>> filter)
    {
        try
        {
            var imported = (byte)RodzajDokumentuElektronicznego.Importowany;
            return sfera.DokumentyElektroniczne().Dane.Wszystkie()
                .Where(e => e.Rodzaj == imported)
                .Where(filter)
                .Select(e => new
                {
                    e.Id,
                    e.NumerKSeF,
                    e.NumerDokumentu,
                    e.StatusPrzetworzenia,
                    e.DokumentPowiazanyId,
                    Branch = e.Oddzial == null ? null : e.Oddzial.Symbol,
                })
                .ToList()
                .Select(e => new Rules.KsefBufferEntry(e.Id, e.NumerKSeF, e.NumerDokumentu, e.StatusPrzetworzenia, e.DokumentPowiazanyId,
                    Visible(grantedBranches, e.Branch)))
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static bool Visible(IReadOnlyCollection<string> grantedBranches, string? branch) =>
        RequestBranch.Grants(grantedBranches, OrganizationUnits.Symbol(branch));

    private static DocumentPeriodLockDto LockDto(PeriodLock.State state) => new()
    {
        Subiekt = state.Subiekt,
        Accounting = state.Accounting,
        FollowsDate = state.Field,
        Unreadable = state.Unreadable || state.SettingUnreadable,
    };

    private static string Snapshot(string step, Dokument header)
    {
        var lines = header.Pozycje.OfType<PozycjaKorekty>()
            .Select(p => $"{CorrectedPositionId(p)?.ToString() ?? "new"}:{p.IloscOryginalna:0.####}->{p.Ilosc:0.####}")
            .ToList();
        return $"{step}: {lines.Count} line(s) [{string.Join(", ", lines)}]";
    }

    private static Outcome NotAccessible(int id)
    {
        var outcome = new Outcome { Status = Status.NotFound, Message = RequestBranch.NotAccessible("originalDocumentId", id) };
        outcome.Errors.Add(outcome.Message);
        return outcome;
    }

    private static Outcome Refused(string message, IEnumerable<string> errors, PurchaseCorrectionDto result)
    {
        var outcome = new Outcome { Status = Status.Refused, Message = message, Result = result };
        outcome.Errors.AddRange(errors);
        return outcome;
    }
}
