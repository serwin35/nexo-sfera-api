using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using InsERT.Moria.ModelDanych;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using NexoSferaApi.Filters;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// One API key issues documents in every branch it was granted (<c>DefaultBranch</c> + <c>AllowedBranches</c>) and in
/// no other; a key without <c>AllowedBranches</c> keeps exactly its old behaviour.
/// </summary>
public sealed class RequestBranchTests
{
    [Fact]
    public void AKeyWithoutAllowedBranchesIsGrantedOnlyItsDefaultBranch()
    {
        Assert.Equal(new[] { "DMs" }, RequestBranch.Allowed("DMs", null));
        Assert.Empty(RequestBranch.Allowed(null, null));
        Assert.Empty(RequestBranch.Allowed("", Array.Empty<string>()));
    }

    [Fact]
    public void AllowedBranchesAddToTheDefaultBranchInOrderWithoutBlanksOrRepeats()
    {
        Assert.Equal(new[] { "DMs", "IT" }, RequestBranch.Allowed("DMs", new[] { "DMs", "IT" }));
        Assert.Equal(new[] { "DMs", "IT", "WAW" }, RequestBranch.Allowed("DMs", new[] { "IT", " ", null, "IT", "WAW" }));
        Assert.Equal(new[] { "IT" }, RequestBranch.Allowed(null, new[] { "IT" }));
    }

    [Theory]
    [InlineData("DMs")]
    [InlineData(null)]
    public void WithoutBranchSymbolTheRequestWorksAsBefore(string? defaultBranch)
    {
        var resolution = RequestBranch.Resolve(null, defaultBranch, RequestBranch.Allowed(defaultBranch, null));

        Assert.Equal(new RequestBranch.Resolution(defaultBranch, false, null), resolution);
    }

    [Fact]
    public void AGrantedBranchIsTheRequestsBranch()
    {
        var resolution = RequestBranch.Resolve("IT", "DMs", RequestBranch.Allowed("DMs", new[] { "DMs", "IT" }));

        Assert.Equal(new RequestBranch.Resolution("IT", true, null), resolution);
    }

    [Fact]
    public void NamingTheDefaultBranchIsAllowedWithoutAllowedBranches()
    {
        var resolution = RequestBranch.Resolve("DMs", "DMs", RequestBranch.Allowed("DMs", null));

        Assert.Equal(new RequestBranch.Resolution("DMs", true, null), resolution);
    }

    [Fact]
    public void AnExistingKeyCannotNameAnotherBranch()
    {
        var resolution = RequestBranch.Resolve("IT", "DMs", RequestBranch.Allowed("DMs", null));

        Assert.Null(resolution.Branch);
        Assert.Equal("branchSymbol 'IT' is not allowed for this API key; allowed: DMs; nothing saved.", resolution.Refusal);
    }

    [Fact]
    public void ARefusalNamesTheAllowedSet()
    {
        var resolution = RequestBranch.Resolve("WAW", "DMs", RequestBranch.Allowed("DMs", new[] { "IT" }));

        Assert.Equal("branchSymbol 'WAW' is not allowed for this API key; allowed: DMs, IT; nothing saved.", resolution.Refusal);
    }

    [Fact]
    public void AKeyWithoutBranchesCannotNameOne()
    {
        var resolution = RequestBranch.Resolve("IT", null, RequestBranch.Allowed(null, null));

        Assert.Equal("branchSymbol 'IT': this API key may not name a branch (it has no DefaultBranch or AllowedBranches); nothing saved.",
            resolution.Refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AnEmptyBranchSymbolIsRefused(string requested)
    {
        var resolution = RequestBranch.Resolve(requested, "DMs", RequestBranch.Allowed("DMs", new[] { "IT" }));

        Assert.Equal("branchSymbol must not be empty (leave it out for the API key's branch); nothing saved.", resolution.Refusal);
    }

    [Theory]
    [InlineData("it")]
    [InlineData("IT ")]
    public void SymbolsCompareExactlyAsNexoLooksThemUp(string requested)
    {
        var resolution = RequestBranch.Resolve(requested, "DMs", RequestBranch.Allowed("DMs", new[] { "IT" }));

        Assert.NotNull(resolution.Refusal);
    }

    [Fact]
    public void AGrantedBranchBecomesTheBranchTheRouterApplies()
    {
        var context = Context("DMs", "MG", "DMs", "IT");

        var resolution = RequestBranch.Apply(context, "IT");

        Assert.Equal(new RequestBranch.Resolution("IT", true, null, "MG"), resolution);
        Assert.Equal("IT", RequestBranch.Override(context));
    }

    [Fact]
    public void WithoutBranchSymbolTheRouterKeepsTheKeysBranch()
    {
        var context = Context("DMs", "MG", "DMs", "IT");

        var resolution = RequestBranch.Apply(context, null);

        Assert.Equal(new RequestBranch.Resolution("DMs", false, null, "MG"), resolution);
        Assert.Null(RequestBranch.Override(context));
    }

    [Fact]
    public void ARefusedBranchNeverReachesTheRouter()
    {
        var context = Context("DMs", null, "DMs");

        var resolution = RequestBranch.Apply(context, "IT");

        Assert.NotNull(resolution.Refusal);
        Assert.Null(RequestBranch.Override(context));
        Assert.Null(RequestBranch.Override(null));
    }

    [Fact]
    public void APrincipalWithOnlyTheDefaultBranchClaimIsGrantedThatBranch()
    {
        // A principal built without NexoAllowedBranch claims (another handler) still gets DefaultBranch only.
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("NexoBranch", "DMs") }, "test")) };

        Assert.Null(RequestBranch.Apply(context, "DMs").Refusal);
        Assert.NotNull(RequestBranch.Apply(context, "IT").Refusal);
    }

    [Fact]
    public void NothingIsCheckedWithoutANamedBranch()
    {
        // The key's own branch, not named: the endpoint works as before (the sales invoice keeps its TenantBranch check).
        var notNamed = new RequestBranch.Resolution("DMs", false, null);

        Assert.Null(RequestBranch.Check(notNamed, new DokumentDS(), RequestBranch.Kind.Receipt, "before the number", NullLogger.Instance));
    }

    [Fact]
    public void ADocumentInTheNamedBranchGoesOn()
    {
        var named = new RequestBranch.Resolution("IT", true, null);
        var header = new DokumentDS { MiejsceWprowadzenia = new Oddzial { Symbol = "IT" } };

        Assert.Null(RequestBranch.Check(named, header, RequestBranch.Kind.Receipt, "before the number", NullLogger.Instance));
    }

    [Fact]
    public void ADocumentInAnotherBranchIsRefused()
    {
        var named = new RequestBranch.Resolution("IT", true, null);
        var header = new DokumentPZ { MiejsceWprowadzenia = new Centrala { Symbol = "DMs" } };

        Assert.Equal("Branch IT of this API key: Nexo put the PZ in branch DMs; nothing saved.",
            RequestBranch.Check(named, header, RequestBranch.Kind.ExternalReceipt, "before Zapisz()", NullLogger.Instance));
    }

    [Fact]
    public void ADocumentWithoutABranchIsRefused()
    {
        var named = new RequestBranch.Resolution("IT", true, null);

        Assert.Equal("Branch IT of this API key: the purchase invoice (FZ) has no branch (Dokument.MiejsceWprowadzenia); nothing saved.",
            RequestBranch.Check(named, new DokumentDZ(), RequestBranch.Kind.PurchaseInvoice, "before the number", NullLogger.Instance));
    }

    [Fact]
    public void EveryDocumentTheEndpointsCreateCarriesItsBranch()
    {
        // TenantBranch.Read reads Dokument.MiejsceWprowadzenia: every header the endpoints check is a Dokument.
        Dokument[] headers = { new DokumentDS(), new DokumentDZ(), new DokumentZK(), new DokumentWZ(), new DokumentPZ(), new DokumentRW(), new DokumentPW() };

        foreach (var header in headers)
        {
            header.MiejsceWprowadzenia = new Oddzial { Symbol = "IT" };
            Assert.Equal("IT", TenantBranch.Read(header));
        }
    }

    [Fact]
    public void EveryKindHasAName()
    {
        foreach (var kind in Enum.GetValues<RequestBranch.Kind>())
        {
            Assert.False(string.IsNullOrEmpty(RequestBranch.Name(kind)));
        }
    }

    [Fact]
    public void ACorrectionInTheCorrectedDocumentsBranchGoesOn()
    {
        var original = new DokumentDS { MiejsceWprowadzenia = new Oddzial { Symbol = "IT" } };
        var correction = new DokumentDS { MiejsceWprowadzenia = new Oddzial { Symbol = "IT" } };

        Assert.Null(RequestBranch.CheckInherited(correction, original, "KFS"));
    }

    [Fact]
    public void ACorrectionInAnotherBranchIsRefused()
    {
        var original = new DokumentDS { MiejsceWprowadzenia = new Oddzial { Symbol = "IT" } };
        var correction = new DokumentDS { MiejsceWprowadzenia = new Centrala { Symbol = "DMs" } };

        Assert.Equal("The KFS would be in branch DMs, the document it corrects is in branch IT; nothing saved.",
            RequestBranch.CheckInherited(correction, original, "KFS"));
        Assert.Equal("The KFS would be in branch (none), the document it corrects is in branch IT; nothing saved.",
            RequestBranch.CheckInherited(new DokumentDS(), original, "KFS"));
    }

    [Fact]
    public void ACorrectionOfADocumentWithoutABranchIsNotChecked()
    {
        Assert.Null(RequestBranch.CheckInherited(new DokumentDS { MiejsceWprowadzenia = new Oddzial { Symbol = "IT" } }, new DokumentDS(), "KFS"));
        Assert.Null(RequestBranch.CheckInherited(new DokumentDS(), null, "KFS"));
    }

    [Theory]
    [InlineData("{\"branchSymbol\":\"IT\"}", true)]
    [InlineData("{\"BranchSymbol\":null}", true)]
    [InlineData("{\"items\":[{\"branchSymbol\":\"IT\"}]}", false)]
    [InlineData("{\"type\":1}", false)]
    public void TheFilterSeesOnlyATopLevelBranchSymbol(string body, bool expected)
    {
        Assert.Equal(expected, DocumentNumberFieldFilter.HasTopLevelField(body, RequestBranch.Field));
    }

    [Fact]
    public void TheRefusalListsTheEndpointsThatApplyIt()
    {
        Assert.Equal(10, RequestBranch.SupportedEndpoints.Count);
        Assert.StartsWith("branchSymbol is supported only by POST /api/documents/sales-invoice, POST /api/documents/receipt,",
            RequestBranch.Unsupported);
        Assert.EndsWith("POST /api/warehouse-documents/pw; a correction or a return takes the branch of the document it corrects",
            RequestBranch.Unsupported);
    }

    private static DefaultHttpContext Context(string? defaultBranch, string? warehouse, params string[] allowed)
    {
        var claims = new List<Claim>();
        if (defaultBranch != null)
        {
            claims.Add(new Claim("NexoBranch", defaultBranch));
        }

        if (warehouse != null)
        {
            claims.Add(new Claim("NexoWarehouse", warehouse));
        }

        claims.AddRange(allowed.Select(branch => new Claim(RequestBranch.AllowedClaim, branch)));
        return new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
    }
}

/// <summary>
/// HTTP contract of <c>branchSymbol</c>: a branch the key was not granted is refused before anything reaches Nexo, and
/// every endpoint that does not apply the field refuses it. None of these requests reaches the SDK.
/// </summary>
public sealed class RequestBranchContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string ItemsJson = "\"items\":[{\"productSymbol\":\"TEST\",\"quantity\":1}]";

    [Fact]
    public async Task CapabilitiesListTheEndpointsThatApplyIt()
    {
        var response = await Client(NexoApiFactory.ApiKey).GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var endpoints = document.RootElement.GetProperty("data").GetProperty("requestBranch")
            .EnumerateArray().Select(element => element.GetString()!).ToArray();
        Assert.Equal(RequestBranch.SupportedEndpoints, endpoints);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice-correction")]
    [InlineData("/api/documents/receipt-return")]
    [InlineData("/api/documents/purchase-invoice-correction")]
    [InlineData("/api/documents/realize-orders")]
    [InlineData("/api/documents/shop-sale")]
    [InlineData("/api/warehouse-documents/mm")]
    [InlineData("/api/customer-orders")]
    public async Task EndpointsThatDoNotApplyItRefuseIt(string path)
    {
        var response = await Post(NexoApiFactory.BranchesApiKey, path, "{\"type\":0,\"branchSymbol\":\"IT\"," + ItemsJson + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("branchSymbol is supported only by POST /api/documents/sales-invoice", json);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice")]
    [InlineData("/api/documents/purchase-invoice")]
    [InlineData("/api/documents/customer-order")]
    public async Task AKeyWithoutBranchesCannotNameOne(string path)
    {
        var response = await Post(NexoApiFactory.ApiKey, path,
            "{\"type\":1,\"branchSymbol\":\"IT\",\"issueDate\":\"2025-03-07\"," + ItemsJson + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("this API key may not name a branch", json);
    }

    [Fact]
    public async Task ABranchOutsideTheAllowedSetIsRefusedNamingTheSet()
    {
        var response = await Post(NexoApiFactory.BranchesApiKey, "/api/documents/sales-invoice",
            "{\"type\":1,\"branchSymbol\":\"WAW\",\"issueDate\":\"2025-03-07\"," + ItemsJson + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("branchSymbol 'WAW' is not allowed for this API key; allowed: DMs, IT", json);
    }

    [Fact]
    public async Task AWarehouseDocumentRefusesABranchOutsideTheAllowedSet()
    {
        var response = await Post(NexoApiFactory.BranchesApiKey, "/api/warehouse-documents/pz",
            "{\"type\":1,\"warehouseSymbol\":\"MG\",\"branchSymbol\":\"it\"," + ItemsJson + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("branchSymbol 'it' is not allowed for this API key; allowed: DMs, IT", json);
    }

    private Task<HttpResponseMessage> Post(string apiKey, string path, string json) =>
        Client(apiKey).PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

    private HttpClient Client(string apiKey)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return client;
    }
}
