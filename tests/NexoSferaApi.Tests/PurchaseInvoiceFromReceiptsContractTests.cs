using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>POST /api/documents/purchase-invoice/from-receipts</c>: invalid requests are refused before anything
/// reaches Nexo, and capabilities announce the endpoint and its optional fields. None of these requests reaches the SDK.
/// </summary>
public sealed class PurchaseInvoiceFromReceiptsContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string Path = "/api/documents/purchase-invoice/from-receipts";

    [Fact]
    public async Task CapabilitiesListTheEndpointAndItsOptions()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(PurchaseInvoiceFromReceiptsRules.SupportedEndpoints,
            data.GetProperty("purchaseInvoiceFromReceipts").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(PurchaseInvoiceFromReceiptsRules.SupportedOptions,
            data.GetProperty("purchaseInvoiceFromReceiptsOptions").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task AnEmptyRequestIsRefusedBeforeNexo()
    {
        var response = await Post("{\"validateOnly\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid purchase invoice request; nothing was saved", json);
        Assert.Contains("receiptIds: name at least one PZ.", json);
        Assert.Contains("issueDate: required", json);
    }

    [Fact]
    public async Task ADocumentNumberIsRefused()
    {
        var response = await Post(
            "{\"receiptIds\":[146],\"issueDate\":\"2023-12-28\",\"paymentMethod\":\"Przelew\",\"dueDays\":14,\"documentNumber\":5}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ABranchSymbolIsRefused()
    {
        var response = await Post(
            "{\"receiptIds\":[146],\"issueDate\":\"2023-12-28\",\"paymentMethod\":\"Przelew\",\"dueDays\":14,\"branchSymbol\":\"IT\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("branchSymbol", json);
    }

    [Fact]
    public async Task AnAdditionalItemWithoutARateIsRefusedBeforeNexo()
    {
        var response = await Post(
            "{\"receiptIds\":[146],\"issueDate\":\"2023-12-28\",\"paymentMethod\":\"Przelew\",\"dueDays\":14," +
            "\"additionalItems\":[{\"productSymbol\":\"TRANSPORT\",\"quantity\":1,\"priceNet\":25}]}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("additionalItems[0].vatRate: required", json);
    }

    [Fact]
    public async Task ASaveWithoutTheInvoiceNumberOrAnExpectedAmountIsRefusedBeforeNexo()
    {
        var response = await Post("{\"receiptIds\":[146],\"issueDate\":\"2023-12-28\",\"paymentMethod\":\"Przelew\",\"dueDays\":14}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("externalNumber: required to save", json);
        Assert.Contains("expectedTotalGross, expectedAmountToPay: send at least one to save", json);
    }

    private Task<HttpResponseMessage> Post(string json) =>
        Client().PostAsync(Path, new StringContent(json, Encoding.UTF8, "application/json"));

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
