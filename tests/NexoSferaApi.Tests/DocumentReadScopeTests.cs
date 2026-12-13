using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// API-key branch scope of the document reads that were not scoped (<see cref="DocumentReadScope"/>): the rules, and a
/// scan of the actions that every one of them reads the key's branches (no Nexo needed). The association writes and the
/// customer resolver are scanned in <see cref="CustomerAndAssociationSourceTests"/>.
/// </summary>
public sealed class DocumentReadScopeTests
{
    // 11 DMs, 12 IT, 13 no unit, 15 a unit without a symbol.
    private static readonly Dictionary<int, DocumentUnit> Branches = new()
    {
        [11] = DocumentUnit.In("DMs"),
        [12] = DocumentUnit.In("IT"),
        [13] = DocumentUnit.None,
        [15] = DocumentUnit.In(""),
    };

    private static RelatedDocumentDto Link(int id, string relation) => new() { Id = id, RelationType = relation };

    [Fact]
    public void AKeyWithoutBranchesSeesEveryLink()
    {
        var links = new[] { Link(11, "related"), Link(12, "realized-by"), Link(14, "associates") };

        var (visible, hidden) = DocumentReadScope.Visible(links, l => l.Id, new Dictionary<int, DocumentUnit>(), Array.Empty<string>());

        Assert.Equal(new[] { 11, 12, 14 }, visible.Select(l => l.Id));
        Assert.Equal(0, hidden);
        Assert.Null(DocumentReadScope.HiddenMessage(hidden));
    }

    [Fact]
    public void ALimitedKeySeesOnlyItsBranchesAndIsToldHowManyDocumentsWereLeftOut()
    {
        // 12 is another branch's (twice: two relations), 14 was not found and 15's unit has no symbol (fail closed): left
        // out. 13 has no unit, so it belongs to no branch and stays.
        var links = new[]
        {
            Link(11, "related"), Link(12, "realized-by"), Link(12, "related"), Link(13, "associates"), Link(14, "associates"),
            Link(15, "related"),
        };

        var (visible, hidden) = DocumentReadScope.Visible(links, l => l.Id, Branches, new[] { "DMs" });

        Assert.Equal(new[] { 11, 13 }, visible.Select(l => l.Id));
        Assert.Equal(3, hidden);
        Assert.Equal("3 linked documents in a branch this API key was not granted are not listed.", DocumentReadScope.HiddenMessage(hidden));
        Assert.Equal("1 linked document in a branch this API key was not granted is not listed.", DocumentReadScope.HiddenMessage(1));
    }

    [Fact]
    public void AKeyGrantedEveryBranchSeesEveryLinkWithAUnit()
    {
        var links = new[] { Link(11, "related"), Link(12, "realized-by") };

        var (visible, hidden) = DocumentReadScope.Visible(links, l => l.Id, Branches, new[] { "DMs", "IT" });

        Assert.Equal(new[] { 11, 12 }, visible.Select(l => l.Id));
        Assert.Equal(0, hidden);
    }

    [Theory]
    [InlineData(false, null, true)]
    [InlineData(true, "DMs", true)]
    [InlineData(true, "IT", false)]
    [InlineData(true, null, false)]
    [InlineData(true, "", false)]
    public void EveryKeyReadsADocumentWithoutAUnitButNotAUnitWithoutASymbol(bool hasUnit, string? symbol, bool readable)
    {
        var limited = new[] { "DMs" };
        var unit = DocumentUnit.Of(hasUnit, symbol);

        Assert.Equal(readable, DocumentReadScope.Readable(limited, unit));
        Assert.True(DocumentReadScope.Readable(Array.Empty<string>(), unit));
        // The writes keep RequestBranch.Grants: a limited key may not write to a document without a unit.
        Assert.Equal(symbol == "DMs", RequestBranch.Grants(limited, unit.Symbol));
    }

    [Fact]
    public void ACorrectionOfADocumentWithoutAUnitKeepsItsOriginal()
    {
        var dto = new DocumentDto { Correction = new DocumentCorrectionRefDto { OriginalDocumentId = 13, OriginalDocumentNumber = "FS 3/2026" } };

        Assert.Null(DocumentReadScope.ScopeDetail(dto, Array.Empty<RelatedDocumentDto>(), Branches, new[] { "DMs" }));
        Assert.Equal(13, dto.Correction!.OriginalDocumentId);
        Assert.Equal("FS 3/2026", dto.Correction.OriginalDocumentNumber);
    }

    [Fact]
    public void ACorrectionKeepsItsOriginalOnlyInAGrantedBranch()
    {
        // KFS 13 corrects FS 12 of another branch, which is also a related document.
        var dto = new DocumentDto { Correction = new DocumentCorrectionRefDto { OriginalDocumentId = 12, OriginalDocumentNumber = "FS 1/2026/IT" } };
        var links = new[] { Link(11, "related"), Link(12, "related") };

        var message = DocumentReadScope.ScopeDetail(dto, links, Branches, new[] { "DMs" });

        Assert.Equal(new[] { 11 }, dto.RelatedDocuments!.Select(l => l.Id));
        Assert.NotNull(dto.Correction);
        Assert.Null(dto.Correction!.OriginalDocumentId);
        Assert.Null(dto.Correction.OriginalDocumentNumber);
        Assert.Equal("1 linked document in a branch this API key was not granted is not listed.", message);
    }

    [Fact]
    public void ACorrectionOfAGrantedDocumentAndAKeyWithoutBranchesAreUntouched()
    {
        var granted = new DocumentDto { Correction = new DocumentCorrectionRefDto { OriginalDocumentId = 11, OriginalDocumentNumber = "FS 1/2026" } };
        Assert.Null(DocumentReadScope.ScopeDetail(granted, new[] { Link(11, "related") }, Branches, new[] { "DMs" }));
        Assert.Equal(11, granted.Correction!.OriginalDocumentId);
        Assert.Equal("FS 1/2026", granted.Correction.OriginalDocumentNumber);

        var unlimited = new DocumentDto { Correction = new DocumentCorrectionRefDto { OriginalDocumentId = 12, OriginalDocumentNumber = "FS 1/2026/IT" } };
        Assert.Null(DocumentReadScope.ScopeDetail(unlimited, new[] { Link(12, "related") }, new Dictionary<int, DocumentUnit>(), Array.Empty<string>()));
        Assert.Equal(12, unlimited.Correction!.OriginalDocumentId);
        Assert.Equal(new[] { 12 }, unlimited.RelatedDocuments!.Select(l => l.Id));
    }

    [Fact]
    public void ACorrectionsNumberWithoutAnIdIsHiddenFromALimitedKey()
    {
        var dto = new DocumentDto { Correction = new DocumentCorrectionRefDto { OriginalDocumentNumber = "FS 1/2026/IT" } };

        DocumentReadScope.ScopeDetail(dto, Array.Empty<RelatedDocumentDto>(), Branches, new[] { "DMs" });

        Assert.Null(dto.Correction!.OriginalDocumentNumber);
    }

    [Fact]
    public void TheAssociationsListIsWholeOrNotAnswered()
    {
        // A document read without its id (the dynamic mapping reads an unreadable id as 0) fails the list, so WolfFire,
        // which deletes every link missing from a 200, never gets a shorter list.
        var whole = new List<DocumentListItemDto> { new() { Id = 11 }, new() { Id = 12 } };
        Assert.Same(whole, DocumentSkojarzenie.WholeOrThrow(whole, "related documents"));
        var broken = new List<DocumentListItemDto> { new() { Id = 11 }, new() { Id = 0, Symbol = "NULL" } };
        Assert.Contains("related documents", Assert.Throws<InvalidOperationException>(() => DocumentSkojarzenie.WholeOrThrow(broken, "related documents")).Message);

        // Not a 200 on any read failure: nothing is skipped or swallowed inside the action, and its one catch answers 500.
        var body = ActionBody("Controllers/DocumentsController.cs", "GetDocumentAssociations(int id)");
        Assert.DoesNotContain("SdkMember.Read(", body);
        Assert.DoesNotContain("LogWarning", body);
        Assert.Equal(1, Occurrences(body, "catch ("));
        var handler = body[body.IndexOf("catch (", StringComparison.Ordinal)..];
        Assert.Contains("StatusCode(500", handler);
        Assert.Contains("DocumentSkojarzenie.AssociationsUnreadable", handler);
        Assert.DoesNotContain("Ok(", handler);
        Assert.Equal(3, Occurrences(body, "DocumentSkojarzenie.WholeOrThrow("));
    }

    [Fact]
    public void LineLinksReadADocumentWithoutAUnitAsTheOtherReadsDo()
    {
        var reader = Code("Helpers/DocumentLineLinks.cs");
        Assert.Contains("DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(header.HasUnit, header.Branch))", reader);
        Assert.DoesNotContain("RequestBranch.Grants(", reader);
        // Every linked document carries whether it has a unit, next to its unit symbol.
        Assert.Equal(Occurrences(reader, "MiejsceWprowadzenia.Symbol,"), Occurrences(reader, "MiejsceWprowadzeniaId != null,"));
        Assert.DoesNotContain("RequestBranch.Grants(", Code("Helpers/DocumentLineLinksRules.cs"));
    }

    [Theory]
    [InlineData("Controllers/DocumentsController.cs", "GetDocument(int id)", "DocumentReadScope.Hidden(")]
    [InlineData("Controllers/DocumentsController.cs", "GetDocumentAssociations(int id)", "DocumentReadScope.Find(")]
    [InlineData("Controllers/InventoryLotTraceController.cs", "GetLotTrace(", "LotTrace.Documents(")]
    public void EveryDocumentReadReadsTheKeysBranches(string file, string action, string scope)
    {
        var body = ActionBody(file, action);

        Assert.Contains("RequestBranch.Granted(User)", body);
        Assert.Contains(scope, body);
    }

    /// <summary>The source of one action: from its signature to its closing brace at class level.</summary>
    private static string ActionBody(string file, string signature)
    {
        var code = Code(file);
        var start = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} not found in {file}");
        var end = code.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        Assert.True(end > start, $"the end of {signature} not found in {file}");
        return code[start..end];
    }

    private static int Occurrences(string code, string text)
    {
        var count = 0;
        for (var at = code.IndexOf(text, StringComparison.Ordinal); at >= 0; at = code.IndexOf(text, at + text.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string Code(string file) =>
        string.Join("\n", File.ReadAllLines(Path.Combine(SourceRoot(), file))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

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

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
