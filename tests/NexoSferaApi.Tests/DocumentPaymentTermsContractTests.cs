using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>PUT /api/documents/{id}/payment-terms</c>: invalid requests are refused before anything reaches
/// Nexo, and capabilities announce the symbols it changes. None of these requests reaches the SDK.
/// </summary>
public sealed class DocumentPaymentTermsContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheSymbolsWhosePaymentTermsChange()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var symbols = document.RootElement.GetProperty("data").GetProperty("documentPaymentTerms")
            .EnumerateArray().Select(element => element.GetString()!).ToArray();
        Assert.Equal(DocumentPaymentTermsRules.SupportedSymbols, symbols);
    }

    /// <summary>The outcome comes from the SDK, so the mapping is read in the source.</summary>
    [Fact]
    public void ASaveThatWasNotKeptAnswers500()
    {
        var root = factory.Services.GetRequiredService<IWebHostEnvironment>().ContentRootPath;
        var code = File.ReadAllText(Path.Combine(root, "Controllers", "DocumentsController.cs"));

        Assert.Contains("DocumentPaymentTermsWriter.Status.SaveFailed or DocumentPaymentTermsWriter.Status.NotKept => StatusCode(500, response)", code);
        Assert.Contains("Success = outcome.Status == DocumentPaymentTermsWriter.Status.Ok,", code);
    }

    [Fact]
    public async Task ARequestWithoutAFormOrADueDateIsRefusedBeforeNexo()
    {
        var response = await Put("/api/documents/12/payment-terms", "{\"dryRun\":true}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid payment terms; nothing was saved", json);
        Assert.Contains("paymentMethodId, paymentMethod: send one of them.", json);
        Assert.Contains("dueDate, dueDays: send one of them.", json);
    }

    [Fact]
    public async Task AFieldTheEndpointDoesNotApplyIsRefused()
    {
        var response = await Put("/api/documents/12/payment-terms",
            "{\"paymentMethod\":\"Przelew\",\"dueDate\":\"2022-02-24\",\"amount\":1742.20}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("amount: not applied by this endpoint.", json);
    }

    [Fact]
    public async Task ABranchSymbolIsRefused()
    {
        var response = await Put("/api/documents/12/payment-terms",
            "{\"paymentMethod\":\"Przelew\",\"dueDays\":14,\"branchSymbol\":\"IT\"}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("branchSymbol is supported only by POST", json);
    }

    [Fact]
    public async Task AnInvalidExpectedBlockIsRefusedBeforeNexo()
    {
        var response = await Put("/api/documents/12/payment-terms",
            "{\"paymentMethodId\":3,\"dueDays\":14,\"expected\":{\"kind\":\"Cash\"}}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("expected.kind: 'Cash' is not one of Prepayment, Immediate, Deferred.", json);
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
