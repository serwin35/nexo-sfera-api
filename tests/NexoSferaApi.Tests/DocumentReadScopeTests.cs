using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// API-key branch scope of the document reads that were not scoped (<see cref="DocumentReadScope"/>): the rules, and a
/// scan of the actions that every one of them reads the key's branches (no Nexo needed).
/// </summary>
public sealed class DocumentReadScopeTests
{
    private static readonly Dictionary<int, string?> Branches = new() { [11] = "DMs", [12] = "IT", [13] = null };

    private static RelatedDocumentDto Link(int id, string relation) => new() { Id = id, RelationType = relation };

    [Fact]
    public void AKeyWithoutBranchesSeesEveryLink()
    {
        var links = new[] { Link(11, "related"), Link(12, "realized-by"), Link(14, "associates") };

        var (visible, hidden) = DocumentReadScope.Visible(links, l => l.Id, new Dictionary<int, string?>(), Array.Empty<string>());

        Assert.Equal(new[] { 11, 12, 14 }, visible.Select(l => l.Id));
        Assert.Equal(0, hidden);
        Assert.Null(DocumentReadScope.HiddenMessage(hidden));
    }

    [Fact]
    public void ALimitedKeySeesOnlyItsBranchesAndIsToldHowManyDocumentsWereLeftOut()
    {
        // 12 is another branch's (twice: two relations), 13 has no unit, 14 was not found: all left out, fail closed.
        var links = new[] { Link(11, "related"), Link(12, "realized-by"), Link(12, "related"), Link(13, "associates"), Link(14, "associates") };

        var (visible, hidden) = DocumentReadScope.Visible(links, l => l.Id, Branches, new[] { "DMs" });

        Assert.Equal(new[] { 11 }, visible.Select(l => l.Id));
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
        Assert.Null(DocumentReadScope.ScopeDetail(unlimited, new[] { Link(12, "related") }, new Dictionary<int, string?>(), Array.Empty<string>()));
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

    [Theory]
    [InlineData("Controllers/DocumentsController.cs", "GetDocument(int id)")]
    [InlineData("Controllers/DocumentsController.cs", "AssociateDocument(int id, [FromBody] SkojarzenieRequest request)")]
    [InlineData("Controllers/DocumentsController.cs", "AssociateDocument(int id, [FromBody] DocumentAssociationRequest request)")]
    [InlineData("Controllers/DocumentsController.cs", "GetDocumentAssociations(int id)")]
    [InlineData("Controllers/WarehouseDocumentsController.cs", "AssociateDocuments(int id, [FromBody] DocumentAssociationRequest request)")]
    [InlineData("Controllers/InventoryLotTraceController.cs", "GetLotTrace(")]
    public void EveryDocumentReadAndAssociationReadsTheKeysBranches(string file, string action)
    {
        var body = ActionBody(file, action);

        Assert.Contains("RequestBranch.Granted(User)", body);
    }

    [Fact]
    public void TheWarehouseAssociationIsTheDocumentsOneAndReadsItBack()
    {
        var body = ActionBody("Controllers/WarehouseDocumentsController.cs", "AssociateDocuments(int id, [FromBody] DocumentAssociationRequest request)");

        Assert.Contains("DocumentSkojarzenie.AssociateLegacy(", body);
        Assert.DoesNotContain("DokumentyPowiazane", body);
        Assert.DoesNotContain("Zapisz", body);
    }

    [Fact]
    public void TheSharedCustomerResolverRefusesAnIdAndANipOfTwoCards()
    {
        var reader = Code("Helpers/CustomerReader.cs");
        Assert.Contains("CustomerNipRules.IdNipMismatchMessage(nipField, byId.Id, byId.NIP, nip)", reader);

        // The endpoints that resolve the id their own way check the pair first.
        Assert.Contains("CustomerReader.IdNipMismatch(_sferaService.GetSfera(), request.SupplierId, request.SupplierNIP, \"supplierNIP\")",
            Code("Controllers/OrdersController.cs"));
        Assert.Contains("CustomerReader.IdNipMismatch(_sferaService.GetSfera(), request.CustomerId, request.CustomerNIP, \"customerNIP\")",
            Code("Controllers/OrdersController.cs"));
        Assert.Equal(2, Occurrences(Code("Controllers/WarehouseDocumentsController.cs"),
            "CustomerReader.IdNipMismatch(_sferaService.GetSfera(), contractorId, contractorNIP, \"contractorNIP\")"));
        Assert.Contains("CustomerReader.ContractorByIdOrNip(sfera, request.CustomerId, request.CustomerNIP",
            Code("Helpers/CustomerOrderCreator.cs"));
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
