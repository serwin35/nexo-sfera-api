using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// After <c>Zapisz()</c> threw for a new document with a reserved number: which saved documents hold that number, read
/// in SQL as a fresh projection of ids (the save's transaction is over by then, and entities the shared context tracks are
/// not consulted). The number was reserved for this document, so a document holding it (same symbol, same branch) is this
/// one. <see cref="SaveThrewException.Resolve"/> decides from the answer. Must run on the SDK thread.
/// </summary>
public static class SavedNumberLookup
{
    /// <summary>Where Nexo keeps the documents of a kind: customer orders have their own set.</summary>
    public enum Set
    {
        Documents,
        CustomerOrders,
    }

    /// <summary>The unsaved document's symbol and branch, read before <c>Zapisz()</c>; either may be unknown.</summary>
    public sealed record Target(string? Symbol, int? BranchId);

    /// <summary>The symbol (<c>Dokument.Symbol</c>) and branch (<see cref="DocumentBranch.Read"/>) of an unsaved document.</summary>
    public static Target Of(object? document) => document is Dokument dokument
        ? new Target(SdkMember.Text(() => dokument.Symbol), DocumentBranch.Read(dokument).Id)
        : new Target(null, null);

    /// <summary>
    /// Ids of the documents in <paramref name="set"/> with full number <paramref name="number"/>
    /// (<c>NumerWewnetrzny.PelnaSygnatura</c>), the target's symbol and, when known, its branch; at most three. Null when
    /// there is nothing to look for (no number or symbol) or the read fails (logged): never read as "not saved".
    /// </summary>
    public static IReadOnlyCollection<int>? Find(Uchwyt sfera, Set set, string? number, Target target, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(number) || target.Symbol == null)
        {
            return null;
        }

        var symbol = target.Symbol;
        var branchId = target.BranchId;
        try
        {
            // One typed query per set (no covariant IQueryable<Dokument> over the orders' set for the LINQ provider).
            return set == Set.CustomerOrders
                ? sfera.ZamowieniaOdKlientow().Dane.Wszystkie()
                    .Where(d => d.NumerWewnetrzny.PelnaSygnatura == number
                                && d.Symbol == symbol
                                && (branchId == null || d.MiejsceWprowadzeniaId == branchId))
                    .Select(d => d.Id)
                    .Take(3)
                    .ToList()
                : sfera.Dokumenty().Dane.Wszystkie()
                    .Where(d => d.NumerWewnetrzny.PelnaSygnatura == number
                                && d.Symbol == symbol
                                && (branchId == null || d.MiejsceWprowadzeniaId == branchId))
                    .Select(d => d.Id)
                    .Take(3)
                    .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Looking up {Number} after a failed save failed; the outcome stays unknown", number);
            return null;
        }
    }
}
