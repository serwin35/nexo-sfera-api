using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of the requested payment on <c>POST /api/documents/sales-invoice</c> and <c>/receipt</c>: inconsistent
/// payment fields are refused before anything reaches Nexo, <c>dueDays</c> is refused where no payment is added, and
/// capabilities announce the endpoints. None of these requests reaches the SDK.
/// </summary>
public sealed class RequestedPaymentContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string Items = "\"items\":[{\"productSymbol\":\"A\",\"quantity\":1}]";

    [Fact]
    public async Task CapabilitiesListTheEndpointsThatAddTheRequestedPayment()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var endpoints = document.RootElement.GetProperty("data").GetProperty("requestedPayment")
            .EnumerateArray().Select(element => element.GetString()!).ToArray();
        Assert.Equal(RequestedPaymentRules.SupportedEndpoints, endpoints);
    }

    [Fact]
    public async Task AnInvoiceDueDateWithoutAFormIsRefusedNotIgnored()
    {
        var response = await Post("/api/documents/sales-invoice", "{\"type\":1,\"dueDate\":\"2022-02-24\"," + Items + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid payment; nothing was saved", json);
        Assert.Contains("dueDate: send paymentMethodId or paymentMethod with it;", json);
    }

    [Fact]
    public async Task AnInvoiceWithBothFormFieldsIsRefused()
    {
        var response = await Post("/api/documents/sales-invoice",
            "{\"type\":1,\"paymentMethodId\":2,\"paymentMethod\":\"Przelew\"," + Items + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("paymentMethodId, paymentMethod: send one of them.", json);
    }

    [Fact]
    public async Task AReceiptWithADueDateAndDueDaysIsRefused()
    {
        var response = await Post("/api/documents/receipt",
            "{\"paymentMethodId\":2,\"dueDate\":\"2022-02-24\",\"dueDays\":14," + Items + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("dueDate, dueDays: send one of them.", json);
    }

    [Theory]
    [InlineData("/api/documents/purchase-invoice")]
    [InlineData("/api/documents/customer-order")]
    public async Task DueDaysAreRefusedWhereNoPaymentIsAdded(string path)
    {
        var response = await Post(path, "{\"type\":1,\"dueDays\":14," + Items + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(RequestedPaymentRules.DueDaysUnsupported, json);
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
