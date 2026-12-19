using Xunit;
using Rules = NexoSferaApi.Helpers.InterWarehouseTransferRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>POST /api/warehouse-documents/mm</c>: the request is refused before Nexo when a warehouse is missing or the same as
/// the other, or the notes do not fit; a line Nexo would not add refuses the whole MM with every such line listed; and the
/// saved pair is compared with the request per product symbol, warehouse, notes and date. The lines are from the 2026 plan
/// (Q1 2026: MG → INT, 90 lines, 427 pieces).
/// </summary>
public sealed class InterWarehouseTransferRulesTests
{
    private static readonly List<Rules.Line> Requested = new()
    {
        new("AMCWSSC02118", 1m),
        new("AMCWSSC02122", 7m),
        new("DMSUDKS00023_01GL", 75m),
    };

    [Fact]
    public void AValidRequestHasNoRefusal()
    {
        Assert.Empty(Rules.RequestErrors("MG", "INT", "Towar dotyczy rozliczeń Q1 2026"));
        Assert.Empty(Rules.RequestErrors("MG", "INT", null));
    }

    [Theory]
    [InlineData(null, "INT", "warehouseSymbol is required for MM")]
    [InlineData("", "INT", "warehouseSymbol is required for MM")]
    [InlineData("MG", null, "targetWarehouseSymbol is required for MM")]
    [InlineData("MG", " ", "targetWarehouseSymbol is required for MM")]
    public void AMissingWarehouseIsRefusedNotTakenFromTheConfiguration(string? source, string? target, string expected)
    {
        var error = Assert.Single(Rules.RequestErrors(source, target, null));
        Assert.StartsWith(expected, error);
    }

    [Fact]
    public void TheSameWarehouseOnBothSidesIsRefused()
    {
        var error = Assert.Single(Rules.RequestErrors("MG", "MG", null));
        Assert.Equal("warehouseSymbol and targetWarehouseSymbol are both 'MG': an MM moves goods between two warehouses.", error);
    }

    [Fact]
    public void WarehouseSymbolsAreExactSoACaseDifferenceIsTwoWarehouses()
    {
        Assert.Empty(Rules.RequestErrors("MG", "mg", null));
    }

    [Fact]
    public void NotesUpToTheColumnLengthAreAcceptedAndLongerOnesRefused()
    {
        Assert.Empty(Rules.RequestErrors("MG", "INT", new string('x', Rules.NotesMaxLength)));

        var error = Assert.Single(Rules.RequestErrors("MG", "INT", new string('x', Rules.NotesMaxLength + 1)));
        Assert.Equal("notes: 4001 characters, Nexo keeps at most 4000 (Dokumenty.Uwagi).", error);
    }

    [Fact]
    public void EveryRequestRefusalIsListedAtOnce()
    {
        Assert.Equal(2, Rules.RequestErrors(null, null, null).Count);
        Assert.Equal(2, Rules.RequestErrors("MG", "MG", new string('x', 4001)).Count);
    }

    [Fact]
    public void AnUnknownWarehouseNamesTheFieldAndTheSymbol()
    {
        Assert.Equal("targetWarehouseSymbol 'INX': Nexo has no warehouse with this symbol.",
            Rules.UnknownWarehouse("targetWarehouseSymbol", "INX"));
    }

    [Fact]
    public void EveryLineNexoDidNotAddIsListedInRequestOrder()
    {
        var errors = Rules.ItemErrors(new[]
        {
            new Rules.ItemFailure(57, "DMSUDKS00023_01GL", "Nexo did not add the line; the bridge log has its message"),
            new Rules.ItemFailure(3, "AMCWSSC02122", "product not found"),
        });

        Assert.Equal(new[]
        {
            "items[3] (AMCWSSC02122): product not found",
            "items[57] (DMSUDKS00023_01GL): Nexo did not add the line; the bridge log has its message",
        }, errors);
    }

    [Fact]
    public void LinesMatchPerSymbolWhateverTheirSplitAndOrder()
    {
        var saved = new List<Rules.Line>
        {
            new("DMSUDKS00023_01GL", 70m),
            new("AMCWSSC02122", 7m),
            new("DMSUDKS00023_01GL", 5m),
            new("AMCWSSC02118", 1.000m),
        };

        Assert.Empty(Rules.LineDifferences(Requested, saved, "requested", "MMP"));
    }

    [Fact]
    public void AMissingLineAnExtraLineAndAnotherQuantityAreEachReported()
    {
        var saved = new List<Rules.Line>
        {
            new("AMCWSSC02122", 6m),
            new("DMSUDKS00023_01GL", 75m),
            new("BZNSRWS01283", 1m),
        };

        Assert.Equal(new[]
        {
            "AMCWSSC02118: requested 1, MMW 0",
            "AMCWSSC02122: requested 7, MMW 6",
            "BZNSRWS01283: requested 0, MMW 1",
        }, Rules.LineDifferences(Requested, saved, "requested", "MMW"));
    }

    [Fact]
    public void SymbolsAreComparedExactly()
    {
        var saved = new List<Rules.Line> { new("amcwssc02118", 1m), new("AMCWSSC02122", 7m), new("DMSUDKS00023_01GL", 75m) };

        Assert.Equal(2, Rules.LineDifferences(Requested, saved, "requested", "MMP").Count);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "")]
    [InlineData("", null)]
    [InlineData("Towar Q1 2026", "Towar Q1 2026")]
    public void TheSameNotesOrNoneOnBothSidesMatch(string? requested, string? saved)
    {
        Assert.Null(Rules.NotesDifference(requested, saved, "MMP"));
    }

    [Fact]
    public void NotesNexoDidNotKeepAreADifference()
    {
        Assert.Equal("MMW notes: requested \"Towar Q1 2026\", saved (none)", Rules.NotesDifference("Towar Q1 2026", null, "MMW"));
        Assert.Equal("MMP notes: requested \"Towar Q1 2026\", saved \"Towar Q1\"", Rules.NotesDifference("Towar Q1 2026", "Towar Q1", "MMP"));
    }

    [Fact]
    public void ADateIsComparedByDayAndOnlyWhenRequested()
    {
        var requested = new DateTime(2026, 12, 17);

        Assert.Null(Rules.DateDifference(null, new DateTime(2026, 12, 19, 10, 0, 0), "MMP", "entry date"));
        Assert.Null(Rules.DateDifference(requested, new DateTime(2026, 12, 17, 14, 5, 0), "MMP", "entry date"));
        Assert.Equal("MMW entry date: requested 2026-12-17, saved 2026-12-19",
            Rules.DateDifference(requested, new DateTime(2026, 12, 19), "MMW", "entry date"));
        Assert.Equal("MMW entry date: requested 2026-12-17, saved (none)", Rules.DateDifference(requested, null, "MMW", "entry date"));
    }

    [Fact]
    public void BothDatesOfADocumentMustFallOnTheRequestedDay()
    {
        var requested = new DateTime(2026, 12, 17);

        Assert.Empty(Rules.DateDifferences(requested, new DateTime(2026, 12, 17, 9, 30, 0), new DateTime(2026, 12, 17), "MMP"));
        Assert.Empty(Rules.DateDifferences(null, new DateTime(2026, 12, 22), new DateTime(2026, 12, 17), "MMP"));
    }

    [Fact]
    public void AnEntryDateLeftOnTheRunDayIsADifferenceEvenWhenTheIssueDateMatches()
    {
        // The payload asks for 17.12 and runs on 22.12: Nexo numbers and books the MM by DataWprowadzenia, so a matching
        // DataWydaniaWystawienia alone must not pass as "created as requested".
        var differences = Rules.DateDifferences(
            new DateTime(2026, 12, 17), new DateTime(2026, 12, 22, 8, 15, 0), new DateTime(2026, 12, 17), "MMW");

        Assert.Equal(new[] { "MMW entry date (DataWprowadzenia): requested 2026-12-17, saved 2026-12-22" }, differences);
    }

    [Fact]
    public void EachDateNotOnTheRequestedDayIsListedEntryDateFirst()
    {
        var differences = Rules.DateDifferences(new DateTime(2026, 12, 17), null, new DateTime(2026, 12, 18), "MMP");

        Assert.Equal(new[]
        {
            "MMP entry date (DataWprowadzenia): requested 2026-12-17, saved (none)",
            "MMP issue date (DataWydaniaWystawienia): requested 2026-12-17, saved 2026-12-18",
        }, differences);
    }

    [Fact]
    public void OnlyAOneStepMmpWithItsMmwIsAPair()
    {
        Assert.Null(Rules.PairError(oneStep: true, hasIssue: true));
        Assert.Equal("The MMP has no MMW: the goods would not leave the source warehouse.",
            Rules.PairError(oneStep: true, hasIssue: false));
        Assert.Equal("The MMP has no MMW: the goods would not leave the source warehouse.",
            Rules.PairError(oneStep: false, hasIssue: false));
        Assert.Equal("The MMP has an MMW but is not a one-step transfer (DokumentMMP.PrzesuniecieJednokrokowe is false).",
            Rules.PairError(oneStep: false, hasIssue: true));
    }

    [Fact]
    public void TheMmwGoesFromTheSourceToTheTargetAndTheMmpIntoTheTarget()
    {
        Assert.Empty(Rules.WarehouseDifferences("MG", "INT", "MG", "INT", "INT"));

        Assert.Equal(new[]
        {
            "MMW warehouse: requested MG, Nexo holds INT",
            "MMW target warehouse: requested INT, Nexo holds MG",
            "MMP warehouse: requested INT, Nexo holds (none)",
        }, Rules.WarehouseDifferences("MG", "INT", "INT", "MG", null));
    }
}
