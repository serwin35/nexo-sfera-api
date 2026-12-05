using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A back-dated issue may ignore today's quantity reservations only while they keep their stock today.
/// RW MG/24/11/000010 (ILUO, 20.11.2024): DMSUMDP02076_0712, 1 issued, 3 free today, 2 reserved by quantity today.
/// </summary>
public sealed class QuantityReservationBypassTests
{
    private static readonly DateTime Today = new(2026, 12, 5);

    [Fact]
    public void ADocumentDatedBeforeTodayLiftsTheBlock()
    {
        Assert.True(QuantityReservationBypass.Applies(new DateTime(2024, 11, 20), Today));
        Assert.True(QuantityReservationBypass.Applies(Today.AddDays(-1).AddHours(23), Today));
    }

    [Fact]
    public void ADocumentDatedTodayOrLaterOrUndatedKeepsTheBlock()
    {
        Assert.False(QuantityReservationBypass.Applies(Today, Today));
        Assert.False(QuantityReservationBypass.Applies(Today.AddHours(15), Today));
        Assert.False(QuantityReservationBypass.Applies(Today.AddDays(1), Today));
        Assert.False(QuantityReservationBypass.Applies(null, Today));
    }

    [Fact]
    public void AnIssueThatLeavesTheReservationItsStockPasses()
    {
        var lines = new[] { new QuantityReservationBypass.LineStock("DMSUMDP02076_0712", 1m, 3m, 2m) };

        Assert.Empty(QuantityReservationBypass.LineErrors(lines));
    }

    [Fact]
    public void AnIssueThatTakesTheReservationsStockIsRefused()
    {
        var lines = new[] { new QuantityReservationBypass.LineStock("DMSUMDP02076_0712", 2m, 3m, 2m) };

        var errors = QuantityReservationBypass.LineErrors(lines);

        Assert.Equal(new[] { "DMSUMDP02076_0712: issuing 2 leaves 1 free today for 2 reserved by quantity today; the reservation would lose its stock" }, errors);
    }

    [Fact]
    public void LinesOfOneProductAreAddedUp()
    {
        var lines = new[]
        {
            new QuantityReservationBypass.LineStock("DMSUMDP02076_0712", 1m, 3m, 2m),
            new QuantityReservationBypass.LineStock("DMSUMDP02076_0712", 1m, 3m, 2m),
        };

        Assert.Single(QuantityReservationBypass.LineErrors(lines));
    }

    [Fact]
    public void AProductWithoutReservationsIsNeverRefused()
    {
        var lines = new[] { new QuantityReservationBypass.LineStock("DMSUDKP00029_01", 10m, 0m, 0m) };

        Assert.Empty(QuantityReservationBypass.LineErrors(lines));
    }
}
