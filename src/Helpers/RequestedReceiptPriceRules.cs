using System.Globalization;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The rules of <c>priceNet</c> on a new PZ or PW (<c>POST /api/warehouse-documents/pz</c>, <c>/pw</c>), without Nexo: the
/// line is saved at the net unit price asked for, or the document is not saved.
/// </summary>
/// <remarks>
/// Nexo gives a line it adds the discount of the contractor or the price list (<c>Dokument.DomyslneZrodloRabatu</c>) and
/// lowers whatever is written to <c>Cena.NettoPrzedRabatem</c> by it. SDK 63.0.0.9652, <c>InsERT.Moria.Logistyka</c> IL:
/// writing <c>Cena.RabatProcent</c> or <c>Cena.RabatWartosc</c> marks the discount as entered by hand
/// (<c>RabatRecznieEdytowany</c>), writing any <c>Cena</c> member marks the price so (<c>CenaRecznieEdytowana</c>), and
/// Nexo no longer sets the price or the discount of such a line by itself when its quantity changes or stock is posted.
/// </remarks>
public static class RequestedReceiptPriceRules
{
    /// <summary>Nexo's price of a line after <c>Przelicz()</c>; <see cref="PriceNet"/> is null when it cannot be read.</summary>
    /// <param name="Index">The line's index in the request's <c>items</c>.</param>
    /// <param name="Product">The product as the request names it.</param>
    /// <param name="Asked">The request's <c>priceNet</c>.</param>
    /// <param name="PriceNet"><c>Cena.NettoPoRabacie</c>.</param>
    /// <param name="DiscountPercent"><c>Cena.RabatProcent</c>, a fraction (0.1111 = 11.11 %).</param>
    /// <param name="DiscountValue"><c>Cena.RabatWartosc</c>.</param>
    public sealed record Line(int Index, string Product, decimal Asked, decimal? PriceNet, decimal DiscountPercent, decimal DiscountValue);

    /// <summary>
    /// Takes the automatic discount off a line. Before the price is written, so that the price has the last word. Both
    /// members: Nexo calculates from the one <c>Cena.RodzajRabatu</c> names. A line without a discount is left alone.
    /// </summary>
    /// <param name="price"><c>PozycjaDokumentu.Cena</c>.</param>
    public static void RemoveDiscount(dynamic price)
    {
        if (price.RabatProcent == 0m && price.RabatWartosc == 0m) return;

        price.RabatProcent = 0m;
        price.RabatWartosc = 0m;
    }

    /// <summary>One refusal per line whose net price is not the one asked for, or that still has a discount.</summary>
    public static List<string> Refusals(IEnumerable<Line> lines) => lines
        .Where(l => l.PriceNet is not { } price || !Holds(l.Asked, price) || l.DiscountPercent != 0m || l.DiscountValue != 0m)
        .Select(l => $"items[{l.Index}] ({l.Product}): priceNet {Number(l.Asked)} was asked for, Nexo computes "
            + $"{(l.PriceNet is { } price ? Number(price) : "a price that cannot be read")} "
            + $"(discount {Number(l.DiscountPercent * 100m)} %, amount {Number(l.DiscountValue)}); nothing was saved.")
        .ToList();

    /// <summary>One note per line whose price has more decimals than Nexo keeps, with the price it has now.</summary>
    public static List<string> RoundingNotes(IEnumerable<Line> lines) => lines
        .Where(l => l.PriceNet is { } price && price != l.Asked)
        .Select(l => $"items[{l.Index}] ({l.Product}): Nexo rounded priceNet {Number(l.Asked)} to {Number(l.PriceNet!.Value)}")
        .ToList();

    /// <summary>
    /// Whether <paramref name="price"/> is <paramref name="asked"/>, or is it rounded to fewer decimals, never fewer than
    /// two. Nexo rounds a price to the currency's precision (<c>Waluta.PrecyzjaCeny</c> or <c>Waluta.Precyzja</c>, see
    /// <see cref="ReceiptLinePrice"/>), at least 2 decimals in PLN: at most half a grosz, the tolerance of <c>line-price</c>.
    /// So a price of up to 2 decimals must hold exactly, and a price above 0 is never rounded to 0.
    /// </summary>
    public static bool Holds(decimal asked, decimal price)
    {
        if (price == asked) return true;
        if (price == 0m) return false;

        var halfUnit = 0.005m;
        for (var decimals = 2; decimals < 28 && Math.Round(price, decimals) != price; decimals++) halfUnit /= 10m;
        return Math.Abs(price - asked) <= halfUnit;
    }

    private static string Number(decimal value) => value.ToString("0.00########", CultureInfo.InvariantCulture);
}
