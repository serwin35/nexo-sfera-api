using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NexoSferaApi.Controllers;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// Stock, reserved and free quantity from the four independent counters of <c>StanMagazynowy</c>, and the five stock
/// endpoints that report them. DMSUDKP00106: 6 on the shelf, 2 reserved by quantity; the bridge used to say 8 and 6.
/// </summary>
public sealed class StockFiguresTests
{
    [Theory]
    [InlineData(6, 2, 0, 0, 2, 4)] // DMSUDKP00106
    [InlineData(10, 0, 0, 3, 3, 7)] // a document being issued
    [InlineData(10, 0, 4, 0, 4, 6)] // a reservation of deliveries
    [InlineData(20, 2, 4, 3, 9, 11)]
    [InlineData(5, 0, 0, 0, 0, 5)]
    [InlineData(0, 0, 0, 0, 0, 0)]
    [InlineData(1, 2, 0, 0, 2, -1)] // more reserved than there is stays visible
    public void EveryCounterThatHoldsGoodsBackIsTakenOffThePhysicalStockOnce(
        int physical, int byQuantity, int forDeliveries, int allocated, int reserved, int available)
    {
        var figures = new StockFigures(physical, byQuantity, forDeliveries, allocated);

        Assert.Equal((reserved, available), (figures.Reserved, figures.Available));
        Assert.Equal(figures.Physical, figures.Reserved + figures.Available);
    }

    [Fact]
    public void EachCounterIsReadFromItsOwnColumn()
    {
        Assert.Equal(new StockFigures(20m, 2m, 4m, 3m), StockFigures.Read(new Row(1, 20m, 2m, 4m, 3m)));
    }

    [Fact]
    public async Task WarehouseStockGivesThePhysicalStockAndWhatHoldsItBack()
    {
        var controller = new WarehousesController(
            Sfera(new Product(7, "DMSUDKP00106", new Row(1, 6m, 2m, 0m, 0m))), NullLogger<WarehousesController>.Instance);

        var row = Json(await controller.GetStock("DMSUDKP00106")).GetProperty("data")[0];

        AssertFigures(row, "quantity", "reserved", "available", 6m, 2m, 0m, 0m, 2m, 4m);
    }

    /// <summary>WolfFire reads <c>quantity</c> and <c>allocated</c> of every row (COD-5411): zeros are written, not left out.</summary>
    [Fact]
    public async Task AProductWithoutReservationsStillCarriesEveryField()
    {
        var controller = new WarehousesController(
            Sfera(new Product(7, "FREE", new Row(1, 5m, 0m, 0m, 0m), new Row(2, 0m, 0m, 0m, 0m))),
            NullLogger<WarehousesController>.Instance);

        var rows = Json(await controller.GetStock("FREE")).GetProperty("data");

        AssertFigures(rows[0], "quantity", "reserved", "available", 5m, 0m, 0m, 0m, 0m, 5m);
        AssertFigures(rows[1], "quantity", "reserved", "available", 0m, 0m, 0m, 0m, 0m, 0m);
    }

    [Fact]
    public async Task InventoryStockGivesTheSameFiguresForTheListAndForOneProduct()
    {
        var controller = Inventory(new Product(7, "DMSUDKP00106", new Row(1, 6m, 2m, 0m, 0m)));

        var listed = Json((await controller.GetStockLevels(null, null, null, null)).Result).GetProperty("data")[0];
        var single = Json((await controller.GetProductStock(7, null)).Result).GetProperty("data")[0];

        foreach (var row in new[] { listed, single })
        {
            AssertFigures(row, "stockQuantity", "reservedQuantity", "availableQuantity", 6m, 2m, 0m, 0m, 2m, 4m);
        }
    }

    [Fact]
    public async Task InventoryStockReportsDeliveryReservationsAndAllocations()
    {
        var controller = Inventory(new Product(7, "MIXED", new Row(1, 20m, 2m, 4m, 3m)));

        var listed = Json((await controller.GetStockLevels(null, null, null, null)).Result).GetProperty("data")[0];
        var single = Json((await controller.GetProductStock(7, null)).Result).GetProperty("data")[0];

        foreach (var row in new[] { listed, single })
        {
            AssertFigures(row, "stockQuantity", "reservedQuantity", "availableQuantity", 20m, 2m, 4m, 3m, 9m, 11m);
        }
    }

    [Fact]
    public async Task LowStockIsStillMeasuredOnThePhysicalStock()
    {
        var controller = Inventory(
            new Product(1, "ENOUGH", new Row(1, 5m, 3m, 0m, 0m)) { StanMinimalny = 5m },
            new Product(2, "LOW", new Row(1, 4m, 3m, 0m, 0m)) { StanMinimalny = 5m });

        var rows = Json((await controller.GetStockLevels(null, null, null, lowStock: true)).Result).GetProperty("data");

        Assert.Equal("LOW", Assert.Single(rows.EnumerateArray()).GetProperty("productSymbol").GetString());
    }

    [Fact]
    public async Task TheSummaryAddsTheFiguresUp()
    {
        var controller = Inventory(
            new Product(1, "RESERVED", new Row(1, 3m, 2m, 0m, 0m)),
            new Product(2, "TWO-WAREHOUSES", new Row(1, 6m, 2m, 0m, 0m), new Row(2, 10m, 0m, 4m, 3m)));

        var summary = Json((await controller.GetInventorySummary(null)).Result).GetProperty("data");

        Assert.Equal(
            (19m, 11m, 8m),
            (Number(summary, "totalStockQuantity"), Number(summary, "totalReservedQuantity"), Number(summary, "totalAvailableQuantity")));
    }

    [Fact]
    public async Task TheSummaryStillCountsProductsOnThePhysicalStock()
    {
        var controller = Inventory(
            new Product(1, "ALL-RESERVED", new Row(1, 2m, 2m, 0m, 0m)) { StanMinimalny = 2m },
            new Product(2, "LOW", new Row(1, 1m, 0m, 0m, 0m)) { StanMinimalny = 2m },
            new Product(3, "EMPTY", new Row(1, 0m, 0m, 0m, 0m)));

        var summary = Json((await controller.GetInventorySummary(null)).Result).GetProperty("data");

        Assert.Equal(
            (2m, 1m, 1m),
            (Number(summary, "productsInStock"), Number(summary, "productsOutOfStock"), Number(summary, "productsLowStock")));
    }

    [Fact]
    public async Task TheValuationCountsThePhysicalStockOnce()
    {
        var controller = Inventory(new Product(1, "RESERVED", new Row(1, 6m, 2m, 1m, 1m)) { OstatniaCenaZakupuNetto = 10m });

        var valuation = Json((await controller.GetInventoryValuation(null)).Result).GetProperty("data");

        Assert.Equal(60m, Number(valuation, "totalValue"));
    }

    [Fact]
    public void NoOtherCodeReadsTheStockCounters()
    {
        var source = SourceRoot();
        var files = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(file => (Path: Path.GetRelativePath(source, file).Replace('\\', '/'), Lines: File.ReadAllLines(file)))
            .Where(file => !file.Path.StartsWith("obj/", StringComparison.Ordinal) && !file.Path.StartsWith("bin/", StringComparison.Ordinal))
            .ToList();
        var offenders = files.SelectMany(file => CounterReads(file.Path, file.Lines)).ToList();
        Assert.True(offenders.Count == 0, "Take the figures from StockFigures.Read:\n" + string.Join("\n", offenders));

        // Every exception still exists, so the scan has seen the sources and the list has no dead entry.
        Assert.All(OtherReads, read => Assert.Contains(
            files.Single(file => file.Path == read.Path).Lines, line => line.Contains(read.Code, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("Quantity = DynamicPropertyHelper.GetDecimal(stan, \"IloscDostepna\") +", true)]
    [InlineData("    DynamicPropertyHelper.GetDecimal(stan, \"IloscZarezerwowanaIlosciowo\") +", true)]
    [InlineData("    DynamicPropertyHelper.GetDecimal(stan, \"IloscZadysponowana\"),", true)]
    [InlineData("var stock = row.IloscDostepna + row.IloscZarezerwowanaDostawowo;", true)]
    [InlineData("/// <c>IloscZarezerwowanaIlosciowo</c> in a comment", false)]
    [InlineData("magazynier.IloscDostepna(at, asortyment, magazyn);", false)] // the SDK's own calculation, no counter
    [InlineData("IloscDostepnaToday = _stockHelper.GetAvailableStock(asortyment, warehouseSymbol),", false)]
    public void TheGuardSeesTheOldFormula(string line, bool caught)
    {
        Assert.Equal(caught, CounterReads("Controllers/WarehousesController.cs", [line]).Any());
        Assert.Equal(caught, CounterReads("Helpers/ReservationReader.cs", [line]).Any());
    }

    /// <summary>A read of a <c>StanMagazynowy</c> counter, by name or typed.</summary>
    private static readonly Regex Counter = new(
        @"\b(IloscZarezerwowanaIlosciowo|IloscZarezerwowanaDostawowo|IloscZadysponowana)\b|""IloscDostepna""|\.IloscDostepna\b(?!\()");

    /// <summary>The code that may read a counter: the rule, and reads that give no stock figure.</summary>
    private static readonly (string Path, string Code)[] OtherReads =
    [
        ("Helpers/StockFigures.cs", "nameof(StanMagazynowy."),
        // Nexo's own rule for a back-dated issue: quantity reservations against IloscWolna.
        ("Helpers/QuantityReservationBypass.cs", ".Select(s => (decimal?)s.IloscZarezerwowanaIlosciowo)"),
        // The checksum of the listed reservations.
        ("Helpers/ReservationReader.cs", "s.IloscZarezerwowanaIlosciowo != 0m || s.IloscZarezerwowanaDostawowo != 0m"),
        ("Helpers/ReservationReader.cs", "ByQuantity = g.Sum(s => s.IloscZarezerwowanaIlosciowo)"),
        ("Helpers/ReservationReader.cs", "ByDelivery = g.Sum(s => s.IloscZarezerwowanaDostawowo)"),
        // The stock check before a save: physical stock, Nexo enforces the reservations.
        ("Helpers/StockValidationHelper.cs", "totalAvailable += DynamicPropertyHelper.GetDecimal(stan, \"IloscDostepna\")"),
        // A missing component of an assembly order has its own IloscZadysponowana.
        ("Controllers/AssemblyController.cs", "DynamicPropertyHelper.GetDecimal(brak, \"IloscZadysponowana\")"),
    ];

    private static IEnumerable<string> CounterReads(string path, IEnumerable<string> lines) =>
        lines
            .Select((line, index) => (Text: line.Trim(), Number: index + 1))
            .Where(line => !line.Text.StartsWith("//", StringComparison.Ordinal) && Counter.IsMatch(line.Text))
            .Where(line => !OtherReads.Any(read => read.Path == path && line.Text.Contains(read.Code, StringComparison.Ordinal)))
            .Select(line => $"{path}:{line.Number}: {line.Text}");

    private static void AssertFigures(
        JsonElement row, string stockField, string reservedField, string availableField,
        decimal physical, decimal byQuantity, decimal forDeliveries, decimal allocated, decimal reserved, decimal available)
    {
        Assert.Equal((physical, reserved, available), (Number(row, stockField), Number(row, reservedField), Number(row, availableField)));
        Assert.Equal(
            (byQuantity, forDeliveries, allocated),
            (Number(row, "reservedByQuantity"), Number(row, "reservedForDeliveries"), Number(row, "allocated")));
    }

    private static decimal Number(JsonElement element, string field) => element.GetProperty(field).GetDecimal();

    /// <summary>The 200 body as ASP.NET writes it (Program.cs keeps the default JSON options).</summary>
    private static JsonElement Json(IActionResult? result) =>
        JsonSerializer.SerializeToElement(
            Assert.IsType<OkObjectResult>(result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static InventoryController Inventory(params Product[] products)
    {
        var sfera = Sfera(products);
        return new InventoryController(
            sfera, NullLogger<InventoryController>.Instance,
            new StockValidationHelper(sfera, NullLogger<StockValidationHelper>.Instance))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private static ISferaService Sfera(params Product[] products)
    {
        var service = DispatchProxy.Create<ISferaService, StockSferaProxy>();
        ((StockSferaProxy)(object)service).Products = products;
        return service;
    }

    private static string SourceRoot()
    {
        // NEXO_SOURCE_ROOT lets the guard run from a build outside the repository layout.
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

        throw new DirectoryNotFoundException("Could not find the NexoSferaApi source directory.");
    }

    // Stand-ins for the SDK objects, public because the controllers bind to them with `dynamic`.

    public sealed record Warehouse(int Id, string Symbol, string Nazwa);

    /// <summary>A <c>StanMagazynowy</c> row; the counters are given in the order of <see cref="StockFigures"/>.</summary>
    public sealed record Row(
        int Magazyn_Id, decimal IloscDostepna, decimal IloscZarezerwowanaIlosciowo, decimal IloscZarezerwowanaDostawowo,
        decimal IloscZadysponowana)
    {
        public Warehouse Magazyn => StockSferaProxy.Warehouses.Single(w => w.Id == Magazyn_Id);
    }

    public sealed record Kind(bool StanyMagazynowe);

    public sealed class Product(int id, string symbol, params Row[] rows)
    {
        public int Id => id;
        public string Symbol => symbol;
        public string Nazwa => symbol;
        public Kind Rodzaj { get; } = new(true);
        public Row[] StanyMagazynowe => rows;
        public decimal? StanMinimalny { get; init; }
        public decimal? OstatniaCenaZakupuNetto { get; init; }
    }

    public sealed record Found(Product Dane);

    public sealed class Set(object[] items)
    {
        public object[] Wszystkie() => items;
    }

    public sealed class Manager(params object[] items)
    {
        public Set Dane { get; } = new(items);

        public Found? Znajdz(string symbol) =>
            items.OfType<Product>().Where(p => p.Symbol == symbol).Select(p => new Found(p)).FirstOrDefault();
    }

    /// <summary>Runs the operation in place and hands out the two managers the stock endpoints use.</summary>
    public class StockSferaProxy : DispatchProxy
    {
        public static readonly Warehouse[] Warehouses = [new(1, "MG", "Magazyn główny"), new(2, "INT", "Internet")];

        public Product[] Products { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(ISferaService.ExecuteWithLockAsync) => typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(targetMethod.GetGenericArguments())
                .Invoke(null, [((Delegate)args![0]!).DynamicInvoke()]),
            nameof(ISferaService.GetTenantState) => ((Delegate)args![1]!).DynamicInvoke(),
            nameof(ISferaService.GetManager) => (string)args![0]! switch
            {
                "Asortymenty" => new Manager(Products),
                "Magazyny" => new Manager(Warehouses),
                _ => null,
            },
            _ => null, // GetSfera: no barcodes, which the stock rows do without
        };
    }
}
