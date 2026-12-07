using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Numeracja;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Filters;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The manual extension of a stated number (<c>documentNumberExtension</c>, "IT" in FS 2025/03/2/IT) is applied as sent
/// or refused, never dropped: without it number 2 lands in the counter of FS 2025/03/2 (DMs).
/// </summary>
public sealed class DocumentNumberExtensionTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(null, 2)]
    [InlineData("IT", 2)]
    [InlineData("A1", 2)]
    [InlineData("2024", 2)]
    [InlineData("Ł", 2)]
    public void AcceptsWhatNexoKeepsAsSent(string? extension, int? documentNumber)
    {
        Assert.Null(DocumentNumberExtension.Validate(extension, documentNumber));
    }

    [Theory]
    [InlineData("IT", null, "documentNumberExtension needs documentNumber: the extension belongs to a stated number")]
    [InlineData("", 2, "documentNumberExtension must not be empty (leave it out for a number without an extension)")]
    [InlineData("   ", 2, "documentNumberExtension must not be empty (leave it out for a number without an extension)")]
    [InlineData("ITXYZ", 2, "documentNumberExtension 'ITXYZ' has 5 characters; Nexo keeps at most 4")]
    [InlineData("I/T", 2, "documentNumberExtension 'I/T' may hold letters and digits only: no '/', spaces or other signs")]
    [InlineData("/IT", 2, "documentNumberExtension '/IT' may hold letters and digits only: no '/', spaces or other signs")]
    [InlineData(" IT", 2, "documentNumberExtension ' IT' may hold letters and digits only: no '/', spaces or other signs")]
    [InlineData("I T", 2, "documentNumberExtension 'I T' may hold letters and digits only: no '/', spaces or other signs")]
    [InlineData("IT%", 2, "documentNumberExtension 'IT%' may hold letters and digits only: no '/', spaces or other signs")]
    [InlineData("I-T", 2, "documentNumberExtension 'I-T' may hold letters and digits only: no '/', spaces or other signs")]
    [InlineData("it", 2, "documentNumberExtension 'it' must be upper case: Nexo stores it as 'IT'")]
    public void RefusesWhatNexoWouldChangeOrDrop(string extension, int? documentNumber, string expected)
    {
        Assert.Equal(expected, DocumentNumberExtension.Validate(extension, documentNumber));
    }

    [Theory]
    [InlineData("FS 2025/03/", "2", "IT", "")]
    [InlineData("FS ", "2", "IT", "/03/2025")]
    public void AcceptsANumberThatShowsTheExtensionAfterTheNumber(string prefix, string number, string extension, string suffix)
    {
        Assert.Null(DocumentNumberExtension.Mismatch("IT", new PodgladNumeru(prefix, number, '/', extension, suffix)));
    }

    [Fact]
    public void RefusesANumberWithoutTheExtension()
    {
        Assert.Equal("Nexo shows FS 2025/03/2, not the extension /IT",
            DocumentNumberExtension.Mismatch("IT", new PodgladNumeru("FS 2025/03/", "2", '/', string.Empty, string.Empty)));
    }

    [Fact]
    public void RefusesANumberWithAnotherExtension()
    {
        Assert.Equal("Nexo shows FS 2025/03/2/ITA, not the extension /IT",
            DocumentNumberExtension.Mismatch("IT", new PodgladNumeru("FS 2025/03/", "2", '/', "ITA", string.Empty)));
    }

    [Fact]
    public void RefusesWhenNexoShowsNoNumber()
    {
        Assert.Equal("Nexo shows no number, not the extension /IT", DocumentNumberExtension.Mismatch("IT", null));
    }

    [Fact]
    public void ReadsTheExtensionOfADocumentNumber()
    {
        var withExtension = new DokumentDS { NumerWewnetrzny = new Sygnatura { Numer = 1, RozszerzenieNumeru = "IT" } };
        var withoutExtension = new DokumentDS { NumerWewnetrzny = new Sygnatura { Numer = 1, RozszerzenieNumeru = string.Empty } };

        Assert.Equal("IT", DocumentNumberExtension.Read(withExtension));
        Assert.Null(DocumentNumberExtension.Read(withoutExtension));
        Assert.Null(DocumentNumberExtension.Read(null));
        Assert.Null(DocumentNumberExtension.Read("FS 2025/03/1/IT"));
    }

    [Theory]
    [InlineData("{\"documentNumberExtension\":\"IT\"}", true)]
    [InlineData("{\"DocumentNumberExtension\":null}", true)]
    [InlineData("{\"documentNumber\":2}", false)]
    [InlineData("{\"meta\":{\"documentNumberExtension\":\"IT\"}}", false)]
    public void FindsATopLevelExtensionOnly(string body, bool expected)
    {
        Assert.Equal(expected, DocumentNumberFieldFilter.HasTopLevelField(body, DocumentNumberExtension.Field));
    }

    [Fact]
    public void OnlyTheSalesInvoiceAppliesTheExtension()
    {
        Assert.Equal(new[] { "sales-invoice" }, DocumentNumberExtension.SupportedEndpoints);
        Assert.Equal("documentNumberExtension is supported only by POST /api/documents/sales-invoice", DocumentNumberExtension.Unsupported);
    }
}

/// <summary>
/// HTTP contract of <c>documentNumberExtension</c>: only the sales invoice applies it, and clients can ask so. None of
/// these requests reaches the SDK.
/// </summary>
public sealed class DocumentNumberExtensionContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string ItemsJson = "\"items\":[{\"productSymbol\":\"TEST\",\"quantity\":1}]";

    private readonly HttpClient _client = CreateAuthenticatedClient(factory);

    [Fact]
    public async Task CapabilitiesListTheEndpointThatAppliesTheExtension()
    {
        var response = await _client.GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var endpoints = document.RootElement.GetProperty("data").GetProperty("documentNumberExtension")
            .EnumerateArray().Select(element => element.GetString()).ToArray();
        Assert.Equal(new[] { "sales-invoice" }, endpoints);
    }

    [Theory]
    [InlineData("/api/documents/receipt")]
    [InlineData("/api/documents/customer-order")]
    [InlineData("/api/documents/purchase-invoice")]
    [InlineData("/api/documents/sales-invoice-correction")]
    [InlineData("/api/warehouse-documents/pz")]
    public async Task EndpointsThatCannotApplyTheExtensionRefuseIt(string path)
    {
        var response = await PostAsync(path,
            "{\"type\":0,\"documentNumberExtension\":\"IT\",\"issueDate\":\"2025-03-07\"," + ItemsJson + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("documentNumberExtension is supported only by POST /api/documents/sales-invoice", json);
    }

    [Theory]
    [InlineData("{\"type\":1,\"documentNumberExtension\":\"IT\",\"issueDate\":\"2025-03-07\"," + ItemsJson + "}",
        "documentNumberExtension needs documentNumber")]
    [InlineData("{\"type\":1,\"documentNumber\":2,\"documentNumberExtension\":\"it\",\"issueDate\":\"2025-03-07\"," + ItemsJson + "}",
        "must be upper case")]
    [InlineData("{\"type\":1,\"documentNumber\":2,\"documentNumberExtension\":\"I/T\",\"issueDate\":\"2025-03-07\"," + ItemsJson + "}",
        "letters and digits only")]
    [InlineData("{\"type\":1,\"documentNumber\":2,\"documentNumberExtension\":\"\",\"issueDate\":\"2025-03-07\"," + ItemsJson + "}",
        "must not be empty")]
    public async Task TheSalesInvoiceRefusesAnExtensionNexoWouldNotKeep(string body, string expected)
    {
        var response = await PostAsync("/api/documents/sales-invoice", body);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, json);
    }

    private Task<HttpResponseMessage> PostAsync(string path, string json)
    {
        return _client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
    }

    private static HttpClient CreateAuthenticatedClient(NexoApiFactory factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
