using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using NexoSferaApi.Helpers;
using NexoSferaApi.Middleware;
using Xunit;

namespace NexoSferaApi.PortableTests;

public sealed class ErrorHandlingMiddlewareTests
{
    private const string Marker = "LEAK-MARKER";

    public static TheoryData<Exception, HttpStatusCode, string> TechnicalErrors => new()
    {
        { new InvalidOperationException(Marker), HttpStatusCode.BadRequest, "Invalid operation" },
        { new KeyNotFoundException(Marker), HttpStatusCode.NotFound, "Resource not found" },
        { new UnauthorizedAccessException($"Access to the path 'C:\\{Marker}' is denied"), HttpStatusCode.Unauthorized, "Unauthorized" },
        { new Exception(Marker), HttpStatusCode.InternalServerError, "Internal server error" },
        { new Exception($"Error {Marker} SQL"), HttpStatusCode.InternalServerError, "Internal server error" },
        { new Exception("outer", new IOException(Marker)), HttpStatusCode.InternalServerError, "Internal server error" },
        { new InvalidOperationException("outer", new IOException(Marker)), HttpStatusCode.BadRequest, "Invalid operation" },
    };

    /// <summary>The same in every environment, also in Development.</summary>
    [Theory]
    [MemberData(nameof(TechnicalErrors))]
    public async Task ATechnicalErrorGivesOnlyItsId(Exception error, HttpStatusCode status, string message)
    {
        foreach (var environment in new[] { Environments.Production, Environments.Development })
        {
            var (context, body, logs) = await Send(error, "/api/customers", environment);

            Assert.Equal((int)status, context.Response.StatusCode);
            Assert.DoesNotContain(Marker, body, StringComparison.Ordinal);
            Assert.DoesNotContain("Exception", body, StringComparison.Ordinal);
            Assert.Equal((message, ServerError.Text(context.TraceIdentifier)), Read(body));
            Assert.Same(error, logs.Error.Exception);
            Assert.Equal(context.TraceIdentifier, logs.Error.Scope["RequestId"]);
        }
    }

    [Fact]
    public async Task ABadArgumentIsNamed()
    {
        foreach (var error in new[] { new ArgumentException("bad date"), new ArgumentNullException(null, "bad date") })
        {
            var (context, body, _) = await Send(error, "/api/customers", Environments.Production);

            Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
            Assert.Equal(("Invalid argument", "bad date"), Read(body));
        }
    }

    [Fact]
    public async Task ALostConnectionAndATimeoutKeepTheirAnswers()
    {
        var (lost, lostBody, _) = await Send(new InvalidOperationException($"Sfera is not initialized {Marker}"), "/api/customers", Environments.Development);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, lost.Response.StatusCode);
        Assert.Equal(("Sfera connection error", "Unable to connect to Nexo Sfera. Please check the connection settings."), Read(lostBody));

        var (late, lateBody, _) = await Send(new TimeoutException(Marker), "/api/customers", Environments.Development);
        Assert.Equal(StatusCodes.Status504GatewayTimeout, late.Response.StatusCode);
        Assert.Equal(("Operation timeout", "The operation timed out. Please try again."), Read(lateBody));
    }

    [Fact]
    public async Task ADiagnosticRequestKeepsItsFixedAnswer()
    {
        var (context, body, logs) = await Send(new InvalidOperationException(Marker), "/api/health/sdk-sync", Environments.Development);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Equal("The diagnostic request failed.", JsonDocument.Parse(body).RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain(Marker, body, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, entry => entry.Text.Contains(Marker, StringComparison.Ordinal));
    }

    private static async Task<(HttpContext Context, string Body, CapturedLogs Logs)> Send(Exception error, string path, string environment)
    {
        var logs = new CapturedLogs();
        using var host = await new HostBuilder()
            .UseEnvironment(environment)
            .ConfigureLogging(logging => logging.ClearProviders().AddProvider(logs))
            .ConfigureWebHost(web => web.UseTestServer().Configure(app => app.UseErrorHandling().Run(_ => throw error)))
            .StartAsync();
        var context = await host.GetTestServer().SendAsync(request => request.Request.Path = path);
        return (context, await new StreamReader(context.Response.Body).ReadToEndAsync(), logs);
    }

    private static (string? Message, string? Error) Read(string body)
    {
        var json = JsonDocument.Parse(body).RootElement;
        Assert.False(json.GetProperty("success").GetBoolean());
        return (json.GetProperty("message").GetString(), Assert.Single(json.GetProperty("errors").EnumerateArray()).GetString());
    }
}
