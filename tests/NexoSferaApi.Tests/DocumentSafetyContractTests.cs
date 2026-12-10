using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of the endpoints that now refuse instead of guessing: <c>PATCH /api/documents/{id}</c>,
/// <c>PATCH /api/warehouse-documents/{id}</c>, <c>POST /api/documents/{id}/associate</c>, the FZ and ZK creates and
/// <c>by-number</c>. Every request here is refused before anything reaches Nexo.
/// </summary>
public sealed class DocumentSafetyContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheWrittenFieldsAndTheExactNumberLookups()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(DocumentHeaderRules.DocumentFields, Strings(data, "documentUpdateFields"));
        Assert.Equal(DocumentHeaderRules.WarehouseFields, Strings(data, "warehouseDocumentUpdateFields"));
        Assert.Equal(DocumentByNumber.SupportedEndpoints, Strings(data, "numberLookup"));
    }

    [Fact]
    public async Task ADueDateOnPatchIsRefusedWithNothingSaved()
    {
        var response = await Send(HttpMethod.Patch, "/api/documents/12", """{"notes":"x","dueDate":"2024-07-31"}""");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Document not changed; nothing was saved", json);
        Assert.Contains("dueDate: not written by PATCH", json);
    }

    [Fact]
    public async Task AnUnknownFieldOnPatchIsRefused()
    {
        var response = await Send(HttpMethod.Patch, "/api/documents/12", """{"notes":"x","title":"T"}""");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("title: not applied by PATCH /api/documents/{id}", json);
    }

    [Fact]
    public async Task AWarehouseDocumentDateSdk62CannotWriteIsRefused()
    {
        var response = await Send(HttpMethod.Patch, "/api/warehouse-documents/12", """{"externalDocumentDate":"2024-07-01"}""");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Warehouse document not changed; nothing was saved", json);
        Assert.Contains("externalDocumentDate: not written", json);
    }

    [Fact]
    public async Task ARealizationLinkIsNotWrittenByHand()
    {
        var response = await Send(HttpMethod.Post, "/api/documents/12/associate", """{"targetDocumentId":13,"relationType":"realization"}""");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("relationType 'realization': not written.", json);
    }

    [Fact]
    public async Task APurchaseInvoiceLineWithoutAProductIsRefusedBeforeAnythingIsCreated()
    {
        var response = await Send(HttpMethod.Post, "/api/documents/purchase-invoice",
            """{"customerId":7,"items":[{"productEan":"5901234123457","quantity":1,"priceNet":10}]}""");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Purchase invoice not created; nothing was saved", json);
        Assert.Contains("items[0]: productId or productSymbol is required", json);
    }

    [Fact]
    public async Task ACustomerOrderLineWithADiscountItNeverAppliedIsRefused()
    {
        var response = await Send(HttpMethod.Post, "/api/documents/customer-order",
            """{"customerId":7,"items":[{"productId":5,"quantity":1,"priceNet":10,"discountPercent":5}]}""");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Customer order not created; nothing was saved", json);
        Assert.Contains("items[0].discountPercent: not applied by POST /api/documents/customer-order", json);
    }

    [Theory]
    [InlineData("/api/documents/by-number/%20")]
    [InlineData("/api/offers/by-number/%20")]
    [InlineData("/api/customer-orders/by-number/%20")]
    public async Task ABlankNumberIsRefused(string path)
    {
        var response = await Client().GetAsync(path);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("number: must not be blank", json);
    }

    private static string[] Strings(JsonElement data, string name) =>
        data.GetProperty(name).EnumerateArray().Select(element => element.GetString()!).ToArray();

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string json) =>
        Client().SendAsync(new HttpRequestMessage(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
