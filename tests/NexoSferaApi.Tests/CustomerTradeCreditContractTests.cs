using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>allowTradeCredit</c> on <c>POST /api/customers</c> and <c>PUT /api/customers/{id}</c>: capabilities
/// announce it, and invalid or still unwritten fields are refused before anything reaches Nexo. None of these requests
/// reaches the SDK.
/// </summary>
public sealed class CustomerTradeCreditContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheCustomerOperationsThatWriteMerchantCredit()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var operations = document.RootElement.GetProperty("data").GetProperty("customerTradeCredit")
            .EnumerateArray().Select(element => element.GetString()!).ToArray();
        Assert.Equal(CustomerTradeCreditRules.SupportedOperations, operations);
    }

    [Fact]
    public async Task CreateChecksTheCreditLimitAndAcceptsMerchantCredit()
    {
        var response = await Send(HttpMethod.Post, "/api/customers",
            "{\"shortName\":\"Firma ABC\",\"allowTradeCredit\":true,\"tradeCreditLimit\":-1}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("tradeCreditLimit: from 0 to 999999999999.99.", json);
        Assert.DoesNotContain("not supported", json);
        Assert.DoesNotContain("allowTradeCredit:", json);
    }

    [Fact]
    public async Task UpdateChecksTheCreditLimitAndAcceptsMerchantCredit()
    {
        var response = await Send(HttpMethod.Put, "/api/customers/77",
            "{\"allowTradeCredit\":false,\"tradeCreditLimit\":5000.125}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid customer update; nothing was saved", json);
        Assert.Contains("tradeCreditLimit: at most 2 decimal places.", json);
        Assert.DoesNotContain("not supported", json);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string json) =>
        Client().SendAsync(new HttpRequestMessage(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
