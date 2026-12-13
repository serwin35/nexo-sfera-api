using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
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

    [Fact]
    public void TheOtherEndOfEachAssociationIsListedOnceEitherWayRound()
    {
        var rows = new (int?, int?)[] { (5, 7), (8, 5), (5, 7), (7, 5), (9, 10), (5, null), (5, 5) };

        Assert.Equal(new[] { 7, 8 }, DocumentSkojarzenie.OtherEnds(5, rows));
    }

    [Fact]
    public void AssociatedDocumentsAreAddedAsRelatedAfterNexosOwnLinks()
    {
        var listed = new[]
        {
            new DocumentListItemDto { Id = 11, Symbol = "WZ" },
            new DocumentListItemDto { Id = 12, Symbol = "FS", RelationType = "realization" },
        };
        var associated = new[]
        {
            new DocumentListItemDto { Id = 12, Symbol = "FS" },
            new DocumentListItemDto { Id = 13, Symbol = "PW" },
            new DocumentListItemDto { Id = 13, Symbol = "PW" },
        };

        var result = DocumentSkojarzenie.WithAssociated(listed, associated);

        Assert.Equal(new[] { (11, (string?)null), (12, "realization"), (13, "related") },
            result.Select(d => (d.Id, d.RelationType)).ToArray());
    }

    [Fact]
    public void TheLegacyRequestIsRefusedBeforeNexoForARelationOrItself()
    {
        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(DocumentSkojarzenie.LegacyRequestRefusal(5,
            new DocumentAssociationRequest { TargetDocumentId = 6, RelationType = "realization" }));
        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(DocumentSkojarzenie.LegacyRequestRefusal(5,
            new DocumentAssociationRequest { TargetDocumentId = 5 }));
        Assert.Null(DocumentSkojarzenie.LegacyRequestRefusal(5, new DocumentAssociationRequest { TargetDocumentId = 6 }));
    }

    [Fact]
    public void TheLegacyAnswerOfADocumentOutsideTheBranchesIsA404WithNothingElse()
    {
        var answer = DocumentSkojarzenie.LegacyAnswer(5, 6,
            new DocumentSkojarzenie.LegacyAssociation(RequestBranch.NotAccessible("Document", 6), null, "", ""),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Assert.Equal(404, answer.StatusCode);
        var body = Assert.IsType<ApiResponse<object>>(answer.Value);
        Assert.Equal("Document 6: not found, or not in a branch this API key was granted.", body.Message);
        Assert.Null(body.Data);
    }

    [Fact]
    public void TheLegacyAnswerOfAnAssociationNotReadBackIsA500()
    {
        var outcome = new SkojarzenieResultDto { MainDocumentId = 5, AssociatedDocumentId = 6, Applied = false, Errors = { "x" } };

        var answer = DocumentSkojarzenie.LegacyAnswer(5, 6, new DocumentSkojarzenie.LegacyAssociation(null, outcome, "RW 1", "PW 1"),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Assert.Equal(500, answer.StatusCode);
        Assert.Equal(new[] { "x" }, Assert.IsType<ApiResponse<object>>(answer.Value).Errors);
    }
}
