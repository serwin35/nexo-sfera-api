using NexoSferaApi.Helpers;
using Xunit;
using Candidate = NexoSferaApi.Helpers.DocumentByNumber.Candidate;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>GET by-number/{number}</c> without the SDK (<see cref="DocumentByNumber"/>): the full number is compared exactly
/// (letter case and surrounding blanks aside), never as a substring, and several matches are a conflict, not a pick.
/// </summary>
public sealed class DocumentByNumberTests
{
    private static readonly string[] NoBranches = Array.Empty<string>();

    [Theory]
    [InlineData("FS 2024/07/7", "FS 2024/07/7")]
    [InlineData("  FS 2024/07/7 ", "FS 2024/07/7")]
    [InlineData("FS 2024%2F07%2F7", "FS 2024/07/7")]
    [InlineData("FS 2024%2f07%2f7", "FS 2024/07/7")]
    public void TheRouteValueIsReadAsTheFullNumber(string routeValue, string expected)
    {
        Assert.Equal(expected, DocumentByNumber.Normalize(routeValue));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankNumberIsNoNumber(string? routeValue)
    {
        Assert.Null(DocumentByNumber.Normalize(routeValue));
    }

    [Fact]
    public void ANumberThatOnlyContainsTheOneAskedForIsNotAMatch()
    {
        var lookup = DocumentByNumber.Decide("FS 2024/07/7",
            new[] { new Candidate(77, "FS 2024/07/77", null), new Candidate(170, "FS 2024/07/7/IT", null) }, NoBranches);

        Assert.Equal(DocumentByNumber.Status.NotFound, lookup.Status);
        Assert.Null(lookup.Id);
    }

    [Fact]
    public void TheExactNumberIsFoundAmongLongerOnes()
    {
        var lookup = DocumentByNumber.Decide("FS 2024/07/7",
            new[] { new Candidate(77, "FS 2024/07/77", null), new Candidate(7, "FS 2024/07/7", null) }, NoBranches);

        Assert.Equal(DocumentByNumber.Status.Found, lookup.Status);
        Assert.Equal(7, lookup.Id);
    }

    [Fact]
    public void LetterCaseAndSurroundingBlanksAreIgnored()
    {
        var lookup = DocumentByNumber.Decide("fs 2025/03/1/it", new[] { new Candidate(12, "FS 2025/03/1/IT ", null) }, NoBranches);

        Assert.Equal(DocumentByNumber.Status.Found, lookup.Status);
        Assert.Equal(12, lookup.Id);
    }

    [Fact]
    public void SeveralDocumentsWithTheNumberAreAConflictListedById()
    {
        var lookup = DocumentByNumber.Decide("ZK 1/2024",
            new[] { new Candidate(31, "ZK 1/2024", "IT"), new Candidate(30, "ZK 1/2024", "DMs"), new Candidate(30, "ZK 1/2024", "DMs") },
            NoBranches);

        Assert.Equal(DocumentByNumber.Status.Ambiguous, lookup.Status);
        Assert.Null(lookup.Id);
        Assert.Equal(new[] { 30, 31 }, lookup.Matches.Select(m => m.Id));
        Assert.Equal(new[] { "id 30: ZK 1/2024 (branch DMs)", "id 31: ZK 1/2024 (branch IT)" }, DocumentByNumber.Describe(lookup.Matches));
    }

    [Fact]
    public void ADocumentOutsideTheKeysBranchesIsNotACandidate()
    {
        var candidates = new[] { new Candidate(30, "ZK 1/2024", "DMs"), new Candidate(31, "ZK 1/2024", "IT") };

        var lookup = DocumentByNumber.Decide("ZK 1/2024", candidates, new[] { "IT" });
        Assert.Equal(DocumentByNumber.Status.Found, lookup.Status);
        Assert.Equal(31, lookup.Id);

        var none = DocumentByNumber.Decide("ZK 1/2024", candidates, new[] { "XX" });
        Assert.Equal(DocumentByNumber.Status.NotFound, none.Status);
    }

    [Fact]
    public void TheMessagesNameTheNumberAndTheRule()
    {
        Assert.Equal(
            "Offer OE 3/2024: not found (the full number is compared exactly, ignoring letter case), or not in a branch this API key was granted.",
            DocumentByNumber.NotFound(DocumentByNumber.Kind.Offer, "OE 3/2024"));
        Assert.Equal(
            "Customer order number ZK 1/2024 is carried by 2 documents; nothing was picked. Read the one you mean by id.",
            DocumentByNumber.Ambiguous(DocumentByNumber.Kind.CustomerOrder, "ZK 1/2024", 2));
    }
}
