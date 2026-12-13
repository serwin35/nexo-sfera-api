using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// API-key branch scope of the document reads that were not scoped: <c>GET /api/documents/{id}</c> (and its
/// <c>relatedDocuments</c>) and <c>GET /api/documents/{id}/associations</c>. The document asked for is answered as a
/// missing one when it lies outside the key's branches (<see cref="RequestBranch.NotAccessible"/>), checked first; a
/// linked document outside them is left out of the list and only counted (<see cref="HiddenMessage"/>), so a limited key
/// learns neither its id nor its number, and still knows the list is not complete.
/// </summary>
/// <remarks>
/// A key without branches (<see cref="RequestBranch.Granted"/> empty) sees everything, as before, and costs no extra
/// query. A document without a unit (<c>MiejsceWprowadzeniaId</c> null) belongs to no branch, so every key may read it
/// (<see cref="Readable"/>): a limited key must not lose sight of a document no branch owns (WolfFire takes a 404 for a
/// deleted document and cancels it, COD-965). A document with a unit whose symbol is empty or cannot be read is not such a
/// document: it is outside every granted branch (fail closed). The writes stay closed for a document without a unit too
/// (<see cref="RequestBranch.Grants"/>).
/// </remarks>
public static class DocumentReadScope
{
    /// <summary>
    /// Whether a key granted <paramref name="grantedBranches"/> (empty: no limit) may read a document entered in
    /// <paramref name="unit"/>: the document has no unit (it belongs to no branch), or the key was granted the unit's
    /// symbol. A unit without a symbol matches no granted branch. Reads only; a write takes
    /// <see cref="RequestBranch.Grants"/>, which refuses a document without a unit to a limited key.
    /// </summary>
    public static bool Readable(IReadOnlyCollection<string> grantedBranches, DocumentUnit unit) =>
        !unit.HasUnit || RequestBranch.Grants(grantedBranches, unit.Symbol);

    /// <summary>
    /// Whether a key limited to <paramref name="grantedBranches"/> must be answered as if the document did not exist: it
    /// does not, or it is outside those branches. One SQL projection of the document's unit symbol; false without a query
    /// for a key without branches, whose own lookup says whether the document exists. Must run on the SDK thread.
    /// </summary>
    public static bool Hidden(Uchwyt sfera, int id, IReadOnlyCollection<string> grantedBranches)
    {
        if (grantedBranches.Count == 0)
        {
            return false;
        }

        var header = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                d.Id,
                HasUnit = d.MiejsceWprowadzeniaId != null,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            })
            .FirstOrDefault();
        return header == null || !Readable(grantedBranches, DocumentUnit.Of(header.HasUnit, header.Branch));
    }

    /// <summary>
    /// The document, when it exists and a key granted <paramref name="grantedBranches"/> may read it (<see cref="Hidden"/>);
    /// else null, one answer for both. Must run on the SDK thread.
    /// </summary>
    public static Dokument? Find(Uchwyt sfera, int id, IReadOnlyCollection<string> grantedBranches) =>
        Hidden(sfera, id, grantedBranches) ? null : sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);

    /// <summary>
    /// The unit of each document in <paramref name="ids"/> that exists; one SQL query. Empty for a key without branches,
    /// which needs none. Must run on the SDK thread.
    /// </summary>
    public static Dictionary<int, DocumentUnit> Branches(Uchwyt sfera, IEnumerable<int> ids, IReadOnlyCollection<string> grantedBranches)
    {
        var wanted = ids.Distinct().ToList();
        if (grantedBranches.Count == 0 || wanted.Count == 0)
        {
            return new Dictionary<int, DocumentUnit>();
        }

        return sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => wanted.Contains(d.Id))
            .Select(d => new
            {
                d.Id,
                HasUnit = d.MiejsceWprowadzeniaId != null,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            })
            .AsEnumerable()
            .GroupBy(d => d.Id)
            .ToDictionary(g => g.Key, g => DocumentUnit.Of(g.First().HasUnit, g.First().Branch));
    }

    /// <summary>
    /// The items a key granted <paramref name="grantedBranches"/> may see, in their order, and how many distinct documents
    /// were left out (<see cref="Readable"/>). An item whose document is not in <paramref name="branches"/>
    /// (<see cref="Branches"/>: not found) is left out: fail closed. Without branches every item stays.
    /// </summary>
    public static (List<T> Visible, int Hidden) Visible<T>(IEnumerable<T> items, Func<T, int> documentId,
        IReadOnlyDictionary<int, DocumentUnit> branches, IReadOnlyCollection<string> grantedBranches)
    {
        var all = items.ToList();
        if (grantedBranches.Count == 0)
        {
            return (all, 0);
        }

        bool Granted(int id) => branches.TryGetValue(id, out var unit) && Readable(grantedBranches, unit);

        var visible = all.Where(item => Granted(documentId(item))).ToList();
        var hidden = all.Select(documentId).Where(id => !Granted(id)).Distinct().Count();
        return (visible, hidden);
    }

    /// <summary>
    /// <c>GET /api/documents/{id}</c> as a key granted <paramref name="grantedBranches"/> sees it: the
    /// <paramref name="links"/> outside those branches are left out of <c>relatedDocuments</c>, and the corrected document
    /// of a correction outside them keeps <c>correction</c> (it is a correction) but not its id and number, as
    /// <c>line-links</c> answers such a link. Returns the message counting the distinct documents hidden; null when none
    /// was. <paramref name="branches"/> must cover the links and <c>correction.originalDocumentId</c>.
    /// </summary>
    public static string? ScopeDetail(DocumentDto dto, IReadOnlyList<RelatedDocumentDto> links,
        IReadOnlyDictionary<int, DocumentUnit> branches, IReadOnlyCollection<string> grantedBranches)
    {
        dto.RelatedDocuments = Visible(links, l => l.Id, branches, grantedBranches).Visible;
        if (grantedBranches.Count == 0)
        {
            return null;
        }

        bool Granted(int id) => branches.TryGetValue(id, out var unit) && Readable(grantedBranches, unit);

        var hidden = links.Select(l => l.Id).Where(id => !Granted(id)).ToHashSet();
        if (dto.Correction is { } correction
            && (correction.OriginalDocumentId is not int originalId || !Granted(originalId))
            && (correction.OriginalDocumentId != null || correction.OriginalDocumentNumber != null))
        {
            if (correction.OriginalDocumentId is int hiddenId)
            {
                hidden.Add(hiddenId);
            }

            correction.OriginalDocumentId = null;
            correction.OriginalDocumentNumber = null;
        }

        return HiddenMessage(hidden.Count);
    }

    /// <summary>The response message when linked documents were left out; null when none was.</summary>
    public static string? HiddenMessage(int hidden) => hidden switch
    {
        0 => null,
        1 => "1 linked document in a branch this API key was not granted is not listed.",
        _ => $"{hidden} linked documents in a branch this API key was not granted are not listed.",
    };
}

/// <summary>
/// The unit a document was entered in, as the read scope needs it (<see cref="DocumentReadScope.Readable"/>): whether it
/// has one (<c>Dokument.MiejsceWprowadzeniaId</c> set) and the unit's symbol (null when empty or not read).
/// </summary>
public readonly record struct DocumentUnit(bool HasUnit, string? Symbol)
{
    /// <summary>No unit: the document belongs to no branch.</summary>
    public static DocumentUnit None => new(false, null);

    /// <summary>A unit and its symbol, empty as null.</summary>
    public static DocumentUnit In(string? symbol) => new(true, OrganizationUnits.Symbol(symbol));

    /// <summary><see cref="In"/> when <paramref name="hasUnit"/>, else <see cref="None"/>.</summary>
    public static DocumentUnit Of(bool hasUnit, string? symbol) => hasUnit ? In(symbol) : None;
}
