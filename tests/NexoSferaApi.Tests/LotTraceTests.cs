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
        bool source = true, bool reservation = false, bool returned = false, bool session = false, decimal? free = 5) =>
        LotSwapRules.Check(issue, issueQty, qty, product, warehouse, same, DateTime.Parse(issueDay), DateTime.Parse(targetDay),
            source, reservation, returned, session, free);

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
}
