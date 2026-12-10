using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>POST /api/documents/{id}/associate</c> writes only a <c>Skojarzenie</c> ("related"); the links Nexo makes itself are
/// refused (<see cref="DocumentSkojarzenie"/>).
/// </summary>
public sealed class DocumentSkojarzenieRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("related")]
    [InlineData(" Related ")]
    public void ARelatedLinkIsWritten(string? relationType)
    {
        Assert.Null(DocumentSkojarzenie.LegacyRelationRefusal(relationType));
    }

    [Theory]
    [InlineData("realization")]
    [InlineData("correction")]
    [InlineData("parent")]
    public void OtherRelationTypesAreRefused(string relationType)
    {
        var refusal = DocumentSkojarzenie.LegacyRelationRefusal(relationType);

        Assert.NotNull(refusal);
        Assert.StartsWith($"relationType '{relationType}': not written.", refusal);
    }

    [Fact]
    public void ADocumentIsNotAssociatedWithItself()
    {
        Assert.Equal("A document cannot be associated with itself.", DocumentSkojarzenie.Refusal(5, true, 5, true));
        Assert.Equal("Document 6 not found.", DocumentSkojarzenie.Refusal(5, true, 6, false));
        Assert.Null(DocumentSkojarzenie.Refusal(5, true, 6, true));
    }

    [Fact]
    public void TheLegacyAnswerKeepsTheBareNumber()
    {
        // POST {id}/associate always answered the full number alone, then the symbol, then the id.
        Assert.Equal("FS 1/2026", DocumentSkojarzenie.BareNumber("FS 1/2026", "FS", 5));
        Assert.Equal("FS", DocumentSkojarzenie.BareNumber(" ", "FS", 5));
        Assert.Equal("5", DocumentSkojarzenie.BareNumber(null, null, 5));
    }
}
