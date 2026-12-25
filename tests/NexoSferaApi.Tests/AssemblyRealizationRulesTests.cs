using Xunit;
using Rules = NexoSferaApi.Helpers.AssemblyRealizationRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// Decisions of POST /api/assembly/realize (no Nexo needed). Numbers from the owner's ZM MG/2024/11/1 (id 117570):
/// 10x DMSUMDP00107_01 on 17.11.2024, RW MG/2024/11/8 (HXRPROD00069 0.2, HXRPROD00078_00 150, HXRPROD00021_0010 350,
/// MALPROD00001_01 10) and PW MG/2024/11/8.
/// </summary>
public sealed class AssemblyRealizationRulesTests
{
    private static readonly DateTime Day = new(2024, 11, 17);
    private static readonly DateTime Today = new(2026, 12, 5);

    private static readonly Rules.Line[] OwnersRw =
    {
        new("HXRPROD00069", 0.2m),
        new("HXRPROD00078_00", 150m),
        new("HXRPROD00021_0010", 350m),
        new("MALPROD00001_01", 10m),
    };

    [Fact]
    public void AFullRequestPasses() =>
        Assert.Empty(Rules.RequestRefusals("DMSUMDP00107_01", 10, "MG", Day, Today));

    [Fact]
    public void EachMissingFieldIsNamed()
    {
        var refusals = Rules.RequestRefusals(" ", 0, null, null, Today);

        Assert.Equal(4, refusals.Count);
        Assert.Contains(refusals, r => r.StartsWith("kitSymbol"));
        Assert.Contains(refusals, r => r.StartsWith("quantity"));
        Assert.Contains(refusals, r => r.StartsWith("warehouseSymbol"));
        Assert.Contains(refusals, r => r.StartsWith("issueDate is required"));
    }

    [Fact]
    public void AnIssueDateAfterTodayIsRefused() =>
        Assert.Contains("after today", Assert.Single(Rules.RequestRefusals("K", 1, "MG", Today.AddDays(1), Today)));

    [Fact]
    public void TodayWithATimeOfDayIsNotAfterToday() =>
        Assert.Empty(Rules.RequestRefusals("K", 1, "MG", Today.AddHours(15), Today.AddHours(9)));

    [Fact]
    public void ACardWithoutComponentsIsNotAKit() =>
        Assert.Contains("is not a kit", Rules.KitRefusal("MALPROD00001_01", 0, null));

    [Fact]
    public void AKitPassesBeforeAndAfterMontuj()
    {
        Assert.Null(Rules.KitRefusal("DMSUMDP00107_01", 4, null));
        Assert.Null(Rules.KitRefusal("DMSUMDP00107_01", 4, 4));
    }

    [Fact]
    public void AKitThatMontujLeftEmptyIsRefused() =>
        Assert.Contains("filled no components", Rules.KitRefusal("DMSUMDP00107_01", 4, 0));

    [Fact]
    public void AnUnreadDefinitionLeavesTheDecisionToMontuj()
    {
        Assert.Null(Rules.KitRefusal("DMSUMDP00107_01", null, null));
        Assert.Contains("unknown number", Rules.KitRefusal("DMSUMDP00107_01", null, 0));
    }

    [Fact]
    public void AStatusThatMovesStockAndMakesDocumentsRealizes()
    {
        Assert.Null(Rules.StatusRefusal(35, "Przyjęty towar", true, Rules.StockEffect, Rules.StockEffect));
        Assert.Null(Rules.StatusRefusal(35, "Przyjęty towar", true, null, null));
    }

    [Fact]
    public void AStatusWithoutAutomaticDocumentsIsRefused()
    {
        Assert.Contains("creates no automatic documents", Rules.StatusRefusal(1, "Zlecone", false, 3, 3));
        Assert.Contains("creates no automatic documents", Rules.StatusRefusal(1, "Zlecone", null, 3, 3));
    }

    [Fact]
    public void AStatusThatOnlyReservesIsRefused()
    {
        Assert.Contains("no PW of the kit", Rules.StatusRefusal(2, "x", true, 1, 3));
        Assert.Contains("no RW of the components", Rules.StatusRefusal(2, "x", true, 3, 0));
    }

    [Fact]
    public void ATotalInTheBaseUnitFollowsTheLineRatio()
    {
        Assert.Equal(0.2m, Rules.TotalInBaseUnit(0.02m, 0.02m, 0.2m));
        Assert.Equal(50m, Rules.TotalInBaseUnit(1m, 10m, 5m));  // 5 packs of 10
    }

    [Fact]
    public void AMissingRatioNeverTurnsANeedIntoZero()
    {
        Assert.Equal(0.2m, Rules.TotalInBaseUnit(0.02m, 0m, 0.2m));
        Assert.Equal(0.2m, Rules.TotalInBaseUnit(0m, 0.02m, 0.2m));
    }

    [Fact]
    public void TheOwnersComponentsAreScaledToTenKits() =>
        Assert.Empty(Rules.ComponentTotalErrors(new[]
        {
            ("HXRPROD00069", 0.02m, 0.2m), ("HXRPROD00078_00", 15m, 150m), ("HXRPROD00021_0010", 35m, 350m), ("MALPROD00001_01", 1m, 10m),
        }, 10m));

    [Fact]
    public void AComponentLeftAtOneKitIsNamed() =>
        Assert.Contains("MALPROD00001_01: total 1, but 1 per kit x 10 kits is 10",
            Assert.Single(Rules.ComponentTotalErrors(new[] { ("MALPROD00001_01", 1m, 1m) }, 10m)));

    [Fact]
    public void EnoughFreeStockIsNoShortage() =>
        Assert.Empty(Rules.Shortages(new[]
        {
            new Rules.ComponentNeed("MALPROD00001_01", 10m, 10m), new Rules.ComponentNeed("HXRPROD00069", 0.2m, 3.5m),
        }, Day));

    [Fact]
    public void AShortComponentIsNamedWithItsQuantitiesAndDay() =>
        Assert.Equal("MALPROD00001_01: needed 10, free 9 on 2024-11-17",
            Assert.Single(Rules.Shortages(new[] { new Rules.ComponentNeed("MALPROD00001_01", 10m, 9m) }, Day)));

    [Fact]
    public void AProductTwiceInAKitNeedsBothQuantities() =>
        Assert.Equal("HXRPROD00078_00: needed 300, free 200 on 2024-11-17",
            Assert.Single(Rules.Shortages(new[]
            {
                new Rules.ComponentNeed("HXRPROD00078_00", 150m, 200m), new Rules.ComponentNeed("hxrprod00078_00", 150m, 200m),
            }, Day)));

    [Fact]
    public void AShortfallBelowTheFourthDecimalIsNoShortage() =>
        Assert.Empty(Rules.Shortages(new[] { new Rules.ComponentNeed("HXRPROD00069", 0.20004m, 0.2m) }, Day));

    [Theory]
    [InlineData(4, 4, false)]
    [InlineData(4.0001, 4, true)]
    [InlineData(5, 4, true)]
    public void TheWholeFreeStockMayBeUsedAndNotOneStepMore(decimal needed, decimal free, bool refused) =>
        Assert.Equal(refused, Rules.Shortages(new[] { new Rules.ComponentNeed("MALPROD00001_01", needed, free) }, Day).Count > 0);

    [Fact]
    public void AComponentWhoseStockWasNotReadIsAShortage() =>
        Assert.Equal("MALPROD00001_01: needed 1, free stock on 2024-11-17 was not read",
            Assert.Single(Rules.Shortages(new[] { new Rules.ComponentNeed("MALPROD00001_01", 1m, null) }, Day)));

    [Fact]
    public void DatesOnTheRequestedDayPassWhateverTheTime() =>
        Assert.Empty(Rules.DateErrors("RW MG/2024/11/8", Day,
            ("DataWprowadzenia", Day), ("DataWydaniaWystawienia", Day.AddHours(9).AddMinutes(50))));

    [Fact]
    public void ADateOnAnotherDayOrMissingIsNamed()
    {
        var errors = Rules.DateErrors("PW MG/2026/12/1", Day, ("DataWprowadzenia", Today), ("DataWydaniaWystawienia", null));

        Assert.Equal(new[]
        {
            "PW MG/2026/12/1 DataWprowadzenia is 2026-12-05, not 2024-11-17.",
            "PW MG/2026/12/1 DataWydaniaWystawienia is empty, not 2024-11-17.",
        }, errors);
    }

    [Fact]
    public void StockRowsOnTheRequestedDayPass() =>
        Assert.Empty(Rules.StockDateErrors("RW MG/2024/11/8", Day, new[] { Day, Day }));

    [Fact]
    public void StockMovedOnAnotherDayIsNamed() =>
        Assert.Equal("PW MG/2024/11/8 moved stock on 2026-12-05, not 2024-11-17.",
            Assert.Single(Rules.StockDateErrors("PW MG/2024/11/8", Day, new[] { Day, Today })));

    [Fact]
    public void ADocumentWithoutStockRowsCannotBeChecked() =>
        Assert.Contains("has no stock rows", Assert.Single(Rules.StockDateErrors("RW", Day, Array.Empty<DateTime>())));

    [Fact]
    public void TheOwnersRwMatchesItsOrder() =>
        Assert.Empty(Rules.LineErrors("RW", OwnersRw, OwnersRw.AsEnumerable().Reverse()));

    [Fact]
    public void LinesOfOneProductAreAddedUp() =>
        Assert.Empty(Rules.LineErrors("RW", new[] { new Rules.Line("MALPROD00001_01", 10m) },
            new[] { new Rules.Line("MALPROD00001_01", 9m), new Rules.Line("malprod00001_01", 1m) }));

    [Fact]
    public void AMissingDifferentOrUnplannedLineIsNamed()
    {
        var errors = Rules.LineErrors("RW", OwnersRw, new[]
        {
            new Rules.Line("HXRPROD00069", 0.2m),
            new Rules.Line("HXRPROD00078_00", 15m),
            new Rules.Line("HXRPROD00021_0010", 350m),
            new Rules.Line("DMSUMDP00107_01", 10m),
        });

        Assert.Equal(new[]
        {
            "RW HXRPROD00078_00: 15, planned 150.",
            "RW has no line of MALPROD00001_01 (planned 10).",
            "RW has a line nobody planned: DMSUMDP00107_01 x10.",
        }, errors);
    }

    [Theory]
    [InlineData(false, false, false, 0, "nothingSaved")]
    [InlineData(false, true, true, 3, "nothingSaved")]
    [InlineData(true, true, true, 0, "realized")]
    [InlineData(true, true, true, 1, "savedWithDifferences")]
    [InlineData(true, false, false, 0, "orderWithoutRwAndPw")]
    [InlineData(true, false, true, 0, "orderWithoutRw")]
    [InlineData(true, true, false, 0, "orderWithoutPw")]
    public void TheStateNamesWhatStaysInNexo(bool orderSaved, bool hasIssue, bool hasReceipt, int differences, string state) =>
        Assert.Equal(state, Rules.State(orderSaved, hasIssue, hasReceipt, differences));
}
