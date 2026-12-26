using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.AssemblyProductionRules;

namespace NexoSferaApi.PortableTests;

/// <summary>Rules of POST /api/assembly/production that need no Nexo. All products are made up.</summary>
public sealed class AssemblyProductionRulesTests
{
    private const string Key = "wfpp:1234:1";
    private const int Kit = 10;
    private const int Jacket = 11;
    private const int Backing = 12;
    private const int Thread = 13;

    private static readonly AssemblyProductionComponent[] Requested =
    {
        new(Jacket, 1m, "szt."),
        new(Backing, 0.024m, "mb"),
        new(Thread, 12.85m, "m"),
    };

    private static AssemblyProductionRequest ListRequest(params AssemblyProductionComponentRequest[] components) => new()
    {
        ReferenceKey = Key,
        KitId = Kit,
        Quantity = 15,
        WarehouseSymbol = " MAG ",
        Composition = "list",
        Components = components.ToList(),
    };

    private static AssemblyProductionComponentRequest Component(int? productId = Jacket, string? quantity = "1", string? unit = "szt.") =>
        new() { ProductId = productId, QuantityPerKit = quantity, Unit = unit };

    [Fact]
    public void AListRequestBecomesATypedOrderAndIsADryRun()
    {
        var (errors, order) = Rules.Validate(ListRequest(Component(), Component(Backing, "0.024", " mb ")));

        Assert.Empty(errors);
        Assert.Equal((Key, Kit, 15m, "MAG", false), (order!.ReferenceKey, order.KitId, order.Quantity, order.WarehouseSymbol, order.Apply));
        Assert.Null(order.Notes);
        Assert.Equal(new[] { Requested[0], Requested[1] }, order.Components);
    }

    [Fact]
    public void ACardRequestHasNoComponentsOfItsOwn()
    {
        var request = ListRequest();
        request.Composition = "card";
        request.Apply = true;

        var (errors, order) = Rules.Validate(request);

        Assert.Empty(errors);
        Assert.Null(order!.Components);
        Assert.True(order.Apply);
    }

    [Fact]
    public void EveryMissingFieldIsNamedAtOnce()
    {
        var (errors, order) = Rules.Validate(new AssemblyProductionRequest());

        Assert.Null(order);
        Assert.Equal(new[] { "referenceKey", "kitId", "quantity", "warehouseSymbol", "composition" }, errors.Select(e => e.Split(':')[0]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("wfpp 1")]
    [InlineData("wfpp/1")]
    [InlineData("wfpp:1:1\n")]
    [InlineData("123456789012345678901234567890123456789012345678901")]
    public void AKeyNexoOrThePathCouldNotCarryIsRefused(string key)
    {
        var request = ListRequest(Component());
        request.ReferenceKey = key;

        Assert.StartsWith("referenceKey", Assert.Single(Rules.Validate(request).Errors));
    }

    /// <summary>The order is dated the day it is saved, so a retry on the next day is the same request.</summary>
    [Theory]
    [InlineData("\"2026-12-24\"", 1)]
    [InlineData("\"\"", 1)]
    [InlineData("null", 0)]
    public void AnIssueDateIsRefused(string json, int errors)
    {
        var request = ListRequest(Component());
        request.IssueDate = JsonDocument.Parse(json).RootElement;

        Assert.Equal(errors, Rules.Validate(request).Errors.Count(e => e.StartsWith("issueDate", StringComparison.Ordinal)));
    }

    [Fact]
    public void NotesAreKeptUpToTheirLimit()
    {
        var request = ListRequest(Component());
        request.Notes = new string('x', Rules.MaxNotesLength);
        Assert.Equal(request.Notes, Rules.Validate(request).Order!.Notes);

        request.Notes += "x";
        Assert.StartsWith("notes", Assert.Single(Rules.Validate(request).Errors));
    }

    [Fact]
    public void AnEmptyBodyIsRefused() => Assert.Null(Rules.Validate(null).Order);

    [Fact]
    public void AListWithoutComponentsIsRefused() =>
        Assert.StartsWith("components: required", Assert.Single(Rules.Validate(ListRequest()).Errors));

    [Fact]
    public void AListIsAcceptedUpToItsLimit()
    {
        AssemblyProductionComponentRequest[] Products(int count) => Enumerable.Range(1, count).Select(id => Component(id)).ToArray();

        Assert.Empty(Rules.Validate(ListRequest(Products(Rules.MaxComponents))).Errors);
        Assert.Equal("components: at most 100.", Assert.Single(Rules.Validate(ListRequest(Products(Rules.MaxComponents + 1))).Errors));
    }

    [Fact]
    public void ACardWithComponentsIsRefused()
    {
        var request = ListRequest(Component());
        request.Composition = "card";

        Assert.StartsWith("components: not allowed", Assert.Single(Rules.Validate(request).Errors));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0,024")]
    [InlineData("1e3")]
    [InlineData("0.0000001")]
    [InlineData("")]
    [InlineData(null)]
    public void AQuantityThatIsNotAPlainPositiveDecimalIsRefused(string? quantity) =>
        Assert.StartsWith("components[0].quantityPerKit", Assert.Single(Rules.Validate(ListRequest(Component(quantity: quantity))).Errors));

    [Fact]
    public void AProductListedTwiceIsRefused() =>
        Assert.Contains("already on another component", Assert.Single(Rules.Validate(ListRequest(Component(), Component())).Errors));

    [Fact]
    public void AComponentWithoutProductAndUnitNamesBoth() =>
        Assert.Equal(new[] { "components[0].productId", "components[0].unit" },
            Rules.Validate(ListRequest(Component(null, "1", " "))).Errors.Select(e => e.Split(':')[0]));

    [Fact]
    public void TheRequestedCompositionPasses() => Assert.Empty(Rules.CompositionErrors(Requested, Held(), 15));

    [Fact]
    public void AComponentOfTheCardThatStayedIsNamed() =>
        Assert.Equal("Component 99 is on the order, but was not requested.",
            Assert.Single(Rules.CompositionErrors(Requested, Held().Append(new(99, "szt.", 1, 15, 0)).ToList(), 15)));

    [Fact]
    public void AComponentNexoDidNotTakeIsNamed() =>
        Assert.Contains("0 lines", Assert.Single(Rules.CompositionErrors(Requested, Held().Skip(1).ToList(), 15)));

    [Fact]
    public void AComponentHeldTwiceIsNamed() =>
        Assert.Contains("2 lines", Assert.Single(Rules.CompositionErrors(Requested, Held().Append(Held()[0]).ToList(), 15)));

    [Fact]
    public void AnotherUnitIsNamed() =>
        Assert.Contains("in opak., requested in szt.", Assert.Single(Rules.CompositionErrors(
            new[] { Requested[0] }, new Rules.HeldComponent[] { new(Jacket, "opak.", 1, 15, 0) }, 15)));

    [Fact]
    public void AnotherQuantityForOneKitIsNamed() =>
        Assert.Contains("0.21 for one kit, requested 0.024", string.Join(" ", Rules.CompositionErrors(
            new[] { Requested[1] }, new Rules.HeldComponent[] { new(Backing, "mb", 0.21m, 3.15m, 3) }, 15)));

    /// <summary>0.024 x 7 = 0.168: with 2 decimals Nexo rounds it up to 0.17, never down to 0.16 or on to 0.18.</summary>
    [Theory]
    [InlineData("0.17", 2, true)]
    [InlineData("0.168", 3, true)]
    [InlineData("0.168", null, true)]
    [InlineData("0.16", 2, false)]
    [InlineData("0.18", 2, false)]
    [InlineData("0.169", 3, false)]
    [InlineData("0.17", null, false)]
    [InlineData("0", 2, false)]
    public void OnlyRoundingUpByLessThanOneStepOfTheUnitPasses(string total, int? decimals, bool passes)
    {
        var held = new Rules.HeldComponent(Backing, "mb", 0.024m, decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture), decimals);

        Assert.Equal(passes, Rules.CompositionErrors(new[] { Requested[1] }, new[] { held }, 7).Count == 0);
    }

    [Fact]
    public void AUnitKeptInTensRoundsUpToTen()
    {
        var requested = new[] { new AssemblyProductionComponent(Thread, 12m, "m") };

        Assert.Empty(Rules.CompositionErrors(requested, new Rules.HeldComponent[] { new(Thread, "m", 12, 20, -1) }, 1));
        Assert.Single(Rules.CompositionErrors(requested, new Rules.HeldComponent[] { new(Thread, "m", 12, 30, -1) }, 1));
    }

    /// <summary>All that is checked of a card order: a component whose quantity did not follow the kits is named.</summary>
    [Fact]
    public void AComponentOfTheCardThatDidNotScaleIsNamed()
    {
        Assert.Empty(Rules.TotalErrors(Held(), 15));
        Assert.Equal("Component 11: 1 in total, but 1 x 15 is 15.",
            Assert.Single(Rules.TotalErrors(Held().Skip(1).Append(new(Jacket, "szt.", 1m, 1m, 0)), 15)));
    }

    [Theory]
    [InlineData(100.004, 100.001, true)]
    [InlineData(100.00, 100.01, false)]
    [InlineData(100.00, 0, false)]
    public void ThePwCostsWhatTheRwIssued(decimal issued, decimal received, bool passes) =>
        Assert.Equal(passes, Rules.CostError(issued, received) == null);

    [Fact]
    public void TheSameKeyKitQuantityAndCompositionIsAReplay() => Assert.True(Rules.IsReplay(Order(), HeldOrder()));

    [Fact]
    public void AnotherOrderWithTheKeyIsNotAReplay()
    {
        Assert.False(Rules.IsReplay(Order(), HeldOrder() with { KitId = 99 }));
        Assert.False(Rules.IsReplay(Order(), HeldOrder() with { KitId = null }));
        Assert.False(Rules.IsReplay(Order(), HeldOrder() with { Quantity = 14 }));
        Assert.False(Rules.IsReplay(Order(), HeldOrder() with { Components = Held().Skip(1).ToList() }));
        Assert.False(Rules.IsReplay(Order(), HeldOrder() with { Components = Held().Append(new(99, "szt.", 1, 15, 0)).ToList() }));
    }

    /// <summary>The database finds the key in any letter case.</summary>
    [Fact]
    public void AKeyInAnotherCaseIsNotAReplay() =>
        Assert.False(Rules.IsReplay(Order(), HeldOrder() with { ReferenceKey = Key.ToUpperInvariant() }));

    [Fact]
    public void ACardRequestIsAReplayWhateverTheCardHeldThen()
    {
        var card = Order() with { Components = null };

        Assert.True(Rules.IsReplay(card, HeldOrder() with { Components = Held().Take(1).ToList() }));
        Assert.False(Rules.IsReplay(card, HeldOrder() with { Quantity = 14 }));
    }

    /// <summary>In WF_Test the unit is <c>szt</c>, and <c>szt.</c> only an alias of it.</summary>
    [Fact]
    public void AnAliasOfAUnitBecomesItsSymbol()
    {
        var dictionary = new Rules.UnitNames[] { new("szt", new[] { "szt.", "sztuka" }), new("mb", Array.Empty<string>()) };

        var units = Rules.InMainUnits(Order(), dictionary).Components!.Select(component => component.Unit);

        Assert.Equal(new[] { "szt", "mb", "m" }, units);
    }

    [Fact]
    public void ASymbolWinsOverAnAliasAndAnAmbiguousAliasStays()
    {
        var dictionary = new Rules.UnitNames[] { new("opak", new[] { "szt.", "mb" }), new("szt.", Array.Empty<string>()), new("rolka", new[] { "mb" }) };

        var units = Rules.InMainUnits(Order(), dictionary).Components!.Select(component => component.Unit);

        Assert.Equal(new[] { "szt.", "mb", "m" }, units);
    }

    [Fact]
    public void ACardRequestHasNoUnitsToRename() =>
        Assert.Null(Rules.InMainUnits(Order() with { Components = null }, Array.Empty<Rules.UnitNames>()).Components);

    [Fact]
    public void AShortageNamesTheProductWithItsWholeNeed()
    {
        var shortage = Assert.Single(Rules.Shortages(new Rules.ComponentNeed[]
        {
            new(Jacket, "JACKET", "szt", 15, 15),
            new(Thread, "THREAD", "m", 100, 150),
            new(Thread, "THREAD", "m", 92.75m, 150),
        }));

        Assert.Equal((Thread, "THREAD", "m", 192.75m, 150m), (shortage.ProductId, shortage.Symbol, shortage.Unit, shortage.Needed, shortage.Free));
    }

    [Theory]
    [InlineData(7, 7, false)]
    [InlineData(7.000001, 7, true)]
    [InlineData(8, 7, true)]
    [InlineData(0.000001, 0, true)]
    public void TheWholeFreeStockMayBeUsedAndNotOneStepMore(decimal needed, decimal free, bool refused)
    {
        var needs = new Rules.ComponentNeed[] { new(Jacket, "JACKET", "szt", needed, free) };

        Assert.Equal(refused ? new[] { free } : Array.Empty<decimal>(), Rules.Shortages(needs).Select(shortage => shortage.Free));
        Assert.Empty(Rules.UnreadStock(needs));
    }

    [Fact]
    public void AComponentOnSeveralLinesIsWeighedAgainstTheStockOnce()
    {
        var needs = new Rules.ComponentNeed[] { new(Thread, "THREAD", "m", 100, 150), new(Thread, "THREAD", "m", 50, 150) };

        Assert.Empty(Rules.Shortages(needs));
        Assert.Single(Rules.Shortages(needs.Append(new(Thread, "THREAD", "m", 0.000001m, 150))));
    }

    [Fact]
    public void AComponentWhoseStockWasNotReadIsRefusedOnceAndClaimsNoFreeStock()
    {
        var needs = new Rules.ComponentNeed[]
        {
            new(Jacket, "JACKET", "szt", 1, 1),
            new(Thread, "THREAD", "m", 100, null),
            new(Thread, "THREAD", "m", 50, null),
        };

        Assert.Equal("Component 13 (THREAD): its free stock was not read before the order was built.", Assert.Single(Rules.UnreadStock(needs)));
        Assert.Empty(Rules.Shortages(needs));
    }

    private static AssemblyProductionOrder Order() => new(Key, Kit, 15, "MAG", Requested, null, true);

    private static Rules.HeldOrder HeldOrder() => new(Key, Kit, 15, Held());

    private static List<Rules.HeldComponent> Held() => new()
    {
        new(Jacket, "szt.", 1m, 15m, 0),
        new(Backing, "mb", 0.024m, 0.36m, 3),
        new(Thread, "m", 12.85m, 192.75m, 2),
    };
}
