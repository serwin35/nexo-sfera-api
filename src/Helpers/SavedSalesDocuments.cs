using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Edits of saved documents through their business object: <c>IObiektyBiznesowe.Znajdz(encja)</c> edits its own copy of
/// the document until <c>Zapisz()</c>; disposing it unsaved discards every change.
/// </summary>
public static class SavedSalesDocuments
{
    private static readonly string[] GrossSymbols = { "FS", "PA" };

    /// <summary>The business object of a saved document of any kind (<c>IDokumenty.Znajdz</c>), or null when absent.</summary>
    public static object? Open(Uchwyt sfera, int id)
    {
        var documents = sfera.PodajObiektTypu<IDokumenty>();
        var entity = documents.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        return entity == null ? null : documents.Znajdz(entity);
    }

    /// <summary>
    /// Recalculates a saved FS or PA from gross: <c>OperacjePrzeliczaniaPozycji.Brutto_ID</c>, the VAT rate of a line that
    /// names one, the gross price of every line, <c>Przelicz()</c>, the single payment set to the new total
    /// (<c>Ustaw100Procent</c>). Lines, quantities, number, dates and stock stay. Saved only with <c>apply</c> and when
    /// nothing is refused; otherwise discarded.
    /// </summary>
    public static GrossRecalculationDto RecalculateFromGross(Uchwyt sfera, int id, RecalculateFromGrossRequest request)
    {
        var result = new GrossRecalculationDto { Id = id };
        var sales = sfera.DokumentySprzedazy();
        var entity = sales.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null)
        {
            result.NotFound = true;
            result.Refusals.Add($"Sales document {id} not found.");
            return result;
        }

        using var document = sales.Znajdz(entity);
        var header = document.Dane;
        result.FullNumber = header.NumerWewnetrzny?.PelnaSygnatura ?? header.Symbol;
        result.Symbol = header.Symbol;
        result.Before = Totals(header);

        if (!GrossSymbols.Contains(header.Symbol))
        {
            result.Refusals.Add($"Only FS and PA are recalculated, this is {header.Symbol}.");
            return result;
        }

        var positions = header.Pozycje.OrderBy(p => p.LP).ToList();
        var byLp = positions.ToDictionary(p => p.LP);
        if (request.Lines.Count != positions.Count)
        {
            result.Refusals.Add($"The request has {request.Lines.Count} lines, the document {positions.Count}.");
        }

        foreach (var line in request.Lines)
        {
            if (!byLp.TryGetValue(line.Lp, out var position))
            {
                result.Refusals.Add($"Line {line.Lp}: no such line on the document.");
            }
            else if (position.Ilosc != line.Quantity)
            {
                result.Refusals.Add($"Line {line.Lp}: quantity {position.Ilosc} on the document, {line.Quantity} in the request.");
            }
            else if (line.Symbol != null
                     && !string.Equals(SdkMember.Text(() => position.AsortymentAktualny?.Symbol), line.Symbol.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                result.Refusals.Add($"Line {line.Lp}: {SdkMember.Text(() => position.AsortymentAktualny?.Symbol) ?? "no product"} on the document, {line.Symbol} in the request.");
            }
        }

        var rates = new Dictionary<int, StawkaVat>();
        foreach (var line in request.Lines.Where(l => !string.IsNullOrWhiteSpace(l.VatRate)))
        {
            if (LineVat.Find(sfera, line.VatRate) is { } rate)
            {
                rates[line.Lp] = rate;
            }
            else
            {
                result.Refusals.Add($"Line {line.Lp}: VAT rate '{line.VatRate}' not found.");
            }
        }

        var linesBefore = positions.ToDictionary(p => p.LP, p => (Net: p.Wartosc.NettoPoRabacie, Gross: p.Wartosc.BruttoPoRabacie, Unit: p.Cena.BruttoPoRabacie, Vat: p.StawkaVat?.Symbol));
        if (result.Refusals.Count > 0)
        {
            return result;
        }

        header.OperacjePrzeliczaniaPozycji = OperacjePrzeliczaniaPozycji.Brutto_ID;
        foreach (var line in request.Lines)
        {
            if (rates.TryGetValue(line.Lp, out var rate))
            {
                byLp[line.Lp].StawkaVat = rate;
            }

            byLp[line.Lp].Cena.BruttoPrzedRabatem = line.PriceGross;
        }

        document.Przelicz();
        if (!SalesCalculation.KeptGross(header))
        {
            result.Refusals.Add(SalesCalculation.NotKept);
        }

        var gross = header.Wartosc.BruttoPoRabacie;
        var payments = header.PlatnosciDokumentow.ToList();
        if (payments.Count == 1 && payments[0].KwotaDokumentu != gross)
        {
            document.Platnosci.Ustaw100Procent(payments[0]);
        }
        else if (payments.Count > 1 && payments.Sum(p => p.KwotaDokumentu) != gross)
        {
            result.Refusals.Add($"{payments.Count} payments sum to {payments.Sum(p => p.KwotaDokumentu):0.00}, the document to {gross:0.00}; " +
                                "only a single payment is moved to the new total.");
        }

        result.After = Totals(header);
        result.Lines = positions.Select(p => new GrossRecalculationLineDto
        {
            Lp = p.LP,
            Symbol = SdkMember.Text(() => p.AsortymentAktualny?.Symbol),
            Quantity = p.Ilosc,
            VatRateBefore = linesBefore[p.LP].Vat,
            VatRateAfter = p.StawkaVat?.Symbol,
            UnitGrossBefore = linesBefore[p.LP].Unit,
            UnitGrossAfter = p.Cena.BruttoPoRabacie,
            NetBefore = linesBefore[p.LP].Net,
            NetAfter = p.Wartosc.NettoPoRabacie,
            GrossBefore = linesBefore[p.LP].Gross,
            GrossAfter = p.Wartosc.BruttoPoRabacie,
        }).ToList();

        if (request.ExpectedTotalNet is decimal net && Math.Round(result.After.TotalNet, 2) != Math.Round(net, 2))
        {
            result.Refusals.Add($"Total net {result.After.TotalNet:0.00} after the recalculation, {net:0.00} expected.");
        }

        if (request.ExpectedTotalGross is decimal expectedGross && Math.Round(result.After.TotalGross, 2) != Math.Round(expectedGross, 2))
        {
            result.Refusals.Add($"Total gross {result.After.TotalGross:0.00} after the recalculation, {expectedGross:0.00} expected.");
        }

        var businessObject = document as IObiektBiznesowy;
        result.CanSave = SdkMember.Read<bool?>(() => businessObject?.MoznaZapisac, null);
        if (result.Refusals.Count > 0 || !request.Apply)
        {
            if (businessObject != null && result.CanSave == false)
            {
                result.Errors.AddRange(SdkErrors.Of(businessObject));
            }

            return result;  // disposed unsaved: nothing changes
        }

        result.Saved = document.Zapisz();
        if (!result.Saved && businessObject != null)
        {
            result.Errors.AddRange(SdkErrors.Of(businessObject));
        }

        result.Applied = result.Saved;
        return result;
    }

    private static GrossRecalculationTotalsDto Totals(Dokument header) => new()
    {
        TotalNet = header.Wartosc.NettoPoRabacie,
        TotalGross = header.Wartosc.BruttoPoRabacie,
        AmountToPay = header.KwotaDoZaplaty,
        FromGross = SalesCalculation.KeptGross(header),
        Payments = header.PlatnosciDokumentow.Select(p => p.KwotaDokumentu).ToList(),
    };
}
