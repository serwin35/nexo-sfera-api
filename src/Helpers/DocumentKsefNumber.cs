using System.Linq.Expressions;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>The KSeF number of a document, <c>ksefStatus.ksefNumber</c> of the document detail.</summary>
/// <remarks>
/// <para>
/// <c>Dokument</c> has no KSeF number of its own. SDK 63.0.0.9652 (IL) takes it, for the settlement
/// (<c>PlatnoscDokumentuPart.UstawNumerKSeF</c>) and for the corrected document
/// (<c>DokumentKorygowany.NumerKSeFDokumentuZrodlowego</c>), from the linked e-document (<c>DokumentyElektroniczne</c>:
/// every invoice Subiekt sent, and a purchase invoice made from a received one), then from the one linked by hand
/// (<c>ReczniePowiazanyDokumentElektroniczny</c>), then from the number typed on a purchase document
/// (<c>NumerKSeFDokumentu</c>). A sales invoice never has the last one.
/// </para>
/// <para>
/// Deleting a sent e-document in Subiekt leaves its number in <c>DaneUsunietychDokumentowElektronicznych</c>; the invoice
/// is still in KSeF and <c>KSeFExtensions.StatusKSeF</c> still reports it as sent, so that number comes last.
/// </para>
/// </remarks>
public static class DocumentKsefNumber
{
    /// <summary>The numbers Nexo holds for one document, one per source.</summary>
    public sealed class Sources
    {
        public string? Electronic { get; set; }
        public string? LinkedByHand { get; set; }
        public string? Typed { get; set; }
        public string? DeletedElectronic { get; set; }
    }

    /// <summary>What <see cref="Read"/> selects.</summary>
    public static readonly Expression<Func<Dokument, Sources>> Projection = d => new Sources
    {
        Electronic = d.DokumentyElektroniczne
            .Where(e => e.NumerKSeF != null && e.NumerKSeF != "")
            .OrderBy(e => e.Id)
            .Select(e => e.NumerKSeF)
            .FirstOrDefault(),
        LinkedByHand = d.ReczniePowiazanyDokumentElektroniczny == null ? null : d.ReczniePowiazanyDokumentElektroniczny.NumerKSeF,
        Typed = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
        DeletedElectronic = d.DaneUsunietychDokumentowElektronicznych
            .Where(e => e.NumerKSeF != null && e.NumerKSeF != "")
            .OrderBy(e => e.Id)
            .Select(e => e.NumerKSeF)
            .FirstOrDefault(),
    };

    /// <summary>
    /// The number of a saved document, or null. One SQL query (a projection: KSeF gives the number after the invoice is
    /// saved, and entities the shared context loaded earlier keep the values they had then). Must run on the SDK thread.
    /// </summary>
    public static string? Read(Uchwyt sfera, int id) =>
        Pick(sfera.Dokumenty().Dane.Wszystkie().Where(d => d.Id == id).Select(Projection).FirstOrDefault());

    /// <summary>The first number that is not blank, in Nexo's order.</summary>
    public static string? Pick(Sources? sources) =>
        sources == null
            ? null
            : new[] { sources.Electronic, sources.LinkedByHand, sources.Typed, sources.DeletedElectronic }
                .FirstOrDefault(number => !string.IsNullOrWhiteSpace(number))?.Trim();

    /// <summary>Puts the number in <c>ksefStatus</c>; without a number the DTO stays as it is.</summary>
    public static void Fill(DocumentDto dto, string? number)
    {
        if (number == null) return;

        dto.KsefStatus ??= new KsefStatusDto();
        dto.KsefStatus.KsefNumber = number;
    }
}
