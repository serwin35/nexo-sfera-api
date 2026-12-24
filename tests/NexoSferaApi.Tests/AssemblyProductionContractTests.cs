using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Services;
using Xunit;
using ReadStatus = NexoSferaApi.Helpers.AssemblyOrderReader.ReadStatus;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>POST /api/assembly/production</c> and its three reads, with the SDK replaced by
/// <see cref="ScriptedSferaProxy"/>. The rules themselves are in <c>AssemblyProductionRulesTests</c> (portable tests).
/// </summary>
public sealed class AssemblyProductionContractTests : IClassFixture<NexoApiFactory>, IDisposable
{
    private const string Production = "/api/assembly/production";
    private const string ByReference = "/api/assembly/by-reference/wfpp:1234:1";
    private const string ByKit = "/api/assembly/by-kit/10?from=2026-12-01";
    private const string Documents = "/api/assembly/documents?orderId=26&issueId=28&receiptId=27";
    private const string Secret = "SECRET Server=sql;Password=x";

    private const string ListBody = """
        {"referenceKey":"wfpp:1234:1","kitId":10,"quantity":15,"warehouseSymbol":"MAG","composition":"list",
         "components":[{"productId":11,"quantityPerKit":"0.024","unit":"mb"}],"apply":true}
        """;

    private readonly WebApplicationFactory<Program> _app;
    private readonly ScriptedSferaProxy _sfera;
    private readonly HttpClient _client;
    private readonly HttpClient _anonymous;

    public AssemblyProductionContractTests(NexoApiFactory factory)
    {
        var proxy = DispatchProxy.Create<ISferaService, ScriptedSferaProxy>();
        _sfera = (ScriptedSferaProxy)(object)proxy;
        _app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(proxy);
        }));
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        _anonymous = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public void Dispose()
    {
        _client.Dispose();
        _anonymous.Dispose();
        _app.Dispose();
    }

    private async Task<(HttpStatusCode Status, JsonElement Json, HttpResponseMessage Response)> Send(
        Task<HttpResponseMessage> request)
    {
        var response = await request;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, document.RootElement.Clone(), response);
    }

    private Task<(HttpStatusCode Status, JsonElement Json, HttpResponseMessage Response)> Post(string body = ListBody) =>
        Send(_client.PostAsync(Production, new StringContent(body, Encoding.UTF8, "application/json")));

    private Task<(HttpStatusCode Status, JsonElement Json, HttpResponseMessage Response)> Get(string path) => Send(_client.GetAsync(path));

    private static AssemblyProductionDto Assembly(bool replayed = false, bool canceled = false) => new()
    {
        ReferenceKey = "wfpp:1234:1",
        KitId = 10,
        Quantity = 15,
        IsCanceled = canceled,
        Replayed = replayed,
        Saved = true,
        State = "realized",
        Order = new AssemblyProductionDocumentDto { Id = 26, Number = "ZM 1/2026", Symbol = "ZM", IsCanceled = canceled },
        Issue = new AssemblyProductionDocumentDto { Id = 28, Number = "RW 1/2026", Symbol = "RW", WarehouseCost = 132.82m },
        Receipt = new AssemblyProductionDocumentDto { Id = 27, Number = "PW 2/2026", Symbol = "PW", WarehouseCost = 132.82m },
    };

    private static List<ShopSaleExistingDocumentDto> Holders() => new()
    {
        new() { Id = 501, FullNumber = "FS 7/2026", Symbol = "FS", ReferenceKey = "wfpp:1234:1", IsCanceled = false },
    };

    [Fact]
    public async Task EveryRouteNeedsAnApiKey()
    {
        var post = await _anonymous.PostAsync(Production, new StringContent(ListBody, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        foreach (var path in new[] { ByReference, ByKit, Documents })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.GetAsync(path)).StatusCode);
        }

        Assert.Equal(0, _sfera.LockCalls);
    }

    [Theory]
    [InlineData("\"composition\":\"list\"", "components")]
    [InlineData("\"composition\":\"list\",\"components\":[]", "components")]
    [InlineData("\"composition\":\"card\",\"components\":[{\"productId\":11,\"quantityPerKit\":\"1\",\"unit\":\"szt\"}]", "components")]
    [InlineData("\"composition\":\"card\",\"issueDate\":\"2026-12-24\"", "issueDate")]
    [InlineData("\"components\":[{\"productId\":11,\"quantityPerKit\":\"1\",\"unit\":\"szt\"}]", "composition")]
    public async Task AMalformedRequestIs400AndNeverReachesNexo(string composition, string field)
    {
        var (status, json, _) = await Post(
            "{\"referenceKey\":\"wfpp:1234:1\",\"kitId\":10,\"quantity\":15,\"warehouseSymbol\":\"MAG\",\"apply\":true," + composition + "}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.StartsWith(field + ":", Assert.Single(json.GetProperty("errors").EnumerateArray()).GetString());
        Assert.Equal(0, _sfera.LockCalls);
    }

    [Fact]
    public async Task ARequestWithoutAKeyIs400()
    {
        var (status, json, _) = await Post("{\"kitId\":10,\"quantity\":15,\"warehouseSymbol\":\"MAG\",\"composition\":\"card\"}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.StartsWith("referenceKey:", Assert.Single(json.GetProperty("errors").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task ASavedOrderIs201WithItsDocumentsAndWhereToReadIt()
    {
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.Saved, Assembly());

        var (status, json, response) = await Post();
        var data = json.GetProperty("data");

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("/api/assembly/by-reference/wfpp%3A1234%3A1", response.Headers.Location?.OriginalString);
        Assert.Equal(new[] { 26, 28, 27 }, new[] { "order", "issue", "receipt" }.Select(name => data.GetProperty(name).GetProperty("id").GetInt32()));
        Assert.False(data.GetProperty("replayed").GetBoolean());
        Assert.False(data.GetProperty("isCanceled").GetBoolean());
    }

    /// <summary>The document exists, so a difference is not an HTTP error: the client links it and marks it for a check.</summary>
    [Fact]
    public async Task ASaveWithDifferencesIsStill201()
    {
        var assembly = Assembly();
        assembly.State = "savedWithDifferences";
        assembly.Differences.Add("RW THREAD: 192.8, planned 192.75.");
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.Saved, assembly);

        var (status, json, _) = await Post();

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Single(json.GetProperty("data").GetProperty("differences").EnumerateArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameKeyAgainIs200WithReplayedAndWhetherTheOrderIsCancelled(bool canceled)
    {
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.Replayed, Assembly(replayed: true, canceled));

        var (status, json, _) = await Post();
        var data = json.GetProperty("data");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(data.GetProperty("replayed").GetBoolean());
        Assert.Equal(canceled, data.GetProperty("isCanceled").GetBoolean());
        Assert.Equal(26, data.GetProperty("order").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task ADryRunIs200AndSavesNothing()
    {
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.DryRun, new AssemblyProductionDto { CanSave = true });

        var (status, json, _) = await Post();

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(json.GetProperty("data").GetProperty("saved").GetBoolean());
        Assert.Equal("nothingSaved", json.GetProperty("data").GetProperty("state").GetString());
    }

    [Fact]
    public async Task AKeyOnAnotherDocumentIs409WithTheDocumentThatHoldsIt()
    {
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.Conflict, Holders: Holders());

        var (status, json, _) = await Post();

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(501, Assert.Single(json.GetProperty("data").EnumerateArray()).GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task MissingStockIs422WithTheShortages()
    {
        var assembly = new AssemblyProductionDto { Refusals = { "Not enough free stock in MAG for: THREAD." } };
        assembly.Shortages.Add(new AssemblyProductionShortageDto { ProductId = 13, Symbol = "THREAD", Unit = "m", Needed = 192.75m, Free = 150 });
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.Refused, assembly);

        var (status, json, _) = await Post();
        var shortage = Assert.Single(json.GetProperty("data").GetProperty("shortages").EnumerateArray());

        Assert.Equal((HttpStatusCode)422, status);
        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.Single(json.GetProperty("errors").EnumerateArray());
        Assert.Equal(192.75m, shortage.GetProperty("needed").GetDecimal());
        Assert.Equal(150m, shortage.GetProperty("free").GetDecimal());
    }

    [Fact]
    public async Task AFailedKeySearchIs503AndSaysNothingWasCreated()
    {
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.SearchFailed);

        var (status, json, _) = await Post();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("nothing was created", json.GetProperty("message").GetString());
    }

    [Fact]
    public async Task ASaveNexoReportedButDoesNotHoldIs500AndPointsToTheKeyRead()
    {
        _sfera.Respond = () => new AssemblyProductionOutcome(AssemblyProductionResult.Unknown, new AssemblyProductionDto());

        var (status, json, _) = await Post();

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Contains("by-reference", json.GetProperty("message").GetString());
    }

    /// <summary>
    /// The connection to Nexo opens before the work starts, so a failure there attempted nothing. A failed read is 503 on every
    /// read route, never a 404 or an empty list. The client gets an error id, the text of the exception stays in the log.
    /// </summary>
    [Fact]
    public async Task WithoutANexoConnectionEveryRouteIs503WithAnErrorIdOnly()
    {
        _sfera.Throw = new InvalidOperationException(Secret);

        var post = await Post();
        Assert.Contains("nothing was created", post.Json.GetProperty("message").GetString());
        foreach (var (status, json, _) in new[] { post, await Get(ByReference), await Get(ByKit), await Get(Documents) })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
            Assert.False(json.GetProperty("success").GetBoolean());
            Assert.Contains("traceId", Assert.Single(json.GetProperty("errors").EnumerateArray()).GetString());
            Assert.DoesNotContain("SECRET", json.GetRawText());
        }
    }

    [Fact]
    public async Task AnExceptionAfterTheWorkStartedIsAnUnknownOutcome()
    {
        using var app = _app.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(DispatchProxy.Create<ISferaService, FailingWorkProxy>());
        }));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);

        var (status, json, _) = await Send(client.PostAsync(Production, new StringContent(ListBody, Encoding.UTF8, "application/json")));

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Contains("by-reference", json.GetProperty("message").GetString());
        Assert.Contains("traceId", Assert.Single(json.GetProperty("errors").EnumerateArray()).GetString());
        Assert.DoesNotContain("SECRET", json.GetRawText());
    }

    [Fact]
    public async Task AnOrderFoundByItsKeyIs200WithItsCancellation()
    {
        _sfera.Respond = () => new AssemblyOrderReader.KeyLookup(ReadStatus.Found, Assembly(canceled: true), new());

        var (status, json, _) = await Get(ByReference);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(json.GetProperty("data").GetProperty("isCanceled").GetBoolean());
        Assert.Equal(28, json.GetProperty("data").GetProperty("issue").GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task AKeyNobodyHoldsIs404AndAKeyOnAnotherDocumentIs409()
    {
        _sfera.Respond = () => new AssemblyOrderReader.KeyLookup(ReadStatus.NotFound, null, new());
        Assert.Equal(HttpStatusCode.NotFound, (await Get(ByReference)).Status);

        _sfera.Respond = () => new AssemblyOrderReader.KeyLookup(ReadStatus.Conflict, null, Holders());
        var (status, json, _) = await Get(ByReference);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Single(json.GetProperty("data").EnumerateArray());
    }

    [Fact]
    public async Task TheOrdersOfAKitAreListedWithTheirCancellation()
    {
        _sfera.Respond = () => new AssemblyOrderReader.ReadResult<List<AssemblyOfKitDto>>(ReadStatus.Found, new List<AssemblyOfKitDto>
        {
            new() { Id = 26, Number = "ZM 1/2026", IssueDate = "2026-12-24", Quantity = 15, ReferenceKey = "wfpp:1234:1", IsCanceled = false, IssueId = 28, ReceiptId = 27 },
            new() { Id = 30, Number = "ZM 2/2026", IssueDate = "2026-12-24", Quantity = 5, IsCanceled = true },
        });

        var (status, json, _) = await Get(ByKit);
        var rows = json.GetProperty("data").EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { false, true }, rows.Select(row => row.GetProperty("isCanceled").GetBoolean()));
        Assert.Equal(new[] { 28, 27 }, new[] { rows[0].GetProperty("issueId").GetInt32(), rows[0].GetProperty("receiptId").GetInt32() });
    }

    [Theory]
    [InlineData(ReadStatus.NotFound, HttpStatusCode.NotFound)]
    [InlineData(ReadStatus.Forbidden, HttpStatusCode.Forbidden)]
    public async Task AListThatWouldNotBeWholeIsAnErrorNotAShorterList(ReadStatus read, HttpStatusCode expected)
    {
        _sfera.Respond = () => new AssemblyOrderReader.ReadResult<List<AssemblyOfKitDto>>(read, Message: "why");

        var (status, json, _) = await Get(ByKit);

        Assert.Equal(expected, status);
        Assert.Equal("why", json.GetProperty("message").GetString());
        Assert.False(json.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task TheStateOfTheThreeDocumentsTellsMissingFromCancelled()
    {
        _sfera.Respond = () => new AssemblyOrderReader.ReadResult<AssemblyDocumentsDto>(ReadStatus.Found, new AssemblyDocumentsDto
        {
            Order = new AssemblyDocumentStateDto { Id = 26, Exists = true, Number = "ZM 1/2026", IsCanceled = true },
            Issue = new AssemblyDocumentStateDto { Id = 28 },
        });

        var (status, json, _) = await Get(Documents);
        var data = json.GetProperty("data");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(data.GetProperty("order").GetProperty("isCanceled").GetBoolean());
        Assert.False(data.GetProperty("issue").GetProperty("exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("receipt").ValueKind);
    }

    [Fact]
    public async Task AnIdOfAnotherKindOfDocumentIs409()
    {
        _sfera.Respond = () => new AssemblyOrderReader.ReadResult<AssemblyDocumentsDto>(ReadStatus.Conflict, Message: "Document 28 is not a RW");

        Assert.Equal(HttpStatusCode.Conflict, (await Get(Documents)).Status);
    }

    [Theory]
    [InlineData("/api/assembly/by-reference/123456789012345678901234567890123456789012345678901")]
    [InlineData("/api/assembly/by-kit/10")]
    [InlineData("/api/assembly/by-kit/10?from=01.12.2026")]
    [InlineData("/api/assembly/documents")]
    [InlineData("/api/assembly/documents?orderId=0")]
    public async Task AReadWithoutItsArgumentIs400AndNeverReachesNexo(string path)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(path)).Status);
        Assert.Equal(0, _sfera.LockCalls);
    }
}

/// <summary>Runs the work item, which fails inside.</summary>
public class FailingWorkProxy : SferaServiceProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        nameof(ISferaService.ExecuteWithLockAsync) => Task.FromResult(((Func<AssemblyProductionOutcome>)args![0]!)()),
        nameof(ISferaService.GetSfera) => throw new InvalidOperationException("SECRET Server=sql;Password=x"),
        _ => base.Invoke(targetMethod, args),
    };
}
