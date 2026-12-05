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

    private static bool Exists(Uchwyt sfera, int mainId, int associatedId) =>
        sfera.Skojarzenia().Dane.Wszystkie().Any(s => s.GlownyDokumentId == mainId && s.SkojarzonyDokumentId == associatedId);

    private static string? Describe(Dokument? document) => document == null
        ? null
        : $"{SdkMember.Read(() => document.NumerWewnetrzny.PelnaSygnatura, document.Symbol)} ({document.DataWydaniaWystawienia:yyyy-MM-dd})";
}
