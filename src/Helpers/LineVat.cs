using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The VAT rate a request names for one line of a sales document. Without it Nexo takes the rate of the product card,
/// and a historical document then differs from the one actually issued: ILUO FS 24/06/00054 had every line at 8%, while
/// 13 of its cards are at 23% or 5% today, so FS 2024/06/54 came out with the same gross and 380.73 less net.
/// </summary>
public static class LineVat
{
    /// <summary>The rate whose <c>StawkaVat.Symbol</c> matches ("23", "8", "5", "0", "zw", "np"; "8%" accepted), or null.</summary>
    public static StawkaVat? Find(Uchwyt sfera, string? requested)
    {
        var wanted = Normalize(requested);
        if (wanted == null)
        {
            return null;
        }

        return sfera.StawkiVat().Dane.Wszystkie().AsEnumerable()
            .FirstOrDefault(rate => string.Equals(Normalize(rate.Symbol), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>One message per requested rate Nexo does not have; empty when every given rate resolves.</summary>
    public static List<string> Unknown(Uchwyt sfera, IEnumerable<string?>? requested)
    {
        return (requested ?? Enumerable.Empty<string?>())
            .Where(rate => Normalize(rate) != null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(rate => Find(sfera, rate) == null)
            .Select(rate => $"vatRate: VAT rate '{rate}' not found; nothing was created.")
            .ToList();
    }

    /// <summary>
    /// Sets the rate on a line just added (<c>Pozycje.Dodaj</c> returns the entity or a wrapper with <c>Dane</c>), before
    /// its price, so a price from gross is split with this rate. False when the line has no settable <c>StawkaVat</c>.
    /// </summary>
    public static bool Apply(dynamic position, StawkaVat rate)
    {
        if (DynamicPropertyHelper.TrySetProperty((object)position, "StawkaVat", rate))
        {
            return true;
        }

        object? data = DynamicPropertyHelper.GetProperty((object)position, "Dane");
        return data != null && DynamicPropertyHelper.TrySetProperty(data, "StawkaVat", rate);
    }

    private static string? Normalize(string? rate)
    {
        var trimmed = rate?.Trim().TrimEnd('%').Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
