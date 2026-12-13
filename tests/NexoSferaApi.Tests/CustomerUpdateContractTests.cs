using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of the customer NIP lookup and of <c>PUT /api/customers/{id}</c>: capabilities announce the writable
/// fields and the normalised NIP operations, and invalid requests are refused before anything reaches Nexo. None of these
/// requests reaches the SDK.
/// </summary>
public sealed class CustomerUpdateContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheUpdateFieldsAndTheNormalisedNipOperations()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(CustomerUpdateRules.WritableFields, Strings(data.GetProperty("customerUpdateFields")));
        Assert.True(data.GetProperty("customerUpdateValidateOnly").GetBoolean());
        Assert.Equal(CustomerNipRules.NormalizedOperations, Strings(data.GetProperty("customerNipNormalized")));
    }

    [Fact]
    public async Task UpdateAcceptsTheNewFieldsAndRefusesTheRest()
    {
        var response = await Send(HttpMethod.Put, "/api/customers/77",
            "{\"email\":\"biuro@firma.pl\",\"phone\":\"600100200\",\"website\":\"https://firma.pl\",\"isActive\":false," +
            "\"address\":{\"city\":\"Łódź\"},\"tradeCreditLimit\":5000,\"bankAccount\":\"PL61109010140000071219812874\"," +
            "\"paymentTermSales\":14,\"paymentTermPurchase\":30,\"maxCreditPaymentTerm\":60,\"euTaxId\":\"DE123456789\"," +
            "\"notes\":\"Z ILUO\",\"messageText\":\"Uwaga\",\"displayMessage\":true,\"isOneTime\":false," +
            "\"vatDeductible\":true,\"bankName\":\"mBank\",\"validateOnly\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("bankName: not supported by PUT /api/customers/{id}", json);
        foreach (var field in CustomerUpdateRules.WritableFields)
        {
            Assert.DoesNotContain($"{field}: not supported", json);
        }
    }

    [Fact]
    public async Task AMisspeltValidateOnlyIsRefusedNotSaved()
    {
        var response = await Send(HttpMethod.Put, "/api/customers/77", "{\"notes\":\"Z ILUO\",\"validate_only\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("validate_only: unknown field; PUT /api/customers/{id} takes", json);
        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.GetProperty("saved").GetBoolean());
    }

    [Fact]
    public async Task AMisspeltFieldOnCreateIsRefusedNotDropped()
    {
        var response = await Send(HttpMethod.Post, "/api/customers",
            "{\"shortName\":\"Firma ABC\",\"validate_only\":true,\"address\":{\"city\":\"Łódź\",\"postalCode\":\"90-001\",\"flat\":\"2\"}}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("validate_only: unknown field; POST /api/customers takes", json);
        Assert.Contains("address.flat: unknown field; the address takes", json);
        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.GetProperty("saved").GetBoolean());
    }

    [Theory]
    [InlineData("POST", "/api/customers", "{\"shortName\":5}", "shortName: ")]
    [InlineData("POST", "/api/customers", "{\"shortName\":\"Firma ABC\",\"nip\":\"12345678901234567890\"}", "nip: ")]
    [InlineData("PUT", "/api/customers/77", "{\"paymentTermSales\":\"czternascie\"}", "paymentTermSales: ")]
    public async Task ARequestTheModelRefusesStillStatesNothingWasSaved(string method, string path, string body, string field)
    {
        var response = await Send(new HttpMethod(method), path, body);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.False(root.GetProperty("saved").GetBoolean());
        Assert.Equal(NexoSferaApi.Filters.StatesSavedAttribute.InvalidRequestMessage, root.GetProperty("message").GetString());
        Assert.Contains(Strings(root.GetProperty("errors")), error => error.StartsWith(field, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OtherEndpointsKeepTheFrameworksValidationAnswer()
    {
        var response = await Send(HttpMethod.Post, "/api/documents/12/associations", "{\"documentId\":\"x\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        Assert.True(document.RootElement.TryGetProperty("title", out _));
        Assert.False(document.RootElement.TryGetProperty("saved", out _));
    }

    [Fact]
    public async Task UpdateRefusesAWrongAccountNumberBeforeNexo()
    {
        var response = await Send(HttpMethod.Put, "/api/customers/77",
            "{\"bankAccount\":\"61 1090 1014 0000 0712 1981 2875\",\"validateOnly\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid customer update; nothing was saved", json);
        Assert.Contains("bankAccount: 61109010140000071219812875 is not a valid Polish account number (NRB check digits).", json);
    }

    [Fact]
    public async Task UpdateRefusesBlankValuesInsteadOfClearingThem()
    {
        var response = await Send(HttpMethod.Put, "/api/customers/77", "{\"phone\":\"  \",\"address\":{}}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid customer update; nothing was saved", json);
        Assert.Contains("phone: must not be blank; omit it to keep the current value.", json);
        Assert.Contains("address: send at least one field", json);
    }

    [Fact]
    public async Task ABlankNipLookupIsABadRequest()
    {
        var response = await Client().GetAsync("/api/customers/by-nip/%20-%20");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("nip: must not be blank", json);
    }

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(element => element.GetString()!).ToArray();

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string json) =>
        Client().SendAsync(new HttpRequestMessage(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
