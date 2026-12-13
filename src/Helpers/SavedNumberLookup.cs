using InsERT.Moria.ModelDanych;
using InsERT.Moria.Numeracja;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// After <c>Zapisz()</c> threw for a new document with a reserved number: which saved documents hold that number, read
/// in SQL as fresh projections of ids (the save's transaction is over by then). <see cref="SaveThrewException.Resolve"/>
/// decides from the answer, and gives the number back only when it is empty. Empty therefore has to cover the saved row
/// whatever its number text: three reads, all of which must run (<see cref="Decide"/>). Anything short of that is null:
/// the outcome stays unknown and the number is kept. Must run on the SDK thread.
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>The full number (<c>NumerWewnetrzny.PelnaSygnatura</c>, the database comparison, as
/// <c>GET /api/documents/by-number</c> does) with the same symbol and branch.</item>
/// <item>The document's own row: the id the business object holds after the throw, if any.</item>
/// <item>The numbering counter and sequence number (<c>NumerWewnetrzny.IdLicznika</c>, <c>Numer</c>, the extension
/// compared as text): independent of how the number is written. A reservation is unique per counter, number and
/// extension, so a document holding them holds this number.</item>
/// </list>
/// An unknown branch is doubt, never "any branch".
/// </remarks>
public static class SavedNumberLookup
{
    /// <summary>Where Nexo keeps the documents of a kind: customer orders have their own set.</summary>
    public enum Set
    {
        Documents,
        CustomerOrders,
    }

    /// <summary>
    /// The unsaved document as read before <c>Zapisz()</c>: symbol, branch, the reserved sequence number and extension (the
    /// preview's), the numbering counter; and, read after the throw (<see cref="After"/>), its id. Any may be unknown.
    /// </summary>
    public sealed record Target(string? Symbol, int? BranchId, int? Sequence, string? Extension, int? Counter, int? DocumentId);

    /// <summary>
    /// The target of an unsaved document (<paramref name="document"/>, a <c>Dokument</c>) and of the business object that
    /// reserved its number (<paramref name="numbered"/>, <c>IObiektNumerowany</c>, for the preview). Read before <c>Zapisz()</c>.
    /// </summary>
    public static Target Of(object? document, object? numbered)
    {
        if (document is not Dokument dokument)
        {
            return new Target(null, null, null, null, null, null);
        }

        var preview = numbered is IObiektNumerowany reserving
            ? SdkMember.Read(() => reserving.PodajPodgladNumeru(), (PodgladNumeru?)null)
            : null;
        return new Target(
            SdkMember.Text(() => dokument.Symbol),
            DocumentBranch.Read(dokument).Id,
            ExplicitDocumentNumber.ParseNumber(preview?.Numer) ?? SdkMember.Read(() => dokument.NumerWewnetrzny.Numer, null),
            SdkMember.Text(() => preview?.Rozszerzenie) ?? SdkMember.Text(() => dokument.NumerWewnetrzny.RozszerzenieNumeru),
            SdkMember.Read(() => dokument.NumerWewnetrzny.IdLicznika, null),
            null);
    }

    /// <summary>
    /// The target completed after the throw: the document's id (store-generated, so only a save that got that far has
    /// one) and the counter when it was unknown before.
    /// </summary>
    public static Target After(this Target target, object? document)
    {
        if (document is not Dokument dokument)
        {
            return target;
        }

        var id = SdkMember.Read<int?>(() => dokument.Id, null);
        return target with
        {
            DocumentId = id > 0 ? id : null,
            Counter = target.Counter ?? SdkMember.Read(() => dokument.NumerWewnetrzny.IdLicznika, null),
        };
    }

    /// <summary>
    /// The answer from the three reads: the documents found by full number; else the document's own row
    /// (<paramref name="ownRow"/>, its id when the row exists); else those found by counter and sequence. Null
    /// <paramref name="byCounter"/>: that read could not run, so "none" is not proven and the answer is null (unknown).
    /// </summary>
    public static IReadOnlyCollection<int>? Decide(IReadOnlyCollection<int> byNumber, int? ownRow, IReadOnlyCollection<int>? byCounter)
    {
        if (byNumber.Count > 0)
        {
            return byNumber;
        }

        if (ownRow is int id)
        {
            return new[] { id };
        }

        return byCounter;
    }

    /// <summary>Whether two number extensions are the same: blank is none, letter case aside.</summary>
    public static bool SameExtension(string? stored, string? reserved) =>
        string.Equals(
            string.IsNullOrWhiteSpace(stored) ? null : stored.Trim(),
            string.IsNullOrWhiteSpace(reserved) ? null : reserved.Trim(),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Ids of the documents in <paramref name="set"/> holding <paramref name="number"/> (see the remarks); at most a few.
    /// Null when the answer would not be proof: no number, symbol or branch, counter or sequence unknown with nothing
    /// found, or a read failed (logged). Never read null as "not saved".
    /// </summary>
    public static IReadOnlyCollection<int>? Find(Uchwyt sfera, Set set, string? number, Target target, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(number) || target.Symbol is not string symbol || target.BranchId is not int branchId)
        {
            logger.LogWarning("Not looking up {Number} after a failed save: number, symbol or branch unknown ({Target})", number, target);
            return null;
        }

        try
        {
            // One typed query per set: no covariant IQueryable<Dokument> over the orders' set for the LINQ provider.
            return set == Set.CustomerOrders
                ? Find(sfera.ZamowieniaOdKlientow().Dane.Wszystkie(), number, symbol, branchId, target, logger)
                : Find(sfera.Dokumenty().Dane.Wszystkie(), number, symbol, branchId, target, logger);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Looking up {Number} after a failed save failed; the outcome stays unknown", number);
            return null;
        }
    }

    private static IReadOnlyCollection<int>? Find<T>(IQueryable<T> documents, string number, string symbol, int branchId, Target target, ILogger logger)
        where T : Dokument
    {
        var byNumber = documents
            .Where(d => d.NumerWewnetrzny.PelnaSygnatura == number && d.Symbol == symbol && d.MiejsceWprowadzeniaId == branchId)
            .Select(d => d.Id)
            .Take(3)
            .ToList();

        int? ownRow = null;
        if (byNumber.Count == 0 && target.DocumentId is int documentId
            && documents.Where(d => d.Id == documentId).Select(d => d.Id).Any())
        {
            ownRow = documentId;
        }

        List<int>? byCounter = null;
        if (byNumber.Count == 0 && ownRow == null && target.Counter is int counter && target.Sequence is int sequence)
        {
            // Not narrowed by symbol or branch: the counter and number are the reservation's own key.
            byCounter = documents
                .Where(d => d.NumerWewnetrzny.IdLicznika == counter && d.NumerWewnetrzny.Numer == sequence)
                .Select(d => new { d.Id, d.NumerWewnetrzny.RozszerzenieNumeru })
                .Take(20)
                .ToList()
                .Where(d => SameExtension(d.RozszerzenieNumeru, target.Extension))
                .Select(d => d.Id)
                .ToList();
        }

        logger.LogWarning(
            "After a failed save of {Number}: by number {ByNumber}, own row {OwnRow}, by counter {ByCounter} ({Target})",
            number, string.Join(",", byNumber), ownRow, byCounter == null ? "not checked" : string.Join(",", byCounter), target);
        return Decide(byNumber, ownRow, byCounter);
    }
}
