using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>POST /api/documents/purchase-invoice-correction</c> (KFZ) and
/// <c>POST /api/warehouse-documents/pz-correction</c> (KPZ): invalid requests, the old dynamic shape included, are refused
/// before anything reaches Nexo, and capabilities announce both endpoints and their fields. None of these requests reaches
/// the SDK.
/// </summary>
public sealed class PurchaseCorrectionContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string InvoicePath = "/api/documents/purchase-invoice-correction";
    private const string ReceiptPath = "/api/warehouse-documents/pz-correction";

    [Fact]
    public async Task CapabilitiesListTheEndpointsAndFields()
    {
        var response = await Client().GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");
        Assert.Equal(PurchaseCorrectionRules.SupportedEndpoints,
            data.GetProperty("purchaseCorrection").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(PurchaseCorrectionRules.SupportedFields,
            data.GetProperty("purchaseCorrectionFields").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Contains(InvoicePath, PurchaseCorrectionRules.SupportedEndpoints);
        Assert.Contains(ReceiptPath, PurchaseCorrectionRules.SupportedEndpoints);
    }

    [Fact]
    public async Task TheOldShapeIsRefusedByNameBeforeNexo()
    {
        // What the dynamic endpoint took: a correction without an FZ (customerId), a reason, dryRun and a unit per line.
        var response = await Post(InvoicePath,
            "{\"customerId\":12,\"correctionReason\":\"Zwrot\",\"dryRun\":true,\"issueDate\":\"2026-12-02\"," +
            "\"items\":[{\"productSymbol\":\"BOOTS_43\",\"quantityCorrection\":-1,\"unit\":\"par\"}]}");
        var json = Text(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid KFZ request; nothing was saved", json);
        Assert.Contains("customerId: not applied: a correction without a corrected document is not supported", json);
        Assert.Contains("correctionReason: not applied", json);
        Assert.Contains("dryRun: not applied: replaced by validateOnly.", json);
        Assert.Contains("items[0].unit: not applied", json);
        Assert.Contains("originalDocumentId: required (the FZ to correct).", json);
    }

    [Fact]
    public async Task AKfzWithoutTheSuppliersDocumentIsRefusedBeforeNexo()
    {
        var response = await Post(InvoicePath,
            "{\"originalDocumentId\":113535,\"validateOnly\":true,\"items\":[{\"originalPositionId\":501,\"quantityCorrection\":-1}]}");
        var json = Text(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("externalNumber: required (the supplier's correcting invoice number)", json);
        Assert.Contains("issueDate: required (the date of the supplier's correcting invoice).", json);
        Assert.Contains("receiptDate: required", json);
        Assert.Contains("ksefNumber or outsideKsefReason: required on a KFZ.", json);
    }

    [Fact]
    public async Task AKfzSaveWithoutItsGuardsIsRefusedBeforeNexo()
    {
        var response = await Post(InvoicePath,
            "{\"originalDocumentId\":113535,\"externalNumber\":\"KOR/1\",\"issueDate\":\"2026-12-02\",\"receiptDate\":\"2026-12-03\"," +
            "\"items\":[{\"originalPositionId\":501,\"quantityCorrection\":-1}]}");
        var json = Text(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("expectedNumber: required to save", json);
        Assert.Contains("expectedGrossChange: required to save", json);
    }

    [Fact]
    public async Task AKpzRefusesTheInvoiceFieldsBeforeNexo()
    {
        var response = await Post(ReceiptPath,
            "{\"originalDocumentId\":2201,\"validateOnly\":true,\"issueDate\":\"2026-12-05\",\"externalNumber\":\"KOR/1\"," +
            "\"items\":[{\"originalPositionId\":501,\"quantityCorrection\":-1}]}");
        var json = Text(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid KPZ request; nothing was saved", json);
        Assert.Contains("externalNumber: a KFZ field", json);
        Assert.DoesNotContain("originalDocumentId", json);

        var ksef = await Post(ReceiptPath,
            "{\"originalDocumentId\":2201,\"validateOnly\":true,\"issueDate\":\"2026-12-05\",\"ksefNumber\":\"5260250274-20261202-0A1B2C3D4E5F-AB\"," +
            "\"items\":[{\"originalPositionId\":501,\"quantityCorrection\":-1}]}");
        Assert.Equal(HttpStatusCode.BadRequest, ksef.StatusCode);
        Assert.Contains("ksefNumber: a KFZ field", Text(await ksef.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task ASwapNeedsTheReplacedPositionInTheRequest()
    {
        var response = await Post(ReceiptPath,
            "{\"originalDocumentId\":2201,\"validateOnly\":true,\"issueDate\":\"2026-12-05\"," +
            "\"items\":[{\"replacesPositionId\":501,\"productId\":7009,\"quantityCorrection\":2,\"priceNetCorrection\":10.5}]}");
        var json = Text(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("items[0].replacesPositionId: position 501 must be corrected to 0 in the same request", json);
    }

    /// <summary>The message and errors of a response, decoded (the serializer escapes an apostrophe as \u0027).</summary>
    private static string Text(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var parts = new List<string> { root.GetProperty("message").GetString() ?? string.Empty };
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            parts.AddRange(errors.EnumerateArray().Select(e => e.GetString() ?? string.Empty));
        }

        return string.Join("\n", parts);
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
