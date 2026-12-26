using System.Globalization;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Stock of one product on a day through <c>IMagazynier</c> (SDK 62.0.0.9537), bound to the typed overloads at compile
/// time: <c>IloscWolna(DateTime?, Asortyment, Magazyn)</c> and <c>IloscDostepna(DateTime?, Asortyment, Magazyn)</c>.
/// </summary>
/// <remarks>
/// SDK docs: <c>IloscWolna</c> is "maksymalna ilość asortymentu, jaką można wydać z konkretnego magazynu, w danym dniu",
/// <c>IloscDostepna</c> is "remanent na dzień bieżący/dowolny"; the date is the one "do której mają być uwzględniane
/// przychody (i rozchody)", null means "na dowolny dzień", a null warehouse means all warehouses. Overloads for
/// <c>Partia</c> and <c>Przyjecie</c> exist with the same shape, which is why a <c>dynamic</c> call can bind wrongly (or,
/// as the old 2-argument call of <c>free-quantity</c>, not at all).
/// </remarks>
public static class StockAtDate
{
    public const string DateFormat = "yyyy-MM-dd";
    public const string DefaultWarehouse = "MG";

    /// <summary>A calendar day written as yyyy-MM-dd, nothing else.</summary>
    public static bool TryParseDay(string? text, out DateTime day)
    {
        var parsed = DateTime.TryParseExact(text?.Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
        day = day.Date;
        return parsed;
    }

    /// <summary>The last second of <paramref name="day"/>: receipts and issues of that day included.</summary>
    public static DateTime EndOfDay(DateTime day) => day.Date.AddDays(1).AddSeconds(-1);

    public static decimal Free(IMagazynier magazynier, DateTime? at, Asortyment asortyment, Magazyn? magazyn) =>
        magazynier.IloscWolna(at, asortyment, magazyn);

    /// <summary>
    /// Free stock of each product at <paramref name="at"/>, by product id, for a document about to be built. Call it before
    /// the first call that adds a line: Nexo disposes a line's stock while the document is still unsaved, so
    /// <c>IloscWolna</c> read after that already lacks the document's own quantity, and a check against it takes that
    /// quantity off twice (S-6 of COD-5653: 7 free, an order of 4 read 3 and was refused). The quantity must not be added back
    /// to a later read either: an order of 8 read 0, not -1. A product missing from the result was not read: refuse it.
    /// </summary>
    public static Dictionary<int, decimal> FreeBeforeLines(
        IMagazynier magazynier, DateTime? at, IEnumerable<Asortyment> products, Magazyn magazyn) => products
        .DistinctBy(product => product.Id)
        .ToDictionary(product => product.Id, product => Free(magazynier, at, product, magazyn));

    public static decimal Available(IMagazynier magazynier, DateTime? at, Asortyment asortyment, Magazyn? magazyn) =>
        magazynier.IloscDostepna(at, asortyment, magazyn);

    /// <summary>
    /// What can still be issued from one lot (<c>IloscWolna(DateTime?, Partia, Magazyn)</c>): receipts up to
    /// <paramref name="at"/>, issues and reservations of any day.
    /// </summary>
    public static decimal FreeOfLot(IMagazynier magazynier, DateTime? at, Partia partia, Magazyn? magazyn) =>
        magazynier.IloscWolna(at, partia, magazyn);

    /// <summary>
    /// What is left of one delivery (<c>IloscDostepna(DateTime?, Przyjecie, Magazyn)</c>, "remanent wg przyjęć"): receipts
    /// and issues up to <paramref name="at"/>; null: every movement.
    /// </summary>
    public static decimal LeftOfDelivery(IMagazynier magazynier, DateTime? at, Przyjecie przyjecie, Magazyn? magazyn) =>
        magazynier.IloscDostepna(at, przyjecie, magazyn);
}
