using NexoSferaApi.Controllers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>Lot trace grouping and the lot swap checks (no Nexo needed).</summary>
public sealed class LotTraceTests
{
    private static LotTraceReceiptDto Receipt(int id, string day, decimal qty, string doc) =>
        new() { ReceiptId = id, Date = DateTime.Parse(day), Quantity = qty, Documents = doc };

    private static LotTraceIssueDto Issue(int id, string day, decimal qty, int? source, string? doc = null, string? reservation = null) =>
        new()
        {
            IssueId = id, Date = DateTime.Parse(day), Quantity = qty, SourceReceiptId = source,
            IssueDocuments = doc, ReservationDocuments = reservation, IsReservation = doc == null && reservation != null
        };

    [Fact]
    public void IssuesSitUnderTheReceiptTheyTookAndTheRestIsWhatIsLeft()
    {
        var trace = LotTrace.Build("03973", "MG",
            new[] { Receipt(1, "2024-05-16", 3, "PZ MG/2024/05/57"), Receipt(2, "2026-02-16", 5, "PZ MG/2026/02/17") },
            new[]
            {
                Issue(10, "2026-02-17", 2, 1, "RW MG/2026/02/1"),
                Issue(11, "2026-02-18", 1, 1, "WZ MG/2026/02/19"),
                Issue(12, "2026-02-18", 2, 2, "WZ MG/2026/02/19")
            });

        Assert.Equal(new[] { 10, 11 }, trace.Receipts[0].Issues.Select(i => i.IssueId));
        Assert.Equal(0m, trace.Receipts[0].Remaining);
        Assert.Equal(3m, trace.Receipts[1].Remaining);
        Assert.Empty(trace.IssuesWithoutKnownReceipt);
    }

    [Fact]
    public void AReservationHoldsADeliveryWithoutAnIssueDocument()
    {
        var trace = LotTrace.Build("03973", "MG", new[] { Receipt(1, "2024-05-16", 3, "PZ") },
            new[] { Issue(20, "2024-06-01", 3, 1, null, "ZK 2024/05/9") });

        var held = Assert.Single(trace.Receipts[0].Issues);
        Assert.True(held.IsReservation);
        Assert.Equal("ZK 2024/05/9", held.ReservationDocuments);
        Assert.Equal(0m, trace.Receipts[0].Remaining);
    }

    [Fact]
    public void AnIssueFromAnotherWarehouseReceiptIsListedApart()
    {
        var trace = LotTrace.Build("03973", "MG", new[] { Receipt(1, "2024-05-16", 3, "PZ") },
            new[] { Issue(30, "2024-06-01", 1, 99, "MM"), Issue(31, "2024-06-01", 1, null, "RW") });

        Assert.Equal(new[] { 30, 31 }, trace.IssuesWithoutKnownReceipt.Select(i => i.IssueId));
        Assert.Equal(3m, trace.Receipts[0].Remaining);
    }

    private static string? Check(bool issue = true, decimal issueQty = 2, decimal qty = 2, bool product = true,
        bool warehouse = true, bool same = false, string issueDay = "2026-02-17 10:00", string targetDay = "2026-02-16 09:00",
        bool source = true, bool reservation = false, bool returned = false, bool session = false, decimal? free = 5,
        int corrections = 0, bool moveReservation = false, bool moveReturn = false) =>
        LotSwapRules.Check(issue, issueQty, qty, product, warehouse, same, DateTime.Parse(issueDay), DateTime.Parse(targetDay),
            source, reservation, returned, session, free, corrections, moveReservation, moveReturn);

    // WZ MG/2026/09/10 (4.09.2026) issued 3 helmets KIXUDRH01372 from PZ MG/2024/11/32 (row 128999), and KWZ MG/2026/09/3
    // (10.09.2026) returned them in full (receipt 116618, untouched); ILUO FS 24/12/00105 (27.12.2024) needs that delivery.
    private static ReturnReceiptFacts HelmetReturn(decimal qty = 3, int? zwrot = 100037, string day = "2026-09-10",
        decimal taken = 0, int id = 116618) => new(id, qty, DateTime.Parse(day), 128999, zwrot, taken);

    [Fact]
    public void AReturnedIssueStaysWithoutTheFlag() => Assert.Contains("moveReturn=true", Check(returned: true));

    [Fact]
    public void AReturnedIssuePassesTheSwapChecksWithTheFlag() => Assert.Null(Check(returned: true, moveReturn: true));

    [Fact]
    public void AnIssueReturnedInFullByOneReturnMovesWithIt() =>
        Assert.Null(ReturnMoveRules.Check(3, new[] { HelmetReturn() }));

    [Fact]
    public void AnIssueWithoutReturnsNeedsNothingMore() => Assert.Null(ReturnMoveRules.Check(3, Array.Empty<ReturnReceiptFacts>()));

    [Fact]
    public void AReturnInTwoReceiptsOfOneDayMovesToo() =>
        Assert.Null(ReturnMoveRules.Check(3, new[] { HelmetReturn(qty: 2), HelmetReturn(qty: 1, id: 116620) }));

    [Theory]
    [InlineData("part returned", "not returned in full")]
    [InlineData("transfer", "without a return")]
    [InlineData("two returns", "one Zwrot")]
    [InlineData("two days", "different dates")]
    [InlineData("taken", "took 1")]
    [InlineData("kk", "cost-correction")]
    public void AReturnMoveIsRefusedWhenItCannotBeRight(string why, string message)
    {
        var refusal = why switch
        {
            "part returned" => ReturnMoveRules.Check(3, new[] { HelmetReturn(qty: 2) }),
            "transfer" => ReturnMoveRules.Check(3, new[] { HelmetReturn(zwrot: null) }),
            "two returns" => ReturnMoveRules.Check(3, new[] { HelmetReturn(qty: 2), HelmetReturn(qty: 1, zwrot: 100038, id: 116620) }),
            "two days" => ReturnMoveRules.Check(3, new[] { HelmetReturn(qty: 2), HelmetReturn(qty: 1, day: "2026-09-11", id: 116620) }),
            "taken" => ReturnMoveRules.Check(3, new[] { HelmetReturn(taken: 1) }),
            _ => ReturnMoveRules.Check(3, new[] { HelmetReturn() }, returnCostCorrectionRows: 1)
        };

        Assert.Contains(message, refusal);
    }

    // ZK 2026/07/3 (16.07.2026) reserved 17 of DMSUDKS00023_01GL on PW MG/2024/04/26, so PA 24/07/000055 had none.
    [Fact]
    public void AReservationRowMovesWhenAskedTo() =>
        Assert.Null(Check(issue: false, reservation: true, moveReservation: true));

    [Fact]
    public void AReservationRowStaysWithoutTheFlag() =>
        Assert.Contains("moveReservation=true", Check(issue: false, reservation: true));

    [Fact]
    public void AnIssueRealizingAReservationStaysEvenWithTheFlag() =>
        Assert.Contains("realizes a reservation", Check(issue: true, reservation: true, moveReservation: true));

    [Fact]
    public void AReservationRowFollowsTheIssueRules()
    {
        Assert.NotNull(Check(issue: false, reservation: true, moveReservation: true, targetDay: "2026-02-18"));
        Assert.NotNull(Check(issue: false, reservation: true, moveReservation: true, free: 1));
        Assert.NotNull(Check(issue: false, reservation: true, moveReservation: true, session: true));
    }

    // WZ MG/2026/04/6, issue 126249: a KK row points at it, so Nexo refused the delete that Wycofaj makes.
    [Fact]
    public void AWholeIssueWithCostCorrectionsCanMove() => Assert.Null(Check(issueQty: 1, qty: 1, corrections: 1));

    [Fact]
    public void PartOfAnIssueWithCostCorrectionsIsRefused() =>
        Assert.Contains("cost-correction", Check(issueQty: 2, qty: 1, corrections: 1));

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, true, true)]
    [InlineData(1, false, false)]
    public void AnApplyChangesKkDocumentsOnlyWhenAskedTo(int rows, bool withdraw, bool passes) =>
        Assert.Equal(passes, LotSwapRules.CostCorrectionGate(rows, withdraw) == null);

    [Fact]
    public void ASwapToAnEarlierReceiptOfTheSameCardPasses() => Assert.Null(Check());

    [Fact]
    public void ASwapToAnEarlierTimeTheSameDayPasses() => Assert.Null(Check(targetDay: "2026-02-17 08:00"));

    [Fact]
    public void ASwapToALaterTimeTheSameDayIsRefused() => Assert.NotNull(Check(targetDay: "2026-02-17 11:00"));

    [Theory]
    [InlineData("not an issue")]
    [InlineData("too much")]
    [InlineData("other product")]
    [InlineData("other warehouse")]
    [InlineData("same receipt")]
    [InlineData("later receipt")]
    [InlineData("no source")]
    [InlineData("realizes a reservation")]
    [InlineData("returned")]
    [InlineData("session disposition")]
    [InlineData("target short")]
    public void ASwapIsRefusedWhenItCannotBeRight(string why)
    {
        var refusal = why switch
        {
            "not an issue" => Check(issue: false),
            "too much" => Check(qty: 3),
            "other product" => Check(product: false),
            "other warehouse" => Check(warehouse: false),
            "same receipt" => Check(same: true),
            "no source" => Check(source: false),
            "realizes a reservation" => Check(reservation: true),
            "returned" => Check(returned: true),
            "session disposition" => Check(session: true),
            "target short" => Check(free: 1),
            _ => Check(targetDay: "2026-02-18")
        };

        Assert.NotNull(refusal);
    }

    // WZ 32 issued 3 from two old deliveries and was returned in full the same day; WZ 34 issued 3 from PZ 2026/09/53.
    private static readonly DateTime Day = DateTime.Parse("2026-09-18");

    private static IssueFacts Returned(int id, decimal qty, int source, int wydanie = 32) =>
        new(id, qty, Day, source, DateTime.Parse("2024-05-16"), wydanie, 3973, 1, false, false);

    private static IssueFacts Reissue(decimal qty = 3, string receiptDay = "2026-09-16", int source = 53, int wydanie = 34,
        bool reservation = false, int product = 3973) =>
        new(129356, qty, Day, source, DateTime.Parse(receiptDay), wydanie, product, 1, reservation, false);

    private static ReturnReceiptFacts Back(int id, decimal qty, int ofIssue, int? zwrot = 7, decimal taken = 0, string? day = null) =>
        new(id, qty, day == null ? Day : DateTime.Parse(day), ofIssue, zwrot, taken);

    private static string? CheckReissue(IssueFacts? reissue = null, IReadOnlyList<ReturnReceiptFacts>? returns = null,
        IReadOnlyList<IssueFacts>? returned = null, bool reissueReturned = false, int corrections = 0,
        IReadOnlyList<IssueFacts>? reissueRows = null) =>
        ReturnedReissueRules.Check(
            returned ?? new[] { Returned(1, 1, 10), Returned(2, 2, 11) },
            returns ?? new[] { Back(101, 1, 1), Back(102, 2, 2) },
            reissueRows ?? new[] { reissue ?? Reissue() },
            reissueReturned,
            corrections);

    // Silencer MSKSRWT01438: WZ 2026/11/39 issued 1 from PZ 2024/05/31 (109947) and 1 from PZ 2026/11/38 (117042), was
    // returned in full by KWZ MG/2026/11/1 (return receipts 117125, 117126), and WZ 2026/11/40 issued 1 from PZ 2026/11/38
    // and 1 from return receipt 117126. The returned position can take both pieces of PZ 2026/11/38 once the reissue
    // gives back its two rows, which frees PZ 2024/05/31 for its own day.
    private static readonly DateTime SilencerDay = DateTime.Parse("2026-11-25");

    private static IssueFacts SilencerRow(int id, int source, string receiptDay, int wydanie, decimal qty = 1) =>
        new(id, qty, SilencerDay, source, DateTime.Parse(receiptDay), wydanie, 1438, 1, false, false);

    private static readonly IssueFacts[] SilencerReturned =
    {
        SilencerRow(130787, 109947, "2024-05-13", 39),
        SilencerRow(130788, 117042, "2026-11-17", 39),
    };

    private static ReturnReceiptFacts SilencerBack(int id, int ofIssue, decimal taken) =>
        new(id, 1, SilencerDay, ofIssue, 100055, taken);

    private static string? CheckSilencer(IReadOnlyList<IssueFacts>? reissueRows = null,
        IReadOnlyList<ReturnReceiptFacts>? returns = null, IReadOnlyList<IssueFacts>? returned = null) =>
        ReturnedReissueRules.Check(
            returned ?? SilencerReturned,
            returns ?? new[] { SilencerBack(117125, 130787, 0), SilencerBack(117126, 130788, 1) },
            reissueRows ?? new[] { SilencerRow(130799, 117042, "2026-11-17", 40), SilencerRow(130802, 117126, "2026-11-25", 40) },
            false);

    [Fact]
    public void AReissueOnItsDeliveryAndOnTheReturnCanBeUntangled() => Assert.Null(CheckSilencer());

    [Theory]
    [InlineData("return taken by another issue")]
    [InlineData("reissue only on the return")]
    [InlineData("reissue on two deliveries")]
    [InlineData("delivery too small")]
    [InlineData("reissue rows of two positions")]
    [InlineData("reissue rows on different days")]
    public void ASplitReissueIsRefusedWhenItCannotBeRight(string why)
    {
        var refusal = why switch
        {
            "return taken by another issue" => CheckSilencer(
                reissueRows: new[] { SilencerRow(130799, 117042, "2026-11-17", 40, qty: 2) }),
            "reissue only on the return" => CheckSilencer(
                reissueRows: new[] { SilencerRow(130801, 117125, "2026-11-25", 40), SilencerRow(130802, 117126, "2026-11-25", 40) },
                returns: new[] { SilencerBack(117125, 130787, 1), SilencerBack(117126, 130788, 1) }),
            "reissue on two deliveries" => CheckSilencer(
                reissueRows: new[] { SilencerRow(130799, 117042, "2026-11-17", 40), SilencerRow(130800, 116651, "2026-09-09", 40) },
                returns: new[] { SilencerBack(117125, 130787, 0), SilencerBack(117126, 130788, 0) }),
            "delivery too small" => CheckSilencer(
                returned: new[] { SilencerRow(130787, 109947, "2024-05-13", 39), SilencerRow(130788, 116651, "2026-09-09", 39) }),
            "reissue rows of two positions" => CheckSilencer(
                reissueRows: new[] { SilencerRow(130799, 117042, "2026-11-17", 40), SilencerRow(130802, 117126, "2026-11-25", 41) }),
            _ => CheckSilencer(
                reissueRows: new[]
                {
                    SilencerRow(130799, 117042, "2026-11-17", 40),
                    SilencerRow(130802, 117126, "2026-11-25", 40) with { Date = SilencerDay.AddDays(1) },
                }),
        };

        Assert.NotNull(refusal);
    }

    [Fact]
    public void AFullyReturnedPositionCanTakeOverTheReissueDelivery() => Assert.Null(CheckReissue());

    [Fact]
    public void AReturnedReissueWithCostCorrectionsIsRefused() =>
        Assert.Contains("cost-correction", CheckReissue(corrections: 2));

    [Theory]
    [InlineData("partly returned")]
    [InlineData("two returns")]
    [InlineData("return taken")]
    [InlineData("return dates differ")]
    [InlineData("return after reissue")]
    [InlineData("quantities differ")]
    [InlineData("reissue receipt later")]
    [InlineData("same position")]
    [InlineData("other product")]
    [InlineData("reissue reservation")]
    [InlineData("reissue returned")]
    [InlineData("reissue on returned delivery")]
    [InlineData("two positions")]
    public void AReturnedReissueSwapIsRefusedWhenItCannotBeRight(string why)
    {
        var refusal = why switch
        {
            "partly returned" => CheckReissue(returns: new[] { Back(101, 1, 1), Back(102, 1, 2) }, reissue: Reissue(qty: 3)),
            "two returns" => CheckReissue(returns: new[] { Back(101, 1, 1, zwrot: 7), Back(102, 2, 2, zwrot: 8) }),
            "return taken" => CheckReissue(returns: new[] { Back(101, 1, 1), Back(102, 2, 2, taken: 1) }),
            "return dates differ" => CheckReissue(returns: new[] { Back(101, 1, 1), Back(102, 2, 2, day: "2026-09-19") }),
            "return after reissue" => CheckReissue(returns: new[] { Back(101, 1, 1, day: "2026-09-18 10:00"), Back(102, 2, 2, day: "2026-09-18 10:00") }),
            "quantities differ" => CheckReissue(reissue: Reissue(qty: 21)),
            "reissue receipt later" => CheckReissue(reissue: Reissue(receiptDay: "2026-09-18 08:00")),
            "same position" => CheckReissue(reissue: Reissue(wydanie: 32)),
            "other product" => CheckReissue(reissue: Reissue(product: 4000)),
            "reissue reservation" => CheckReissue(reissue: Reissue(reservation: true)),
            "reissue returned" => CheckReissue(reissueReturned: true),
            "reissue on returned delivery" => CheckReissue(reissue: Reissue(source: 101)),
            _ => CheckReissue(returned: new[] { Returned(1, 1, 10), Returned(2, 2, 11, wydanie: 33) })
        };

        Assert.NotNull(refusal);
    }

    /// <summary>The SQL aggregate: a null branch is a document without a unit (fourth field "0").</summary>
    private static string Entries(params (string Number, string Symbol, string? Branch)[] documents) =>
        string.Join(LotTrace.RecordSeparator, documents.Select(d =>
            string.Join(LotTrace.FieldSeparator, d.Number, d.Symbol, d.Branch ?? "", d.Branch == null ? LotTrace.NoUnit : "1")));

    [Fact]
    public void AKeyWithoutBranchesSeesTheNumbersAsBefore()
    {
        var aggregated = Entries(("WZ MG/2026/02/19", "WZ", "DMs"), ("RW MG/2026/02/1", "RW", "IT"), ("PZ 1", "PZ", null));

        Assert.Equal("WZ MG/2026/02/19, RW MG/2026/02/1, PZ 1", LotTrace.Documents(aggregated, Array.Empty<string>()));
        Assert.Null(LotTrace.Documents(null, Array.Empty<string>()));
    }

    [Fact]
    public void ALimitedKeySeesAnotherBranchsDocumentOnlyByItsType()
    {
        var aggregated = Entries(("WZ MG/2026/02/19", "WZ", "DMs"), ("RW MG/2026/02/1", "RW", "IT"), ("PZ 1", "PZ", null));

        // PZ 1 has no unit: it belongs to no branch, so every key reads it.
        Assert.Equal(
            "WZ MG/2026/02/19, RW in a branch this API key was not granted, PZ 1",
            LotTrace.Documents(aggregated, new[] { "DMs" }));
    }

    [Fact]
    public void AnEntryWhoseFieldsCannotBeReadIsHiddenFromALimitedKey()
    {
        // A unit without a symbol (or one the join missed): "1" with an empty symbol stays closed.
        var unitWithoutSymbol = string.Join(LotTrace.FieldSeparator, "WZ 7", "WZ", "", "1");
        Assert.Equal("WZ in a branch this API key was not granted", LotTrace.Documents(unitWithoutSymbol, new[] { "DMs" }));
        Assert.Equal("WZ 7", LotTrace.Documents(unitWithoutSymbol, Array.Empty<string>()));
        // Three fields only (no unit flag): closed.
        Assert.Equal("WZ in a branch this API key was not granted",
            LotTrace.Documents(string.Join(LotTrace.FieldSeparator, "WZ 8", "WZ", ""), new[] { "DMs" }));

        Assert.Equal("a document in a branch this API key was not granted", LotTrace.Documents("FS 1/2026", new[] { "DMs" }));
        Assert.Equal("FS 1/2026", LotTrace.Documents("FS 1/2026", Array.Empty<string>()));
    }
}
