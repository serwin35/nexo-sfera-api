using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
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
    private const string IssueSymbol = "WZ";

    /// <summary>Listed by <c>GET /api/documents/capabilities</c> as <c>stockIssue</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { "sales-invoice", "{id}/issue-stock" };

    public static StockIssueDto Issue(Uchwyt sfera, int id, int? statusId, DateTime? warehouseDate, bool apply)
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

        var stockPositions = header.Pozycje
            .Where(p => SdkMember.Read<bool?>(() => p.AsortymentAktualny.Rodzaj.StanyMagazynowe, null) == true)
            .ToList();
        result.StockLines = stockPositions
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

        if (header.StatusDokumentu?.TworzDokumentyAutomatyczne == true)
        {
            // Setting the same kind of status again changes nothing; an invoice in such a status without a linked WZ
            // needs a look in Subiekt, not a second issue.
            result.Refusals.Add($"Status {Describe(header.StatusDokumentu)} already creates automatic documents, yet no WZ " +
                "is linked and the warehouse cost is 0: check the invoice in Subiekt.");
            return result;
        }

        if (header.DataWydaniaWystawienia is not DateTime issued)
        {
            result.Refusals.Add("The invoice has no issue date.");
            return result;
        }

        var issueDay = (warehouseDate ?? issued).Date;
        if (warehouseDate != null)
        {
            // The WZ may follow the invoice (goods delivered after an invoice issued ahead, FS 2024/06/16), never precede it.
            if (issueDay < issued.Date || issueDay > DateTime.Today)
            {
                result.Refusals.Add($"warehouseDate {issueDay:yyyy-MM-dd} must be between the invoice date {issued:yyyy-MM-dd} and today.");
                return result;
            }

            if (header is not DokumentHandlowy trade)
            {
                result.Refusals.Add("Only a trade document carries a warehouse date (DokumentHandlowy.DataMagazynowa).");
                return result;
            }

            trade.SynchronizacjaDatyMagazynowej = (byte)SposobSynchronizacjiDatyMagazynowej.Brak;
            trade.DataMagazynowa = issueDay;
        }

        result.WarehouseDate = issueDay;
        result.Shortages = Shortages(sfera, header, stockPositions, issueDay);
        if (result.Shortages.Count > 0)
        {
            // Nexo refuses such a save without a validation message (FS 2024/06/16, 4.12.2026), so say why up front.
            result.Refusals.Add($"Not enough free stock on {issueDay:yyyy-MM-dd} for the WZ.");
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

    /// <summary>
    /// WZ linked to the invoice. Nexo links the automatic WZ through <c>DokumentyPowiazane</c>; <c>DokumentyRealizujace</c>
    /// alone came back empty for invoices that had one (FS 2024/06/15 and 27, 4.12.2026).
    /// </summary>
    private static List<string> Issuing(Dokument header) => SdkMember.Read(() => header.DokumentyPowiazane
        .Concat(header.DokumentyRealizujace)
        .Where(d => d.Symbol == IssueSymbol)
        .GroupBy(d => d.Id)
        .Select(g => g.First())
        .Select(d => $"{d.Id} {d.NumerWewnetrzny.PelnaSygnatura} {d.DataWydaniaWystawienia:yyyy-MM-dd}")
        .ToList(), new List<string>());

    /// <summary>Cards whose free quantity on the issue day (<c>IMagazynier.IloscWolna</c>) is below what the invoice issues.</summary>
    private static List<string> Shortages(Uchwyt sfera, Dokument header, IReadOnlyCollection<PozycjaDokumentu> stockPositions, DateTime day)
    {
        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        return stockPositions
            .GroupBy(p => p.AsortymentAktualny.Id)
            .Select(g =>
            {
                var product = g.First().AsortymentAktualny;
                var needed = g.Sum(p => SdkMember.Read(() => p.IloscWJednostceBazowej, p.Ilosc));
                var free = StockAtDate.Free(magazynier, day, product, header.Magazyn);
                return free < needed ? $"{product.Symbol}: needed {needed:0.####}, free {free:0.####} on {day:yyyy-MM-dd}" : null;
            })
            .Where(text => text != null)
            .Select(text => text!)
            .ToList();
    }

    private static string? Describe(StatusDokumentu? status) => status == null
        ? null
        : $"{status.Id} {status.Nazwa} (auto {status.TworzDokumentyAutomatyczne}, issue {SdkMember.Text(() => status.SkutekMagazynowyWydania.ToString())})";
}
