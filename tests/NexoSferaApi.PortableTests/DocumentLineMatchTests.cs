using System.Text.RegularExpressions;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Card = NexoSferaApi.Helpers.DocumentLineProducts.Card;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// The letter case of a line's <c>productSymbol</c> (<see cref="DocumentLineProducts.Match"/>): the sales invoice takes
/// the one card that differs only in it, as it did before the lines were matched up front; every other endpoint compares
/// exactly. The rest of the matching is in <c>NexoSferaApi.Tests/DocumentLineProductsTests</c>.
/// </summary>
public sealed class DocumentLineMatchTests
{
    [Fact]
    public void AnotherLetterCaseTakesTheOnlyCardWithThatSymbol()
    {
        var (matched, errors) = Match("kurtka-01", anyLetterCase: true, new Card(8, "KURTKA-01"));

        Assert.Empty(errors);
        Assert.Equal(8, matched[0]);
    }

    [Fact]
    public void TheExactSymbolWinsOverAnotherLetterCase()
    {
        var (matched, errors) = Match("Kurtka-01", anyLetterCase: true, new Card(8, "KURTKA-01"), new Card(9, "Kurtka-01"));

        Assert.Empty(errors);
        Assert.Equal(9, matched[0]);
    }

    [Fact]
    public void AnotherLetterCaseOfSeveralCardsIsRefused()
    {
        var (matched, errors) = Match("kurtka-01", anyLetterCase: true, new Card(8, "KURTKA-01"), new Card(9, "Kurtka-01"));

        Assert.Empty(matched);
        Assert.Equal(new[] { "items[0].productSymbol: kurtka-01 belongs to several products (8, 9)." }, errors);
    }

    [Fact]
    public void AnUnknownSymbolIsRefusedInAnyLetterCase()
    {
        var (matched, errors) = Match("BRAK", anyLetterCase: true);

        Assert.Empty(matched);
        Assert.Equal(new[] { "items[0].productSymbol: product BRAK not found." }, errors);
    }

    [Fact]
    public void WithoutTheOptionTheSymbolIsComparedExactly()
    {
        var (matched, errors) = Match("kurtka-01", anyLetterCase: false, new Card(8, "KURTKA-01"));

        Assert.Empty(matched);
        Assert.Equal(
            new[] { "items[0].productSymbol: product kurtka-01 not found (the symbol is compared exactly, letter case included)." }, errors);
    }

    [Fact]
    public void OnlyTheSalesInvoiceTakesAnotherLetterCase()
    {
        const string file = "Controllers/DocumentsController.cs";
        var source = new SourceCode(file, File.ReadAllText(Path.Combine(ExceptionLeakGuardTests.SourceRoot(), file)));

        var call = Assert.Single(Regex.Matches(source.Code, @"\bDocumentLineProducts\.Resolve\([^;]*, anyLetterCase: true\);").ToArray());
        Assert.Equal("CreateSalesInvoice", source.MethodAt(call.Index));
    }

    private static (Dictionary<int, int> Matched, List<string> Errors) Match(string symbol, bool anyLetterCase, params Card[] bySymbol)
    {
        var errors = new List<string>();
        var matched = DocumentLineProducts.Match(
            new[] { new CreateDocumentItemRequest { ProductSymbol = symbol, Quantity = 1m } }, Array.Empty<Card>(), bySymbol, errors, anyLetterCase);
        return (matched, errors);
    }
}
