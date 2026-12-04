using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A PZ line moves to another product card with its quantity, price and values; anything else changing refuses the save.
/// Lines from PZ MG/2024/08/31 (4.12.2026): KONG Original SDX2 size 10 booked on KONG PRO SDX2P size 10.
/// </summary>
public sealed class ReceiptLineProductTests
{
    private const string Wrong = "MBCUDRH02960_10";
    private const string Right = "MBCUDRH02966_10";

    private static readonly ReceiptLineProduct.LineState Pro9 = new(121398, "MBCUDRH02960_09", 2m, 127.66m, 255.32m, 314.04m);
    private static readonly ReceiptLineProduct.LineState Original9 = new(121400, "MBCUDRH02966_09", 8m, 99.44m, 795.51m, 978.48m);
    private static readonly ReceiptLineProduct.LineState Booked = new(121401, Wrong, 4m, 99.44m, 397.76m, 489.24m);
    private static readonly ReceiptLineProduct.LineState Moved = new(0, Right, 4m, 99.44m, 397.76m, 489.24m);

    private static readonly List<ReceiptLineProduct.LineState> Before = new() { Pro9, Original9, Booked };

    [Fact]
    public void TheLineMovesWithItsQuantityPriceAndValues()
    {
        var after = new List<ReceiptLineProduct.LineState> { Pro9, Original9, Moved };

        Assert.Empty(ReceiptLineProduct.ChangeErrors(Before, after, Booked.Id, Right));
    }

    [Fact]
    public void ANewLineWithAnotherValueIsRefused()
    {
        var after = new List<ReceiptLineProduct.LineState> { Pro9, Original9, Moved with { PriceNet = 101.20m, ValueNet = 404.80m } };

        var errors = ReceiptLineProduct.ChangeErrors(Before, after, Booked.Id, Right);

        Assert.Contains(errors, e => e.StartsWith("The new line differs"));
    }

    [Fact]
    public void ANewLineOnAnotherProductIsRefused()
    {
        var after = new List<ReceiptLineProduct.LineState> { Pro9, Original9, Moved with { Symbol = "MBCUDRH02966_09" } };

        var errors = ReceiptLineProduct.ChangeErrors(Before, after, Booked.Id, Right);

        Assert.Contains(errors, e => e.Contains("not " + Right));
    }

    [Fact]
    public void AnotherLineChangingIsRefused()
    {
        var after = new List<ReceiptLineProduct.LineState> { Pro9, Original9 with { ValueNet = 795.52m }, Moved };

        var errors = ReceiptLineProduct.ChangeErrors(Before, after, Booked.Id, Right);

        Assert.Contains(errors, e => e.StartsWith($"Line {Original9.Id} would change"));
    }

    [Fact]
    public void AnotherLineDisappearingIsRefused()
    {
        var after = new List<ReceiptLineProduct.LineState> { Original9, Moved };

        var errors = ReceiptLineProduct.ChangeErrors(Before, after, Booked.Id, Right);

        Assert.Contains(errors, e => e.StartsWith($"Line {Pro9.Id}") && e.EndsWith("would disappear."));
    }

    [Fact]
    public void TheOldLineStayingIsRefused()
    {
        var after = new List<ReceiptLineProduct.LineState> { Pro9, Original9, Booked, Moved };

        var errors = ReceiptLineProduct.ChangeErrors(Before, after, Booked.Id, Right);

        Assert.Contains(errors, e => e.Contains("is still on the receipt"));
    }

    [Fact]
    public void NoNewLineOrTwoAreRefused()
    {
        var none = new List<ReceiptLineProduct.LineState> { Pro9, Original9 };
        var two = new List<ReceiptLineProduct.LineState> { Pro9, Original9, Moved, Moved with { Id = -1 } };

        Assert.Contains(ReceiptLineProduct.ChangeErrors(Before, none, Booked.Id, Right), e => e == "Expected one new line, got 0.");
        Assert.Contains(ReceiptLineProduct.ChangeErrors(Before, two, Booked.Id, Right), e => e == "Expected one new line, got 2.");
    }

    [Fact]
    public void ALineNotOnTheReceiptIsRefused()
    {
        var errors = ReceiptLineProduct.ChangeErrors(Before, Before, 999, Right);

        Assert.Equal(new[] { "Line 999 was not on the receipt." }, errors);
    }

    [Theory]
    [InlineData(0, Wrong, Right, "lineId is required.")]
    [InlineData(121401, "", Right, "expectedProductSymbol is required: the product the line holds now.")]
    [InlineData(121401, Wrong, " ", "newProductSymbol is required.")]
    [InlineData(121401, Right, Right, "The line already holds that product.")]
    public void AnIncompleteRequestIsRefusedBeforeTheReceiptOpens(int lineId, string expected, string target, string error)
    {
        var request = new ReceiptLineProductRequest { LineId = lineId, ExpectedProductSymbol = expected, NewProductSymbol = target };

        Assert.Contains(error, ReceiptLineProduct.RequestErrors(request));
    }

    [Fact]
    public void ACompleteRequestPasses()
    {
        var request = new ReceiptLineProductRequest { LineId = Booked.Id, ExpectedProductSymbol = Wrong, NewProductSymbol = Right };

        Assert.Empty(ReceiptLineProduct.RequestErrors(request));
    }
}
