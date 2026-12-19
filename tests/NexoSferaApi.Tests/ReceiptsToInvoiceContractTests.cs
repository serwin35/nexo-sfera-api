using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of <c>GET /api/documents/receipts-to-invoice</c>: a bad request is a 400 before the database is asked,
/// no connection or a failed query is a 503 without the exception's text and never an empty list, and capabilities
/// announce it. The Sfera service is a fake that hands out a scripted connection string and counts the calls.
/// </summary>
public sealed class ReceiptsToInvoiceContractTests : IClassFixture<NexoApiFactory>, IDisposable
{
    private const string Path = "/api/documents/receipts-to-invoice";

    /// <summary>A connection string SqlClient refuses at once ("Keyword not supported"), naming this secret.</summary>
    private const string BrokenConnection = "SecretKeyword=SECRET-connection-value";

    private readonly WebApplicationFactory<Program> _app;
    private readonly ConnectionSferaProxy _sfera;
    private readonly HttpClient _client;

    public ReceiptsToInvoiceContractTests(NexoApiFactory factory)
    {
        var proxy = DispatchProxy.Create<ISferaService, ConnectionSferaProxy>();
        _sfera = (ConnectionSferaProxy)(object)proxy;
        _app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(proxy);
        }));
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task TheListNeedsAnApiKey()
    {
        using var anonymous = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await anonymous.GetAsync($"{Path}?dateFrom=2027-01-01");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, _sfera.ConnectionStringCalls);
    }

    [Theory]
    [InlineData("", "dateFrom: required (yyyy-MM-dd)")]
    [InlineData("?dateTo=2027-01-31", "dateFrom: required (yyyy-MM-dd)")]
    [InlineData("?dateFrom=2027-1-5", "dateFrom: expected yyyy-MM-dd")]
    [InlineData("?dateFrom=2027-01-05&dateTo=31.01.2027", "dateTo: expected yyyy-MM-dd")]
    [InlineData("?dateFrom=2027-01-05&dateTo=2027-01-04", "dateTo: before dateFrom")]
    [InlineData("?dateFrom=2027-01-01&dateTo=2028-01-02", "dateFrom..dateTo: at most 366 days")]
    public async Task ABadRequestIs400BeforeTheDatabase(string query, string error)
    {
        _sfera.ConnectionString = BrokenConnection;

        var response = await _client.GetAsync(Path + query);
        var json = await Json(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.Equal("Invalid receipts-to-invoice request", json.GetProperty("message").GetString());
        Assert.Equal(new[] { error }, json.GetProperty("errors").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, _sfera.ConnectionStringCalls);
    }

    [Fact]
    public async Task NoConnectionIs503NotAnEmptyList()
    {
        _sfera.ConnectionString = null;

        var response = await _client.GetAsync($"{Path}?dateFrom=2027-01-01&dateTo=2027-01-31");
        var json = await Json(response);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.Equal("Not connected to Nexo", json.GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
    }

    [Fact]
    public async Task AFailedQueryIs503WithoutTheExceptionText()
    {
        _sfera.ConnectionString = BrokenConnection;

        var response = await _client.GetAsync($"{Path}?dateFrom=2027-01-01&dateTo=2027-01-31&includeInvoiced=true");
        var body = await response.Content.ReadAsStringAsync();
        var json = await Json(response);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Receipts to invoice could not be read; the bridge log has the details",
            json.GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("errors").ValueKind);
        Assert.DoesNotContain("SECRET", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Keyword", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, _sfera.ConnectionStringCalls);
    }

    [Fact]
    public async Task CapabilitiesAnnounceReceiptInvoicing()
    {
        var response = await _client.GetAsync("/api/documents/capabilities");
        var json = await Json(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(json.GetProperty("data").GetProperty("receiptInvoicing").GetBoolean());
    }
}

/// <summary>
/// An <see cref="ISferaService"/> that returns <see cref="ConnectionString"/> and counts the calls; every other member
/// returns its default and <c>ExecuteWithLockAsync</c> is never expected.
/// </summary>
public class ConnectionSferaProxy : DispatchProxy
{
    private static readonly MethodInfo FromResult = typeof(Task).GetMethods()
        .Single(m => m.Name == nameof(Task.FromResult) && m.IsGenericMethodDefinition);

    private int _connectionStringCalls;

    public string? ConnectionString { get; set; }

    public int ConnectionStringCalls => Volatile.Read(ref _connectionStringCalls);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(ISferaService.GetConnectionString))
        {
            Interlocked.Increment(ref _connectionStringCalls);
            return ConnectionString;
        }

        var returnType = targetMethod?.ReturnType ?? typeof(void);
        if (returnType == typeof(Task))
        {
            return Task.CompletedTask;
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var resultType = returnType.GenericTypeArguments[0];
            return FromResult.MakeGenericMethod(resultType).Invoke(null,
                new[] { resultType.IsValueType ? Activator.CreateInstance(resultType) : null });
        }

        return returnType.IsValueType && returnType != typeof(void) ? Activator.CreateInstance(returnType) : null;
    }
}
