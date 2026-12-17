using Xunit;
using Rules = NexoSferaApi.Helpers.ReservationRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// COD-5154: release and the reservations listing. ZK 2026/07/3 [113724] ("Częściowa rezerwacja dostaw") was released
/// line by line on 17.12.2026, saved, and still held 28 of DMSUDKS00023_01GL by quantity (the supplementary
/// reservations Nexo creates again at the save); the listing showed none of them.
/// </summary>
public sealed class ReservationRulesTests
{
    private const string Order = "ZK 2026/07/3";
    private const int OrderType = 8;
    private const int InvoiceType = 16;

    private static readonly Rules.Status PartialDelivery = new(31, "Częściowa rezerwacja dostaw", OrderType, false, false, Rules.DeliveryReservationType, 2);
    private static readonly Rules.Status DeliveryReservation = new(30, "Rezerwacja dostaw", OrderType, false, false, Rules.DeliveryReservationType, 1);
    private static readonly Rules.Status NoReservation = new(29, "Bez rezerwacji", OrderType, false, false, null, 0);
    private static readonly Rules.Status Cancelled = new(40, "Anulowane", OrderType, true, false, null, 0);
    private static readonly Rules.Status Closed = new(41, "Zrealizowane", OrderType, false, true, null, 0);
    private static readonly Rules.Status InvoiceWithoutReservation = new(50, "Bez rezerwacji (FS)", InvoiceType, false, false, null, 0);

    private static readonly Rules.Status[] Statuses = { PartialDelivery, DeliveryReservation, NoReservation, Cancelled, Closed, InvoiceWithoutReservation };

    private static Rules.DocumentFacts PartialOrder(decimal held = 28m) =>
        new(true, Rules.DeliveryReservationType, Rules.PartialReservationEffect, PartialDelivery, held);

    private static Rules.DocumentFacts OrderWithoutReservation(Rules.Status? current = null) =>
        new(true, null, 0, current ?? NoReservation, 0m);

    private static readonly Rules.DocumentFacts Invoice = new(false, null, Rules.PartialReservationEffect, InvoiceWithoutReservation, 2m);

    private static readonly Rules.Ask Whole = new(LinesChosen: false, StatusNamed: false);
    private static readonly Rules.Ask Chosen = new(LinesChosen: true, StatusNamed: false);
    private static readonly Rules.Ask WholeWithStatus = new(LinesChosen: false, StatusNamed: true);

    [Fact]
    public void AReservingOrderIsReleasedWholeByItsStatus()
    {
        var (method, refusal) = Rules.ReleaseMethod(Order, PartialOrder(), Whole);

        Assert.Equal(Rules.Method.Status, method);
        Assert.Null(refusal);
    }

    [Fact]
    public void ChosenLinesOfAPartiallyReservingOrderAreRefusedBecauseTheSaveReservesThemAgain()
    {
        var (method, refusal) = Rules.ReleaseMethod(Order, PartialOrder(), Chosen);

        Assert.Null(method);
        Assert.Contains("supplementary quantity reservation", refusal);
        Assert.Contains("Release the whole order", refusal);
    }

    [Fact]
    public void ChosenLinesOfAFullyReservingOrderAreStillReleasedLineByLine()
    {
        var order = new Rules.DocumentFacts(true, Rules.DeliveryReservationType, Rules.ReservationEffect, DeliveryReservation, 8m);

        Assert.Equal(Rules.Method.Lines, Rules.ReleaseMethod(Order, order, Chosen).Method);
        Assert.Contains("send no symbols", Rules.ReleaseMethod(Order, order, new Rules.Ask(true, true)).Refusal);
    }

    [Fact]
    public void AnOrderWithoutReservationTypeOrAnotherDocumentIsReleasedLineByLine()
    {
        Assert.Equal(Rules.Method.Lines, Rules.ReleaseMethod(Order, OrderWithoutReservation(), Chosen).Method);
        Assert.Equal(Rules.Method.Lines, Rules.ReleaseMethod("FS 1/2026", Invoice, Whole).Method);
        Assert.Contains("send no statusId", Rules.ReleaseMethod("FS 1/2026", Invoice, WholeWithStatus).Refusal);
    }

    [Fact]
    public void AnOrderHoldingNothingKeepsItsStatus()
    {
        var (method, refusal) = Rules.ReleaseMethod(Order, PartialOrder(held: 0m), Whole);

        Assert.Null(method);
        Assert.Contains("nothing to release", refusal);
    }

    [Fact]
    public void ACancelledOrClosedOrderIsNeverGivenAnotherStatus()
    {
        var cancelled = new Rules.DocumentFacts(true, Rules.DeliveryReservationType, Rules.PartialReservationEffect, Cancelled, 2m);
        var closed = new Rules.DocumentFacts(true, Rules.DeliveryReservationType, Rules.PartialReservationEffect, Closed, 2m);
        var unreadable = new Rules.DocumentFacts(true, Rules.DeliveryReservationType, Rules.PartialReservationEffect, null, 2m);

        Assert.Contains("would undo that", Rules.ReleaseMethod(Order, cancelled, Whole).Refusal);
        Assert.Contains("would reopen it", Rules.ReleaseMethod(Order, closed, Whole).Refusal);
        Assert.Contains("could not be read", Rules.ReleaseMethod(Order, unreadable, Whole).Refusal);
        Assert.Contains("would undo that", Rules.RestoreMethod(Order, OrderWithoutReservation(Cancelled), WholeWithStatus).Refusal);
        Assert.Contains("would reopen it", Rules.RestoreMethod(Order, OrderWithoutReservation(Closed), WholeWithStatus).Refusal);
    }

    [Fact]
    public void AnOrderWithoutReservationTypeIsRestoredOnlyWithAReservingStatus()
    {
        Assert.Contains("restore it with statusId", Rules.RestoreMethod(Order, OrderWithoutReservation(), Whole).Refusal);
        Assert.Equal(Rules.Method.Status, Rules.RestoreMethod(Order, OrderWithoutReservation(), WholeWithStatus).Method);
        Assert.Contains("send no symbols", Rules.RestoreMethod(Order, OrderWithoutReservation(), new Rules.Ask(true, true)).Refusal);
    }

    [Fact]
    public void AReservingOrderOrAnotherDocumentIsRestoredLineByLine()
    {
        Assert.Equal(Rules.Method.Lines, Rules.RestoreMethod(Order, PartialOrder(), Chosen).Method);
        Assert.Equal(Rules.Method.Lines, Rules.RestoreMethod("FS 1/2026", Invoice, Whole).Method);
        Assert.Contains("already reserves", Rules.RestoreMethod(Order, PartialOrder(), WholeWithStatus).Refusal);
        Assert.Contains("only a customer order", Rules.RestoreMethod("FS 1/2026", Invoice, WholeWithStatus).Refusal);
    }

    [Fact]
    public void TheReleaseStatusReservesNothingAndNeitherCancelsNorCloses()
    {
        var choice = Rules.ChooseStatus(Order, OrderType, Statuses, null, reserving: false);

        Assert.Null(choice.Error);
        Assert.Equal(NoReservation, choice.Chosen);
        Assert.Equal(new[] { NoReservation }, choice.Candidates);
    }

    [Fact]
    public void TwoStatusesWithoutReservationNeedOneNamed()
    {
        var other = new Rules.Status(28, "Oczekuje", OrderType, false, null, null, null);
        var statuses = Statuses.Append(other).ToList();

        var unnamed = Rules.ChooseStatus(Order, OrderType, statuses, null, reserving: false);
        var named = Rules.ChooseStatus(Order, OrderType, statuses, 28, reserving: false);
        var wrong = Rules.ChooseStatus(Order, OrderType, statuses, PartialDelivery.Id, reserving: false);

        Assert.Null(unnamed.Chosen);
        Assert.Equal("statusId: Nexo has 2 statuses without reservation for ZK 2026/07/3's type (28 Oczekuje, 29 Bez rezerwacji); name one.", unnamed.Error);
        Assert.Equal(other, named.Chosen);
        Assert.Null(wrong.Chosen);
        Assert.Contains("statusId 31: not a status without reservation", wrong.Error);
    }

    [Fact]
    public void TheRestoreStatusIsAReservingOneOfTheOrderType()
    {
        var unnamed = Rules.ChooseStatus(Order, OrderType, Statuses, null, reserving: true);
        var named = Rules.ChooseStatus(Order, OrderType, Statuses, PartialDelivery.Id, reserving: true);

        Assert.Equal(new[] { DeliveryReservation, PartialDelivery }, unnamed.Candidates);
        Assert.Null(unnamed.Chosen);
        Assert.Equal(PartialDelivery, named.Chosen);
    }

    [Fact]
    public void AnUnreadableDocumentTypeChoosesNoStatus()
    {
        var choice = Rules.ChooseStatus(Order, null, Statuses, null, reserving: false);

        Assert.Null(choice.Chosen);
        Assert.Contains("Konfiguracja.TypDokumentu", choice.Error);
    }

    [Fact]
    public void ALineReleasedButStillHeldAfterTheSaveIsReported()
    {
        var after = new[]
        {
            new Rules.LineHold(1001, 3, "DMSUDKS00023_01GL", 0m, 0m, 4m),
            new Rules.LineHold(1002, 4, "DMSUDKS00023_01GL", 0m, 0m, 0m),
            new Rules.LineHold(1003, 5, "DMSUDKS00023_0801", 1m, 0m, 0m),
        };

        var notReleased = Rules.NotReleased(after, new[] { 1001, 1002 });

        Assert.Equal(new[] { "LP 3 DMSUDKS00023_01GL: still holds supplementary 4 after the save." }, notReleased);
    }

    [Fact]
    public void CountersThatDidNotDropByWhatWasReleasedAreReported()
    {
        // ZK 2026/07/3 on 17.12: the release was saved and 28 of DMSUDKS00023_01GL stayed reserved by quantity.
        var before = new Dictionary<int, Rules.ProductCounters>
        {
            [7001] = new(7001, "DMSUDKS00023_01GL", 28m, 0m),
            [7002] = new(7002, "DMSUDKS00023_0801", 1m, 0m),
        };
        var after = new Dictionary<int, Rules.ProductCounters>
        {
            [7001] = new(7001, "DMSUDKS00023_01GL", 28m, 0m),
            [7002] = new(7002, "DMSUDKS00023_0801", 0m, 0m),
        };
        var released = new Dictionary<int, decimal> { [7001] = 28m, [7002] = 1m };

        Assert.Equal(
            new[] { "DMSUDKS00023_01GL (product 7001): the released lines held 28, the stock counters dropped by 0 (28 → 28); 28 is still reserved." },
            Rules.CountersNotReleased(before, after, released));
        Assert.Empty(Rules.CountersNotReleased(before, new Dictionary<int, Rules.ProductCounters>(), released));
    }

    [Fact]
    public void ALineByLineReleaseOfAReservingDocumentWithASupplementaryReservationIsRefused()
    {
        var lines = new[]
        {
            new Rules.LineHold(1, 1, "DMSUDKP00106", 0m, 0m, 2m),
            new Rules.LineHold(2, 2, "DMSUDKP01983_0114", 4m, 0m, 0m),
        };
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var other = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dmsudkp01983_0114" };

        Assert.Equal(
            "FS 1/2026 still reserves (stock effect 2); Nexo gives a released line its supplementary reservation back when " +
            "the document is saved: LP 1 DMSUDKP00106 (supplementary 2). Give it a status without reservation in Subiekt.",
            Rules.SupplementaryComesBack("FS 1/2026", 2, lines, all));
        Assert.Null(Rules.SupplementaryComesBack("FS 1/2026", 2, lines, other));
        Assert.Null(Rules.SupplementaryComesBack("ZK 2026/05/6", 0, lines, all));
    }

    [Fact]
    public void ListedReservationsMatchingTheCountersPass()
    {
        var listed = new Dictionary<int, decimal> { [7001] = 28m, [7002] = 2m };
        var counters = new Dictionary<int, Rules.ProductCounters>
        {
            [7001] = new(7001, "DMSUDKS00023_01GL", 28m, 0m),
            [7002] = new(7002, "DMSUDKP00106", 1m, 1m),
        };

        Assert.Empty(Rules.ChecksumErrors(listed, counters, new Dictionary<int, string?>(), null));
    }

    [Fact]
    public void ReservationsTheListingMissesAreAnErrorNotAShortList()
    {
        // The old listing read only PozycjeDokumentu.Rezerwacja of ZK: none of the 28 supplementary pieces.
        var listed = new Dictionary<int, decimal> { [7002] = 2m };
        var counters = new Dictionary<int, Rules.ProductCounters>
        {
            [7001] = new(7001, "DMSUDKS00023_01GL", 28m, 0m),
            [7002] = new(7002, "DMSUDKP00106", 2m, 0m),
        };

        var errors = Rules.ChecksumErrors(listed, counters, new Dictionary<int, string?>(), null);

        Assert.Equal(new[]
        {
            "DMSUDKS00023_01GL (product 7001): reservations listed 0, stock counters 28 (by quantity 28, by delivery 0).",
        }, errors);
    }

    [Fact]
    public void AReservationWithoutCountersIsAnErrorTooAndTheProductFilterNarrowsTheCheck()
    {
        var listed = new Dictionary<int, decimal> { [7001] = 1m, [7003] = 5m };
        var counters = new Dictionary<int, Rules.ProductCounters> { [7001] = new(7001, "A", 1m, 0m) };
        var symbols = new Dictionary<int, string?> { [7003] = "KWEUDRH02882_2" };

        Assert.Equal(
            new[] { "KWEUDRH02882_2 (product 7003): reservations listed 5, stock counters 0 (by quantity 0, by delivery 0)." },
            Rules.ChecksumErrors(listed, counters, symbols, null));
        Assert.Empty(Rules.ChecksumErrors(listed, counters, symbols, 7001));
    }

    [Fact]
    public void ALineDescribesWhatItHolds()
    {
        Assert.Equal("delivery 2, stock 1.5, supplementary 4", Rules.Describe(new Rules.LineHold(1, 1, "X", 2m, 1.5m, 4m)));
        Assert.Equal("nothing", Rules.Describe(new Rules.LineHold(1, 1, "X", 0m, 0m, 0m)));
    }

    [Fact]
    public void AnOpenReservationIsNeverNegative()
    {
        Assert.Equal(2m, Rules.OpenQuantity(6m, 4m));
        Assert.Equal(0m, Rules.OpenQuantity(4m, 6m));
        Assert.Equal(0m, Rules.OpenQuantity(null, null));
    }
}
