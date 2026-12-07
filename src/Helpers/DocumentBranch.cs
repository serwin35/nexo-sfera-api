using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The organisational unit a document belongs to, <c>branchId</c> / <c>branchSymbol</c> on the document DTOs:
/// <c>Dokument.MiejsceWprowadzenia</c> ("Miejsce z modelu organizacyjnego mojej firmy"), the head office or a branch.
/// It is the unit the document was entered in and the one its number series follows (see <see cref="TenantBranch"/>).
/// </summary>
/// <remarks>
/// <para>
/// Lists read the typed foreign key <c>Dokument.MiejsceWprowadzeniaId</c> (<c>int?</c>, column
/// <c>Dokumenty.MiejsceWprowadzeniaId</c> → <c>JednostkiOrganizacyjne.Id</c>). It is a column of the document row the
/// list has already loaded, so no row loads its unit. The symbols come from one dictionary of the units per request
/// (<see cref="OrganizationUnits.Symbols"/>, two small SQL projections), read only when a listed document has a unit.
/// </para>
/// <para>
/// A single document (detail, a created document) reads the navigation <c>Dokument.MiejsceWprowadzenia</c>, at most one
/// lookup. A new document has the unit there before the foreign key is filled.
/// </para>
/// <para>Nothing here throws: an unreadable member leaves the field null.</para>
/// </remarks>
public static class DocumentBranch
{
    /// <summary>The unit id of a loaded document (<c>MiejsceWprowadzeniaId</c>, no lookup); null when unknown.</summary>
    public static int? Id(object? document) =>
        document is Dokument dokument ? Known(SdkMember.Read<int?>(() => dokument.MiejsceWprowadzeniaId, null)) : null;

    /// <summary>
    /// The unit of one document: id and symbol from <c>MiejsceWprowadzenia</c>, the id from <c>MiejsceWprowadzeniaId</c>
    /// when the unit cannot be read.
    /// </summary>
    public static (int? Id, string? Symbol) Read(object? document)
    {
        if (document is not Dokument dokument)
        {
            return (null, null);
        }

        JednostkaOrganizacyjna? unit = SdkMember.Read(() => dokument.MiejsceWprowadzenia, null);
        int? unitId = unit == null ? null : Known(SdkMember.Read<int?>(() => unit.Id, null));
        string? symbol = unit == null ? null : OrganizationUnits.Symbol(SdkMember.Read(() => unit.Symbol, null));
        return (unitId ?? Id(dokument), symbol);
    }

    /// <summary>
    /// Fills <c>branchSymbol</c> of list rows from their <c>branchId</c>; reads the units only when a row has an id.
    /// </summary>
    public static void FillSymbols(Uchwyt sfera, IReadOnlyCollection<DocumentListItemDto> items)
    {
        if (items.Any(i => i.BranchId.HasValue))
        {
            ApplySymbols(items, OrganizationUnits.Symbols(sfera));
        }
    }

    /// <summary><c>branchSymbol</c> = the symbol of <c>branchId</c>; null without an id or for an unknown one.</summary>
    public static void ApplySymbols(IEnumerable<DocumentListItemDto> items, IReadOnlyDictionary<int, string> symbols)
    {
        foreach (var item in items)
        {
            item.BranchSymbol = item.BranchId is int id && symbols.TryGetValue(id, out var symbol) ? symbol : null;
        }
    }

    /// <summary>Nexo ids are positive; anything else is "no unit".</summary>
    public static int? Known(int? id) => id > 0 ? id : null;
}
