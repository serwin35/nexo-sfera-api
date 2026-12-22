using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.AssemblyProductionRules;

namespace NexoSferaApi.PortableTests;

/// <summary>Rules of POST /api/assembly/production that need no Nexo. All products are made up.</summary>
public sealed class AssemblyProductionRulesTests
{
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
        KitId = 10,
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
        Assert.Equal((10, 15m, "MAG", false), (order!.KitId, order.Quantity, order.WarehouseSymbol, order.Apply));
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
        Assert.Equal(new[] { "kitId", "quantity", "warehouseSymbol", "composition" }, errors.Select(e => e.Split(':')[0]));
    }

    [Fact]
    public void AnEmptyBodyIsRefused() => Assert.Null(Rules.Validate(null).Order);

    [Fact]
    public void AListWithoutComponentsIsRefused() =>
        Assert.StartsWith("components: required", Assert.Single(Rules.Validate(ListRequest()).Errors));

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

    [Theory]
    [InlineData(100.004, 100.001, true)]
    [InlineData(100.00, 100.01, false)]
    [InlineData(100.00, 0, false)]
    public void ThePwCostsWhatTheRwIssued(decimal issued, decimal received, bool passes) =>
        Assert.Equal(passes, Rules.CostError(issued, received) == null);

    private static List<Rules.HeldComponent> Held() => new()
    {
        new(Jacket, "szt.", 1m, 15m, 0),
        new(Backing, "mb", 0.024m, 0.36m, 3),
        new(Thread, "m", 12.85m, 192.75m, 2),
    };
}
