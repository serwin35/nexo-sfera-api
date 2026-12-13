using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// Scans of the actions changed by the #115/#116 follow-ups (no Nexo needed): every association write reads the API key's
/// branches first, the warehouse association is the documents' one, and the contractor id/NIP pair is checked wherever a
/// contractor is resolved.
/// </summary>
public sealed class CustomerAndAssociationSourceTests
{
    [Theory]
    [InlineData("Controllers/DocumentsController.cs", "AssociateDocument(int id, [FromBody] SkojarzenieRequest request)")]
    [InlineData("Controllers/DocumentsController.cs", "AssociateDocument(int id, [FromBody] DocumentAssociationRequest request)")]
    [InlineData("Controllers/WarehouseDocumentsController.cs", "AssociateDocuments(int id, [FromBody] DocumentAssociationRequest request)")]
    public void EveryAssociationWriteReadsTheKeysBranches(string file, string action)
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
    public void TheAssociationsListReadsTheSkojarzenia()
    {
        var body = ActionBody("Controllers/DocumentsController.cs", "GetDocumentAssociations(int id)");

        Assert.Contains("DocumentSkojarzenie.AssociatedDocuments(", body);
        Assert.Contains("DocumentSkojarzenie.WithAssociated(", body);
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
