using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.ReceiptLinePriceRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// One PW line takes a new net price or value; anything else changing refuses the save. The line of PW MG/2026/12/39
/// (18.12.2026): 4 x DMSZEKM00391 at 298.81 (1 195.24), while RW MG/2026/12/40 it was produced from is worth 1 235.27.
/// </summary>
public sealed class ReceiptLinePriceRulesTests
{
    private const string Symbol = "DMSZEKM00391";

    private static readonly Rules.LineState Booked = new(163443, Symbol, 4m, 298.81m, 1195.24m, 1195.24m);

    /// <summary>A second line, made up, to show that the others must stay as they are.</summary>
    private static readonly Rules.LineState Other = new(163444, "DMSZEKM00392", 1m, 100m, 100m, 100m);

    private static readonly List<Rules.LineState> Before = new() { Booked, Other };

    private static ReceiptLinePriceRequest PriceRequest(decimal price) => new()
    {
        LineId = Booked.Id,
        ExpectedProductSymbol = Symbol,
        ExpectedQuantity = 4m,
        ExpectedPriceNet = 298.81m,
        PriceNet = price,
    };

    private static ReceiptLinePriceRequest ValueRequest(decimal value) => new()
    {
        LineId = Booked.Id,
        ExpectedProductSymbol = Symbol,
        ExpectedQuantity = 4m,
        ExpectedPriceNet = 298.81m,
        ValueNet = value,
    };

    [Fact]
    public void APriceNexoRoundsToTwoDecimalsIsAcceptedAndShownAsRounded()
    {
        var request = PriceRequest(308.8175m);
        var after = new List<Rules.LineState> { Booked with { PriceNet = 308.82m, ValueNet = 1235.28m, ValueGross = 1235.28m }, Other };

        Assert.Empty(Rules.ChangeErrors(Before, after, request));
        Assert.True(Rules.RoundedByNexo(after[0], request));
    }

    [Fact]
    public void APriceNexoKeepsWithFourDecimalsIsNotRounded()
    {
        var request = PriceRequest(308.8175m);
        var after = new List<Rules.LineState> { Booked with { PriceNet = 308.8175m, ValueNet = 1235.27m, ValueGross = 1235.27m }, Other };

        Assert.Empty(Rules.ChangeErrors(Before, after, request));
        Assert.False(Rules.RoundedByNexo(after[0], request));
    }

    [Fact]
    public void AValueIsKeptAndThePriceFollowsIt()
    {
        var request = ValueRequest(1235.27m);
        var after = new List<Rules.LineState> { Booked with { PriceNet = 308.82m, ValueNet = 1235.27m, ValueGross = 1235.27m }, Other };

        Assert.Empty(Rules.ChangeErrors(Before, after, request));
        Assert.False(Rules.RoundedByNexo(after[0], request));
    }

    [Fact]
    public void APriceNexoDidNotTakeIsRefused()
    {
        var errors = Rules.ChangeErrors(Before, Before, PriceRequest(308.82m));

        Assert.Contains(errors, e => e.StartsWith("Nexo kept the net price 298.81"));
    }

    [Fact]
    public void AValueNexoDidNotTakeIsRefused()
    {
        var errors = Rules.ChangeErrors(Before, Before, ValueRequest(1235.27m));

        Assert.Contains(errors, e => e.StartsWith("Nexo kept the net value 1195.24"));
    }

    [Fact]
    public void AFigureFartherThanRoundingIsRefused()
    {
        var after = new List<Rules.LineState> { Booked with { PriceNet = 308.83m, ValueNet = 1235.32m, ValueGross = 1235.32m }, Other };

        var errors = Rules.ChangeErrors(Before, after, PriceRequest(308.8175m));

        Assert.Contains(errors, e => e.StartsWith("Nexo set the net price of line 163443 to 308.83, not 308.8175"));
    }

    [Fact]
    public void AValueNexoMovedIsRefused()
    {
        var after = new List<Rules.LineState> { Booked with { PriceNet = 308.82m, ValueNet = 1235.28m, ValueGross = 1235.28m }, Other };

        var errors = Rules.ChangeErrors(Before, after, ValueRequest(1235.27m));

        Assert.Contains(errors, e => e.StartsWith("Nexo set the net value of line 163443 to 1235.28, not 1235.27"));
    }

    [Fact]
    public void AQuantityChangingWithThePriceIsRefused()
    {
        var after = new List<Rules.LineState> { Booked with { Quantity = 4.0001m, PriceNet = 308.82m, ValueNet = 1235.27m }, Other };

        var errors = Rules.ChangeErrors(Before, after, ValueRequest(1235.27m));

        Assert.Contains(errors, e => e.StartsWith("Line 163443 would change more than its price"));
    }

    [Fact]
    public void AnotherLineChangingIsRefused()
    {
        var after = new List<Rules.LineState> { Booked with { PriceNet = 308.82m, ValueNet = 1235.28m }, Other with { ValueNet = 100.01m } };

        var errors = Rules.ChangeErrors(Before, after, PriceRequest(308.82m));

        Assert.Contains(errors, e => e.StartsWith($"Line {Other.Id} would change"));
    }

    [Fact]
    public void AnotherLineDisappearingOrALineAddedIsRefused()
    {
        var changed = Booked with { PriceNet = 308.82m, ValueNet = 1235.28m };
        var gone = new List<Rules.LineState> { changed };
        var added = new List<Rules.LineState> { changed, Other, Other with { Id = 163445 } };

        Assert.Contains(Rules.ChangeErrors(Before, gone, PriceRequest(308.82m)), e => e.EndsWith("would disappear."));
        Assert.Contains(Rules.ChangeErrors(Before, added, PriceRequest(308.82m)), e => e.StartsWith("A line would be added"));
    }

    [Fact]
    public void ALineNotOnTheReceiptIsRefused()
    {
        var request = PriceRequest(308.82m);
        request.LineId = 999;

        Assert.Equal(new[] { "Line 999 is not on the receipt before and after the change." }, Rules.ChangeErrors(Before, Before, request));
    }

    [Fact]
    public void TheLineAsExpectedPasses()
    {
        Assert.Empty(Rules.LineErrors(Booked, 0m, 0m, PriceRequest(308.82m)));
        Assert.Empty(Rules.LineErrors(Booked, 0m, 0m, ValueRequest(1235.27m)));
    }

    [Fact]
    public void ALineThatIsNotAsExpectedIsRefused()
    {
        var errors = Rules.LineErrors(Booked with { Symbol = "DMSZEKM00392", Quantity = 3m, PriceNet = 300m }, 0m, 0m, PriceRequest(308.82m));

        Assert.Contains(errors, e => e == "Line 163443 holds DMSZEKM00392, not DMSZEKM00391; nothing changed.");
        Assert.Contains(errors, e => e == "Line 163443 has quantity 3, not 4; nothing changed.");
        Assert.Contains(errors, e => e == "Line 163443 has net price 300, not 298.81; nothing changed.");
    }

    [Fact]
    public void ADiscountedLineIsRefused()
    {
        Assert.Contains(Rules.LineErrors(Booked, 0.05m, 0m, PriceRequest(308.82m)), e => e.Contains("has a discount (5.00%"));
        Assert.Contains(Rules.LineErrors(Booked, 0m, 1m, PriceRequest(308.82m)), e => e.Contains("has a discount"));
    }

    [Fact]
    public void TheValueAlreadyThereIsRefused()
    {
        Assert.Contains("The line already has that value.", Rules.LineErrors(Booked, 0m, 0m, ValueRequest(1195.24m)));
    }

    [Theory]
    [InlineData(0, Symbol, "4", "298.81", "308.82", null, "lineId is required.")]
    [InlineData(163443, "", "4", "298.81", "308.82", null, "expectedProductSymbol is required: the product the line holds now.")]
    [InlineData(163443, Symbol, null, "298.81", "308.82", null, "expectedQuantity is required: the line's quantity now, above 0.")]
    [InlineData(163443, Symbol, "0", "298.81", "308.82", null, "expectedQuantity is required: the line's quantity now, above 0.")]
    [InlineData(163443, Symbol, "4", null, "308.82", null, "expectedPriceNet is required: the line's net unit price now, 0 or more.")]
    [InlineData(163443, Symbol, "4", "298.81", null, null, "Send exactly one of priceNet (the new net unit price) and valueNet (the new net value of the line).")]
    [InlineData(163443, Symbol, "4", "298.81", "308.82", "1235.27", "Send exactly one of priceNet (the new net unit price) and valueNet (the new net value of the line).")]
    [InlineData(163443, Symbol, "4", "298.81", "0", null, "priceNet must be above 0.")]
    [InlineData(163443, Symbol, "4", "298.81", null, "-1", "valueNet must be above 0.")]
    [InlineData(163443, Symbol, "4", "298.81", "298.81", null, "The line already has that price.")]
    public void AnIncompleteRequestIsRefusedBeforeTheDocumentOpens(
        int lineId, string expectedSymbol, string? quantity, string? expectedPrice, string? price, string? value, string error)
    {
        var request = new ReceiptLinePriceRequest
        {
            LineId = lineId,
            ExpectedProductSymbol = expectedSymbol,
            ExpectedQuantity = Parse(quantity),
            ExpectedPriceNet = Parse(expectedPrice),
            PriceNet = Parse(price),
            ValueNet = Parse(value),
        };

        Assert.Contains(error, Rules.RequestErrors(request));
    }

    [Fact]
    public void ACompleteRequestPasses()
    {
        Assert.Empty(Rules.RequestErrors(PriceRequest(308.8175m)));
        Assert.Empty(Rules.RequestErrors(ValueRequest(1235.27m)));
        Assert.Equal(Rules.Target.Price, Rules.TargetOf(PriceRequest(308.82m)));
        Assert.Equal(Rules.Target.Value, Rules.TargetOf(ValueRequest(1235.27m)));
    }

    [Fact]
    public void ALineAtZeroMayBePriced()
    {
        var request = PriceRequest(308.82m);
        request.ExpectedPriceNet = 0m;

        Assert.Empty(Rules.RequestErrors(request));
    }

    [Fact]
    public void OnlyAnInternalReceiptIsHandled()
    {
        Assert.Null(Rules.DocumentTypeRefusal("PW"));
        Assert.Contains("POST /api/warehouse-documents/pz-correction", Rules.DocumentTypeRefusal("PZ"));
        Assert.Contains("POST /api/documents/purchase-invoice-correction", Rules.DocumentTypeRefusal("FZ"));
        Assert.Equal("Only an internal receipt (PW) is handled here, this is RW.", Rules.DocumentTypeRefusal("RW"));
        Assert.Equal("Only an internal receipt (PW) is handled here, this is a document without a symbol.", Rules.DocumentTypeRefusal(null));
    }

    [Fact]
    public void TheHeaderMustStayAsItIs()
    {
        var header = new Rules.HeaderState("PW MG/2026/12/39", new DateTime(2026, 12, 15), new DateTime(2026, 12, 15), "MG", 9, null);

        Assert.Empty(Rules.HeaderErrors(header, header with { }));
        Assert.Equal(
            new[] { "The receipt's issue date would change: 2026-12-15 00:00:00 -> 2026-12-16 00:00:00." },
            Rules.HeaderErrors(header, header with { IssueDate = new DateTime(2026, 12, 16) }));
        Assert.Contains(Rules.HeaderErrors(header, header with { Number = "PW MG/2026/12/40", Notes = "x" }),
            e => e == "The receipt's notes would change: none -> x.");
    }

    [Fact]
    public void TheTotalsMoveByTheLineAlone()
    {
        var after = Booked with { PriceNet = 308.82m, ValueNet = 1235.27m, ValueGross = 1235.27m };

        Assert.Empty(Rules.TotalErrors(1195.24m, 1235.27m, 1195.24m, 1235.27m, Booked, after));
        Assert.Equal(2, Rules.TotalErrors(1195.24m, 1235.28m, 1195.24m, 1235.30m, Booked, after).Count);
        Assert.StartsWith("The net total would move by 40.04", Rules.TotalErrors(1195.24m, 1235.28m, 1195.24m, 1235.27m, Booked, after).Single());
    }

    [Fact]
    public void TheCostCorrectionCoversTheReceiptDayToTheLastIssue()
    {
        var pwDay = new DateTime(2026, 12, 15);

        Assert.Null(Rules.CostCorrectionRange(pwDay, Array.Empty<DateTime>()));
        Assert.Equal((pwDay, pwDay), Rules.CostCorrectionRange(pwDay, new[] { new DateTime(2026, 12, 15, 14, 3, 0) }));
        Assert.Equal((pwDay, new DateTime(2026, 12, 17)),
            Rules.CostCorrectionRange(pwDay, new[] { new DateTime(2026, 12, 17), new DateTime(2026, 12, 15) }));
        Assert.Equal((new DateTime(2026, 12, 16), new DateTime(2026, 12, 16)),
            Rules.CostCorrectionRange(null, new[] { new DateTime(2026, 12, 16) }));
    }

    private static decimal? Parse(string? value) =>
        value == null ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
