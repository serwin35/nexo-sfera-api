using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using NexoSferaApi.Configuration;
using NexoSferaApi.Middleware;
using Xunit;

namespace NexoSferaApi.PortableTests;

public sealed class ErrorIdLoggingTests
{
    /// <summary>The real console output of a host set up as in Program.cs, not a logger of the test.</summary>
    [Fact]
    public async Task TheConsoleLogShowsTheIdTheClientGot()
    {
        var console = Console.Out;
        var output = new StringWriter();
        string id;
        Console.SetOut(output);
        try
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.AddErrorIdsToConsole();
            await using var app = builder.Build();
            app.UseErrorHandling();
            app.Run(_ => throw new IOException("disk"));
            await app.StartAsync();
            id = (await app.GetTestServer().SendAsync(request => request.Request.Path = "/api/customers")).TraceIdentifier;
        }
        finally
        {
            Console.SetOut(console);
        }

        Assert.Contains($"RequestId:{id}", output.ToString(), StringComparison.Ordinal);
    }
}
