using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>POST /api/warehouse-documents/mm</c> up to Nexo: a missing or equal warehouse is refused (422), a
/// request model validation refuses states <c>saved: false</c> (400), and <c>branchSymbol</c> is applied, not refused as
/// unsupported. None of these requests reaches the SDK.
/// </summary>
public sealed class InterWarehouseTransferContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string Items = "\"items\":[{\"productSymbol\":\"AMCWSSC02118\",\"quantity\":1}]";

    [Fact]
    public async Task AMissingTargetWarehouseIsRefusedNotTakenFromTheConfiguration()
    {
        var (status, root) = await Post("{\"type\":4,\"warehouseSymbol\":\"MG\"," + Items + "}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.False(root.GetProperty("saved").GetBoolean());
        Assert.Equal("Invalid MM; nothing was saved", root.GetProperty("message").GetString());
        Assert.StartsWith("targetWarehouseSymbol is required for MM", Errors(root).Single());
    }

    [Fact]
    public async Task TheSameWarehouseOnBothSidesIsRefused()
    {
        var (status, root) = await Post("{\"type\":4,\"warehouseSymbol\":\"MG\",\"targetWarehouseSymbol\":\"MG\"," + Items + "}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.False(root.GetProperty("saved").GetBoolean());
        Assert.Equal("warehouseSymbol and targetWarehouseSymbol are both 'MG': an MM moves goods between two warehouses.",
            Errors(root).Single());
    }

    [Fact]
    public async Task AModelValidationRefusalStatesNothingWasSaved()
    {
        var (status, root) = await Post("{\"type\":4,\"targetWarehouseSymbol\":\"INT\"," + Items + "}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.False(root.GetProperty("saved").GetBoolean());
        Assert.Contains(Errors(root), e => e.StartsWith("warehouseSymbol:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABranchTheKeyMayNotNameIsRefusedAsForTheOtherWarehouseDocuments()
    {
        var (status, root) = await Post(
            "{\"type\":4,\"warehouseSymbol\":\"MG\",\"targetWarehouseSymbol\":\"INT\",\"branchSymbol\":\"IT\"," + Items + "}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.False(root.GetProperty("saved").GetBoolean());
        var error = Errors(root).Single();
        Assert.StartsWith("branchSymbol 'IT': this API key may not name a branch", error);
        Assert.NotEqual(RequestBranch.Unsupported, error);
    }

    private async Task<(HttpStatusCode Status, JsonElement Root)> Post(string json)
    {
        var response = await Client().PostAsync("/api/warehouse-documents/mm", new StringContent(json, Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(body).RootElement.Clone());
    }

    private static string[] Errors(JsonElement root) =>
        root.GetProperty("errors").EnumerateArray().Select(e => e.GetString()!).ToArray();

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
