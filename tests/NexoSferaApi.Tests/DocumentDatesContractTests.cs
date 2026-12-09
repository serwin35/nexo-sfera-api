using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>PUT /api/documents/{id}/dates</c>: invalid requests are refused before anything reaches Nexo, and
/// capabilities announce the symbols and fields. None of these requests reaches the SDK.
/// </summary>
public sealed class DocumentDatesContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheSymbolsAndFields()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(DocumentDatesRules.SupportedSymbols,
            data.GetProperty("documentDates").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(DocumentDatesRules.SupportedFields,
            data.GetProperty("documentDatesFields").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task AnEmptyRequestIsRefusedBeforeNexo()
    {
        var response = await Put("/api/documents/113535/dates", "{\"validateOnly\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid date correction; nothing was saved", json);
        Assert.Contains("Send at least one of issueDate, entryDate, saleDate, dueDate, number.", json);
    }

    [Fact]
    public async Task ASaveWithoutTheCurrentNumberIsRefusedBeforeNexo()
    {
        var response = await Put("/api/documents/113535/dates", "{\"entryDate\":\"2024-11-08\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("expectedNumber: required to save", json);
    }

    [Fact]
    public async Task AFutureDateIsRefusedBeforeNexo()
    {
        var response = await Put("/api/documents/113535/dates", "{\"entryDate\":\"2924-11-08\",\"validateOnly\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("entryDate: 2924-11-08 is after today", json);
    }

    [Fact]
    public async Task AFieldTheEndpointDoesNotApplyIsRefused()
    {
        var response = await Put("/api/documents/113535/dates", "{\"entryDate\":\"2024-11-08\",\"validateOnly\":true,\"vatPeriod\":\"2024-11\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("vatPeriod: not applied by this endpoint", json);
    }

    [Fact]
    public async Task DocumentNumberAndBranchSymbolAreRefused()
    {
        var number = await Put("/api/documents/113535/dates", "{\"entryDate\":\"2024-11-08\",\"validateOnly\":true,\"documentNumber\":57}");
        Assert.Equal(HttpStatusCode.BadRequest, number.StatusCode);
        Assert.Contains("documentNumber is supported only by POST", await number.Content.ReadAsStringAsync());

        var branch = await Put("/api/documents/113535/dates", "{\"entryDate\":\"2024-11-08\",\"validateOnly\":true,\"branchSymbol\":\"IT\"}");
        Assert.Equal(HttpStatusCode.BadRequest, branch.StatusCode);
        Assert.Contains("branchSymbol is supported only by POST", await branch.Content.ReadAsStringAsync());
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
