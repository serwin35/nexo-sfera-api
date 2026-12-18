using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Reservations as the database holds them (SQL projections, never cached entities): what the lines of one document
/// hold, every open reservation (<c>Rezerwacje</c>) with its owner, and the reserved quantity counters of the products
/// (<c>StanyMagazynowe</c>).
/// </summary>
/// <remarks>Must run on the SDK thread. Nothing here modifies SDK objects.</remarks>
public static class ReservationReader
{
    /// <summary>
    /// What each line of the document holds: the open part of <c>Rezerwacja</c> (delivery or stock) and of
    /// <c>RezerwacjaDopelniajaca</c>, in the stock unit, with the line's product.
    /// </summary>
    public static List<(ReservationRules.LineHold Hold, int? ProductId)> LineHolds(Uchwyt sfera, int documentId)
    {
        var rows = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == documentId)
            .SelectMany(d => d.Pozycje)
            .Select(p => new
            {
                LineId = p.Id,
                p.LP,
                ProductId = p.AsortymentAktualnyId,
                Symbol = p.AsortymentAktualny.Symbol,
                MainQuantity = (decimal?)p.Rezerwacja.Ilosc,
                MainRealized = (decimal?)p.Rezerwacja.IloscZrealizowana,
                MainIsStock = (bool?)p.Rezerwacja.Ilosciowa,
                SupplementaryQuantity = (decimal?)p.RezerwacjaDopelniajaca.Ilosc,
                SupplementaryRealized = (decimal?)p.RezerwacjaDopelniajaca.IloscZrealizowana,
            })
            .ToList();

        return rows
            .OrderBy(r => r.LP)
            .Select(r =>
            {
                var main = ReservationRules.OpenQuantity(r.MainQuantity, r.MainRealized);
                var isStock = r.MainIsStock == true;
                return (new ReservationRules.LineHold(r.LineId, r.LP, r.Symbol, isStock ? 0m : main, isStock ? main : 0m,
                    ReservationRules.OpenQuantity(r.SupplementaryQuantity, r.SupplementaryRealized)), r.ProductId);
            })
            .ToList();
    }

    /// <summary>
    /// <c>IloscZarezerwowanaIlosciowo</c> and <c>IloscZarezerwowanaDostawowo</c> per product, summed over its warehouses:
    /// of <paramref name="productIds"/>, or (null) of every product with a reserved quantity.
    /// </summary>
    public static Dictionary<int, ReservationRules.ProductCounters> Counters(Uchwyt sfera, IReadOnlyCollection<int>? productIds)
    {
        var stock = sfera.Asortymenty().Dane.Wszystkie().SelectMany(a => a.StanyMagazynowe);
        if (productIds != null)
        {
            var ids = productIds.Distinct().ToList();
            stock = stock.Where(s => ids.Contains(s.Asortyment_Id));
        }
        else
        {
            stock = stock.Where(s => s.IloscZarezerwowanaIlosciowo != 0m || s.IloscZarezerwowanaDostawowo != 0m);
        }

        return stock
            .GroupBy(s => new { s.Asortyment_Id, s.Asortyment.Symbol })
            .Select(g => new
            {
                ProductId = g.Key.Asortyment_Id,
                g.Key.Symbol,
                ByQuantity = g.Sum(s => s.IloscZarezerwowanaIlosciowo),
                ByDelivery = g.Sum(s => s.IloscZarezerwowanaDostawowo),
            })
            .ToList()
            .ToDictionary(r => r.ProductId, r => new ReservationRules.ProductCounters(r.ProductId, r.Symbol, r.ByQuantity, r.ByDelivery));
    }

    /// <summary>One open reservation (<c>Rezerwacje</c>, <c>Ilosc &gt; IloscZrealizowana</c>) and what holds it.</summary>
    public sealed class OpenRow
    {
        public int ReservationId { get; set; }
        public int ProductId { get; set; }
        public string? ProductSymbol { get; set; }
        public string? ProductName { get; set; }
        public decimal Reserved { get; set; }
        public decimal Realized { get; set; }
        public bool IsStock { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public string? StockUnitSymbol { get; set; }
        public string? BaseUnitSymbol { get; set; }

        /// <summary>Held as <c>PozycjeDokumentu.Rezerwacja_Id</c>.</summary>
        public int? LineId { get; set; }

        /// <summary>Held as <c>PozycjeDokumentu.RezerwacjaDopelniajaca_Id</c>.</summary>
        public int? SupplementedLineId { get; set; }

        public int? DocumentId { get; set; }
        public string? DocumentSymbol { get; set; }
        public string? DocumentNumber { get; set; }
        public int? CustomerId { get; set; }
        public string? CustomerName { get; set; }
        public DateTime? DocumentDate { get; set; }
        public string? DocumentStatus { get; set; }
        public string? LineWarehouseSymbol { get; set; }
        public string? DocumentWarehouseSymbol { get; set; }

        /// <summary>Held by an inventory count line (<c>PozycjeInwentaryzacji.RezerwacjaId</c>).</summary>
        public int? InventoryId { get; set; }

        /// <summary>
        /// Warehouse of a stock reservation's reserved quantities (<c>IlosciZarezerwowane</c>), the first by symbol, for a
        /// reservation no line holds.
        /// </summary>
        public string? ReservedWarehouseSymbol { get; set; }

        /// <summary>The open part, stock unit (<see cref="ReservationRules.OpenQuantity"/>).</summary>
        public decimal Open => ReservationRules.OpenQuantity(Reserved, Realized);

        /// <summary>The line that holds it, as its own reservation or as the supplementary one.</summary>
        public int? HoldingLineId => LineId ?? SupplementedLineId;

        /// <summary>Held only as a line's <c>RezerwacjaDopelniajaca</c>.</summary>
        public bool IsSupplementary => LineId == null && SupplementedLineId != null;

        public string? WarehouseSymbol => LineWarehouseSymbol ?? DocumentWarehouseSymbol ?? ReservedWarehouseSymbol;
    }

    /// <summary>
    /// Every open reservation of the database, whatever holds it: a document line of any type (its own reservation or
    /// the supplementary one), an inventory count, or nothing the model links. One SQL query.
    /// </summary>
    public static List<OpenRow> OpenReservations(Uchwyt sfera)
    {
        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        var rows = magazynier.Dane.Rezerwacje()
            .Where(r => r.Ilosc > r.IloscZrealizowana)
            .Select(r => new
            {
                r.Id,
                ProductId = (int?)r.Asortyment.Id,
                ProductSymbol = r.Asortyment.Symbol,
                ProductName = r.Asortyment.Nazwa,
                r.Ilosc,
                r.IloscZrealizowana,
                r.Ilosciowa,
                r.Termin,
                StockUnit = r.Asortyment.JednostkaMagazynowa.JednostkaMiary.Symbol,
                BaseUnit = r.Asortyment.PodstawowaJednostkaMiaryAsortymentu.JednostkaMiary.Symbol,

                MainLineId = (int?)r.PozycjaDokumentu.Id,
                MainDocumentId = (int?)r.PozycjaDokumentu.Dokument.Id,
                MainDocumentSymbol = r.PozycjaDokumentu.Dokument.Symbol,
                MainDocumentNumber = r.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                MainCustomerId = r.PozycjaDokumentu.Dokument.PodmiotId,
                MainCustomerName = r.PozycjaDokumentu.Dokument.Podmiot.NazwaSkrocona,
                MainDate = (DateTime?)r.PozycjaDokumentu.Dokument.DataWydaniaWystawienia,
                MainStatus = r.PozycjaDokumentu.Dokument.StatusDokumentu.Nazwa,
                MainLineWarehouse = r.PozycjaDokumentu.Magazyn.Symbol,
                MainDocumentWarehouse = r.PozycjaDokumentu.Dokument.Magazyn.Symbol,

                SupplementedLineId = (int?)r.PozycjaDokumentuDlaKtorejDopelniajaca.Id,
                SupplementedDocumentId = (int?)r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.Id,
                SupplementedDocumentSymbol = r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.Symbol,
                SupplementedDocumentNumber = r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.NumerWewnetrzny.PelnaSygnatura,
                SupplementedCustomerId = r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.PodmiotId,
                SupplementedCustomerName = r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.Podmiot.NazwaSkrocona,
                SupplementedDate = (DateTime?)r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.DataWydaniaWystawienia,
                SupplementedStatus = r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.StatusDokumentu.Nazwa,
                SupplementedLineWarehouse = r.PozycjaDokumentuDlaKtorejDopelniajaca.Magazyn.Symbol,
                SupplementedDocumentWarehouse = r.PozycjaDokumentuDlaKtorejDopelniajaca.Dokument.Magazyn.Symbol,

                InventoryId = r.PozycjeInwentaryzacji.Select(p => (int?)p.Inwentaryzacja.Id).FirstOrDefault(),
                ReservedWarehouse = r.IlosciZarezerwowane.Select(i => i.Magazyn.Symbol).OrderBy(w => w).FirstOrDefault(),
            })
            .ToList();

        return rows.Select(r =>
        {
            var main = r.MainLineId != null;
            return new OpenRow
            {
                ReservationId = r.Id,
                ProductId = r.ProductId ?? 0,
                ProductSymbol = r.ProductSymbol,
                ProductName = r.ProductName,
                Reserved = r.Ilosc,
                Realized = r.IloscZrealizowana,
                IsStock = r.Ilosciowa,
                ExpiresAt = r.Termin,
                StockUnitSymbol = r.StockUnit,
                BaseUnitSymbol = r.BaseUnit,
                LineId = r.MainLineId,
                SupplementedLineId = r.SupplementedLineId,
                DocumentId = main ? r.MainDocumentId : r.SupplementedDocumentId,
                DocumentSymbol = main ? r.MainDocumentSymbol : r.SupplementedDocumentSymbol,
                DocumentNumber = main ? r.MainDocumentNumber : r.SupplementedDocumentNumber,
                CustomerId = main ? r.MainCustomerId : r.SupplementedCustomerId,
                CustomerName = main ? r.MainCustomerName : r.SupplementedCustomerName,
                DocumentDate = main ? r.MainDate : r.SupplementedDate,
                DocumentStatus = main ? r.MainStatus : r.SupplementedStatus,
                LineWarehouseSymbol = main ? r.MainLineWarehouse : r.SupplementedLineWarehouse,
                DocumentWarehouseSymbol = main ? r.MainDocumentWarehouse : r.SupplementedDocumentWarehouse,
                InventoryId = r.InventoryId,
                ReservedWarehouseSymbol = r.ReservedWarehouse,
            };
        }).ToList();
    }

}
