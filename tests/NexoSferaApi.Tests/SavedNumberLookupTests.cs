using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// Which saved documents hold a reserved number after <c>Zapisz()</c> threw. Only an answer that provably covers the saved
/// row may be "none" (the number is then given back): the full-number text, the document's own id, and the numbering
/// counter with the sequence number must all have been read and found nothing. Any read that could not run is doubt:
/// null, the outcome stays unknown and the number is kept.
/// </summary>
public sealed class SavedNumberLookupTests
{
    [Fact]
    public void ADocumentFoundByItsFullNumberIsTheAnswer()
    {
        Assert.Equal(new[] { 120731 }, SavedNumberLookup.Decide(new[] { 120731 }, null, null));
        Assert.Equal(new[] { 7, 9 }, SavedNumberLookup.Decide(new[] { 7, 9 }, null, Array.Empty<int>()));
    }

    [Fact]
    public void TheDocumentsOwnRowFoundByIdIsSavedWhateverItsNumberText()
    {
        // The full-number text may be written differently from the preview; the row with the in-memory id is this document.
        Assert.Equal(new[] { 120731 }, SavedNumberLookup.Decide(Array.Empty<int>(), 120731, null));
    }

    [Fact]
    public void ADocumentHoldingTheSameCounterAndSequenceIsTheAnswer()
    {
        Assert.Equal(new[] { 55 }, SavedNumberLookup.Decide(Array.Empty<int>(), null, new[] { 55 }));
    }

    [Fact]
    public void NoneOnlyWhenTheCounterCheckRanToo()
    {
        Assert.Empty(SavedNumberLookup.Decide(Array.Empty<int>(), null, Array.Empty<int>())!);
        // Counter or sequence unknown: the text alone does not prove the number is free, so the outcome stays unknown.
        Assert.Null(SavedNumberLookup.Decide(Array.Empty<int>(), null, null));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", null, true)]
    [InlineData(" ", "", true)]
    [InlineData("IT", "IT", true)]
    [InlineData("it", "IT", true)]
    [InlineData("IT", null, false)]
    [InlineData(null, "IT", false)]
    [InlineData("IT", "KR", false)]
    public void AnEmptyExtensionIsNoExtension(string? stored, string? reserved, bool same)
    {
        Assert.Equal(same, SavedNumberLookup.SameExtension(stored, reserved));
    }

    [Fact]
    public void TheLookupNeverSearchesEveryBranchOrGuessesTheNumber()
    {
        // Source scan (comments aside): an unknown branch is doubt (null), never "any branch"; the counter query
        // compares the numbering counter and the sequence number, not the text.
        var code = string.Join("\n", File.ReadAllLines(Path.Combine(SourceRoot(), "Helpers", "SavedNumberLookup.cs"))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.DoesNotContain("branchId == null ||", code);
        Assert.Contains("target.BranchId is not int branchId", code);
        Assert.Contains("d.NumerWewnetrzny.IdLicznika == counter && d.NumerWewnetrzny.Numer == sequence", code);
        Assert.Contains("d.Id == documentId", code);
    }

    private static string SourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj")))
            {
                return Path.Combine(current.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test output; set NEXO_SOURCE_ROOT");
    }
}
