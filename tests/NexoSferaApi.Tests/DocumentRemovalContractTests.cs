using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>POST /api/documents/{id}/cancel</c> and <c>DELETE /api/documents/{id}</c>: invalid requests are
/// refused before anything reaches Nexo, and capabilities announce the symbols and fields. None of these requests reaches
/// the SDK.
/// </summary>
public sealed class DocumentRemovalContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheSymbolsAndFields()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        var removal = data.GetProperty("documentRemoval");
        foreach (var (operation, expected) in DocumentRemovalRules.SupportedSymbols)
        {
            Assert.Equal(expected, removal.GetProperty(operation).EnumerateArray().Select(e => e.GetString()!).ToArray());
        }

        Assert.Equal(DocumentRemovalRules.SupportedFields,
            data.GetProperty("documentRemovalFields").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task ACancelWithoutWhatItExpectsIsRefusedBeforeNexo()
    {
        var response = await Send(HttpMethod.Post, "/api/documents/130001/cancel", "{}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid document cancel; nothing was saved", json);
        Assert.Contains("expectedNumber: required to save", json);
        Assert.Contains("expectedGrossTotal: required to save", json);
        Assert.Contains("reason: required to save", json);
    }

    [Fact]
    public async Task ADeleteWithAStatusIsRefusedBeforeNexo()
    {
        var response = await Send(HttpMethod.Delete, "/api/documents/130001",
            "{\"expectedNumber\":\"PZ 12/12/2026\",\"expectedGrossTotal\":1230.00,\"reason\":\"duplicate entry\",\"statusId\":9}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid document deletion; nothing was saved", json);
        Assert.Contains("statusId: cancel only", json);
    }

    [Fact]
    public async Task AFieldTheEndpointDoesNotApplyIsRefused()
    {
        var response = await Send(HttpMethod.Delete, "/api/documents/130001", "{\"validateOnly\":true,\"cascade\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("cascade: not applied by this endpoint", json);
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
