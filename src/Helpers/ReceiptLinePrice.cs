using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.ReceiptLinePriceRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Changes the net price, or the net value, of one line of a saved internal receipt (PW). Dry run unless <c>apply</c>.
/// </summary>
/// <remarks>
/// <para>
/// For a PW booked at the wrong cost: PW MG/2026/12/39 (15.12.2026) took 4 x DMSZEKM00391 in at 298.81 (1 195.24), while
/// RW MG/2026/12/40 it was produced from is worth 1 235.27. Opened by <c>PrzychodyWewnetrzne().Znajdz</c>; the price is
/// set on <c>Cena.NettoPrzedRabatem</c>, the value on <c>Wartosc.NettoPoRabacie</c>, then <c>Przelicz()</c>. Nexo does
/// the arithmetic (SDK 63.0.0.9652, <c>InsERT.Moria.Logistyka</c> IL): from a price, the price is rounded to the
/// document's price precision and the value is price x quantity rounded to the currency's precision
/// (<c>CenaWartosc.WyliczCenyIWartosciBezMarzy</c>); from a value, the value is kept (rounded to the currency's
/// precision) and the price is value / quantity rounded to the price precision (<c>WyliczCenyZWartosciBezMarzy</c>).
/// The price precision is <c>Waluta.PrecyzjaCeny</c> when the document's configuration has
/// <c>PrecyzjaCenyNaDokumencie</c>, else <c>Waluta.Precyzja</c> (<c>BazoweOperacjePrzeliczaniaPozycji.PrecyzjaCeny</c>).
/// The bridge never rounds: the response shows Nexo's figures.
/// </para>
/// <para>
/// All or nothing: refused unless the line holds the expected product, quantity and price and has no discount, and unless
/// only that line's price and value and the totals (by the same amount) change; every other line and the header must
/// come out unchanged. The response lists the issues that took from the line's lot: their warehouse cost stays as it was
/// until a cost correction (<c>POST /api/inventory/cost-correction</c>), which this endpoint never runs.
/// </para>
/// </remarks>
public static class ReceiptLinePrice
{
    private const string CostCorrectionNote =
        "The issues listed keep their warehouse cost until Nexo's cost correction (KK) recalculates it: after the save, "
        + "run POST /api/inventory/cost-correction with this warehouse and date range, as a dry run first. "
        + "This endpoint does not run it.";

    public static ReceiptLinePriceDto Change(
        Uchwyt sfera, int id, ReceiptLinePriceRequest request, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        var target = Rules.TargetOf(request);
        var result = new ReceiptLinePriceDto
        {
            Id = id,
            LineId = request.LineId,
            ProductSymbol = request.ExpectedProductSymbol,
            Changed = target switch
            {
                Rules.Target.Price => "price",
                Rules.Target.Value => "value",
                _ => null,
            },
            Requested = request.PriceNet ?? request.ValueNet,
        };
        result.Refusals.AddRange(Rules.RequestErrors(request));
        if (result.Refusals.Count > 0 || target == null)
        {
            return result;
        }

        var entity = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null || !RequestBranch.Grants(grantedBranches, DocumentBranch.Read(entity).Symbol))
        {
            result.NotFound = true;
            result.Refusals.Add(RequestBranch.NotAccessible("Document", id));
            return result;
        }

        result.FullNumber = SdkMember.Text(() => entity.NumerWewnetrzny.PelnaSygnatura) ?? entity.Symbol;
        result.Symbol = entity.Symbol;
        if (entity is not DokumentPW internalReceipt)
        {
            result.Refusals.Add(Rules.DocumentTypeRefusal(entity.Symbol) ?? $"Document {id} is not an internal receipt (PW).");
            return result;
        }

        IPrzychodWewnetrzny document;
        try
        {
            document = sfera.PrzychodyWewnetrzne().Znajdz(internalReceipt);
        }
        catch (Exception ex)
        {
            result.Refusals.Add($"Nexo will not open {result.FullNumber} for editing: " +
                SdkRejection.Text(ex, logger, $"Opening receipt {id} for editing"));
            return result;
        }

        using (document)
        {
            return Change(sfera, document, document.Dane, request, target.Value, grantedBranches, result, logger);
        }
    }

    private static ReceiptLinePriceDto Change(Uchwyt sfera, IPrzychodWewnetrzny document, DokumentPW header,
        ReceiptLinePriceRequest request, Rules.Target target, IReadOnlyCollection<string> grantedBranches, ReceiptLinePriceDto result, ILogger logger)
    {
        var line = header.Pozycje.FirstOrDefault(p => p.Id == request.LineId);
        if (line == null)
        {
            result.Refusals.Add($"{result.FullNumber} has no line {request.LineId}.");
            return result;
        }

        var before = States(header);
        var lineBefore = before.First(l => l.Id == request.LineId);
        result.ProductSymbol = lineBefore.Symbol;
        result.Quantity = lineBefore.Quantity;
        result.PriceNetBefore = lineBefore.PriceNet;
        result.ValueNetBefore = lineBefore.ValueNet;
        result.LinesBefore = before.Select(Rules.Describe).ToList();
        result.CurrencyDecimals = SdkMember.Read<int?>(() => header.Waluta.Precyzja, null);
        result.CurrencyPriceDecimals = SdkMember.Read<int?>(() => header.Waluta.PrecyzjaCeny, null);
        result.Refusals.AddRange(Rules.LineErrors(lineBefore,
            SdkMember.Read(() => line.Cena.RabatProcent, 0m), SdkMember.Read(() => line.Cena.RabatWartosc, 0m), request));
        if (result.Refusals.Count > 0)
        {
            return result;
        }

        var intakeId = SdkMember.Read<int?>(() => line.Przyjecie.Id, null);
        result.Issues = intakeId == null ? new List<ReceiptLineIssueDto>() : Issues(sfera, intakeId.Value, grantedBranches);
        var range = Rules.CostCorrectionRange(
            intakeId == null ? null : ReceiptDay(sfera, intakeId.Value), result.Issues.Select(i => i.Date).ToList());
        if (range is { } days)
        {
            result.CostCorrection = new CostCorrectionHintDto
            {
                Warehouse = SdkMember.Text(() => header.Magazyn.Symbol),
                DateFrom = days.From,
                DateTo = days.To,
                Note = CostCorrectionNote,
            };
        }

        var headerBefore = Header(header);
        result.TotalNetBefore = SdkMember.Read(() => header.Wartosc.NettoPoRabacie, 0m);
        result.TotalGrossBefore = SdkMember.Read(() => header.Wartosc.BruttoPoRabacie, 0m);

        try
        {
            if (target == Rules.Target.Price)
            {
                line.Cena.NettoPrzedRabatem = request.PriceNet!.Value;
            }
            else
            {
                line.Wartosc.NettoPoRabacie = request.ValueNet!.Value;
            }

            (document as IPrzelicz)?.Przelicz();
        }
        catch (Exception ex)
        {
            result.Refusals.Add($"Nexo refused the change: {SdkRejection.Text(ex, logger, $"Changing the price of line {request.LineId}")}");
            return result;  // disposed unsaved: nothing changes
        }

        var after = States(header);
        Describe(result, header, after, request);
        result.Refusals.AddRange(Rules.ChangeErrors(before, after, request));
        result.Refusals.AddRange(Rules.HeaderErrors(headerBefore, Header(header)));
        if (after.FirstOrDefault(l => l.Id == request.LineId) is { } lineAfter)
        {
            result.Refusals.AddRange(Rules.TotalErrors(result.TotalNetBefore, result.TotalNetAfter,
                result.TotalGrossBefore, result.TotalGrossAfter, lineBefore, lineAfter));
        }

        if (result.Refusals.Count > 0)
        {
            return result;  // disposed unsaved: nothing changes
        }

        result.CanSave = SdkMember.Read<bool?>(() => document.MoznaZapisac, null);
        if (result.CanSave == false)
        {
            var messages = SdkErrors.Of(document);
            result.Errors.AddRange(messages.Count > 0
                ? messages
                : new List<string> { $"{result.FullNumber}: Nexo says it cannot be saved without naming a reason." });
            return result;  // disposed unsaved: nothing changes
        }

        // Nexo's info and warnings, read from the entities (Bledy is empty once Nexo can save); no verdict: what Bledy holds.
        result.NexoMessages.AddRange(result.CanSave == true ? SdkErrors.Notes(document) : SdkErrors.Of(document));
        if (!request.Apply)
        {
            return result;  // disposed unsaved: nothing changes
        }

        result.Saved = document.Zapisz();
        if (!result.Saved)
        {
            result.Errors.AddRange(SdkErrors.Of(document));
            return result;
        }

        // Read back: the lines and totals Nexo holds after the save must be the ones the check above accepted.
        var saved = States(header);
        var totalNet = result.TotalNetAfter;
        var totalGross = result.TotalGrossAfter;
        Describe(result, header, saved, request);
        if (!saved.SequenceEqual(after) || result.TotalNetAfter != totalNet || result.TotalGrossAfter != totalGross)
        {
            result.Errors.Add($"Saved, but Nexo holds other figures than were checked: net total {totalNet} -> {result.TotalNetAfter}, "
                + $"lines {string.Join("; ", after.Select(Rules.Describe))} -> {string.Join("; ", saved.Select(Rules.Describe))}. "
                + "Read the document before anything else.");
        }

        return result;
    }

    /// <summary>The figures after the change (or after the save) into the response.</summary>
    private static void Describe(ReceiptLinePriceDto result, DokumentPW header, List<Rules.LineState> lines, ReceiptLinePriceRequest request)
    {
        var line = lines.FirstOrDefault(l => l.Id == request.LineId);
        result.LinesAfter = lines.Select(Rules.Describe).ToList();
        result.PriceNetAfter = line?.PriceNet;
        result.ValueNetAfter = line?.ValueNet;
        result.RoundedByNexo = line != null && Rules.RoundedByNexo(line, request);
        result.TotalNetAfter = SdkMember.Read(() => header.Wartosc.NettoPoRabacie, 0m);
        result.TotalGrossAfter = SdkMember.Read(() => header.Wartosc.BruttoPoRabacie, 0m);
    }

    /// <summary>
    /// The issues (<c>Rozchody</c> with a <c>Wydanie</c>) that took from the lot of the line's receipt
    /// (<c>Partia.Przyjecie</c>), returns re-issued included. Read only. A document outside the API key's branches keeps
    /// its row, date and quantity, not its id, number and the issue's cost (<see cref="DocumentReadScope.Readable"/>), as
    /// <c>receipt-lines</c> and <c>party</c> withhold them in their stock.
    /// </summary>
    internal static List<ReceiptLineIssueDto> Issues(Uchwyt sfera, int intakeId, IReadOnlyCollection<string> grantedBranches)
    {
        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        return magazynier.Dane.Rozchody()
            .Where(r => r.Wydanie != null && r.Partia.Przyjecie.Id == intakeId)
            .Select(r => new
            {
                r.Id,
                r.Data,
                r.Ilosc,
                Cost = (decimal?)r.KosztMagazynowy,
                DocumentId = (int?)r.Wydanie.PozycjaDokumentu.Dokument.Id,
                Number = r.Wydanie.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                HasUnit = r.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzeniaId != null,
                Branch = r.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzenia.Symbol,
            })
            .ToList()
            .OrderBy(r => r.Data)
            .ThenBy(r => r.Id)
            .Select(r =>
            {
                var readable = DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(r.HasUnit, r.Branch));
                return new ReceiptLineIssueDto
                {
                    IssueId = r.Id,
                    Date = r.Data,
                    Quantity = r.Ilosc,
                    WarehouseCost = readable ? r.Cost : null,
                    DocumentId = readable ? r.DocumentId : null,
                    DocumentNumber = readable ? r.Number : null,
                    DocumentAccessible = r.DocumentId == null ? null : readable,
                };
            })
            .ToList();
    }

    /// <summary>The first day the line's receipt entered stock (<c>Przychody.Data</c>, returns aside), read only.</summary>
    internal static DateTime? ReceiptDay(Uchwyt sfera, int intakeId)
    {
        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        var days = magazynier.Dane.Przychody("Partia")
            .Where(p => p.RozchodZrodlowy == null && p.Partia.Przyjecie.Id == intakeId)
            .Select(p => p.Data)
            .ToList();
        return days.Count == 0 ? null : days.Min().Date;
    }

    private static Rules.HeaderState Header(DokumentPW header) => new(
        SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura),
        SdkMember.Read<DateTime?>(() => header.DataWydaniaWystawienia, null),
        SdkMember.Read<DateTime?>(() => header.DataWprowadzenia, null),
        SdkMember.Text(() => header.Magazyn.Symbol),
        SdkMember.Read<int?>(() => header.StatusDokumentuId, null),
        SdkMember.Text(() => header.Uwagi));

    private static List<Rules.LineState> States(Dokument header) => header.Pozycje
        .Select(p => new Rules.LineState(
            p.Id,
            SdkMember.Text(() => p.AsortymentAktualny.Symbol),
            p.Ilosc,
            SdkMember.Read(() => p.Cena.NettoPrzedRabatem, 0m),
            SdkMember.Read(() => p.Wartosc.NettoPoRabacie, 0m),
            SdkMember.Read(() => p.Wartosc.BruttoPoRabacie, 0m)))
        .OrderBy(l => l.Id)
        .ToList();
}
