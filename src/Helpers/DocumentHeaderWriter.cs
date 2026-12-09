using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.DocumentHeaderRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Writes the header fields of a saved document (<c>PATCH /api/documents/{id}</c>,
/// <c>PATCH /api/warehouse-documents/{id}</c>): typed, all or nothing, with Nexo's own validation and a read-back.
/// </summary>
/// <remarks>
/// <para>
/// In one <c>ExecuteWithLockAsync</c>: the document by id (typed SQL), the API key's branches (a document outside them is
/// answered as missing), every check of <see cref="DocumentHeaderRules"/>, then the business object
/// (<c>IDokumenty.Znajdz</c>; for warehouse documents the manager of their kind, e.g.
/// <c>PrzyjeciaZewnetrzne().Znajdz</c>), the values set, <c>MoznaZapisac</c>, one <c>Zapisz()</c>, and the values read back
/// from the database. A refusal opens nothing or disposes the business object unsaved, so nothing changes.
/// </para>
/// <para>
/// <c>validateOnly</c> stops after <c>MoznaZapisac</c>: Nexo's own errors come back as a refusal, nothing is saved.
/// </para>
/// </remarks>
public static class DocumentHeaderWriter
{
    public enum Status
    {
        /// <summary>Saved and read back as requested, or (validateOnly) Nexo accepts the change; nothing more to do.</summary>
        Ok,

        /// <summary>No such document, or not in a branch the API key was granted (404).</summary>
        NotFound,

        /// <summary>Refused by the bridge or by Nexo; nothing saved (400).</summary>
        Refused,

        /// <summary><c>Zapisz()</c> threw, or the document was saved without a requested value (500).</summary>
        SaveFailed,
    }

    /// <summary>The result; <see cref="Data"/> is the document mapped by the caller while it was still open.</summary>
    public sealed class Outcome<T>
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; init; } = new();
        public T? Data { get; init; }
    }

    /// <summary>
    /// <c>PATCH /api/documents/{id}</c>. <paramref name="map"/> maps the saved header (the business object's document)
    /// before it is disposed. Must run on the SDK thread.
    /// </summary>
    public static Outcome<T> UpdateDocument<T>(
        Uchwyt sfera, int id, UpdateDocumentRequest request, IReadOnlyCollection<string> grantedBranches,
        Func<Dokument, T> map, ILogger logger)
    {
        var documents = sfera.Dokumenty();
        var entity = documents.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null || !RequestBranch.Grants(grantedBranches, DocumentBranch.Read(entity).Symbol))
        {
            return NotFound<T>(id);
        }

        var name = Name(entity);
        var errors = new List<string>();
        if (request.SaleDate.HasValue)
        {
            errors.AddRange(Rules.CheckSaleDate(name, entity.Symbol, CarriesSaleDate(entity)));
        }

        StatusDokumentu? target = null;
        if (request.StatusId is int statusId)
        {
            target = sfera.StatusyDokumentow().Dane.Wszystkie().FirstOrDefault(s => s.Id == statusId);
            var current = SdkMember.Read(() => entity.StatusDokumentu, null);
            var documentType = SdkMember.Read<int?>(() => entity.Konfiguracja.TypDokumentu, null);
            errors.AddRange(Rules.CheckStatus(statusId, Facts(target), Facts(current), documentType, name));
            if (current != null && target != null && current.Id == target.Id)
            {
                target = null;  // it has that status already: nothing to set
            }
        }

        if (errors.Count > 0)
        {
            return Refused<T>(name, errors);
        }

        var businessObject = documents.Znajdz(entity);
        using var disposable = businessObject as IDisposable;
        if (((dynamic)businessObject).Dane is not Dokument header)
        {
            return new Outcome<T> { Status = Status.SaveFailed, Message = $"{name}: the document could not be opened for editing; nothing was saved." };
        }

        SetCommon(header, request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber);
        if (request.SaleDate is DateTime saleDate)
        {
            switch (header)
            {
                case DokumentHandlowy trade:
                    trade.DataSprzedazy = saleDate.Date;
                    break;
                case DokumentZK order:
                    order.DataSprzedazy = saleDate.Date;
                    break;
            }
        }

        if (target != null)
        {
            header.StatusDokumentu = target;
        }

        var requested = new Rules.HeaderValues(request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber,
            request.SaleDate, request.StatusId);
        return Finish(sfera, businessObject, header, id, name, request.ValidateOnly, requested,
            request.SaleDate.HasValue ? entity : null, map, logger);
    }

    /// <summary>
    /// <c>PATCH /api/warehouse-documents/{id}</c> on a WZ, PZ, RW, PW or MMW, opened by the manager of its kind.
    /// <paramref name="map"/> maps the saved header before it is disposed. Must run on the SDK thread.
    /// </summary>
    public static Outcome<T> UpdateWarehouseDocument<T>(
        Uchwyt sfera, int id, UpdateWarehouseDocumentRequest request, IReadOnlyCollection<string> grantedBranches,
        Func<Dokument, T> map, ILogger logger)
    {
        var entity = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null || !IsWarehouseDocument(entity)
            || !RequestBranch.Grants(grantedBranches, DocumentBranch.Read(entity).Symbol))
        {
            return new Outcome<T>
            {
                Status = Status.NotFound,
                Message = $"Warehouse document {id}: not found (WZ, PZ, RW, PW, MMW), or not in a branch this API key was granted.",
            };
        }

        var name = Name(entity);
        var (businessObject, header) = OpenWarehouseDocument(sfera, entity);
        using var disposable = businessObject as IDisposable;
        if (businessObject is not IObiektBiznesowy opened || header == null)
        {
            return new Outcome<T> { Status = Status.SaveFailed, Message = $"{name}: the document could not be opened for editing; nothing was saved." };
        }

        SetCommon(header, request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber);
        var requested = new Rules.HeaderValues(request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber, null, null);
        return Finish(sfera, opened, header, id, name, request.ValidateOnly, requested, null, map, logger);
    }

    /// <summary>The warehouse documents <c>PATCH /api/warehouse-documents/{id}</c> edits.</summary>
    public static bool IsWarehouseDocument(Dokument document) =>
        document is DokumentWZ || document is DokumentPZ || document is DokumentRW || document is DokumentPW || document is DokumentMMW;

    /// <summary>
    /// Documents whose sale date PATCH writes and reads back through their own manager: sales and purchase documents and
    /// their corrections (<c>DokumentHandlowy</c>), and customer orders.
    /// </summary>
    private static bool CarriesSaleDate(Dokument document) =>
        document is DokumentDS || document is DokumentKDS || document is DokumentDZ || document is DokumentKDZ || document is DokumentZK;

    private static (object? BusinessObject, Dokument? Header) OpenWarehouseDocument(Uchwyt sfera, Dokument entity)
    {
        switch (entity)
        {
            case DokumentPZ receipt:
            {
                var document = sfera.PrzyjeciaZewnetrzne().Znajdz(receipt);
                return (document, document?.Dane);
            }
            case DokumentWZ issue:
            {
                var document = sfera.WydaniaZewnetrzne().Znajdz(issue);
                return (document, document?.Dane);
            }
            case DokumentRW internalIssue:
            {
                var document = sfera.RozchodyWewnetrzne().Znajdz(internalIssue);
                return (document, document?.Dane);
            }
            case DokumentPW internalReceipt:
            {
                var document = sfera.PrzychodyWewnetrzne().Znajdz(internalReceipt);
                return (document, document?.Dane);
            }
            case DokumentMMW transfer:
            {
                var document = sfera.WydaniaMiedzymagazynowe().Znajdz(transfer);
                return (document, document?.Dane);
            }
            default:
                return (null, null);
        }
    }

    /// <summary>Sets the text fields that were sent; an empty string clears one.</summary>
    private static void SetCommon(Dokument header, string? wystawil, string? odebral, string? notes, string? externalNumber)
    {
        if (wystawil != null) header.Wystawil = wystawil;
        if (odebral != null) header.Odebral = odebral;
        if (notes != null) header.Uwagi = notes;
        if (externalNumber != null) header.NumerZewnetrzny = externalNumber;
    }

    private static Outcome<T> Finish<T>(
        Uchwyt sfera, IObiektBiznesowy businessObject, Dokument header, int id, string name, bool validateOnly,
        Rules.HeaderValues requested, Dokument? saleDateOf, Func<Dokument, T> map, ILogger logger)
    {
        var canSave = SdkMember.Read<bool?>(() => businessObject.MoznaZapisac, null);
        if (canSave == false)
        {
            var reasons = SdkErrors.Of(businessObject);
            return Refused<T>(name, reasons.Count > 0 ? reasons : new List<string> { "Nexo refuses the change (MoznaZapisac is false) without a reason." });
        }

        if (validateOnly)
        {
            return new Outcome<T>
            {
                Status = Status.Ok,
                Message = $"Validation only: {name} can take the change; nothing was saved.",
                Data = map(header),
            };
        }

        bool saved;
        try
        {
            saved = businessObject.Zapisz();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[DocumentHeader] {Id} {Name}: Zapisz() threw", id, name);
            return new Outcome<T>
            {
                Status = Status.SaveFailed,
                Message = $"Saving {name} failed; read GET /api/documents/{id} before trying again.",
                Errors = new List<string> { $"Zapisz() threw: {ex.Message}" },
            };
        }

        if (!saved)
        {
            var reasons = SdkErrors.Of(businessObject);
            return Refused<T>(name, reasons.Count > 0 ? reasons : new List<string> { "Nexo did not save the change and gave no reason." });
        }

        var after = ReadBack(sfera, id, saleDateOf);
        var notKept = after == null
            ? new List<string> { "The document could not be read back after Zapisz()." }
            : Rules.NotKept(requested, after);
        if (notKept.Count > 0)
        {
            logger.LogWarning("[DocumentHeader] {Id} {Name}: saved, not kept: {NotKept}", id, name, string.Join("; ", notKept));
            return new Outcome<T>
            {
                Status = Status.SaveFailed,
                Message = $"{name} was saved, but Nexo did not keep every requested value; read GET /api/documents/{id}.",
                Errors = notKept,
            };
        }

        logger.LogInformation("[DocumentHeader] {Id} {Name}: updated", id, name);
        return new Outcome<T> { Status = Status.Ok, Message = $"{name} updated.", Data = map(header) };
    }

    /// <summary>The header values as the database holds them now (SQL projections, never the cached entity).</summary>
    private static Rules.HeaderValues? ReadBack(Uchwyt sfera, int id, Dokument? saleDateOf)
    {
        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { d.Wystawil, d.Odebral, d.Uwagi, d.NumerZewnetrzny, d.StatusDokumentuId })
            .FirstOrDefault();
        if (row == null)
        {
            return null;
        }

        DateTime? sale = saleDateOf switch
        {
            null => null,
            DokumentZK => sfera.ZamowieniaOdKlientow().Dane.Wszystkie().Where(d => d.Id == id).Select(d => (DateTime?)d.DataSprzedazy).FirstOrDefault(),
            DokumentKDS => sfera.KorektyDokumentowSprzedazy().Dane.Wszystkie().Where(d => d.Id == id).Select(d => (DateTime?)d.DataSprzedazy).FirstOrDefault(),
            DokumentDS => sfera.DokumentySprzedazy().Dane.Wszystkie().Where(d => d.Id == id).Select(d => (DateTime?)d.DataSprzedazy).FirstOrDefault(),
            DokumentKDZ => sfera.KorektyDokumentowZakupu().Dane.Wszystkie().Where(d => d.Id == id).Select(d => (DateTime?)d.DataSprzedazy).FirstOrDefault(),
            DokumentDZ => sfera.DokumentyZakupu().Dane.Wszystkie().Where(d => d.Id == id).Select(d => (DateTime?)d.DataSprzedazy).FirstOrDefault(),
            _ => null,
        };

        return new Rules.HeaderValues(row.Wystawil, row.Odebral, row.Uwagi, row.NumerZewnetrzny, sale, row.StatusDokumentuId);
    }

    private static Rules.StatusFacts? Facts(StatusDokumentu? status) => status == null
        ? null
        : new Rules.StatusFacts(status.Id, status.Nazwa, status.TypyDokumentow, status.Uniewazniony,
            status.TworzDokumentyAutomatyczne, status.SkutekMagazynowyWydania, status.SkutekMagazynowyPrzyjecia, status.TypRezerwacji);

    private static string Name(Dokument document) =>
        SdkMember.Text(() => document.NumerWewnetrzny.PelnaSygnatura) ?? $"{document.Symbol} {document.Id}";

    private static Outcome<T> NotFound<T>(int id) =>
        new() { Status = Status.NotFound, Message = RequestBranch.NotAccessible("Document", id) };

    private static Outcome<T> Refused<T>(string name, List<string> errors) =>
        new() { Status = Status.Refused, Message = $"{name} not changed; nothing was saved.", Errors = errors };
}
