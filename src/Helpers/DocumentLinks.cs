using InsERT.Moria.ModelDanych;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Documents nexo links to a document: "Dokumenty powiązane" and realization both ways (e.g. a production RW and its
/// PW, a sales invoice and its WZ, an order and what realizes it).
/// </summary>
/// <remarks>
/// <c>GET /api/documents/{id}</c> returned <c>relatedDocuments: null</c> for every document: the field was never filled.
/// 5.12.2026: listing RW/PW without a production pair needs the links nexo keeps. Read typed, so a renamed member fails
/// the build instead of coming back empty.
/// </remarks>
public static class DocumentLinks
{
    public const string Related = "related";
    public const string Realizes = "realizes";
    public const string RealizedBy = "realized-by";

    /// <summary>Linked documents, one row per document and relation; an unreadable collection gives no rows.</summary>
    public static List<RelatedDocumentDto> Read(Dokument document) =>
        Of(() => document.DokumentyPowiazane, Related)
            .Concat(Of(() => document.DokumentyRealizowane, Realizes))
            .Concat(Of(() => document.DokumentyRealizujace, RealizedBy))
            .Where(d => d.Id != document.Id)
            .GroupBy(d => (d.Id, d.RelationType))
            .Select(g => g.First())
            .OrderBy(d => d.RelationType)
            .ThenBy(d => d.Id)
            .ToList();

    private static List<RelatedDocumentDto> Of(Func<IEnumerable<Dokument>> collection, string relation) =>
        SdkMember.Read(() => collection()
            .Select(d => new RelatedDocumentDto
            {
                Id = d.Id,
                Number = d.NumerWewnetrzny != null ? d.NumerWewnetrzny.PelnaSygnatura : null,
                Symbol = d.Symbol,
                RelationType = relation,
                Date = d.DataWydaniaWystawienia
            })
            .ToList(), new List<RelatedDocumentDto>());
}
