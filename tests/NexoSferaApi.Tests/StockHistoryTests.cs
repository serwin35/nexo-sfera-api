using InsERT.Moria.ModelDanych;
using NexoSferaApi.Helpers;
using Xunit;
using Rules = NexoSferaApi.Helpers.StockHistoryRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>GET /api/inventory/stock-history</c>: the stock of every product of a warehouse at the end of a day, counted as
/// Nexo's "Remanent na dzień" counts it. The movement and cost rules run here on in-memory entities through the same LINQ
/// the bridge sends to SQL (<see cref="StockHistory.MovementsByProduct"/>); the shaping into the answer is
/// <see cref="Rules.Build"/>.
/// </summary>
public sealed class StockHistoryTests
{
    private static readonly DateTime Day = new(2025, 12, 31);
    private static readonly DateTime Before = Day.AddDays(1);
    private static readonly string[] NoBranches = Array.Empty<string>();

    private static readonly Magazyn Mg = new() { Id = 1, Symbol = "MG", Nazwa = "Magazyn główny" };
    private static readonly Magazyn Mg2 = new() { Id = 2, Symbol = "MG2", Nazwa = "Magazyn 2" };

    private static int _nextId = 1000;

    private static Asortyment Product(int id, string symbol, string unit = "szt.") => new()
    {
        Id = id,
        Symbol = symbol,
        Nazwa = $"Card {symbol}",
        JednostkaMagazynowa = new JednostkaMiaryAsortymentu { JednostkaMiary = new JednostkaMiary { Symbol = unit } },
    };

    /// <summary>A delivery of <paramref name="quantity"/> whose original cost is <paramref name="value"/> × <paramref name="rate"/>.</summary>
    private static Przyjecie Delivery(decimal quantity, decimal value, decimal rate = 1m) => new()
    {
        Id = ++_nextId,
        Ilosc = quantity,
        KosztPierwotny = new KosztPrzyjecia { Id = ++_nextId, Lp = 0, Data = Day.AddDays(-30), Ilosc = quantity, Wartosc = value, Kurs = rate },
    };

    private static Przychod Receipt(Asortyment product, DateTime date, decimal quantity, Przyjecie? delivery, Magazyn? warehouse = null)
    {
        var receipt = new Przychod { Id = ++_nextId, Asortyment = product, Magazyn = warehouse ?? Mg, Data = date, Ilosc = quantity };
        if (delivery != null)
        {
            receipt.Partia = Lot(delivery, quantity);
        }

        return receipt;
    }

    /// <summary>A lot of <paramref name="delivery"/>; Nexo sets <c>Partia.Przyjecie</c> itself (no public setter).</summary>
    private static Partia Lot(Przyjecie delivery, decimal quantity)
    {
        var lot = new Partia { Id = ++_nextId, Ilosc = quantity };
        typeof(Partia).GetProperty(nameof(Partia.Przyjecie))!.GetSetMethod(nonPublic: true)!.Invoke(lot, new object?[] { delivery });
        Link(delivery.Partie, lot);
        return lot;
    }

    /// <summary>A row taken from <paramref name="from"/>: an issue (default), a reservation or a disposition.</summary>
    private static Rozchod Taken(Przychod from, DateTime date, decimal quantity, string kind = "issue")
    {
        var row = new Rozchod { Id = ++_nextId, Data = date, Ilosc = quantity, Magazyn = from.Magazyn, Asortyment = from.Asortyment };
        switch (kind)
        {
            case "issue":
                row.Wydanie = new Wydanie { Id = ++_nextId, Ilosc = quantity };
                break;
            case "reservation":
                row.Rezerwacja = new Rezerwacja { Id = ++_nextId, Ilosc = quantity };
                break;
            default:
                row.SesjaRezerwujaca = Guid.NewGuid();
                break;
        }

        row.PrzychodZrodlowy = from;
        Link(from.Rozchody, row);
        return row;
    }

    private static void Link<T>(ICollection<T> collection, T item)
    {
        if (!collection.Contains(item))
        {
            collection.Add(item);
        }
    }

    private static List<StockHistory.ProductRow> Movements(IEnumerable<Przychod> receipts, string? productSymbol = null) =>
        StockHistory.MovementsByProduct(receipts.AsQueryable(), Mg.Id, Before, productSymbol)
            .OrderBy(p => p.ProductId)
            .ToList();

    [Fact]
    public void ARequestNamesEveryProblemAtOnce()
    {
        var errors = Rules.CheckRequest("2025-12-32", "MG", null, 0, 0, false, null, null, out var request);

        Assert.Null(request);
        Assert.Equal(new[]
        {
            "date is required as yyyy-MM-dd",
            "page must be at least 1",
            $"pageSize must be between 1 and {Rules.MaxPageSize}",
        }, errors);
        Assert.Equal("date is required as yyyy-MM-dd", Assert.Single(Rules.CheckRequest(null, null, null, 1, 10, false, null, null, out _)));
        Assert.Equal("page is past any warehouse's last product", Assert.Single(Rules.CheckRequest("2025-12-31", null, null, int.MaxValue, 20000, false, null, null, out _)));
        Assert.Equal("date must be before 9999-12-31", Assert.Single(Rules.CheckRequest("9999-12-31", null, null, 1, 10, false, null, null, out _)));
        Assert.Single(Rules.CheckRequest("2025-12-31", null, null, 1, Rules.MaxPageSize + 1, false, null, null, out _));
    }

    [Fact]
    public void AValidRequestDefaultsTheWarehouseAndTrims()
    {
        Assert.Empty(Rules.CheckRequest("2025-12-31", "  ", "   ", 2, 500, true, null, null, out var request));

        Assert.Equal(new Rules.Request(Day, "MG", null, 2, 500, true), request);
        Assert.Equal(new DateTime(2026, 1, 1), request!.Before);

        Assert.Equal(Rules.MaxPageSize, Rules.DefaultPageSize);
        Rules.CheckRequest("2024-06-11", " MG2 ", " DMSUDKP03820_10 ", 1, Rules.DefaultPageSize, false, null, null, out request);
        Assert.Equal(new Rules.Request(new DateTime(2024, 6, 11), "MG2", "DMSUDKP03820_10", 1, 20000, false), request);
    }

    [Fact]
    public void TheWholeDayCountsAndNothingAfterIt()
    {
        var shirt = Product(501, "A");
        var midnight = Receipt(shirt, Day, 5m, Delivery(5m, 50m));
        var evening = Receipt(shirt, Day.AddHours(23).AddMinutes(59).AddSeconds(59), 3m, Delivery(3m, 30m));
        var nextDay = Receipt(shirt, Before, 7m, Delivery(7m, 70m));
        Taken(midnight, Day.AddHours(18), 2m);
        Taken(midnight, Before, 1m);
        Taken(evening, Before.AddDays(3), 3m);

        var row = Assert.Single(Movements(new[] { midnight, evening, nextDay }));

        Assert.Equal((8m, 2m, 2, 1), (row.ReceivedQuantity, row.IssuedQuantity, row.ReceiptRows, row.IssueRows));
        Assert.Equal((1, 1), (row.ReceiptRowsWithTimeOfDay, row.IssueRowsWithTimeOfDay));
        Assert.Equal(("A", "Card A", "szt."), (row.ProductSymbol, row.ProductName, row.Unit));
    }

    [Fact]
    public void OnlyIssuesCountNotReservationsOrDispositions()
    {
        var shirt = Product(501, "A");
        var receipt = Receipt(shirt, Day.AddDays(-10), 10m, Delivery(10m, 100m));
        Taken(receipt, Day.AddDays(-5), 4m);
        Taken(receipt, Day.AddDays(-5), 3m, "reservation");
        Taken(receipt, Day.AddDays(-5), 2m, "disposition");

        var row = Assert.Single(Movements(new[] { receipt }));

        Assert.Equal((10m, 4m, 1), (row.ReceivedQuantity, row.IssuedQuantity, row.IssueRows));
    }

    [Fact]
    public void ReturnsCountAsReceiptsAndOtherWarehousesDoNot()
    {
        var shirt = Product(501, "A");
        var delivery = Delivery(10m, 100m);
        var receipt = Receipt(shirt, Day.AddDays(-10), 10m, delivery);
        var sold = Taken(receipt, Day.AddDays(-8), 4m);
        var returned = Receipt(shirt, Day.AddDays(-2), 1m, delivery);
        returned.Zwrot = new Zwrot { Id = ++_nextId, Ilosc = 1m };
        returned.RozchodZrodlowy = sold;
        var elsewhere = Receipt(shirt, Day.AddDays(-10), 50m, Delivery(50m, 500m), Mg2);

        var row = Assert.Single(Movements(new[] { receipt, returned, elsewhere }));

        // 10 in, 4 out, 1 back: 7, the return valued at its delivery's cost like the delivery.
        Assert.Equal((11m, 4m, 2), (row.ReceivedQuantity, row.IssuedQuantity, row.ReceiptRows));
        Assert.Equal((110m, 40m), (row.ReceivedValue, row.IssuedCost));
    }

    [Fact]
    public void ValuesUseTheDeliverysCostOnTheDay()
    {
        var shirt = Product(501, "A");
        var delivery = Delivery(10m, 1000m);
        delivery.KorektyKosztow.Add(new KosztPrzyjecia { Id = ++_nextId, Lp = 1, Data = Day.AddDays(-1), Ilosc = 10m, Wartosc = 1200m, Kurs = 1m });
        delivery.KorektyKosztow.Add(new KosztPrzyjecia { Id = ++_nextId, Lp = 2, Data = Before.AddDays(4), Ilosc = 10m, Wartosc = 1500m, Kurs = 1m });
        delivery.KosztyDodatkowe.Add(new KosztDodatkowy { Id = ++_nextId, Data = Day.AddDays(-2), Wartosc = 10m, Kurs = 5m });
        delivery.KosztyDodatkowe.Add(new KosztDodatkowy { Id = ++_nextId, Data = Before, Wartosc = 30m, Kurs = 1m });
        var receipt = Receipt(shirt, Day.AddDays(-20), 10m, delivery);
        Taken(receipt, Day.AddDays(-3), 4m);

        var row = Assert.Single(Movements(new[] { receipt }));

        // Correction Lp 1 (Lp 2 is dated after the day): 120 a unit; additional 10 × 5 over the delivery's 10 units: 5.
        Assert.Equal((1250m, 500m), (row.ReceivedValue, row.IssuedCost));
    }

    [Fact]
    public void ValuesWithoutACorrectionUseTheOriginalCostInPln()
    {
        var shirt = Product(501, "A");
        var euro = Receipt(shirt, Day.AddDays(-20), 2m, Delivery(2m, 100m, 4.5m));
        var free = Receipt(shirt, Day.AddDays(-20), 3m, Delivery(0m, 0m));
        var bare = Receipt(shirt, Day.AddDays(-20), 4m, null);

        var row = Assert.Single(Movements(new[] { euro, free, bare }));

        Assert.Equal((9m, 450m, 3, 1), (row.ReceivedQuantity, row.ReceivedValue, row.ReceiptRows, row.ReceiptRowsWithoutDelivery));
    }

    [Fact]
    public void MovementsOfCancelledDocumentsCountAsInNexosReportAndOtherProductsAreFiltered()
    {
        var shirt = Product(501, "A");
        var cap = Product(502, "B");
        var cancelled = new StatusDokumentu { Id = 7, Nazwa = "Anulowany", Uniewazniony = true };

        // Gate B probe: a cancelled PZ of 10 whose valid WZ took 4, and another receipt of 5. Nexo's report: 11. Leaving
        // the cancelled receipt out would still subtract its valid issue (5).
        var cancelledDelivery = Delivery(10m, 100m);
        var cancelledReceipt = Receipt(shirt, Day.AddDays(-10), 10m, cancelledDelivery);
        var validIssue = Taken(cancelledReceipt, Day.AddDays(-5), 4m);
        var other = Receipt(shirt, Day.AddDays(-9), 5m, Delivery(5m, 50m));
        var capReceipt = Receipt(cap, Day.AddDays(-10), 2m, Delivery(2m, 20m));
        var pz = Document(31, "PZ", "PZ MG/2025/12/1", cancelled);
        pz.Pozycje.Add(new PozycjaDokumentu { Id = 9001, Przyjecie = cancelledDelivery });
        Link(cancelledReceipt.Partia.Przychody, cancelledReceipt);
        var wz = Document(33, "WZ", "WZ MG/2025/12/2", new StatusDokumentu { Id = 1, Nazwa = "Zwykły" });
        wz.Pozycje.Add(Line(9003, validIssue));
        var all = new[] { cancelledReceipt, other, capReceipt };

        var rows = Movements(all);

        Assert.Equal(new[] { (501, 15m, 4m), (502, 2m, 0m) }, rows.Select(r => (r.ProductId, r.ReceivedQuantity, r.IssuedQuantity)));
        Assert.Equal(11m, rows[0].ReceivedQuantity - rows[0].IssuedQuantity);
        Assert.Equal(502, Assert.Single(Movements(all, productSymbol: "B")).ProductId);
        Assert.Empty(Movements(all, productSymbol: "C"));

        // Listed as a warning, with the product's quantity; the valid WZ is not.
        var documents = new Dokument[] { pz, wz }.AsQueryable();
        var listed = StockHistory.CancelledReceipts(documents, Mg.Id, Before).AsEnumerable()
            .Select(r => new Rules.CancelledMovement(Rules.MovementKind.Receipt, r.MovementId, r.DocumentId, r.Symbol, r.Number, r.Branch, r.ProductId, r.ProductSymbol, r.Quantity, r.HasUnit))
            .ToList();
        Assert.Empty(StockHistory.CancelledIssues(documents, Mg.Id, Before));
        var products = rows.Select(r => new Rules.ProductMovements(r.ProductId, r.ProductSymbol, r.ProductName, r.Unit, r.ReceivedQuantity, r.ReceivedValue, r.IssuedQuantity, r.IssuedCost, r.ReceiptRows, r.IssueRows)).ToList();
        var dto = Rules.Build(FirstPage, "MG", null, products, null, listed, NoBranches, DateTimeOffset.UnixEpoch);
        Assert.Equal((11m, 110m), (dto.Items[0].StockQuantity, dto.Items[0].StockValue));
        var affected = Assert.Single(dto.CancelledDocumentMovements.Products);
        Assert.Equal((501, "A", 10m, 0m), (affected.ProductId, affected.ProductSymbol, affected.ReceivedQuantity, affected.IssuedQuantity));
        Assert.Contains("1 receipt and 0 issue rows of 1 cancelled documents are still held by Nexo and count", Assert.Single(dto.Warnings));
    }

    [Fact]
    public void CancelledDocumentsGiveTheirOwnRowsOnly()
    {
        var shirt = Product(501, "A");
        var cancelled = new StatusDokumentu { Id = 7, Nazwa = "Anulowany", Uniewazniony = true };

        // A cancelled PZ whose delivery is still in MG, with a return of another document on the same lot.
        var delivery = Delivery(10m, 100m);
        var own = Receipt(shirt, Day.AddDays(-10), 10m, delivery);
        var sold = Taken(own, Day.AddDays(-8), 2m);
        var returned = Receipt(shirt, Day.AddDays(-6), 2m, delivery);
        returned.Partia = own.Partia;
        Link(own.Partia.Przychody, own);
        Link(own.Partia.Przychody, returned);
        returned.Zwrot = new Zwrot { Id = ++_nextId, Ilosc = 2m };
        returned.RozchodZrodlowy = sold;
        var pz = Document(31, "PZ", "PZ MG/2025/12/1", cancelled);
        pz.Pozycje.Add(new PozycjaDokumentu { Id = 9001, Przyjecie = delivery });

        // A cancelled WZ whose issue is still in MG, and a valid one.
        var wz = Document(32, "WZ", "WZ MG/2025/12/1", cancelled);
        wz.Pozycje.Add(Line(9002, sold));
        var validWz = Document(33, "WZ", "WZ MG/2025/12/2", new StatusDokumentu { Id = 1, Nazwa = "Zwykły" });
        validWz.Pozycje.Add(Line(9003, Taken(own, Day.AddDays(-7), 1m)));

        // A cancelled correction holding the return.
        var kwz = Document(34, "KWZ", "KWZ MG/2025/12/1", cancelled);
        var returnLine = new PozycjaDokumentu { Id = 9004 };
        returnLine.Zwroty.Add(returned.Zwrot);
        Link(returned.Zwrot.Przychody, returned);
        kwz.Pozycje.Add(returnLine);

        var documents = new Dokument[] { pz, wz, validWz, kwz }.AsQueryable();

        Assert.Equal(new[] { (sold.Id, 32) }, StockHistory.CancelledIssues(documents, Mg.Id, Before).AsEnumerable().Select(r => (r.MovementId, r.DocumentId)));
        Assert.Equal(new[] { (own.Id, 31) }, StockHistory.CancelledReceipts(documents, Mg.Id, Before).AsEnumerable().Select(r => (r.MovementId, r.DocumentId)));
        Assert.Equal(new[] { (returned.Id, 34) }, StockHistory.CancelledReturnReceipts(documents, Mg.Id, Before).AsEnumerable().Select(r => (r.MovementId, r.DocumentId)));
        Assert.Empty(StockHistory.CancelledIssues(documents, Mg2.Id, Before));
        Assert.Empty(StockHistory.CancelledReceipts(documents, Mg.Id, own.Data));
        var issue = Assert.Single(StockHistory.CancelledIssues(documents, Mg.Id, Before));
        Assert.Equal(("WZ", "WZ MG/2025/12/1", "DMs"), (issue.Symbol, issue.Number, issue.Branch));
        Assert.Equal((501, "A", 2m), (issue.ProductId, issue.ProductSymbol, issue.Quantity));
        Assert.Equal((501, 10m), StockHistory.CancelledReceipts(documents, Mg.Id, Before, "A").AsEnumerable().Select(r => (r.ProductId, r.Quantity)).Single());
        Assert.Empty(StockHistory.CancelledIssues(documents, Mg.Id, Before, "B"));
        Assert.Empty(StockHistory.CancelledReceipts(documents, Mg.Id, Before, "B"));
        Assert.Empty(StockHistory.CancelledReturnReceipts(documents, Mg.Id, Before, "B"));
    }

    private static DokumentDS Document(int id, string symbol, string number, StatusDokumentu status) => new()
    {
        Id = id,
        Symbol = symbol,
        NumerWewnetrzny = new Sygnatura { PelnaSygnatura = number },
        MiejsceWprowadzenia = new Centrala { Id = 1, Symbol = "DMs" },
        StatusDokumentu = status,
    };

    private static PozycjaDokumentu Line(int id, Rozchod issued)
    {
        var line = new PozycjaDokumentu { Id = id, Wydanie = issued.Wydanie };
        Link(issued.Wydanie.Rozchody, issued);
        return line;
    }

    private static Rules.ProductMovements Sums(int id, string? symbol, decimal received, decimal issued, decimal receivedValue = 0m, decimal issuedCost = 0m) =>
        new(id, symbol, $"Card {symbol}", "szt.", received, receivedValue, issued, issuedCost, 1, 1);

    private static readonly Rules.Request FirstPage = new(Day, "MG", null, 1, 2, false);

    [Fact]
    public void TheAnswerIsSortedPagedAndTotalledOverEveryPage()
    {
        var products = new[]
        {
            Sums(3, "b", 5m, 1m, 50.005m, 10.004m),
            Sums(1, "B", 2m, 2m, 20m, 20m),
            Sums(2, "A", 4m, 0m, 40.333m),
            Sums(4, null, 1m, 3m, 10m, 30m),
        };

        var dto = Rules.Build(FirstPage with { Page = 2 }, "MG", "Magazyn główny", products, null, Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch);

        // Ordinal: null first (as ""), then "A", "B", "b".
        Assert.Equal((4, 2, 2), (dto.TotalCount, dto.TotalPages, dto.Page));
        Assert.Equal(new[] { 1, 3 }, dto.Items.Select(i => i.ProductId));
        var item = dto.Items[1];
        Assert.Equal((5m, 1m, 4m), (item.ReceivedQuantity, item.IssuedQuantity, item.StockQuantity));
        Assert.Equal((50.01m, 10.00m, 40.00m), (item.ReceivedValue, item.IssuedCost, item.StockValue));
        Assert.Equal((12m, 6m, 6m), (dto.Totals.ReceivedQuantity, dto.Totals.IssuedQuantity, dto.Totals.StockQuantity));
        Assert.Equal((120.34m, 60.00m, 60.33m), (dto.Totals.ReceivedValue, dto.Totals.IssuedCost, dto.Totals.StockValue));
        Assert.Equal((4, 1), (dto.Totals.ProductCount, dto.Totals.ProductsWithNegativeStock));
        Assert.Equal(("2025-12-31", "2026-01-01T00:00:00"), (dto.Date, dto.MovementsBefore));
        Assert.Equal(new[] { "1 products have negative stock on the day." }, dto.Warnings);
    }

    [Fact]
    public void OnlyNonZeroDropsEmptyProductsAndARequestedProductWithoutMovementsIsZero()
    {
        var products = new[] { Sums(1, "A", 2m, 2m), Sums(2, "B", 3m, 1m) };
        var dto = Rules.Build(FirstPage with { OnlyNonZero = true }, "MG", null, products, null, Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch);
        Assert.Equal(2, Assert.Single(dto.Items).ProductId);

        var quiet = Rules.Build(FirstPage with { ProductSymbol = "C" }, "MG", null, Array.Empty<Rules.ProductMovements>(), new Rules.ProductFacts(9, "C", "Card C", "kpl"), Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch);
        var zero = Assert.Single(quiet.Items);
        Assert.Equal((9, "kpl", 0m, 0m), (zero.ProductId, zero.Unit, zero.StockQuantity, zero.StockValue));
        Assert.Empty(Rules.Build(FirstPage with { ProductSymbol = "C", OnlyNonZero = true }, "MG", null, Array.Empty<Rules.ProductMovements>(), new Rules.ProductFacts(9, "C", "Card C", "kpl"), Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch).Items);
    }

    [Fact]
    public void CancelledDocumentsAreCountedAndNamedOnlyInGrantedBranches()
    {
        var cancelled = new[]
        {
            new Rules.CancelledMovement(Rules.MovementKind.Issue, 80001, 32, "WZ", "WZ MG/2025/12/1", "DMs", 502, "B", 1m),
            new Rules.CancelledMovement(Rules.MovementKind.Issue, 80002, 32, "WZ", "WZ MG/2025/12/1", "DMs", 501, "A", 2m),
            new Rules.CancelledMovement(Rules.MovementKind.Receipt, 70001, 31, "PZ", "PZ MG/2025/12/1/IT", "IT", 501, "A", 6m),
            new Rules.CancelledMovement(Rules.MovementKind.Receipt, 70001, 31, "PZ", "PZ MG/2025/12/1/IT", "IT", 501, "A", 6m),
            new Rules.CancelledMovement(Rules.MovementKind.Issue, 80003, 35, "WZ", "WZ MG/2025/12/9", null, 501, "A", 3m, HasUnit: false),
            new Rules.CancelledMovement(Rules.MovementKind.Issue, 80004, 36, "WZ", "WZ MG/2025/12/10", null, 502, "B", 4m),
        };

        // A row reached through two lines comes back twice from SQL; it counts once.
        Assert.Equal(5, Rules.DistinctMovements(cancelled).Count);
        var dto = Rules.Build(FirstPage, "MG", null, Array.Empty<Rules.ProductMovements>(), null, cancelled, new[] { "DMs" }, DateTimeOffset.UnixEpoch);

        // 35 has no unit (no branch owns it): named. 36 has a unit without a symbol: counted only (fail closed).
        var section = dto.CancelledDocumentMovements;
        Assert.Equal((1, 4, 2), (section.ReceiptRows, section.IssueRows, section.DocumentsInOtherBranches));
        Assert.Equal(new[] { 32, 35 }, section.Documents.Select(d => d.DocumentId));
        Assert.Equal(new[] { (501, "A", 6m, 5m), (502, "B", 0m, 5m) },
            section.Products.Select(p => (p.ProductId, p.ProductSymbol!, p.ReceivedQuantity, p.IssuedQuantity)));
        Assert.Equal(
            "1 receipt and 4 issue rows of 4 cancelled documents are still held by Nexo and count, as in Nexo's own report; " +
            "2 products are affected (cancelledDocumentMovements.products).",
            Assert.Single(dto.Warnings));
    }

    [Fact]
    public void TimeOfDayAndMissingDeliveriesAreWarned()
    {
        var products = new[] { new Rules.ProductMovements(1, "A", null, null, 1m, 0m, 0m, 0m, 2, 1, 1, 2, 1) };

        var warnings = Rules.Build(FirstPage, "MG", null, products, null, Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch).Warnings;

        Assert.Equal(2, warnings.Count);
        Assert.StartsWith("2 receipt and 1 issue rows carry a time of day", warnings[0]);
        Assert.StartsWith("1 receipt rows have no delivery", warnings[1]);
    }

    [Fact]
    public void AWarehouseIsVisibleToAKeyGrantedOneOfItsUnitsOrWhenNoUnitUsesIt()
    {
        Assert.True(Rules.WarehouseVisible(NoBranches, new[] { "DMs" }));
        Assert.True(Rules.WarehouseVisible(new[] { "IT" }, new[] { "DMs", "IT" }));
        Assert.False(Rules.WarehouseVisible(new[] { "IT" }, new[] { "DMs" }));

        // No unit uses it: it belongs to no branch, so a limited key reads it (as #126's document reads).
        Assert.True(Rules.WarehouseVisible(new[] { "IT" }, Array.Empty<string?>()));

        // A unit without a symbol matches no granted branch (fail closed).
        Assert.False(Rules.WarehouseVisible(new[] { "IT" }, new string?[] { null, "" }));
        Assert.Equal("Warehouse 'MG': not found, or not in a branch this API key was granted.", Rules.WarehouseNotAccessible("MG"));
    }

    [Fact]
    public void TheBreakdownNeedsAKnownGroupByAndAFromInsideTheRange()
    {
        Assert.Equal(new[] { "groupBy must be documentSymbol", "from must be a day as yyyy-MM-dd" },
            Rules.CheckRequest("2025-12-31", null, null, 1, 10, false, "2025-13-01", "type", out _));
        Assert.Equal("from must not be after date",
            Assert.Single(Rules.CheckRequest("2025-12-31", null, null, 1, 10, false, "2026-01-01", "documentSymbol", out _)));
        Assert.Equal("from bounds the breakdown only; it needs groupBy=documentSymbol",
            Assert.Single(Rules.CheckRequest("2025-12-31", null, null, 1, 10, false, "2025-01-01", null, out _)));

        Assert.Empty(Rules.CheckRequest("2025-12-31", null, null, 1, 10, false, " 2025-01-01 ", "DocumentSymbol", out var request));
        Assert.Equal((new DateTime(2025, 1, 1), true), (request!.From, request.ByDocumentSymbol));
        Assert.Empty(Rules.CheckRequest("2025-12-31", null, null, 1, 10, false, null, "documentSymbol", out request));
        Assert.Equal(((DateTime?)null, true), (request!.From, request.ByDocumentSymbol));
    }

    /// <summary>Points a single reference Nexo fills itself (the far end of a key) when it is still empty.</summary>
    private static void Point(object entity, string property, object target)
    {
        var info = entity.GetType().GetProperty(property)!;
        if (info.GetValue(entity) == null)
        {
            info.GetSetMethod(nonPublic: true)!.Invoke(entity, new[] { target });
        }
    }

    private static PozycjaDokumentu LineOf(string symbol, int id)
    {
        var document = Document(id, symbol, $"{symbol} MG/2025/12/{id}", new StatusDokumentu { Id = 1, Nazwa = "Zwykły" });
        var line = new PozycjaDokumentu { Id = 9000 + id };
        Link(document.Pozycje, line);
        Point(line, nameof(PozycjaDokumentu.Dokument), document);
        return line;
    }

    private static void Receives(PozycjaDokumentu line, Przyjecie delivery)
    {
        line.Przyjecie = delivery;
        Point(delivery, nameof(Przyjecie.PozycjaDokumentu), line);
    }

    private static void Issues(PozycjaDokumentu line, Rozchod issue)
    {
        line.Wydanie = issue.Wydanie;
        Point(issue.Wydanie, nameof(Wydanie.PozycjaDokumentu), line);
    }

    [Fact]
    public void MovementsAreBrokenDownByTheDocumentLineThatHoldsThem()
    {
        var shirt = Product(501, "A");
        var bought = Delivery(10m, 100m);
        Receives(LineOf("PZ", 1), bought);
        var receipt = Receipt(shirt, Day.AddDays(-10), 10m, bought);
        var elsewhere = Receipt(shirt, Day.AddDays(-12), 4m, bought, Mg2);
        var movedOutOfMg2 = Taken(elsewhere, Day.AddDays(-3), 4m);
        Issues(LineOf("MMW", 6), movedOutOfMg2);
        var movedIn = Receipt(shirt, Day.AddDays(-3), 4m, null);
        movedIn.Partia = elsewhere.Partia;
        movedIn.RozchodZrodlowy = movedOutOfMg2;
        movedIn.Zwrot = new Zwrot { Id = ++_nextId, Ilosc = 4m };
        var transferLine = LineOf("MMP", 2);
        Link(transferLine.Zwroty, movedIn.Zwrot);
        Point(movedIn.Zwrot, nameof(Zwrot.PozycjaDokumentu), transferLine);
        var sold = Taken(receipt, Day.AddDays(-4), 3m);
        Issues(LineOf("WZ", 3), sold);
        var movedOut = Taken(receipt, Day.AddDays(-6), 2m);
        Issues(LineOf("MMW", 4), movedOut);
        var returned = Receipt(shirt, Day.AddDays(-2), 1m, bought);
        returned.Zwrot = new Zwrot { Id = ++_nextId, Ilosc = 1m };
        returned.RozchodZrodlowy = sold;
        var correctionLine = LineOf("KWZ", 5);
        Link(correctionLine.Zwroty, returned.Zwrot);
        Point(returned.Zwrot, nameof(Zwrot.PozycjaDokumentu), correctionLine);
        var bare = Receipt(shirt, Day.AddDays(-1), 5m, null);
        var fromAnIssue = Receipt(shirt, Day.AddDays(-1), 2m, null);
        fromAnIssue.Partia = receipt.Partia;
        fromAnIssue.RozchodZrodlowy = movedOut;
        var unlinked = Taken(receipt, Day.AddDays(-1), 1m);
        Taken(receipt, Day.AddDays(-1), 2m, "reservation");
        var receipts = new[] { receipt, movedIn, returned, bare, fromAnIssue }.AsQueryable();
        var issues = new[] { receipt, movedIn, returned, bare, fromAnIssue }.SelectMany(p => p.Rozchody).AsQueryable();
        var from = Day.AddDays(-5);

        var received = StockHistory.ReceiptsByDocumentSymbol(receipts, Mg.Id, from, Before, null)
            .AsEnumerable().Select(r => (r.DocumentSymbol, r.Quantity, r.Rows)).OrderBy(r => r.DocumentSymbol ?? "~", StringComparer.Ordinal).ToList();
        var issued = StockHistory.IssuesByDocumentSymbol(issues, Mg.Id, from, Before, null)
            .AsEnumerable().Select(r => (r.DocumentSymbol, r.Quantity, r.Rows)).OrderBy(r => r.DocumentSymbol ?? "~", StringComparer.Ordinal).ToList();

        // A return goes to its own line (KWZ) and a transfer in to its MMP, not to their lot's delivery (PZ); a receipt
        // made from an issue without a Zwrot, or one or an issue no line holds: null.
        Assert.Equal(new (string?, decimal, int)[] { ("KWZ", 1m, 1), ("MMP", 4m, 1), (null, 7m, 2) }, received);
        Assert.Equal(new (string?, decimal, int)[] { ("WZ", 3m, 1), (null, 1m, 1) }, issued);
        Assert.Equal(new string?[] { "MMP", "PZ", "KWZ", null }.OrderBy(s => s ?? "~", StringComparer.Ordinal),
            StockHistory.ReceiptsByDocumentSymbol(receipts, Mg.Id, null, Before, null).AsEnumerable().Select(r => r.DocumentSymbol).OrderBy(s => s ?? "~", StringComparer.Ordinal));
        Assert.Equal(new string?[] { "MMW", "WZ", null }.OrderBy(s => s ?? "~", StringComparer.Ordinal),
            StockHistory.IssuesByDocumentSymbol(issues, Mg.Id, null, Before, null).AsEnumerable().Select(r => r.DocumentSymbol).OrderBy(s => s ?? "~", StringComparer.Ordinal));
        Assert.Empty(StockHistory.IssuesByDocumentSymbol(issues, Mg.Id, null, Before, "B"));
        Assert.Empty(StockHistory.ReceiptsByDocumentSymbol(receipts, Mg.Id, null, Before, "B"));

        // The period sums, counted without the documents, agree with the breakdown.
        var row = Assert.Single(Movements(new[] { receipt, movedIn, returned, bare, fromAnIssue }));
        var period = Assert.Single(StockHistory.PeriodMovementsByProduct(receipts, Mg.Id, from, Before, null));
        Assert.Equal((501, 12m, 4m, 22m, 6m), (period.ProductId, period.ReceivedQuantity, period.IssuedQuantity, row.ReceivedQuantity, row.IssuedQuantity));
        Assert.Empty(StockHistory.PeriodMovementsByProduct(receipts, Mg.Id, from, Before, "B"));
        var all = Assert.Single(StockHistory.PeriodMovementsByProduct(receipts, Mg.Id, DateTime.MinValue, Before, null));
        Assert.Equal((row.ReceivedQuantity, row.IssuedQuantity), (all.ReceivedQuantity, all.IssuedQuantity));

        var products = new[]
        {
            new Rules.ProductMovements(501, "A", "Card A", "szt.", row.ReceivedQuantity, 0m, row.IssuedQuantity, 0m, 5, 4,
                PeriodReceivedQuantity: period.ReceivedQuantity, PeriodIssuedQuantity: period.IssuedQuantity),
        };
        var breakdown = received.Select(r => new Rules.DocumentMovements(501, r.DocumentSymbol, r.Quantity, 0m, r.Rows, 0))
            .Concat(issued.Select(r => new Rules.DocumentMovements(501, r.DocumentSymbol, 0m, r.Quantity, 0, r.Rows)))
            .ToList();
        var dto = Rules.Build(FirstPage with { From = from, ByDocumentSymbol = true }, "MG", null, products, null, Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch, breakdown);

        var item = Assert.Single(dto.Items);
        Assert.Equal(("documentSymbol", "2025-12-26"), (dto.GroupBy, dto.BreakdownFrom));
        Assert.Equal(new[] { ("KWZ", 1m, 0m), ("MMP", 4m, 0m), ("WZ", 0m, 3m), ("unknown", 7m, 1m) },
            item.ByDocumentSymbol!.Select(s => (s.DocumentSymbol, s.ReceivedQuantity, s.IssuedQuantity)));
        Assert.Equal((true, 12m, 4m), (item.BreakdownAddsUp, item.PeriodReceivedQuantity, item.PeriodIssuedQuantity));
        Assert.Equal((true, 0, 12m), (dto.Totals.BreakdownAddsUp, dto.Totals.ProductsWithUnreliableBreakdown, dto.Totals.PeriodReceivedQuantity));
        Assert.Empty(dto.Totals.UnreliableByDocumentSymbol!);
        Assert.Equal("2 receipt and 1 issue rows of the period have no document the bridge can attribute (documentSymbol unknown).", Assert.Single(dto.Warnings));
    }

    [Fact]
    public void ABreakdownThatDoesNotAddUpIsFlaggedAndNamed()
    {
        var products = new[]
        {
            new Rules.ProductMovements(1, "A", null, null, 10m, 0m, 2m, 0m, 1, 1, PeriodReceivedQuantity: 10m, PeriodIssuedQuantity: 2m),
            new Rules.ProductMovements(2, "B", null, null, 7m, 0m, 0m, 0m, 1, 0, PeriodReceivedQuantity: 7m, PeriodIssuedQuantity: 0m),
        };

        // Product A's delivery came back with two lines (PZ and FZ): its receipt counts twice in the breakdown.
        var breakdown = new[]
        {
            new Rules.DocumentMovements(1, "PZ", 10m, 0m, 1, 0),
            new Rules.DocumentMovements(1, "FZ", 10m, 0m, 1, 0),
            new Rules.DocumentMovements(1, "WZ", 0m, 2m, 0, 1),
            new Rules.DocumentMovements(2, "PZ", 7m, 0m, 1, 0),
            new Rules.DocumentMovements(3, "PZ", 99m, 0m, 1, 0),
        };
        var dto = Rules.Build(FirstPage with { ByDocumentSymbol = true }, "MG", null, products, null, Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch, breakdown);

        Assert.Equal(new bool?[] { false, true }, dto.Items.Select(i => i.BreakdownAddsUp));
        Assert.Null(dto.BreakdownFrom);
        Assert.Equal((false, 1), (dto.Totals.BreakdownAddsUp, dto.Totals.ProductsWithUnreliableBreakdown));
        Assert.Equal(new[] { ("PZ", 7m, 0m) }, dto.Totals.ByDocumentSymbol!.Select(s => (s.DocumentSymbol, s.ReceivedQuantity, s.IssuedQuantity)));
        Assert.Equal(new[] { ("FZ", 10m, 0m), ("PZ", 10m, 0m), ("WZ", 0m, 2m) },
            dto.Totals.UnreliableByDocumentSymbol!.Select(s => (s.DocumentSymbol, s.ReceivedQuantity, s.IssuedQuantity)));
        Assert.Equal((17m, 2m), (dto.Totals.PeriodReceivedQuantity!.Value, dto.Totals.PeriodIssuedQuantity!.Value));
        Assert.StartsWith("1 products have a breakdown by document that does not add up", Assert.Single(dto.Warnings));
        Assert.EndsWith("(totals.unreliableByDocumentSymbol): A.", dto.Warnings[0]);

        var plain = Rules.Build(FirstPage, "MG", null, products, null, Array.Empty<Rules.CancelledMovement>(), NoBranches, DateTimeOffset.UnixEpoch, breakdown);
        Assert.Null(plain.GroupBy);
        Assert.All(plain.Items, i => Assert.Null(i.ByDocumentSymbol));
        Assert.Null(plain.Totals.ByDocumentSymbol);
        Assert.Null(plain.Totals.BreakdownAddsUp);
        Assert.Null(plain.Totals.UnreliableByDocumentSymbol);
    }

    [Fact]
    public void TheReaderOnlyReads()
    {
        // Read only by construction: no business object is opened, nothing is saved, nothing is late-bound (comments aside).
        foreach (var file in new[]
                 {
                     Path.Combine("Helpers", "StockHistory.cs"),
                     Path.Combine("Controllers", "InventoryStockHistoryController.cs"),
                 })
        {
            var code = string.Join("\n", File.ReadAllLines(Path.Combine(SourceRoot(), file))
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            foreach (var forbidden in new[] { "dynamic", "DynamicPropertyHelper", "Zapisz", "Usun", "Dodaj", "Znajdz", "SaveChanges", ".Add(", ".Remove(", "GetManager", "SqlCommand", "ExecuteSql" })
            {
                Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"{file} mentions {forbidden}");
            }
        }
    }

    private static string SourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj")))
            {
                return Path.Combine(current.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
