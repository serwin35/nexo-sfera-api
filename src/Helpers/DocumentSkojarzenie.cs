using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// "Dokumenty skojarzone": a <c>Skojarzenie</c> between two documents, saved through the <c>Skojarzenia()</c> manager.
/// </summary>
/// <remarks>
/// 5.12.2026: the owner links a production RW with its PW this way (PW MG/2022/04/9 shows "RW MG/2022/04/9" under
/// dokumenty skojarzone) and wants the RW/PW moved from ILUO linked the same. The association is its own entity, so
/// neither document is opened or saved again: their lines, dispositions and costs stay as they are.
/// <para>
/// The older <c>POST /api/documents/{id}/associate</c> and <c>DELETE /api/documents/{id}/associations/{targetId}</c> wrote
/// <c>Dokument.DokumentyPowiazane</c> on a loaded entity, which has no <c>Zapisz()</c>, and the fallback
/// <c>manager.Edytuj</c> does not exist either, so they answered success (<c>saved = true</c>) without saving. They now go
/// through this class: <see cref="Associate"/> and <see cref="Remove"/>, both read back.
/// </para>
/// </remarks>
public static class DocumentSkojarzenie
{
    public static SkojarzenieResultDto Associate(Uchwyt sfera, int mainId, SkojarzenieRequest request)
    {
        var result = new SkojarzenieResultDto { MainDocumentId = mainId, AssociatedDocumentId = request.DocumentId };
        var main = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == mainId);
        var associated = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == request.DocumentId);
        result.MainDocument = Describe(main);
        result.AssociatedDocument = Describe(associated);
        result.Refusal = Refusal(mainId, main != null, request.DocumentId, associated != null);
        if (result.Refusal != null)
        {
            return result;
        }

        result.AlreadyAssociated = Exists(sfera, mainId, request.DocumentId) || Exists(sfera, request.DocumentId, mainId);
        result.Applied = result.AlreadyAssociated;
        if (result.AlreadyAssociated || !request.Apply)
        {
            return result;
        }

        using (var association = sfera.Skojarzenia().Utworz())
        {
            association.Dane.GlownyDokument = main!;
            association.Dane.SkojarzonyDokument = associated!;

            if (!string.IsNullOrWhiteSpace(request.Description))
            {
                association.Dane.Opis = request.Description.Trim();
            }

            var saved = false;
            try
            {
                saved = association.Zapisz();
            }
            catch (Exception ex)
            {
                result.Errors.Add($"Zapisz() threw: {ex.Message}");
            }

            if (!saved)
            {
                result.Errors.AddRange(SdkErrors.Of(association));
            }
        }

        result.Applied = Exists(sfera, mainId, request.DocumentId);
        if (result.Applied)
        {
            result.Errors.Clear();
        }
        else if (result.Errors.Count == 0)
        {
            result.Errors.Add("The association is not in the database after Zapisz().");
        }

        return result;
    }

    /// <summary>
    /// The relation types of <c>POST /api/documents/{id}/associate</c> (<c>relationType</c>): only <c>related</c> (the
    /// default) is written, as a <c>Skojarzenie</c>. Nexo links realizations and corrections itself when it creates them,
    /// so the bridge does not write those links by hand. Null when allowed.
    /// </summary>
    public static string? LegacyRelationRefusal(string? relationType)
    {
        if (string.IsNullOrWhiteSpace(relationType) || string.Equals(relationType.Trim(), "related", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"relationType '{relationType}': not written. Only 'related' (a Skojarzenie, \"dokumenty skojarzone\") is; " +
               "Nexo links realizations and corrections itself when it creates them.";
    }

    public enum RemovalStatus
    {
        /// <summary>Every association between the two documents is gone (read back).</summary>
        Removed,

        /// <summary>No such document, or one outside the API key's branches (404).</summary>
        NotFound,

        /// <summary>The two documents have no association (404).</summary>
        NoAssociation,

        /// <summary>The documents are linked by Nexo itself (related or realizing documents), not by an association (400).</summary>
        SystemLink,

        /// <summary>Nexo refused, or an association is still there after the deletion (500).</summary>
        Failed,
    }

    /// <summary>The result of <see cref="Remove"/>.</summary>
    public sealed record Removal(RemovalStatus Status, string Message, List<string> Errors, List<int> RemovedIds);

    /// <summary>
    /// <c>DELETE /api/documents/{id}/associations/{targetId}</c>: deletes the associations (<c>Skojarzenie</c>) between the
    /// two documents, either way round, through <c>Skojarzenia().Znajdz(...).Usun()</c>, and reads back that none is left.
    /// A link Nexo keeps itself (<c>DokumentyPowiazane</c>, <c>DokumentyRealizujace</c>) is refused: it is part of how the
    /// documents were created, not something the bridge removes. Must run on the SDK thread.
    /// </summary>
    public static Removal Remove(Uchwyt sfera, int id, int targetId, IReadOnlyCollection<string> grantedBranches)
    {
        if (Inaccessible(sfera, grantedBranches, id, targetId) is { } notFound)
        {
            return new Removal(RemovalStatus.NotFound, notFound, new List<string>(), new List<int>());
        }

        var documents = sfera.Dokumenty().Dane.Wszystkie();
        var source = documents.First(d => d.Id == id);
        var target = documents.First(d => d.Id == targetId);

        var associations = Between(sfera, id, targetId);
        if (associations.Count == 0)
        {
            var systemLink = IsSystemLink(source, targetId) || IsSystemLink(target, id);
            return systemLink
                ? new Removal(RemovalStatus.SystemLink,
                    $"Documents {id} and {targetId} are linked by Nexo itself (related or realizing documents), not by an " +
                    "association; the bridge does not remove that link.", new List<string>(), new List<int>())
                : new Removal(RemovalStatus.NoAssociation,
                    $"Documents {id} and {targetId} have no association.", new List<string>(), new List<int>());
        }

        var errors = new List<string>();
        foreach (var association in associations)
        {
            using var opened = sfera.Skojarzenia().Znajdz(association);
            var deleted = false;
            try
            {
                deleted = opened.Usun();
            }
            catch (Exception ex)
            {
                errors.Add($"Association {association.Id}: Usun() threw: {ex.Message}");
            }

            if (!deleted)
            {
                errors.AddRange(SdkErrors.Of(opened).Select(e => $"Association {association.Id}: {e}"));
            }
        }

        var left = Between(sfera, id, targetId).Select(a => a.Id).ToList();
        var removed = associations.Select(a => a.Id).Except(left).ToList();
        if (left.Count == 0)
        {
            return new Removal(RemovalStatus.Removed, "Association removed.", new List<string>(), removed);
        }

        if (errors.Count == 0)
        {
            errors.Add($"Associations still in the database after Usun(): {string.Join(", ", left)}.");
        }

        return new Removal(RemovalStatus.Failed,
            removed.Count == 0 ? "The association was not removed." : "Not every association was removed.", errors, removed);
    }

    /// <summary>
    /// The 404 message for the first of <paramref name="ids"/> that does not exist or lies outside the API key's branches
    /// (<see cref="RequestBranch.NotAccessible"/>); null when every one is accessible.
    /// </summary>
    public static string? Inaccessible(Uchwyt sfera, IReadOnlyCollection<string> grantedBranches, params int[] ids)
    {
        foreach (var id in ids)
        {
            var document = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
            if (document == null || !RequestBranch.Grants(grantedBranches, DocumentBranch.Read(document).Symbol))
            {
                return RequestBranch.NotAccessible("Document", id);
            }
        }

        return null;
    }

    /// <summary>
    /// The bare number of a document as the legacy <c>POST {id}/associate</c> always answered it: the full number
    /// (<c>NumerWewnetrzny.PelnaSygnatura</c>), else the symbol, else the id. Must run on the SDK thread.
    /// </summary>
    public static string BareNumber(Uchwyt sfera, int id)
    {
        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { Number = d.NumerWewnetrzny.PelnaSygnatura, d.Symbol })
            .FirstOrDefault();
        return BareNumber(row?.Number, row?.Symbol, id);
    }

    /// <summary>The first of the full number and the symbol that is not blank, else the id.</summary>
    public static string BareNumber(string? number, string? symbol, int id) =>
        !string.IsNullOrWhiteSpace(number) ? number
        : !string.IsNullOrWhiteSpace(symbol) ? symbol
        : id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Why the association cannot be written; null when it can.</summary>
    public static string? Refusal(int mainId, bool mainFound, int associatedId, bool associatedFound)
    {
        if (mainId == associatedId)
        {
            return "A document cannot be associated with itself.";
        }

        if (!mainFound)
        {
            return $"Document {mainId} not found.";
        }

        return associatedFound ? null : $"Document {associatedId} not found.";
    }

    private static List<Skojarzenie> Between(Uchwyt sfera, int id, int otherId) =>
        sfera.Skojarzenia().Dane.Wszystkie()
            .Where(s => (s.GlownyDokumentId == id && s.SkojarzonyDokumentId == otherId)
                        || (s.GlownyDokumentId == otherId && s.SkojarzonyDokumentId == id))
            .OrderBy(s => s.Id)
            .ToList();

    private static bool IsSystemLink(Dokument document, int otherId) =>
        SdkMember.Read(() => document.DokumentyPowiazane.Any(d => d.Id == otherId), false)
        || SdkMember.Read(() => document.DokumentyRealizujace.Any(d => d.Id == otherId), false);

    private static bool Exists(Uchwyt sfera, int mainId, int associatedId) =>
        sfera.Skojarzenia().Dane.Wszystkie().Any(s => s.GlownyDokumentId == mainId && s.SkojarzonyDokumentId == associatedId);

    private static string? Describe(Dokument? document) => document == null
        ? null
        : $"{SdkMember.Read(() => document.NumerWewnetrzny.PelnaSygnatura, document.Symbol)} ({document.DataWydaniaWystawienia:yyyy-MM-dd})";
}
