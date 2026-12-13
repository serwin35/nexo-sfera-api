using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using Rules = NexoSferaApi.Helpers.StockHistoryRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Reads <c>GET /api/inventory/stock-history</c>: the stock of every product of one warehouse at the end of a day, counted
/// from Nexo's stock movements. Typed LINQ over <c>IMagazynier.Dane</c>, <c>sfera.Magazyny()</c>,
/// <c>sfera.Asortymenty()</c> and <c>sfera.Dokumenty()</c>, run as SQL; nothing is opened as a business object and nothing
/// is written. Must run on the SDK thread.
/// </summary>
/// <remarks>
/// <para>SDK 62 members it stands on ([IL]: read in the SDK's IL; [doc]: the database documentation; [meta]: metadata):</para>
/// <list type="bullet">
/// <item><c>RaportRemanentuNaDzien.PobierzDaneWstepneZoptymalizowane</c> (InsERT.Moria.Asortymenty), Nexo's "Remanent na
/// dzień": per receipt <c>p.Data &lt;= D</c> of the chosen warehouses, stock = <c>p.Ilosc − Σ p.Rozchody.Where(r =&gt;
/// r.Data &lt;= D &amp;&amp; r.Wydanie != null).Ilosc</c> (with "delivery reservations" ticked, also those rows), unit cost
/// as in <see cref="Rules"/> [IL]. The bridge compares with <c>&lt; D + 1 day</c>: the same when dates are midnight, the
/// whole day when they carry a time (counted in the totals).</item>
/// <item><c>Przychody.Data</c> "data, z którą przychód wchodzi na magazyn", <c>Rozchody.Data</c> "data, z którą wydawany
/// jest asortyment", both <c>Ilosc</c> in the warehouse unit [doc].</item>
/// <item><c>Rozchod.Wydanie</c> set: part of an issue; unset with <c>Rezerwacja</c> or <c>SesjaRezerwujaca</c>: a
/// reservation or a disposition, not a movement [meta, IL of lot-swap].</item>
/// <item><c>Przyjecie.KorektyKosztow</c> (<c>KosztyZakupu.PrzyjecieDlaKtoregoKorekta_Id</c>), <c>KosztPierwotny</c>
/// (<c>Przyjecia.KosztPierwotny_Id</c>), "the cost with the highest Lp is the current one, the original has Lp 0";
/// <c>Przyjecie.KosztyDodatkowe</c> (<c>KosztyDodatkowe.Przyjecie_Id</c>) [doc, meta].</item>
/// <item><c>Magazyn.JednostkiOrganizacyjne</c>: the units that use the warehouse [meta, doc]; <c>StatusDokumentu.Uniewazniony</c>
/// [meta].</item>
/// <item>An empty <c>Contains</c> list is the constant false in the SDK's Entity Framework
/// (<c>ContainsTranslator.TranslateContains</c>), so <c>!ids.Contains(id)</c> with no ids filters nothing [IL].</item>
/// </list>
/// <para>
/// Round trips: the warehouse, the product when <c>productSymbol</c> is given, three for the movements of cancelled
/// documents, one for the sums per product: at most 6. The sums are one SQL <c>GROUP BY</c>; no entity is materialized.
/// The reads are not one snapshot.
/// </para>
/// </remarks>
public static class StockHistory
{
    /// <summary>How a request ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>The page (200).</summary>
        Ok,

        /// <summary>No such warehouse, or one outside the key's branches; or no such product (404).</summary>
        NotFound,

        /// <summary>More movements of cancelled documents than one read leaves out (500, the message says so).</summary>
        TooManyCancelled,
    }

    /// <summary>Result of <see cref="Read"/>.</summary>
    public sealed record Outcome(Status Status, string? Message, StockHistoryDto? Result);

    /// <summary>A receipt and what was issued from it, before the sums per product (one SQL row each).</summary>
    public sealed class ReceiptRow
    {
        public int ProductId { get; set; }
        public string? ProductSymbol { get; set; }
        public string? ProductName { get; set; }
        public string? Unit { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public bool HasDelivery { get; set; }
        public bool HasTimeOfDay { get; set; }
        public decimal IssuedQuantity { get; set; }
        public int IssueRows { get; set; }
        public int IssueRowsWithTimeOfDay { get; set; }
    }

    /// <summary>The sums of one product (one SQL row).</summary>
    public sealed class ProductRow
    {
        public int ProductId { get; set; }
        public string? ProductSymbol { get; set; }
        public string? ProductName { get; set; }
        public string? Unit { get; set; }
        public decimal ReceivedQuantity { get; set; }
        public decimal ReceivedValue { get; set; }
        public decimal IssuedQuantity { get; set; }
        public decimal IssuedCost { get; set; }
        public int ReceiptRows { get; set; }
        public int IssueRows { get; set; }
        public int ReceiptRowsWithoutDelivery { get; set; }
        public int ReceiptRowsWithTimeOfDay { get; set; }
        public int IssueRowsWithTimeOfDay { get; set; }
    }

    /// <summary>A movement row of a cancelled document's line (one SQL row).</summary>
    public sealed class CancelledRow
    {
        public int MovementId { get; set; }
        public int DocumentId { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public string? Branch { get; set; }
    }

    /// <summary>
    /// One page of the warehouse's products with their stock at the end of the day. The request has passed
    /// <see cref="Rules.CheckRequest"/>. <paramref name="grantedBranches"/>: the API key's branches
    /// (<see cref="RequestBranch.Granted"/>); empty: no limit.
    /// </summary>
    public static Outcome Read(Uchwyt sfera, Rules.Request request, IReadOnlyCollection<string> grantedBranches)
    {
        var warehouseSymbol = request.WarehouseSymbol;
        var warehouse = sfera.Magazyny().Dane.Wszystkie()
            .Where(m => m.Symbol == warehouseSymbol)
            .Select(m => new { m.Id, m.Symbol, m.Nazwa, Units = m.JednostkiOrganizacyjne.Select(u => u.Symbol) })
            .FirstOrDefault();
        if (warehouse == null || !Rules.WarehouseVisible(grantedBranches, warehouse.Units.ToList()))
        {
            return new Outcome(Status.NotFound, Rules.WarehouseNotAccessible(warehouseSymbol), null);
        }

        Rules.ProductFacts? product = null;
        if (request.ProductSymbol != null)
        {
            var productSymbol = request.ProductSymbol;
            var row =sfera.Asortymenty().Dane.Wszystkie()
                .Where(a => a.Symbol == productSymbol)
                .Select(a => new
                {
                    a.Id,
                    a.Symbol,
                    a.Nazwa,
                    Unit = a.JednostkaMagazynowa != null
                        ? a.JednostkaMagazynowa.JednostkaMiary.Symbol
                        : a.PodstawowaJednostkaMiaryAsortymentu != null
                            ? a.PodstawowaJednostkaMiaryAsortymentu.JednostkaMiary.Symbol
                            : null,
                })
                .FirstOrDefault();
            if (row == null)
            {
                return new Outcome(Status.NotFound, Rules.ProductNotFound(productSymbol), null);
            }

            product = new Rules.ProductFacts(row.Id, row.Symbol, row.Nazwa, row.Unit);
        }

        var documents = sfera.Dokumenty().Dane.Wszystkie();
        var before = request.Before;
        var cancelled = CancelledIssues(documents, warehouse.Id, before).ToList()
            .Select(r => new Rules.CancelledMovement(Rules.MovementKind.Issue, r.MovementId, r.DocumentId, r.Symbol, r.Number, r.Branch))
            .Concat(CancelledReceipts(documents, warehouse.Id, before).ToList()
                .Concat(CancelledReturnReceipts(documents, warehouse.Id, before).ToList())
                .Select(r => new Rules.CancelledMovement(Rules.MovementKind.Receipt, r.MovementId, r.DocumentId, r.Symbol, r.Number, r.Branch)))
            .ToList();
        var (excludedReceipts, excludedIssues) = Rules.ExcludedIds(cancelled);
        if (excludedReceipts.Count > Rules.MaxExcludedMovements || excludedIssues.Count > Rules.MaxExcludedMovements)
        {
            return new Outcome(Status.TooManyCancelled, Rules.TooManyCancelledMovements(excludedReceipts.Count + excludedIssues.Count), null);
        }

        var receipts = sfera.PodajObiektTypu<IMagazynier>().Dane.Przychody();
        var products = MovementsByProduct(receipts, warehouse.Id, before, request.ProductSymbol, excludedReceipts, excludedIssues)
            .ToList()
            .Select(p => new Rules.ProductMovements(
                p.ProductId,
                p.ProductSymbol,
                p.ProductName,
                p.Unit,
                p.ReceivedQuantity,
                p.ReceivedValue,
                p.IssuedQuantity,
                p.IssuedCost,
                p.ReceiptRows,
                p.IssueRows,
                p.ReceiptRowsWithoutDelivery,
                p.ReceiptRowsWithTimeOfDay,
                p.IssueRowsWithTimeOfDay))
            .ToList();

        return new Outcome(
            Status.Ok,
            null,
            Rules.Build(request, warehouse.Symbol, warehouse.Nazwa, products, product, cancelled, grantedBranches, DateTimeOffset.Now));
    }

    /// <summary>
    /// The sums per product of the receipts of warehouse <paramref name="warehouseId"/> dated before
    /// <paramref name="before"/> and of the issues taken from them dated before it (one SQL query with a <c>GROUP BY</c>).
    /// Receipts in <paramref name="excludedReceiptIds"/> and issue rows in <paramref name="excludedIssueIds"/> are left out.
    /// Values unrounded; see <see cref="Rules"/> for the cost. Pure LINQ: the tests run it on in-memory entities.
    /// </summary>
    public static IQueryable<ProductRow> MovementsByProduct(
        IQueryable<Przychod> receipts,
        int warehouseId,
        DateTime before,
        string? productSymbol,
        List<int> excludedReceiptIds,
        List<int> excludedIssueIds)
    {
        var counted = receipts.Where(p => p.Magazyn.Id == warehouseId && p.Data < before && !excludedReceiptIds.Contains(p.Id));
        if (productSymbol != null)
        {
            counted = counted.Where(p => p.Asortyment.Symbol == productSymbol);
        }

        return counted
            .Select(p => new ReceiptRow
            {
                ProductId = p.Asortyment.Id,
                ProductSymbol = p.Asortyment.Symbol,
                ProductName = p.Asortyment.Nazwa,
                Unit = p.Asortyment.JednostkaMagazynowa != null
                    ? p.Asortyment.JednostkaMagazynowa.JednostkaMiary.Symbol
                    : p.Asortyment.PodstawowaJednostkaMiaryAsortymentu != null
                        ? p.Asortyment.PodstawowaJednostkaMiaryAsortymentu.JednostkaMiary.Symbol
                        : null,
                Quantity = p.Ilosc,
                HasDelivery = p.Partia != null && p.Partia.Przyjecie != null,
                HasTimeOfDay = p.Data.Hour != 0 || p.Data.Minute != 0 || p.Data.Second != 0,

                // Nexo's cost of the delivery on the day: the last correction dated up to it, else the original cost, as
                // Wartosc × Kurs / Ilosc; plus the additional costs dated up to it per unit of the delivery.
                UnitCost = p.Partia == null || p.Partia.Przyjecie == null
                    ? 0m
                    : (p.Partia.Przyjecie.KorektyKosztow
                            .Where(k => k.Data < before)
                            .OrderByDescending(k => k.Lp)
                            .Select(k => (decimal?)(k.Ilosc != 0m ? k.Wartosc * k.Kurs / k.Ilosc : 0m))
                            .FirstOrDefault()
                        ?? (p.Partia.Przyjecie.KosztPierwotny != null && p.Partia.Przyjecie.KosztPierwotny.Ilosc != 0m
                            ? p.Partia.Przyjecie.KosztPierwotny.Wartosc * p.Partia.Przyjecie.KosztPierwotny.Kurs
                                / p.Partia.Przyjecie.KosztPierwotny.Ilosc
                            : 0m))
                      + (p.Partia.Przyjecie.Ilosc != 0m
                          ? (p.Partia.Przyjecie.KosztyDodatkowe
                                  .Where(c => c.Data < before)
                                  .Sum(c => (decimal?)(c.Wartosc * c.Kurs)) ?? 0m)
                              / p.Partia.Przyjecie.Ilosc
                          : 0m),

                // Issues only: rows without Wydanie are reservations or dispositions.
                IssuedQuantity = p.Rozchody
                    .Where(r => r.Wydanie != null && r.Data < before && !excludedIssueIds.Contains(r.Id))
                    .Sum(r => (decimal?)r.Ilosc) ?? 0m,
                IssueRows = p.Rozchody
                    .Count(r => r.Wydanie != null && r.Data < before && !excludedIssueIds.Contains(r.Id)),
                IssueRowsWithTimeOfDay = p.Rozchody
                    .Count(r => r.Wydanie != null && r.Data < before && !excludedIssueIds.Contains(r.Id)
                        && (r.Data.Hour != 0 || r.Data.Minute != 0 || r.Data.Second != 0)),
            })
            .GroupBy(x => new { x.ProductId, x.ProductSymbol, x.ProductName, x.Unit })
            .Select(g => new ProductRow
            {
                ProductId = g.Key.ProductId,
                ProductSymbol = g.Key.ProductSymbol,
                ProductName = g.Key.ProductName,
                Unit = g.Key.Unit,
                ReceivedQuantity = g.Sum(x => x.Quantity),
                ReceivedValue = g.Sum(x => x.Quantity * x.UnitCost),
                IssuedQuantity = g.Sum(x => x.IssuedQuantity),
                IssuedCost = g.Sum(x => x.IssuedQuantity * x.UnitCost),
                ReceiptRows = g.Count(),
                IssueRows = g.Sum(x => x.IssueRows),
                ReceiptRowsWithoutDelivery = g.Count(x => !x.HasDelivery),
                ReceiptRowsWithTimeOfDay = g.Count(x => x.HasTimeOfDay),
                IssueRowsWithTimeOfDay = g.Sum(x => x.IssueRowsWithTimeOfDay),
            });
    }

    /// <summary>
    /// Issue rows (<c>Wydanie.Rozchody</c>) of lines of cancelled documents that would count: taken from receipts of the
    /// warehouse, both dated before <paramref name="before"/>.
    /// </summary>
    public static IQueryable<CancelledRow> CancelledIssues(IQueryable<Dokument> documents, int warehouseId, DateTime before) =>
        from d in documents
        where d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony
        from line in d.Pozycje
        where line.Wydanie != null
        from r in line.Wydanie.Rozchody
        where r.PrzychodZrodlowy != null
            && r.PrzychodZrodlowy.Magazyn.Id == warehouseId
            && r.Data < before
            && r.PrzychodZrodlowy.Data < before
        select new CancelledRow
        {
            MovementId = r.Id,
            DocumentId = d.Id,
            Symbol = d.Symbol,
            Number = d.NumerWewnetrzny.PelnaSygnatura,
            Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
        };

    /// <summary>
    /// Receipt rows of the deliveries of lines of cancelled documents (<c>Przyjecie.Partie[].Przychody</c>) in the
    /// warehouse dated before <paramref name="before"/>; returns (<c>Zwrot</c>) and rows coming from an issue
    /// (<c>RozchodZrodlowy</c>) belong to other documents and are not taken.
    /// </summary>
    public static IQueryable<CancelledRow> CancelledReceipts(IQueryable<Dokument> documents, int warehouseId, DateTime before) =>
        from d in documents
        where d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony
        from line in d.Pozycje
        where line.Przyjecie != null
        from lot in line.Przyjecie.Partie
        from p in lot.Przychody
        where p.Zwrot == null && p.RozchodZrodlowy == null && p.Magazyn.Id == warehouseId && p.Data < before
        select new CancelledRow
        {
            MovementId = p.Id,
            DocumentId = d.Id,
            Symbol = d.Symbol,
            Number = d.NumerWewnetrzny.PelnaSygnatura,
            Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
        };

    /// <summary>
    /// Receipt rows of the returns of lines of cancelled documents (<c>PozycjaDokumentu.Zwroty[].Przychody</c>) in the
    /// warehouse dated before <paramref name="before"/>.
    /// </summary>
    public static IQueryable<CancelledRow> CancelledReturnReceipts(IQueryable<Dokument> documents, int warehouseId, DateTime before) =>
        from d in documents
        where d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony
        from line in d.Pozycje
        from z in line.Zwroty
        from p in z.Przychody
        where p.Magazyn.Id == warehouseId && p.Data < before
        select new CancelledRow
        {
            MovementId = p.Id,
            DocumentId = d.Id,
            Symbol = d.Symbol,
            Number = d.NumerWewnetrzny.PelnaSygnatura,
            Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
        };
}
