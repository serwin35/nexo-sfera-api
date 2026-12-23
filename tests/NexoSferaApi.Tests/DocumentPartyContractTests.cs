using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>PUT /api/documents/{id}/party</c>: invalid requests are refused before anything reaches Nexo, and
/// capabilities announce the symbols, roles and fields. None of these requests reaches the SDK.
/// </summary>
public sealed class DocumentPartyContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheRolesAndFields()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        var roles = data.GetProperty("documentPartyRoles");
        foreach (var (symbol, expected) in DocumentPartyRules.SupportedRoles)
        {
            Assert.Equal(expected, roles.GetProperty(symbol).EnumerateArray().Select(e => e.GetString()!).ToArray());
        }

        Assert.Equal(DocumentPartyRules.SupportedFields,
            data.GetProperty("documentPartyFields").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var fromOwnCompany = data.GetProperty("documentPartyFromOwnCompany");
        Assert.Equal(new[] { "PZ" }, fromOwnCompany.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(new[] { DocumentPartyRules.Supplier },
            fromOwnCompany.GetProperty("PZ").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task ASaveWithoutTheCurrentCardAndNumberIsRefusedBeforeNexo()
    {
        var response = await Put("/api/documents/120001/party", "{\"role\":\"buyer\",\"contractorId\":502}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid party change; nothing was saved", json);
        Assert.Contains("expectedContractorId: required to save", json);
        Assert.Contains("expectedNumber: required to save", json);
    }

    [Fact]
    public async Task AnUnknownRoleIsRefusedBeforeNexo()
    {
        var response = await Put("/api/documents/120001/party", "{\"role\":\"nabywca\",\"contractorId\":502,\"validateOnly\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("is not a party role", json);
    }

    [Fact]
    public async Task AFieldTheEndpointDoesNotApplyIsRefused()
    {
        var response = await Put("/api/documents/120001/party",
            "{\"role\":\"buyer\",\"contractorId\":502,\"validateOnly\":true,\"customerNIP\":\"5260000000\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("customerNIP: not applied by this endpoint", json);
    }

    private Task<HttpResponseMessage> Put(string path, string json) =>
        Client().PutAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

    private HttpClient Client()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
