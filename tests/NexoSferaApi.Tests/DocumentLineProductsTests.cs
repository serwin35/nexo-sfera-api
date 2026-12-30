using InsERT.Moria.ModelDanych;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Card = NexoSferaApi.Helpers.DocumentLineProducts.Card;

namespace NexoSferaApi.Tests;

/// <summary>
/// The lines and the warehouse of the endpoints that create a document, without the SDK
/// (<see cref="DocumentLineProducts"/>, <see cref="CustomerOrderCreator.FindWarehouse"/>): a line that cannot be written and
/// an unknown warehouse refuse the request, they are never skipped or replaced.
/// </summary>
public sealed class DocumentLineProductsTests
{
    private const string Endpoint = "POST /api/documents/purchase-invoice";

    private static CreateDocumentItemRequest Line(int? id = null, string? symbol = null) =>
        new() { ProductId = id, ProductSymbol = symbol, Quantity = 1m, PriceNet = 10m };

    [Fact]
    public void LinesWithAProductAndOnePriceAreValid()
    {
        Assert.Empty(DocumentLineProducts.CheckRequest(new[] { Line(id: 5), Line(symbol: "KURTKA-01") }, Endpoint));
        Assert.Empty(DocumentLineProducts.CheckRequest(null, Endpoint));
    }

    [Fact]
    public void ALineWithOnlyAnEanIsRefused()
    {
        var item = new CreateDocumentItemRequest { ProductEan = "5901234123457", Quantity = 1m };

        Assert.Equal(new[] { $"items[0]: productId or productSymbol is required (productEan is not looked up by {Endpoint})." },
            DocumentLineProducts.CheckRequest(new[] { item }, Endpoint));
    }

    [Fact]
    public void BothPricesAreRefused()
    {
        var item = Line(id: 5);
        item.PriceGross = 12.30m;

        Assert.Equal(new[] { "items[0]: send priceNet or priceGross, not both." }, DocumentLineProducts.CheckRequest(new[] { item }, Endpoint));
    }

    [Fact]
    public void FieldsTheEndpointNeverAppliedAreRefused()
    {
        var item = Line(id: 5);
        item.DiscountPercent = 10m;
        item.VatRate = "8";
        item.Name = "Kurtka";
        item.Description = "opis";
        item.WarehouseSymbol = "MAG2";

        var errors = DocumentLineProducts.CheckRequest(new[] { Line(id: 4), item }, Endpoint);

        Assert.Equal(new[]
        {
            $"items[1].discountPercent: not applied by {Endpoint}; send the price after the discount.",
            $"items[1].vatRate: not applied by {Endpoint} (the card's VAT rate is used).",
            $"items[1].name: not applied by {Endpoint} (the card's name is used).",
            $"items[1].description: not applied by {Endpoint}.",
            $"items[1].warehouseSymbol: not applied by {Endpoint} (lines take the document's warehouse).",
        }, errors);
    }

    [Fact]
    public void AZeroDiscountChangesNothingAndPasses()
    {
        var item = Line(id: 5);
        item.DiscountPercent = 0m;

        Assert.Empty(DocumentLineProducts.CheckRequest(new[] { item }, Endpoint));
    }

    [Fact]
    public void OnlyTheFieldsTheEndpointWritesAreAccepted()
    {
        var item = Line(id: 5);
        item.PriceGross = 12.30m;
        item.DiscountPercent = 10m;
        item.VatRate = "8";
        item.WarehouseSymbol = "MAG2";

        Assert.Empty(DocumentLineProducts.CheckRequest(new[] { item }, Endpoint,
            new DocumentLineProducts.Applied(VatRate: true, Warehouse: true, GrossOfBothPrices: true, Discount: true)));
        Assert.Equal(new[] { "items[0]: send priceNet or priceGross, not both." }, DocumentLineProducts.CheckRequest(new[] { item }, Endpoint,
            new DocumentLineProducts.Applied(VatRate: true, Warehouse: true, Discount: true)));
    }

    [Fact]
    public void FiguresTheModelsOfOffersAndMcpToolsDoNotCheckAreRefused()
    {
        var item = new CreateDocumentItemRequest { ProductId = 0, Quantity = 0m, PriceNet = -1m, DiscountPercent = 100.01m };

        Assert.Equal(new[]
        {
            "items[0].productId: must be greater than 0.",
            "items[0].quantity: must be greater than 0.",
            "items[0]: a price must not be negative.",
            "items[0].discountPercent: must be between 0 and 100.",
        }, DocumentLineProducts.CheckRequest(new[] { item }, Endpoint, new DocumentLineProducts.Applied(Discount: true)));
    }

    [Fact]
    public void AnEarlierErrorRefusesADocumentWithoutLinesToo()
    {
        // Without lines nothing is read from Nexo, so no SDK handle is needed. By reflection: this project does not
        // reference the assembly of its type.
        var resolve = typeof(DocumentLineProducts).GetMethod(nameof(DocumentLineProducts.Resolve))!;
        object? Lines(params string[] errors) => resolve.Invoke(null, new object?[] { null, null, errors.ToList(), false });

        Assert.Empty(Assert.IsType<List<DocumentLineProducts.Line>>(Lines()));
        Assert.Null(Lines("warehouseSymbol: warehouse MAG9 not found."));
    }

    [Fact]
    public void AWarehouseIsTakenByItsSymbolAndAnUnknownOneIsRefused()
    {
        var warehouses = new[] { new Magazyn { Id = 1, Symbol = "MG" }, new Magazyn { Id = 2, Symbol = "MAG2" } }.AsQueryable();
        var errors = new List<string>();

        Assert.Equal(2, CustomerOrderCreator.FindWarehouse(warehouses, " MAG2 ", errors, "warehouseSymbol")?.Id);
        Assert.Empty(errors);

        Assert.Null(CustomerOrderCreator.FindWarehouse(warehouses, "MAG9", errors, "warehouseSymbol"));
        Assert.Null(CustomerOrderCreator.FindWarehouse(warehouses, "MAG8", errors, "items[3].warehouseSymbol"));
        Assert.Equal(new[]
        {
            "warehouseSymbol: warehouse MAG9 not found.",
            "items[3].warehouseSymbol: warehouse MAG8 not found.",
        }, errors);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NoWarehouseKeepsTheDefault(string? symbol)
    {
        var errors = new List<string>();

        Assert.Null(CustomerOrderCreator.FindWarehouse(new[] { new Magazyn { Id = 1, Symbol = "MG" } }.AsQueryable(), symbol, errors, "warehouseSymbol"));
        Assert.Empty(errors);
    }

    [Fact]
    public void EveryLineIsMatchedToItsCard()
    {
        var errors = new List<string>();
        var matched = DocumentLineProducts.Match(
            new[] { Line(id: 5), Line(symbol: " KURTKA-01 "), Line(id: 6, symbol: "SPODNIE") },
            new[] { new Card(5, "BUTY"), new Card(6, "SPODNIE") },
            new[] { new Card(8, "KURTKA-01") },
            errors);

        Assert.Empty(errors);
        Assert.Equal(new Dictionary<int, int> { [0] = 5, [1] = 8, [2] = 6 }, matched);
    }

    [Fact]
    public void AProductThatIsNotFoundRefusesTheRequestWithItsLine()
    {
        var errors = new List<string>();
        var matched = DocumentLineProducts.Match(
            new[] { Line(id: 5), Line(id: 404), Line(symbol: "BRAK") },
            new[] { new Card(5, "BUTY") },
            Array.Empty<Card>(),
            errors);

        Assert.Equal(new[]
        {
            "items[1].productId: product 404 not found.",
            "items[2].productSymbol: product BRAK not found (the symbol is compared exactly, letter case included).",
        }, errors);
        Assert.Equal(new[] { 0 }, matched.Keys);
    }

    [Fact]
    public void ASymbolIsComparedWithItsLetterCase()
    {
        var errors = new List<string>();
        DocumentLineProducts.Match(new[] { Line(symbol: "kurtka-01") }, Array.Empty<Card>(), new[] { new Card(8, "KURTKA-01") }, errors);

        Assert.StartsWith("items[0].productSymbol: product kurtka-01 not found", Assert.Single(errors));
    }

    [Fact]
    public void ASymbolOfSeveralCardsIsRefused()
    {
        var errors = new List<string>();
        DocumentLineProducts.Match(new[] { Line(symbol: "KURTKA") }, Array.Empty<Card>(),
            new[] { new Card(8, "KURTKA"), new Card(9, "KURTKA") }, errors);

        Assert.Equal(new[] { "items[0].productSymbol: KURTKA belongs to several products (8, 9)." }, errors);
    }

    [Fact]
    public void AnIdWhoseCardHasAnotherSymbolIsRefused()
    {
        var errors = new List<string>();
        DocumentLineProducts.Match(new[] { Line(id: 5, symbol: "KURTKA") }, new[] { new Card(5, "BUTY") }, Array.Empty<Card>(), errors);

        Assert.Equal(new[] { "items[0]: productId 5 is product BUTY, not productSymbol KURTKA." }, errors);
    }

    [Fact]
    public void AnIdWithItsSymbolInAnotherLetterCaseIsTheSameCard()
    {
        // The database collation ignores letter case: kurtka-01 names the card KURTKA-01.
        var errors = new List<string>();
        var matched = DocumentLineProducts.Match(new[] { Line(id: 8, symbol: "kurtka-01") }, new[] { new Card(8, "KURTKA-01") },
            Array.Empty<Card>(), errors);

        Assert.Empty(errors);
        Assert.Equal(8, matched[0]);
    }
}
