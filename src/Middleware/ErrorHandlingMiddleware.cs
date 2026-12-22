using System.Net;
using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Middleware;

/// <summary>
/// Global error handling middleware
/// Catches all unhandled exceptions and returns consistent error responses
/// </summary>
/// <remarks>
/// The client gets the text of an <see cref="ArgumentException"/> (what is wrong with its request) and, for anything else,
/// an error id (<see cref="ServerError"/>), the same in every environment.
/// </remarks>
public class ErrorHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ErrorHandlingMiddleware> _logger;

    public ErrorHandlingMiddleware(
        RequestDelegate next,
        ILogger<ErrorHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            if (IsDiagnosticRequest(context.Request.Path))
            {
                _logger.LogError("Unhandled diagnostic request failed with exception type {ExceptionType}", ex.GetType().Name);
            }
            else
            {
                _logger.LogError(ex, "Unhandled exception occurred: {Message}", ex.Message);
            }

            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        context.Response.ContentType = "application/json";

        var technical = ServerError.Text(ServerError.Id(context));
        var (statusCode, message, detail) = exception switch
        {
            ArgumentException ex => (HttpStatusCode.BadRequest, "Invalid argument", SdkRejection.Text(ex)),
            KeyNotFoundException => (HttpStatusCode.NotFound, "Resource not found", technical),
            UnauthorizedAccessException => (HttpStatusCode.Unauthorized, "Unauthorized", technical),
            InvalidOperationException ex when ex.Message.Contains("Sfera") => (
                HttpStatusCode.ServiceUnavailable,
                "Sfera connection error",
                "Unable to connect to Nexo Sfera. Please check the connection settings."
            ),
            InvalidOperationException => (HttpStatusCode.BadRequest, "Invalid operation", technical),
            TimeoutException => (HttpStatusCode.GatewayTimeout, "Operation timeout", "The operation timed out. Please try again."),
            _ => (HttpStatusCode.InternalServerError, "Internal server error", technical)
        };
        var response = ApiResponse<object>.Error(message, new List<string> { detail });

        if (IsDiagnosticRequest(context.Request.Path))
        {
            response = ApiResponse<object>.Error("The diagnostic request failed.");
        }

        context.Response.StatusCode = (int)statusCode;

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(response, options));
    }

    private static bool IsDiagnosticRequest(PathString requestPath)
    {
        return requestPath.StartsWithSegments("/api/health")
            || requestPath.StartsWithSegments("/api/diagnostics")
            || requestPath.Value?.Contains("/debug/", StringComparison.OrdinalIgnoreCase) == true;
    }
}

/// <summary>
/// Extension methods for error handling middleware
/// </summary>
public static class ErrorHandlingMiddlewareExtensions
{
    public static IApplicationBuilder UseErrorHandling(this IApplicationBuilder builder)
    {
        return builder.UseMiddleware<ErrorHandlingMiddleware>();
    }
}
