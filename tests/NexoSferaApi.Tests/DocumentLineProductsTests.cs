using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Card = NexoSferaApi.Helpers.DocumentLineProducts.Card;

namespace NexoSferaApi.Tests;

/// <summary>
/// The lines of <c>POST /api/documents/purchase-invoice</c> (FZ) and <c>POST /api/documents/customer-order</c> (ZK)
/// without the SDK (<see cref="DocumentLineProducts"/>): a line that cannot be written refuses the request, it is never
/// skipped.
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
