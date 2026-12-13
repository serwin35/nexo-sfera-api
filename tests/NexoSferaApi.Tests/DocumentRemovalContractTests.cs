using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>POST /api/documents/{id}/cancel</c> and <c>DELETE /api/documents/{id}</c>: off unless
/// <c>DocumentRemoval:Enabled</c> is true (404, capabilities silent); when on, invalid requests are refused before anything
/// reaches Nexo with <c>saved: false</c>, and capabilities announce the symbols and fields. None of these requests reaches
/// the SDK.
/// </summary>
public sealed class DocumentRemovalContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>, IDisposable
{
    private readonly NexoApiFactory _enabled = new(documentRemovalEnabled: true);

    public void Dispose() => _enabled.Dispose();

    [Fact]
    public async Task OffByDefaultBothEndpointsAnswerNotFoundAndCapabilitiesAreSilent()
    {
        var cancel = await Send(factory, HttpMethod.Post, "/api/documents/130001/cancel", "{}");
        var delete = await Send(factory, HttpMethod.Delete, "/api/documents/130001", "{\"validateOnly\":true}");
        var capabilities = await Client(factory).GetAsync("/api/documents/capabilities");
        using var document = JsonDocument.Parse(await capabilities.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);
        var data = document.RootElement.GetProperty("data");
        Assert.False(data.TryGetProperty("documentRemoval", out _));
        Assert.False(data.TryGetProperty("documentRemovalFields", out _));
    }

    [Fact]
    public async Task CapabilitiesListTheSymbolsAndFields()
    {
        var response = await Client(_enabled).GetAsync("/api/documents/capabilities");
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
        var response = await Send(_enabled, HttpMethod.Post, "/api/documents/130001/cancel", "{}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid document cancel; nothing was saved", json);
        Assert.Contains("\"saved\":false", json);
        Assert.Contains("expectedNumber: required to save", json);
        Assert.Contains("expectedGrossTotal: required to save", json);
        Assert.Contains("reason: required to save", json);
    }

    [Fact]
    public async Task ADeleteWithAStatusIsRefusedBeforeNexo()
    {
        var response = await Send(_enabled, HttpMethod.Delete, "/api/documents/130001",
            "{\"expectedNumber\":\"PZ 12/12/2026\",\"expectedGrossTotal\":1230.00,\"reason\":\"duplicate entry\",\"statusId\":9}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid document deletion; nothing was saved", json);
        Assert.Contains("statusId: cancel only", json);
    }

    [Fact]
    public async Task AFieldTheEndpointDoesNotApplyIsRefused()
    {
        var response = await Send(_enabled, HttpMethod.Delete, "/api/documents/130001", "{\"validateOnly\":true,\"cascade\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("cascade: not applied by this endpoint", json);
    }

    [Fact]
    public async Task AWrongJsonTypeIsRefusedWithSavedFalse()
    {
        var response = await Send(_enabled, HttpMethod.Post, "/api/documents/130001/cancel", "{\"statusId\":\"nine\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"saved\":false", json);
    }

    private static Task<HttpResponseMessage> Send(NexoApiFactory host, HttpMethod method, string path, string json) =>
        Client(host).SendAsync(new HttpRequestMessage(method, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") });

    private static HttpClient Client(NexoApiFactory host)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
