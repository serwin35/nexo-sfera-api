using NexoSferaApi.Mcp;

namespace NexoSferaApi.Helpers;

/// <summary>
/// What a client gets instead of the text of a technical exception: an error id that finds the exception in the bridge
/// log. The exception itself (SQL, paths, connection details, stack trace) stays in the log. A refusal from Nexo, whose
/// text is for the user, goes through <see cref="SdkRejection"/>.
/// </summary>
public static class ServerError
{
    /// <summary>
    /// The error id: the request's <c>TraceIdentifier</c>, which hosting also puts in the scope of every log entry of the
    /// request (<c>RequestId</c>). A new id without a request, or when it can no longer be read (a finished request).
    /// </summary>
    public static string Id(HttpContext? context)
    {
        try
        {
            if (context?.TraceIdentifier is { Length: > 0 } id) return id;
        }
        catch (Exception)
        {
            // The request ended and its features are gone; the new id below is written to the log by the caller.
        }

        return Guid.NewGuid().ToString("N");
    }

    /// <summary>The text for the client.</summary>
    public static string Text(string id) => $"Internal bridge error; see the bridge log, traceId: {id}";

    /// <summary>
    /// <c>errors</c> of a 500 answered by a controller. The caller logs the exception in the same <c>catch</c>, on the
    /// request's own flow, so the entry carries the id.
    /// </summary>
    public static List<string> Details(HttpContext? context) => new() { Text(Id(context)) };

    /// <summary>
    /// Logs the exception with a new id and returns the text with that id. For code on the SDK thread and in the helpers:
    /// that thread does not carry the request's log scope, so the id is written in the entry itself.
    /// </summary>
    public static string Logged(ILogger logger, Exception exception, string operation) =>
        Logged(logger, exception, operation, context: null);

    /// <summary>
    /// The JSON of a failed MCP tool: <paramref name="message"/> and the text with the error id. Logs the exception with
    /// that id.
    /// </summary>
    public static string Mcp(IHttpContextAccessor accessor, ILogger logger, Exception exception, string message) =>
        McpToolHelper.Error(message, Logged(logger, exception, $"MCP tool: {message}", accessor.HttpContext));

    private static string Logged(ILogger logger, Exception exception, string operation, HttpContext? context)
    {
        var id = Id(context);
        logger.LogError(exception, "{Operation}; traceId {TraceId}", operation, id);
        return Text(id);
    }
}
