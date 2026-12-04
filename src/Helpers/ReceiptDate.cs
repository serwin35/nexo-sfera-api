using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Moves a saved external receipt (PZ) to an earlier day of the same month (<c>Dokument.DataWydaniaWystawienia</c>), so
/// its goods are in stock from that day. For a PZ dated after the goods were already sold: PA 24/07/000014
/// (15.07.2024) sold the only DMSUDKS03768_01-STRAZ-D4, which came on PZ MG/2024/07/38 dated 16.07.2024 (owner
/// 4.12.2026). Only earlier: a later day could leave issues made in between without stock. Only within the month: the
/// number (PZ MG/yyyy/MM/n) carries it. The entry date (<c>DataWprowadzenia</c>) stays.
/// </summary>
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
            result.Refusals.Add($"Only an external receipt (PZ) is moved here, this is {header.Symbol}.");
            return result;
        }

        if (header.DataWydaniaWystawienia is not DateTime issued)
        {
            result.Refusals.Add("The receipt has no issue date.");
            return result;
        }

        var target = date.Date;
        if (target >= issued.Date)
        {
            result.Refusals.Add($"Only an earlier day: the receipt is dated {issued:yyyy-MM-dd}, requested {target:yyyy-MM-dd}.");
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
}
