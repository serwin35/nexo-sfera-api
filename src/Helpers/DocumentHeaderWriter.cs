using System.Globalization;
using System.Reflection;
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
/// from the database. A refusal opens nothing or disposes the business object unsaved, so nothing changes. The status
/// check runs on the opened copy, so it sees the status the save would replace. A document Nexo does not open (held in
/// Subiekt, or no business object) is refused (400), as in <see cref="DocumentDatesWriter"/>.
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
            errors.AddRange(Rules.CheckSaleDate(name, entity.Symbol, SaleDateKindOf(entity)));
        }

        StatusDokumentu? target = null;
        if (request.StatusId is int statusId)
        {
            target = sfera.StatusyDokumentow().Dane.Wszystkie().FirstOrDefault(s => s.Id == statusId);
            if (target == null)
            {
                errors.AddRange(Rules.CheckStatus(statusId, null, null, null, name));
            }
        }

        if (errors.Count > 0)
        {
            return Refused<T>(name, errors);  // nothing opened
        }

        var opened = Open(name, id, () => OpenDocument(documents, entity), logger);
        using var disposable = opened.BusinessObject as IDisposable;
        var header = opened.Header;
        if (opened.Refusal != null)
        {
            return Refused<T>(name, new List<string> { opened.Refusal });
        }

        if (target != null)
        {
            // On the opened copy: the status this save would replace, not the one the query saw before.
            var currentId = SdkMember.Read<int?>(() => header!.StatusDokumentuId, null);
            var current = currentId == null ? null : sfera.StatusyDokumentow().Dane.Wszystkie().FirstOrDefault(s => s.Id == currentId);
            var documentType = SdkMember.Read<int?>(() => header!.Konfiguracja.TypDokumentu, null);
            var refused = Rules.CheckStatus(target.Id, Facts(sfera, target), Facts(sfera, current), documentType, name);
            if (refused.Count > 0)
            {
                return Refused<T>(name, refused);  // disposed unsaved
            }

            if (current != null && current.Id == target.Id)
            {
                target = null;  // it has that status already: nothing to set
            }
        }

        SetCommon(header!, request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber);
        if (request.SaleDate is DateTime saleDate && header is DokumentZK order)
        {
            order.DataSprzedazy = saleDate.Date;
        }

        if (target != null)
        {
            header!.StatusDokumentu = target;
        }

        var requested = new Rules.HeaderValues(request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber,
            request.SaleDate, request.StatusId);
        return Finish(sfera, opened.BusinessObject!, header!, id, name, request.ValidateOnly, requested,
            request.SaleDate.HasValue, map, logger);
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
        var opened = Open(name, id, () => OpenWarehouseDocument(sfera, entity), logger);
        using var disposable = opened.BusinessObject as IDisposable;
        if (opened.Refusal != null)
        {
            return Refused<T>(name, new List<string> { opened.Refusal });
        }

        SetCommon(opened.Header!, request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber);
        var requested = new Rules.HeaderValues(request.Wystawil, request.Odebral, request.Notes, request.ExternalNumber, null, null);
        return Finish(sfera, opened.BusinessObject!, opened.Header!, id, name, request.ValidateOnly, requested, false, map, logger);
    }

    /// <summary>The warehouse documents <c>PATCH /api/warehouse-documents/{id}</c> edits.</summary>
    public static bool IsWarehouseDocument(Dokument document) =>
        document is DokumentWZ || document is DokumentPZ || document is DokumentRW || document is DokumentPW || document is DokumentMMW;

    /// <summary>
    /// What a status does, as text by member name, for <see cref="Rules.BehaviourDifferences"/>: every scalar member
    /// <c>StatusDokumentu</c> declares (by reflection, so a flag a later SDK adds counts too) but the presentation ones and
    /// those <see cref="Rules.CheckStatus"/> checks itself, and the statuses it gives linked documents
    /// (<c>StatusDokumentuHandlowego</c>, <c>…Przyjecia</c>, <c>…Wydania</c>, <c>…Zwrotu</c>) by id, read with one SQL
    /// projection so they never depend on lazy loading. A member that cannot be read is <see cref="Rules.Unreadable"/>.
    /// </summary>
    private static IReadOnlyDictionary<string, string?> Behaviour(Uchwyt sfera, StatusDokumentu status)
    {
        var values = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var property in typeof(StatusDokumentu).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (property.GetIndexParameters().Length > 0 || !IsScalar(type)
                || Rules.PresentationFields.Contains(property.Name, StringComparer.Ordinal)
                || Rules.SeparatelyCheckedFields.Contains(property.Name, StringComparer.Ordinal))
            {
                continue;
            }

            values[property.Name] = Read(() => Convert.ToString(property.GetValue(status), CultureInfo.InvariantCulture));
        }

        var id = status.Id;
        try
        {
            var row = sfera.StatusyDokumentow().Dane.Wszystkie()
                .Where(s => s.Id == id)
                .Select(s => new
                {
                    Trade = (int?)s.StatusDokumentuHandlowego.Id,
                    Receipt = (int?)s.StatusDokumentuPrzyjecia.Id,
                    Issue = (int?)s.StatusDokumentuWydania.Id,
                    Return = (int?)s.StatusDokumentuZwrotu.Id,
                })
                .FirstOrDefault();
            values[nameof(StatusDokumentu.StatusDokumentuHandlowego)] = row?.Trade?.ToString(CultureInfo.InvariantCulture);
            values[nameof(StatusDokumentu.StatusDokumentuPrzyjecia)] = row?.Receipt?.ToString(CultureInfo.InvariantCulture);
            values[nameof(StatusDokumentu.StatusDokumentuWydania)] = row?.Issue?.ToString(CultureInfo.InvariantCulture);
            values[nameof(StatusDokumentu.StatusDokumentuZwrotu)] = row?.Return?.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            foreach (var link in new[]
            {
                nameof(StatusDokumentu.StatusDokumentuHandlowego), nameof(StatusDokumentu.StatusDokumentuPrzyjecia),
                nameof(StatusDokumentu.StatusDokumentuWydania), nameof(StatusDokumentu.StatusDokumentuZwrotu),
            })
            {
                values[link] = Rules.Unreadable;
            }
        }

        return values;
    }

    private static bool IsScalar(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTime)
        || type == typeof(Guid);

    private static string? Read(Func<string?> getter)
    {
        try
        {
            return getter();
        }
        catch
        {
            return Rules.Unreadable;
        }
    }

    private static Rules.SaleDateKind SaleDateKindOf(Dokument document) => document switch
    {
        DokumentZK => Rules.SaleDateKind.CustomerOrder,
        DokumentHandlowy => Rules.SaleDateKind.Trade,
        _ => Rules.SaleDateKind.None,
    };

    /// <summary>A business object as opened: itself (to dispose), its header, or why it cannot be edited.</summary>
    private sealed record Opened(IObiektBiznesowy? BusinessObject, Dokument? Header, string? Refusal);

    /// <summary>
    /// Opens the business object of a saved document. Never throws: when Nexo does not open it (held in Subiekt, no
    /// business object, no header) the result carries the refusal, and whatever was opened is still returned to dispose.
    /// </summary>
    private static Opened Open(string name, int id, Func<(object? BusinessObject, Dokument? Header)> open, ILogger logger)
    {
        (object? BusinessObject, Dokument? Header) result;
        try
        {
            result = open();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[DocumentHeader] Nexo did not open document {Id} for editing", id);
            return new Opened(null, null, $"{name}: Nexo did not open it for editing: " +
                SdkRejection.Text(ex, logger, $"[DocumentHeader] Opening document {id} for editing"));
        }

        if (result.BusinessObject is not IObiektBiznesowy businessObject)
        {
            (result.BusinessObject as IDisposable)?.Dispose();
            return new Opened(null, null, $"{name}: Nexo did not open it for editing: no business object.");
        }

        return result.Header == null
            ? new Opened(businessObject, null, $"{name}: Nexo did not open it for editing: the business object has no document.")
            : new Opened(businessObject, result.Header, null);
    }

    /// <summary>The business object of any saved document (<c>IDokumenty.Znajdz</c>) and its header.</summary>
    private static (object? BusinessObject, Dokument? Header) OpenDocument(InsERT.Moria.Dokumenty.Logistyka.IDokumenty documents, Dokument entity)
    {
        var businessObject = documents.Znajdz(entity);
        if (businessObject == null)
        {
            return (null, null);
        }

        try
        {
            Dokument? header = ((dynamic)businessObject).Dane as Dokument;
            return (businessObject, header);
        }
        catch
        {
            (businessObject as IDisposable)?.Dispose();
            throw;
        }
    }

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
        Rules.HeaderValues requested, bool readSaleDate, Func<Dokument, T> map, ILogger logger)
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
                Errors = new List<string> { $"Zapisz() threw: {SdkRejection.Text(ex, logger, $"[DocumentHeader] Saving document {id}")}" },
            };
        }

        if (!saved)
        {
            var reasons = SdkErrors.Of(businessObject);
            return Refused<T>(name, reasons.Count > 0 ? reasons : new List<string> { "Nexo did not save the change and gave no reason." });
        }

        var after = ReadBack(sfera, id, readSaleDate);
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
    private static Rules.HeaderValues? ReadBack(Uchwyt sfera, int id, bool readSaleDate)
    {
        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { d.Wystawil, d.Odebral, d.Uwagi, d.NumerZewnetrzny, d.StatusDokumentuId })
            .FirstOrDefault();
        if (row == null)
        {
            return null;
        }

        // Only a customer order takes a sale date here (DocumentHeaderRules.CheckSaleDate).
        DateTime? sale = readSaleDate
            ? sfera.ZamowieniaOdKlientow().Dane.Wszystkie().Where(d => d.Id == id).Select(d => (DateTime?)d.DataSprzedazy).FirstOrDefault()
            : null;

        return new Rules.HeaderValues(row.Wystawil, row.Odebral, row.Uwagi, row.NumerZewnetrzny, sale, row.StatusDokumentuId);
    }

    private static Rules.StatusFacts? Facts(Uchwyt sfera, StatusDokumentu? status) => status == null
        ? null
        : new Rules.StatusFacts(status.Id, status.Nazwa, status.TypyDokumentow, status.Uniewazniony, Behaviour(sfera, status));

    private static string Name(Dokument document) =>
        SdkMember.Text(() => document.NumerWewnetrzny.PelnaSygnatura) ?? $"{document.Symbol} {document.Id}";

    private static Outcome<T> NotFound<T>(int id) =>
        new() { Status = Status.NotFound, Message = RequestBranch.NotAccessible("Document", id) };

    private static Outcome<T> Refused<T>(string name, List<string> errors) =>
        new() { Status = Status.Refused, Message = $"{name} not changed; nothing was saved.", Errors = errors };
}
