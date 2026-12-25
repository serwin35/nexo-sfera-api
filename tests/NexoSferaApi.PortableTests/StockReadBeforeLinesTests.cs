using System.Text.RegularExpressions;
using Xunit;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// Nexo disposes a line's stock while the document is still unsaved, so free stock read after the lines went in lacks the
/// document's own quantity and the check takes it off twice (S-6 of COD-5653). Only a live Nexo shows that, so this reads the
/// order of the calls in the source.
/// </summary>
public sealed class StockReadBeforeLinesTests
{
    [Theory]
    [InlineData("AssemblyProduction.cs", "Assemble", "order.Montuj(")]
    [InlineData("AssemblyRealization.cs", "Realize", "order.Montuj(")]
    [InlineData("ShopSaleCreator.cs", "Create", "document.Pozycje.Dodaj(")]
    public void FreeStockIsReadOnceAndBeforeTheFirstLine(string file, string method, string firstLine)
    {
        var source = new SourceCode(file, File.ReadAllText(Path.Combine(ExceptionLeakGuardTests.SourceRoot(), "Helpers", file)));

        var read = Assert.Single(Regex.Matches(source.Code, @"\b(?:StockAtDate\.(?:Free|Available)\w*|IloscWolna|IloscDostepna|ReadStockToday)\(").ToArray());
        var added = source.Code.IndexOf(firstLine, StringComparison.Ordinal);

        Assert.True(added >= 0, $"{file}: no {firstLine}; name the call that now adds the first line");
        Assert.Equal("StockAtDate.FreeBeforeLines(", read.Value);
        Assert.Equal((method, method), (source.MethodAt(read.Index), source.MethodAt(added)));
        Assert.True(read.Index < added, $"{file}: free stock is read on line {source.LineOf(read.Index)}, after the first line goes in on {source.LineOf(added)}");
    }
}
