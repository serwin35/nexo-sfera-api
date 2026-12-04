using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Sets the issue date of a saved external receipt (PZ) back to the day its goods entered stock.
/// </summary>
/// <remarks>
/// The header date (<c>Dokument.DataWydaniaWystawienia</c>) does not move stock. Nexo's stock rows keep their own date:
/// the receipts (<c>Przychody.Data</c>) and the primary receipt cost (<c>KosztyPrzyjec.Data</c>). Neither the SDK save nor
/// Subiekt moves them. PZ MG/2024/07/38 was moved from 16.07 to 15.07.2024 (4.12.2026), and its D4 still entered stock on
/// 16.07. So the only date accepted is the one on the PZ's stock receipts: this repairs a header that drifted from its
/// stock, and never moves the two apart. Only within the header's month: the number (PZ MG/yyyy/MM/n) carries it.
/// </remarks>
public static class ReceiptDate
{
    private const string ReceiptSymbol = "PZ";

    public static ReceiptDateDto Move(Uchwyt sfera, int id, DateTime date, bool apply)
    {
        var result = new ReceiptDateDto { Id = id, Date = date.Date };
        var receipts = sfera.PrzyjeciaZewnetrzne();
        var entity = receipts.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null)
        {
            result.NotFound = true;
            result.Refusals.Add($"External receipt (PZ) {id} not found.");
            return result;
        }

        using var document = receipts.Znajdz(entity);
        var header = document.Dane;
        result.FullNumber = SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura) ?? header.Symbol;
        result.Symbol = header.Symbol;
        result.IssueDateBefore = header.DataWydaniaWystawienia;
        result.EntryDate = header.DataWprowadzenia;

        if (header.Symbol != ReceiptSymbol)
        {
            result.Refusals.Add($"Only an external receipt (PZ) is handled here, this is {header.Symbol}.");
            return result;
        }

        if (header.DataWydaniaWystawienia is not DateTime issued)
        {
            result.Refusals.Add("The receipt has no issue date.");
            return result;
        }

        result.StockDates = StockDates(sfera, header);
        var target = date.Date;
        if (result.StockDates.Count != 1)
        {
            result.Refusals.Add(result.StockDates.Count == 0
                ? "The receipt has no stock receipts (Przychody), so there is no stock date to follow."
                : $"Its stock receipts have different dates ({string.Join(", ", result.StockDates.Select(d => d.ToString("yyyy-MM-dd")))}).");
            return result;
        }

        if (target != result.StockDates[0])
        {
            result.Refusals.Add($"The header can only follow its stock: the goods entered stock on {result.StockDates[0]:yyyy-MM-dd}, " +
                "and a header date does not move them.");
            return result;
        }

        if (target == issued.Date)
        {
            result.Refusals.Add($"The receipt is already dated {issued:yyyy-MM-dd}.");
            return result;
        }

        if (target.Year != issued.Year || target.Month != issued.Month)
        {
            result.Refusals.Add($"Only within {issued:yyyy-MM}: the number {result.FullNumber} carries the month.");
            return result;
        }

        header.DataWydaniaWystawienia = target;
        var businessObject = document as IObiektBiznesowy;
        result.CanSave = SdkMember.Read<bool?>(() => businessObject?.MoznaZapisac, null);
        if (!apply)
        {
            if (businessObject != null && result.CanSave == false)
            {
                result.Errors.AddRange(SdkErrors.Of(businessObject));
            }

            return result;  // disposed unsaved: nothing changes
        }

        result.Saved = document.Zapisz();
        if (!result.Saved)
        {
            if (businessObject != null)
            {
                result.Errors.AddRange(SdkErrors.Of(businessObject));
            }

            return result;
        }

        result.IssueDateAfter = header.DataWydaniaWystawienia;
        return result;
    }

    /// <summary>Distinct days of the stock receipts (<c>Przychody</c>) made by the PZ's lines, read only.</summary>
    internal static List<DateTime> StockDates(Uchwyt sfera, InsERT.Moria.ModelDanych.Dokument header)
    {
        var intakeIds = header.Pozycje
            .Select(p => SdkMember.Read<int?>(() => p.Przyjecie.Id, null))
            .Where(intakeId => intakeId != null)
            .Select(intakeId => intakeId!.Value)
            .Distinct()
            .ToList();
        if (intakeIds.Count == 0)
        {
            return new List<DateTime>();
        }

        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        return magazynier.Dane.Przychody("Partia")
            .Where(p => p.RozchodZrodlowy == null && intakeIds.Contains(p.Partia.Przyjecie.Id))
            .Select(p => p.Data)
            .ToList()
            .Select(day => day.Date)
            .Distinct()
            .OrderBy(day => day)
            .ToList();
    }
}
