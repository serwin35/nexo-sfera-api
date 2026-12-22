using InsERT.Moria.ModelDanych;

namespace NexoSferaApi.Helpers;

/// <summary>
/// What one stock row (<c>StanMagazynowy</c>: a product in a warehouse) holds, reserves and leaves free. The only place
/// that adds the row's counters up: <c>warehouses/stock</c>, <c>inventory/stock</c>, <c>stock/product</c>,
/// <c>summary</c> and <c>valuation</c> take their figures from here.
/// </summary>
/// <remarks>
/// The four counters are independent columns (SDK 63.0.0.9652 IL): <c>IloscDostepna</c> is the physical stock and drops
/// only when goods are issued. A reservation or an allocation raises its own counter and leaves <c>IloscDostepna</c> as
/// it is, so adding them to it counts the same goods twice: DMSUDKP00106 with 6 on the shelf and 2 reserved came out as
/// a stock of 8 with 6 available.
/// </remarks>
/// <param name="Physical"><c>IloscDostepna</c>: goods in the warehouse, reserved or not.</param>
/// <param name="ReservedByQuantity"><c>IloscZarezerwowanaIlosciowo</c>: quantity reservations.</param>
/// <param name="ReservedForDeliveries"><c>IloscZarezerwowanaDostawowo</c>: reservations of particular deliveries.</param>
/// <param name="Allocated"><c>IloscZadysponowana</c>: taken by documents being issued right now.</param>
public readonly record struct StockFigures(
    decimal Physical, decimal ReservedByQuantity, decimal ReservedForDeliveries, decimal Allocated)
{
    /// <summary>Everything that holds goods back.</summary>
    public decimal Reserved => ReservedByQuantity + ReservedForDeliveries + Allocated;

    /// <summary>Free to issue. Not cut off at zero: below zero Nexo's counters hold back more than there is.</summary>
    public decimal Available => Physical - Reserved;

    /// <summary>Reads the counters of a <c>StanMagazynowy</c> row.</summary>
    public static StockFigures Read(object stockRow) => new(
        DynamicPropertyHelper.GetDecimal(stockRow, nameof(StanMagazynowy.IloscDostepna)),
        DynamicPropertyHelper.GetDecimal(stockRow, nameof(StanMagazynowy.IloscZarezerwowanaIlosciowo)),
        DynamicPropertyHelper.GetDecimal(stockRow, nameof(StanMagazynowy.IloscZarezerwowanaDostawowo)),
        DynamicPropertyHelper.GetDecimal(stockRow, nameof(StanMagazynowy.IloscZadysponowana)));
}
