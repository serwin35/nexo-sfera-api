using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Stock issue (WZ) of a saved sales invoice. Historical invoices (dated over 30 days back) are created with status 4
/// "Bez rezerwacji", which creates no automatic documents, so they never left the warehouse. Moving the saved invoice to a
/// status that creates automatic documents with an issue effect (default 15 "Wydany towar i wykonane usługi", the status
/// receipts are saved with) makes Nexo issue the goods on save.
/// </summary>
public static class InvoiceStockIssue
{
    public const int DefaultStatusId = 15;

    /// <summary>Listed by <c>GET /api/documents/capabilities</c> as <c>stockIssue</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { "sales-invoice", "{id}/issue-stock" };

    public static StockIssueDto Issue(Uchwyt sfera, int id, int? statusId, bool apply)
    {
        var result = new StockIssueDto { Id = id };
        var sales = sfera.DokumentySprzedazy();
        var entity = sales.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null)
        {
            result.NotFound = true;
            result.Refusals.Add($"Sales document {id} not found.");
            return result;
        }

        var statuses = sfera.StatusyDokumentow().Dane.Wszystkie().ToList();
        result.Statuses = statuses.Select(Describe).ToList();
        var target = statuses.FirstOrDefault(s => s.Id == (statusId ?? DefaultStatusId));

        using var document = sales.Znajdz(entity);
        var header = document.Dane;
        result.FullNumber = SdkMember.Text(() => header.NumerWewnetrzny.PelnaSygnatura) ?? header.Symbol;
        result.Symbol = header.Symbol;
        result.IssueDate = header.DataWydaniaWystawienia;
        result.StatusBefore = Describe(header.StatusDokumentu);
        result.WarehouseCostBefore = header.KosztMagazynowyTowarowWydanych;
        result.IssuingDocumentsBefore = Issuing(header);

        if (header.Symbol != "FS")
        {
            result.Refusals.Add($"Only sales invoices (FS) are issued here, this is {header.Symbol}.");
            return result;
        }

        if (target == null)
        {
            result.Refusals.Add($"Status {statusId ?? DefaultStatusId} not found.");
            return result;
        }

        if (target.TworzDokumentyAutomatyczne != true)
        {
            result.Refusals.Add($"Status {target.Id} '{target.Nazwa}' creates no automatic documents, so no WZ.");
            return result;
        }

        result.StockLines = header.Pozycje
            .Where(p => SdkMember.Read<bool?>(() => p.AsortymentAktualny.Rodzaj.StanyMagazynowe, null) == true)
            .Select(p => $"LP {p.LP} {SdkMember.Text(() => p.AsortymentAktualny.Symbol)} x{p.Ilosc:0.####}")
            .ToList();
        if (result.StockLines.Count == 0)
        {
            result.NothingToIssue = true;  // services only: no WZ
            return result;
        }

        if (result.IssuingDocumentsBefore.Count > 0 || result.WarehouseCostBefore != 0)
        {
            result.AlreadyIssued = true;
            return result;
        }

        header.StatusDokumentu = target;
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

        result.StatusAfter = Describe(header.StatusDokumentu);
        result.WarehouseCostAfter = header.KosztMagazynowyTowarowWydanych;
        result.IssuingDocumentsAfter = Issuing(header);
        result.Issued = result.IssuingDocumentsAfter.Count > 0 || result.WarehouseCostAfter != 0;
        return result;
    }

    private static List<string> Issuing(Dokument header) => SdkMember.Read(() => header.DokumentyRealizujace
        .Select(d => $"{d.Id} {d.NumerWewnetrzny.PelnaSygnatura} {d.DataWydaniaWystawienia:yyyy-MM-dd}")
        .ToList(), new List<string>());

    private static string? Describe(StatusDokumentu? status) => status == null
        ? null
        : $"{status.Id} {status.Nazwa} (auto {status.TworzDokumentyAutomatyczne}, issue {SdkMember.Text(() => status.SkutekMagazynowyWydania.ToString())})";
}
