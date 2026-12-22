using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of bank settlement, of settling an existing bank operation and of settling two documents: refusals
/// happen before anything reaches Nexo, and capabilities announce them. None of these requests reaches the SDK.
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

    [Fact]
    public async Task CapabilitiesListTheSettlementOfExistingOperationsAndDocuments()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = document.RootElement.GetProperty("data");

        string[] List(string name) => data.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(new[] { "allowUnsettledRemainder", "vatAmount" }, List("bankSettlementOptions"));
        Assert.Equal(new[] { "/api/payments/bank/{id}/settlements" }, List("bankOperationSettlement"));
        Assert.Equal(new[] { "/api/payments/settlements" }, List("documentSettlement"));
        Assert.Equal(new[] { "compensation", "correction" }, List("documentSettlementKinds"));
        Assert.Equal(new[] { "receivables", "payables" }, List("documentSettlementOptions"));
    }

    [Fact]
    public async Task AnUnsettledRemainderNeedsSettlements()
    {
        var response = await Post("/api/payments/bank/bp", "{\"type\":2,\"amount\":10,\"allowUnsettledRemainder\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("allowUnsettledRemainder: only with settlements", json);
    }

    [Fact]
    public async Task SettlingAnOperationWithoutDocumentsIsRefusedBeforeNexo()
    {
        var response = await Post("/api/payments/bank/4411/settlements", "{\"externalReference\":\"ILUO-1\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid settlement of bank operation 4411; nothing was saved", json);
        Assert.Contains("settlements: required, at least one document.", json);
    }

    /// <remarks>
    /// The factory's SDK stand-in returns nothing, so the company's branches cannot be read: a key with branches is
    /// refused (fail closed). Which keys cover every branch is in <see cref="ExistingSettlementRulesTests"/>.
    /// </remarks>
    [Fact]
    public async Task ABranchKeyCannotSettleAnExistingOperationWhenTheBranchesAreUnknown()
    {
        var response = await Post("/api/payments/bank/4411/settlements",
            "{\"settlements\":[{\"documentId\":12,\"amount\":10}]}", NexoApiFactory.BranchesApiKey);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("only a key of the whole company settles an existing one; this API key is limited to DMs, IT " +
                        "and the company's branches could not be read.", json);
    }

    [Fact]
    public async Task SettlingADocumentAgainstItselfIsRefusedBeforeNexo()
    {
        var response = await Post("/api/payments/settlements", "{\"documentId\":12,\"againstDocumentId\":12,\"amount\":10}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("againstDocumentId: must be another document than documentId.", json);
    }

    [Fact]
    public async Task ACompensationOfSeveralDocumentsWithUnequalSidesIsRefusedBeforeNexo()
    {
        var response = await Post("/api/payments/settlements",
            "{\"receivables\":[{\"documentId\":17,\"amount\":100}]," +
            "\"payables\":[{\"documentId\":21,\"amount\":60},{\"documentId\":22,\"amount\":39.99}],\"date\":\"2022-05-31\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("receivables, payables: they total 100.00 and 99.99; a compensation offsets equal sums.", json);
    }

    [Fact]
    public async Task APairAndAListAreNotSentTogether()
    {
        var response = await Post("/api/payments/settlements",
            "{\"documentId\":12,\"againstDocumentId\":13,\"amount\":10," +
            "\"receivables\":[{\"documentId\":17,\"amount\":10}],\"payables\":[{\"documentId\":21,\"amount\":10}],\"date\":\"2022-05-31\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("send one pair, or receivables and payables for one compensation of several documents; not both.", json);
    }

    private Task<HttpResponseMessage> Post(string path, string json, string apiKey = NexoApiFactory.ApiKey) =>
        Client(apiKey).PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

    private HttpClient Client(string apiKey = NexoApiFactory.ApiKey)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return client;
    }
}
