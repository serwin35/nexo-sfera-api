using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of bank settlement: refusals happen before anything reaches Nexo, and capabilities announce it. None of
/// these requests reaches the SDK.
/// </summary>
public sealed class BankSettlementContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheEndpointsThatSettle()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var endpoints = document.RootElement.GetProperty("data").GetProperty("bankSettlement")
            .EnumerateArray().Select(element => element.GetString()!).ToArray();
        Assert.Equal(BankSettlementRules.SupportedEndpoints, endpoints);
    }

    [Fact]
    public async Task SettlementsThatDoNotAddUpAreRefusedBeforeNexo()
    {
        var response = await Post("/api/payments/bank/bp",
            "{\"type\":2,\"amount\":150,\"bankAccountSymbol\":\"mBank PLN\",\"contractorId\":7," +
            "\"settlements\":[{\"documentId\":12,\"amount\":100},{\"documentId\":13,\"amount\":40}]}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid BP; nothing was saved", json);
        Assert.Contains("the amounts add up to 140.00, the payment amount is 150.00", json);
    }

    [Fact]
    public async Task ABwWithDocumentIdsToSettleIsRefused()
    {
        var response = await Post("/api/payments/bank/bw", "{\"type\":3,\"amount\":10,\"documentIdsToSettle\":[12]}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("send settlements: [{documentId, amount}]", json);
    }

    [Theory]
    [InlineData("/api/payments/cash/kp")]
    [InlineData("/api/payments/cash/kw")]
    public async Task CashPaymentsRefuseSettlements(string path)
    {
        var response = await Post(path, "{\"type\":0,\"amount\":10,\"settlements\":[{\"documentId\":12,\"amount\":10}]}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("settlements: BP and BW only", json);
    }

    [Fact]
    public async Task BankPaymentsRefuseABranchSymbol()
    {
        var response = await Post("/api/payments/bank/bp", "{\"type\":2,\"amount\":10,\"branchSymbol\":\"IT\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("branchSymbol is supported only by POST", json);
    }

    [Theory]
    [InlineData("/api/payments/bank?type=0")]
    [InlineData("/api/payments/bank?pageSize=0")]
    public async Task TheBankListRefusesAnInvalidQuery(string path)
    {
        var response = await Client().GetAsync(path);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private Task<HttpResponseMessage> Post(string path, string json) =>
        Client().PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
