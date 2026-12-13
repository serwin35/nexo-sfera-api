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
/// <item><c>Magazyn.JednostkiOrganizacyjne</c>: the units that use the warehouse [meta, doc]; a warehouse no unit uses is
/// read by every key (<see cref="Rules.WarehouseVisible"/>); <c>StatusDokumentu.Uniewazniony</c> [meta].</item>
/// <item>The report has no document status filter [IL], so movements Nexo still holds for cancelled documents count here
/// too; they are read only to be listed (<see cref="CancelledIssues"/>).</item>
/// </list>
/// <para>
/// The breakdown by document (<c>groupBy=documentSymbol</c>) takes a movement's document from the line that holds it:
/// a receipt with a <c>Zwrot</c> (a return; per gate B also a transfer in, which keeps the moved lot [unverified in
/// data]) from <c>Przychod.Zwrot.PozycjaDokumentu</c> (<c>Zwroty.PozycjaDokumentuId</c>, many to one); a receipt made
/// from an issue (<c>RozchodZrodlowy</c>) without a <c>Zwrot</c> from none (its lot's delivery is another document);
/// any other receipt from its delivery's line <c>Partia.Przyjecie.PozycjaDokumentu</c>
/// (<c>PozycjeDokumentu.Przyjecie_Id</c>); an issue from <c>Rozchod.Wydanie.PozycjaDokumentu</c>
/// (<c>PozycjeDokumentu.Wydanie_Id</c>) [doc, meta]. The last two
/// are the far end of a key with no unique constraint documented: a second line there comes back as a second SQL row,
/// so each product's breakdown is checked against its period movements counted without the documents
/// (<see cref="Rules"/>). The transfer pair is <c>DokumentMMW</c> (issue lines) and <c>DokumentMMP</c> [IL of the
/// report]; Nexo's report also reads issues through <c>Pozycje[].Wydanie.Rozchody</c> [IL].
/// </para>
/// <para>
/// Round trips: the warehouse, the product when <c>productSymbol</c> is given, three for the movements of cancelled
/// documents, one for the sums per product; with the breakdown two more (receipts and issues by document) and, when
/// <c>from</c> is given, one for the period's movements counted without documents: at most 9. Each sum is one SQL
/// <c>GROUP BY</c>; no entity is materialized. The reads are not one snapshot.
/// </para>
/// <para>
/// One call holds the SDK thread for all of them, and each query runs under the command timeout of the SDK's Entity
/// Framework context (<c>SecureObjectContext.SetCommandTimeout</c> takes <c>ITimeoutSettings.CommandTimeout</c>, nullable
/// [IL]; with none set, ADO.NET's 30 s [unverified]). A query over the timeout fails the call with a 500. If the first
/// real reads take more than about 20 s, the sums move to raw SQL with an explicit timeout, as lot-trace does.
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

    /// <summary>One product's movements in the breakdown period, counted without the documents (one SQL row).</summary>
    public sealed class PeriodRow
    {
        public int ProductId { get; set; }
        public decimal ReceivedQuantity { get; set; }
        public decimal IssuedQuantity { get; set; }
    }

    /// <summary>One product's movements of one document type symbol (one SQL row of a breakdown).</summary>
    public sealed class DocumentSymbolRow
    {
        public int ProductId { get; set; }
        public string? DocumentSymbol { get; set; }
        public decimal Quantity { get; set; }
        public int Rows { get; set; }
    }

    /// <summary>A movement row of a cancelled document's line (one SQL row).</summary>
    public sealed class CancelledRow
    {
        public int MovementId { get; set; }
        public int DocumentId { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public string? Branch { get; set; }
        public bool HasUnit { get; set; }
        public int ProductId { get; set; }
        public string? ProductSymbol { get; set; }
        public decimal Quantity { get; set; }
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
        var productFilter = request.ProductSymbol;
        var cancelled = CancelledIssues(documents, warehouse.Id, before, productFilter).ToList()
            .Select(r => Cancelled(Rules.MovementKind.Issue, r))
            .Concat(CancelledReceipts(documents, warehouse.Id, before, productFilter).ToList()
                .Concat(CancelledReturnReceipts(documents, warehouse.Id, before, productFilter).ToList())
                .Select(r => Cancelled(Rules.MovementKind.Receipt, r)))
            .ToList();

        var stock = sfera.PodajObiektTypu<IMagazynier>().Dane;
        var products = MovementsByProduct(stock.Przychody(), warehouse.Id, before, productFilter)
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

        // The breakdown and its period sums only with groupBy; without from the period is everything, already summed.
        List<Rules.DocumentMovements>? breakdown = null;
        if (request.ByDocumentSymbol)
        {
            if (request.From is DateTime from)
            {
                var period = PeriodMovementsByProduct(stock.Przychody(), warehouse.Id, from, before, productFilter)
                    .ToList()
                    .ToDictionary(p => p.ProductId);
                products = products
                    .Select(p => p with
                    {
                        PeriodReceivedQuantity = period.TryGetValue(p.ProductId, out var r) ? r.ReceivedQuantity : 0m,
                        PeriodIssuedQuantity = period.TryGetValue(p.ProductId, out var i) ? i.IssuedQuantity : 0m,
                    })
                    .ToList();
            }

            breakdown = ReceiptsByDocumentSymbol(stock.Przychody(), warehouse.Id, request.From, before, productFilter)
                .ToList()
                .Select(r => new Rules.DocumentMovements(r.ProductId, r.DocumentSymbol, r.Quantity, 0m, r.Rows, 0))
                .Concat(IssuesByDocumentSymbol(stock.Rozchody(), warehouse.Id, request.From, before, productFilter)
                    .ToList()
                    .Select(r => new Rules.DocumentMovements(r.ProductId, r.DocumentSymbol, 0m, r.Quantity, 0, r.Rows)))
                .ToList();
        }

        return new Outcome(
            Status.Ok,
            null,
            Rules.Build(request, warehouse.Symbol, warehouse.Nazwa, products, product, cancelled, grantedBranches, DateTimeOffset.Now, breakdown));
    }

    private static Rules.CancelledMovement Cancelled(Rules.MovementKind kind, CancelledRow r) =>
        new(kind, r.MovementId, r.DocumentId, r.Symbol, r.Number, r.Branch, r.ProductId, r.ProductSymbol, r.Quantity, r.HasUnit);

    /// <summary>
    /// The sums per product of the receipts of warehouse <paramref name="warehouseId"/> dated before
    /// <paramref name="before"/> and of the issues taken from them dated before it (one SQL query with a <c>GROUP BY</c>).
    /// Values unrounded; see <see cref="Rules"/> for the cost. Pure LINQ: the tests run it on in-memory entities.
    /// </summary>
    public static IQueryable<ProductRow> MovementsByProduct(
        IQueryable<Przychod> receipts,
        int warehouseId,
        DateTime before,
        string? productSymbol)
    {
        var counted = receipts.Where(p => p.Magazyn.Id == warehouseId && p.Data < before);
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
                    .Where(r => r.Wydanie != null && r.Data < before)
                    .Sum(r => (decimal?)r.Ilosc) ?? 0m,
                IssueRows = p.Rozchody
                    .Count(r => r.Wydanie != null && r.Data < before),
                IssueRowsWithTimeOfDay = p.Rozchody
                    .Count(r => r.Wydanie != null && r.Data < before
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
    /// The movements that <see cref="MovementsByProduct"/> counts, only those dated from <paramref name="from"/>, summed
    /// per product without the documents: the check of the breakdown (one SQL <c>GROUP BY</c>). Run only with
    /// <c>groupBy</c> and <c>from</c>.
    /// </summary>
    public static IQueryable<PeriodRow> PeriodMovementsByProduct(
        IQueryable<Przychod> receipts,
        int warehouseId,
        DateTime from,
        DateTime before,
        string? productSymbol)
    {
        var counted = receipts.Where(p => p.Magazyn.Id == warehouseId && p.Data < before);
        if (productSymbol != null)
        {
            counted = counted.Where(p => p.Asortyment.Symbol == productSymbol);
        }

        return counted
            .Select(p => new
            {
                ProductId = p.Asortyment.Id,
                Received = p.Data >= from ? p.Ilosc : 0m,
                Issued = p.Rozchody
                    .Where(r => r.Wydanie != null && r.Data < before && r.Data >= from)
                    .Sum(r => (decimal?)r.Ilosc) ?? 0m,
            })
            .GroupBy(x => x.ProductId)
            .Select(g => new PeriodRow
            {
                ProductId = g.Key,
                ReceivedQuantity = g.Sum(x => x.Received),
                IssuedQuantity = g.Sum(x => x.Issued),
            });
    }

    /// <summary>
    /// The receipts that <see cref="MovementsByProduct"/> counts, dated from <paramref name="from"/> (null: all), summed
    /// per product and type symbol of the document line that holds each: the line of its <c>Zwrot</c> (returns, and
    /// transfers in, which keep the moved lot), else, for a receipt not made from an issue, the line of its delivery;
    /// null when there is none (one SQL <c>GROUP BY</c>).
    /// </summary>
    public static IQueryable<DocumentSymbolRow> ReceiptsByDocumentSymbol(
        IQueryable<Przychod> receipts,
        int warehouseId,
        DateTime? from,
        DateTime before,
        string? productSymbol)
    {
        var counted = receipts.Where(p => p.Magazyn.Id == warehouseId && p.Data < before);
        if (from != null)
        {
            var first = from.Value;
            counted = counted.Where(p => p.Data >= first);
        }

        if (productSymbol != null)
        {
            counted = counted.Where(p => p.Asortyment.Symbol == productSymbol);
        }

        return counted
            .Select(p => new
            {
                ProductId = p.Asortyment.Id,
                // A receipt made from an issue (RozchodZrodlowy) keeps the issued lot, so its delivery's line is the
                // lot's first document, not this movement's: without a Zwrot it has no line of its own (unknown).
                DocumentSymbol = p.Zwrot != null
                    ? (p.Zwrot.PozycjaDokumentu != null ? p.Zwrot.PozycjaDokumentu.Dokument.Symbol : null)
                    : p.RozchodZrodlowy != null
                        ? null
                        : (p.Partia != null && p.Partia.Przyjecie != null && p.Partia.Przyjecie.PozycjaDokumentu != null
                            ? p.Partia.Przyjecie.PozycjaDokumentu.Dokument.Symbol
                            : null),
                p.Ilosc,
            })
            .GroupBy(x => new { x.ProductId, x.DocumentSymbol })
            .Select(g => new DocumentSymbolRow
            {
                ProductId = g.Key.ProductId,
                DocumentSymbol = g.Key.DocumentSymbol,
                Quantity = g.Sum(x => x.Ilosc),
                Rows = g.Count(),
            });
    }

    /// <summary>
    /// The issues that <see cref="MovementsByProduct"/> counts, dated from <paramref name="from"/> (null: all), summed per
    /// product (the receipt's, as Nexo groups) and type symbol of the document line that holds the issue; null when
    /// there is none (one SQL <c>GROUP BY</c>).
    /// </summary>
    public static IQueryable<DocumentSymbolRow> IssuesByDocumentSymbol(
        IQueryable<Rozchod> issues,
        int warehouseId,
        DateTime? from,
        DateTime before,
        string? productSymbol)
    {
        var counted = issues.Where(r => r.Wydanie != null
            && r.Data < before
            && r.PrzychodZrodlowy != null
            && r.PrzychodZrodlowy.Magazyn.Id == warehouseId
            && r.PrzychodZrodlowy.Data < before);
        if (from != null)
        {
            var first = from.Value;
            counted = counted.Where(r => r.Data >= first);
        }

        if (productSymbol != null)
        {
            counted = counted.Where(r => r.PrzychodZrodlowy.Asortyment.Symbol == productSymbol);
        }

        return counted
            .Select(r => new
            {
                ProductId = r.PrzychodZrodlowy.Asortyment.Id,
                DocumentSymbol = r.Wydanie.PozycjaDokumentu != null ? r.Wydanie.PozycjaDokumentu.Dokument.Symbol : null,
                r.Ilosc,
            })
            .GroupBy(x => new { x.ProductId, x.DocumentSymbol })
            .Select(g => new DocumentSymbolRow
            {
                ProductId = g.Key.ProductId,
                DocumentSymbol = g.Key.DocumentSymbol,
                Quantity = g.Sum(x => x.Ilosc),
                Rows = g.Count(),
            });
    }

    /// <summary>
    /// Issue rows (<c>Wydanie.Rozchody</c>) of lines of cancelled documents that count: taken from receipts of the
    /// warehouse, both dated before <paramref name="before"/>; of <paramref name="productSymbol"/> only, when given.
    /// </summary>
    public static IQueryable<CancelledRow> CancelledIssues(
        IQueryable<Dokument> documents,
        int warehouseId,
        DateTime before,
        string? productSymbol = null) =>
        from d in documents
        where d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony
        from line in d.Pozycje
        where line.Wydanie != null
        from r in line.Wydanie.Rozchody
        where r.PrzychodZrodlowy != null
            && r.PrzychodZrodlowy.Magazyn.Id == warehouseId
            && r.Data < before
            && r.PrzychodZrodlowy.Data < before
            && (productSymbol == null || r.PrzychodZrodlowy.Asortyment.Symbol == productSymbol)
        select new CancelledRow
        {
            MovementId = r.Id,
            DocumentId = d.Id,
            Symbol = d.Symbol,
            Number = d.NumerWewnetrzny.PelnaSygnatura,
            Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            HasUnit = d.MiejsceWprowadzenia != null,
            ProductId = r.PrzychodZrodlowy.Asortyment.Id,
            ProductSymbol = r.PrzychodZrodlowy.Asortyment.Symbol,
            Quantity = r.Ilosc,
        };

    /// <summary>
    /// Receipt rows of the deliveries of lines of cancelled documents (<c>Przyjecie.Partie[].Przychody</c>) in the
    /// warehouse dated before <paramref name="before"/>; returns (<c>Zwrot</c>) and rows coming from an issue
    /// (<c>RozchodZrodlowy</c>) belong to other documents and are not taken.
    /// </summary>
    public static IQueryable<CancelledRow> CancelledReceipts(
        IQueryable<Dokument> documents,
        int warehouseId,
        DateTime before,
        string? productSymbol = null) =>
        from d in documents
        where d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony
        from line in d.Pozycje
        where line.Przyjecie != null
        from lot in line.Przyjecie.Partie
        from p in lot.Przychody
        where p.Zwrot == null && p.RozchodZrodlowy == null && p.Magazyn.Id == warehouseId && p.Data < before
            && (productSymbol == null || p.Asortyment.Symbol == productSymbol)
        select new CancelledRow
        {
            MovementId = p.Id,
            DocumentId = d.Id,
            Symbol = d.Symbol,
            Number = d.NumerWewnetrzny.PelnaSygnatura,
            Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            HasUnit = d.MiejsceWprowadzenia != null,
            ProductId = p.Asortyment.Id,
            ProductSymbol = p.Asortyment.Symbol,
            Quantity = p.Ilosc,
        };

    /// <summary>
    /// Receipt rows of the returns of lines of cancelled documents (<c>PozycjaDokumentu.Zwroty[].Przychody</c>) in the
    /// warehouse dated before <paramref name="before"/>.
    /// </summary>
    public static IQueryable<CancelledRow> CancelledReturnReceipts(
        IQueryable<Dokument> documents,
        int warehouseId,
        DateTime before,
        string? productSymbol = null) =>
        from d in documents
        where d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony
        from line in d.Pozycje
        from z in line.Zwroty
        from p in z.Przychody
        where p.Magazyn.Id == warehouseId && p.Data < before
            && (productSymbol == null || p.Asortyment.Symbol == productSymbol)
        select new CancelledRow
        {
            MovementId = p.Id,
            DocumentId = d.Id,
            Symbol = d.Symbol,
            Number = d.NumerWewnetrzny.PelnaSygnatura,
            Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            HasUnit = d.MiejsceWprowadzenia != null,
            ProductId = p.Asortyment.Id,
            ProductSymbol = p.Asortyment.Symbol,
            Quantity = p.Ilosc,
        };
}
