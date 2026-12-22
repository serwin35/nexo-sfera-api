using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using NexoSferaApi.Helpers;
using NexoSferaApi.Mcp;
using NexoSferaApi.Models.Responses;
using Xunit;

namespace NexoSferaApi.PortableTests;

public sealed class ServerErrorTests
{
    private const string Marker = "LEAK-MARKER";

    [Fact]
    public async Task AControllers500GivesTheErrorIdAndTheLogEntryCarriesIt()
    {
        var logs = new CapturedLogs();
        using var host = await new HostBuilder()
            .ConfigureLogging(logging => logging.ClearProviders().AddProvider(logs))
            .ConfigureWebHost(web => web.UseTestServer()
                .ConfigureServices(services => services.AddControllers().AddApplicationPart(typeof(FailingController).Assembly))
                .Configure(app => app.UseRouting().UseEndpoints(endpoints => endpoints.MapControllers())))
            .StartAsync();

        var context = await host.GetTestServer().SendAsync(request => request.Request.Path = "/failing");
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.DoesNotContain(Marker, body, StringComparison.Ordinal);
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal("Error X", json.GetProperty("message").GetString());
        Assert.Equal(ServerError.Text(context.TraceIdentifier), Assert.Single(json.GetProperty("errors").EnumerateArray()).GetString());

        Assert.Contains(Marker, logs.Error.Exception!.Message, StringComparison.Ordinal);
        Assert.Equal(context.TraceIdentifier, logs.Error.Scope["RequestId"]);
    }

    [Fact]
    public void AFailedMcpToolGivesTheIdOfItsRequest()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "0HN:7" };

        Assert.Equal("0HN:7", McpErrorId(context));
    }

    [Fact]
    public void AFailedMcpToolWithoutARequestGivesANewId()
    {
        Assert.Matches("^[0-9a-f]{32}$", McpErrorId(null));
    }

    [Fact]
    public void AFailedMcpToolOfAFinishedRequestGivesANewId()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "0HN:7" };
        context.Uninitialize();

        Assert.NotEmpty(McpErrorId(context));
    }

    [Fact]
    public void AnUnreadableRequestIdGivesANewOne()
    {
        Assert.Matches("^[0-9a-f]{32}$", ServerError.Id(new EndedHttpContext()));
    }

    [Fact]
    public void AHelpersErrorIsLoggedWithTheIdItReturns()
    {
        var logs = new CapturedLogs();

        var text = ServerError.Logged(logs.CreateLogger("helper"), new Exception(Marker), "Reading document 5 back");

        Assert.DoesNotContain(Marker, text, StringComparison.Ordinal);
        var id = text[ServerError.Text(string.Empty).Length..];
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal($"Reading document 5 back; traceId {id}", logs.Error.Text);
        Assert.Equal(Marker, logs.Error.Exception!.Message);
    }

    /// <summary>The shape of the MCP document tools: bad JSON from the agent is described to the agent.</summary>
    [Fact]
    public void BadItemsJsonIsDescribedToTheAgent()
    {
        var error = Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<List<Item>>("[{\"quantity\": }]"));

        var json = JsonDocument.Parse(McpToolHelper.Error("Invalid items JSON format", error.Message)).RootElement;

        Assert.Equal(error.Message, json.GetProperty("detail").GetString());
        Assert.Contains("LineNumber: 0", json.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownSaveOutcomeDoesNotCarryTheTextOfTheException()
    {
        var unknown = new SaveOutcomeUnknownException("the receipt", "PA 1/2026", new[] { "Buyer: missing" }, new Exception(Marker));

        Assert.DoesNotContain(Marker, unknown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(unknown.Errors, error => error.Contains(Marker, StringComparison.Ordinal));
    }

    /// <summary>The error id of a failed tool, after checking the JSON and the log entry.</summary>
    private static string McpErrorId(HttpContext? context)
    {
        var logs = new CapturedLogs();
        var accessor = new Accessor { HttpContext = context };

        var json = JsonDocument.Parse(ServerError.Mcp(accessor, logs.CreateLogger("mcp"), new Exception(Marker), "Search failed")).RootElement;

        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.Equal("Search failed", json.GetProperty("error").GetString());
        var detail = json.GetProperty("detail").GetString()!;
        Assert.DoesNotContain(Marker, detail, StringComparison.Ordinal);
        var id = detail[ServerError.Text(string.Empty).Length..];
        Assert.Equal(ServerError.Text(id), detail);
        Assert.EndsWith($"traceId {id}", logs.Error.Text, StringComparison.Ordinal);
        Assert.Equal(Marker, logs.Error.Exception!.Message);
        return id;
    }

    private sealed record Item(decimal Quantity);

    private sealed class Accessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    /// <summary>A context whose server already disposed the request.</summary>
    private sealed class EndedHttpContext : HttpContext
    {
        private readonly DefaultHttpContext _inner = new();

        public override string TraceIdentifier
        {
            get => throw new ObjectDisposedException("IFeatureCollection");
            set => throw new ObjectDisposedException("IFeatureCollection");
        }

        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features => _inner.Features;
        public override HttpRequest Request => _inner.Request;
        public override HttpResponse Response => _inner.Response;
        public override ConnectionInfo Connection => _inner.Connection;
        public override WebSocketManager WebSockets => _inner.WebSockets;
        public override System.Security.Claims.ClaimsPrincipal User { get; set; } = new();
        public override IDictionary<object, object?> Items { get; set; } = new Dictionary<object, object?>();
        public override IServiceProvider RequestServices { get => _inner.RequestServices; set => _inner.RequestServices = value; }
        public override CancellationToken RequestAborted { get; set; }
        public override ISession Session { get => _inner.Session; set => _inner.Session = value; }
        public override void Abort()
        {
        }
    }
}

/// <summary>The shape every controller action of the bridge has for an unexpected error.</summary>
[ApiController]
[Route("failing")]
public sealed class FailingController(ILogger<FailingController> logger) : ControllerBase
{
    [HttpGet]
    public ActionResult<ApiResponse<object>> Get()
    {
        try
        {
            throw new InvalidOperationException("LEAK-MARKER");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error X");
            return StatusCode(500, ApiResponse<object>.Error("Error X", ServerError.Details(HttpContext)));
        }
    }
}
