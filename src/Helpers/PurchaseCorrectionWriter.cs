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
/// <c>SprobujKorygowacPozycjeWedlugId(int, decimal, out PozycjaKorekty)</c>, <c>Dodaj(Asortyment, decimal,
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

        var corrected = kind == Rules.Kind.InvoiceCorrection ? ReadInvoice(sfera, id) : ReadReceipt(sfera, id);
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
            return Refused($"Nexo refused to start a {tag} of {Rules.Name(facts)}; nothing was saved", new List<string> { ex.Message }, result);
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
        result.Trace.Add(Snapshot("created", header));

        try
        {
            SetHeader(kind, request, header);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[{Tag}] Setting the header failed", tag);
            return Refused($"Nexo refused the {tag}'s dates or numbers; nothing was saved", new List<string> { ex.Message }, result);
        }

        var errors = new List<string>();
        errors.AddRange(Rules.CheckLock(tag, PeriodLock.Read(sfera, header), header.DataWydaniaWystawienia, header.DataWprowadzenia, corrected: false));
        errors.AddRange(SetLines(opened, plan, products));
        (opened.BusinessObject as IPrzelicz)?.Przelicz();
        result.Trace.Add(Snapshot("corrected", header));

        var held = header.Pozycje.OfType<PozycjaKorekty>().ToList();
        Fill(result, kind, header, held, plan);
        if (errors.Count == 0)
        {
            errors.AddRange(Rules.LineErrors(plan, held.Select(Held).ToList(), originals));
            errors.AddRange(DateErrors(kind, request, header));
        }

        if (errors.Count == 0)
        {
            var day = Rules.WarehouseDay(request);
            var needs = StockNeeds(sfera, corrected, held, day, result);
            errors.AddRange(Rules.CheckStock(needs, day));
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

        result.Warnings.AddRange(Rules.Warnings(kind, corrected.Facts, result.GrossChange, result.AmountToPay));

        // Nexo puts the correction in the corrected document's branch (DokumentPart.PrzepiszDoKorekty); anywhere else refuses it.
        if (RequestBranch.CheckInherited(header, corrected.Entity, tag) is { } branchError)
        {
            errors.Add(branchError);
        }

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
            logger.LogError(ex, "[{Tag}] Zapisz() threw for a correction of {Id}", tag, corrected.Facts.Id);
            var failed = new Outcome
            {
                Status = Status.SaveFailed,
                Message = $"Saving the {tag} failed; read GET /api/documents/{corrected.Facts.Id} (relatedDocuments) before trying again",
                Result = result,
            };
            failed.Errors.Add("Zapisz() threw; the details are in the bridge log.");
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
        logger.LogInformation("[{Tag}] Created {Number} ({SavedId}) correcting {Id}, {Lines} line(s), {Added} new",
            tag, result.Number, header.Id, corrected.Facts.Id, plan.Lines.Count, plan.NewLines.Count);

        var notKept = ReadBack(sfera, header.Id, plan, originals);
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

    private static Opened Open(Uchwyt sfera, Rules.Kind kind, Dokument entity)
    {
        if (kind == Rules.Kind.InvoiceCorrection)
        {
            var invoice = sfera.KorektyDokumentowZakupu().UtworzKorekteFakturyZakupu((DokumentDZ)entity);
            return new Opened { BusinessObject = invoice, Lines = invoice.Pozycje, Header = invoice.Dane, Shortages = invoice.Braki };
        }

        var receipt = sfera.KorektyPrzyjecZewnetrznych().UtworzKorektePrzyjeciaZewnetrznego((DokumentPZ)entity);
        return new Opened { BusinessObject = receipt, Lines = receipt.Pozycje, Header = receipt.Dane, Shortages = receipt.Braki };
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
    /// with no line is added by id, and the new lines of a swap are added. Returns what Nexo refused.
    /// </summary>
    private static List<string> SetLines(Opened opened, Rules.LinePlan plan, Dictionary<Rules.NewLine, Asortyment> products)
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

                if (wanted?.PriceNetAfter is decimal price && line.Cena.NettoPrzedRabatem != price)
                {
                    line.Cena.NettoPrzedRabatem = price;
                }
            }

            foreach (var line in plan.Lines.Where(l => !heldIds.Contains(l.OriginalPositionId)))
            {
                var wynik = opened.Lines.SprobujKorygowacPozycjeWedlugId(line.OriginalPositionId, line.QuantityAfter, out PozycjaKorekty added);
                if (wynik == null || !wynik.Wynik)
                {
                    errors.Add($"position {line.OriginalPositionId}: {wynik?.Komunikat ?? "Nexo did not correct the position"}");
                    continue;
                }

                if (line.PriceNetAfter is decimal price && added != null)
                {
                    added.Cena.NettoPrzedRabatem = price;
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
            errors.Add($"Nexo refused a line: {ex.Message}");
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
    /// What the correction takes out of stock, per product and warehouse (base unit, positions of stock-kept products whose
    /// quantity goes down), against free stock on the warehouse day and on any day.
    /// </summary>
    private static List<Rules.StockNeed> StockNeeds(
        Uchwyt sfera,
        Corrected corrected,
        IEnumerable<PozycjaKorekty> held,
        DateTime? day,
        PurchaseCorrectionDto result)
    {
        var positions = corrected.Positions.ToDictionary(p => p.Id);
        var takenOut = new Dictionary<(int Product, int? Warehouse), (Asortyment Product, Magazyn? Warehouse, decimal Quantity)>();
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
        }

        if (takenOut.Count == 0)
        {
            return new List<Rules.StockNeed>();
        }

        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        var needs = new List<Rules.StockNeed>();
        foreach (var (product, warehouse, quantity) in takenOut.Values)
        {
            var onDay = StockAtDate.Free(magazynier, day.HasValue ? StockAtDate.EndOfDay(day.Value) : null, product, warehouse);
            var anyDay = StockAtDate.Free(magazynier, null, product, warehouse);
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

        return needs;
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
        result.NetChange = result.Lines.Sum(l => l.NetChange);
        result.VatChange = result.Lines.Sum(l => l.VatChange);
        result.GrossBefore = result.Lines.Sum(l => l.GrossBefore);
        result.GrossAfter = result.Lines.Sum(l => l.GrossAfter);
        result.GrossChange = result.Lines.Sum(l => l.GrossChange);
        result.Vat.AddRange(result.Lines
            .GroupBy(l => l.VatRate)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new PurchaseCorrectionVatDto
            {
                Rate = g.Key,
                NetChange = g.Sum(l => l.NetChange),
                VatChange = g.Sum(l => l.VatChange),
                GrossChange = g.Sum(l => l.GrossChange),
            }));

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
    private static List<string> ReadBack(Uchwyt sfera, int savedId, Rules.LinePlan plan, List<Rules.OriginalLine> originals)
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
                    PriceBefore = p.CenaOryginalna.NettoPoRabacie,
                    PriceAfter = p.Cena.NettoPoRabacie,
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
                    r.PriceBefore, r.PriceAfter, r.Unit, r.VatRate, r.Warehouse))
                .ToList();
            return Rules.LineErrors(plan, held, originals).Select(e => "saved: " + e).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new List<string> { $"The saved correction {savedId} could not be read back: {ex.Message}" };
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

    private static Corrected? ReadInvoice(Uchwyt sfera, int id)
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
                Corrections = d.KorektyDokumentuZakupu.Select(k => new { k.Id, k.Symbol, Number = k.NumerWewnetrzny.PelnaSygnatura }),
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
            .Select(k => new Rules.LinkedDocument(k.Id, k.Symbol, k.NumerWewnetrzny?.PelnaSygnatura))
            .GroupBy(k => k.Id)
            .Select(g => g.First())
            .ToList(), (List<Rules.LinkedDocument>?)null);

        var facts = new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, row.DataWydaniaWystawienia, row.DataWprowadzenia, row.DataMagazynowa, row.Canceled,
            row.Currency, OrganizationUnits.Symbol(row.Branch),
            string.IsNullOrWhiteSpace(row.KsefNumber) ? null : row.KsefNumber, row.BookingStatus,
            row.OperacjePrzeliczaniaPozycji == OperacjePrzeliczaniaPozycji.Brutto_ID, row.PodmiotId,
            row.Corrections.Select(k => new Rules.LinkedDocument(k.Id, k.Symbol, k.Number)).ToList(),
            receiptCorrections);
        return new Corrected(facts, entity, entity.Pozycje.ToList());
    }

    private static Corrected? ReadReceipt(Uchwyt sfera, int id)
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
                Corrections = d.DokumentyKPZ.Select(k => new { k.Id, k.Symbol, Number = k.NumerWewnetrzny.PelnaSygnatura }),
            })
            .FirstOrDefault();
        if (row == null)
        {
            return null;
        }

        var entity = sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie().First(d => d.Id == id);

        // Nexo's KorektaPrzyjeciaZewnetrznegoBO.SprawdzBlokujPowiazanyZHandlowym: a purchase invoice or its correction
        // realizing or realized by the PZ (PodajPowiazaneDokumenty), or a purchase invoice as its DokumentPowiazany.
        var invoices = SdkMember.Read(() => entity.DokumentyRealizujace
            .Concat(entity.DokumentyRealizowane)
            .Concat(entity.DokumentPowiazany is DokumentDZ linked ? new Dokument[] { linked } : Array.Empty<Dokument>())
            .Where(d => d is DokumentDZ || d is DokumentKDZ)
            .Select(d => new Rules.LinkedDocument(d.Id, d.Symbol, d.NumerWewnetrzny?.PelnaSygnatura))
            .GroupBy(d => d.Id)
            .Select(g => g.First())
            .ToList(), (List<Rules.LinkedDocument>?)null);

        var facts = new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, row.DataWydaniaWystawienia, row.DataWprowadzenia, null, row.Canceled,
            row.Currency, OrganizationUnits.Symbol(row.Branch), null, row.BookingStatus,
            row.OperacjePrzeliczaniaPozycji == OperacjePrzeliczaniaPozycji.Brutto_ID, row.PodmiotId,
            row.Corrections.Select(k => new Rules.LinkedDocument(k.Id, k.Symbol, k.Number)).ToList(),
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
            .Select(d => new Rules.SupplierCorrection(d.Id, d.Number, d.NumerZewnetrzny, d.Canceled,
                RequestBranch.Grants(grantedBranches, OrganizationUnits.Symbol(d.Branch))))
            .ToList();
    }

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
