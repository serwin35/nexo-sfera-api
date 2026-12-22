namespace NexoSferaApi.Configuration;

public static class ErrorIdLogging
{
    /// <summary>
    /// Prints the scope of each entry in the console log. Hosting puts <c>RequestId</c> there: the traceId a client gets with
    /// a technical error (<see cref="Helpers.ServerError"/>).
    /// </summary>
    /// <remarks>
    /// Not <c>Configure&lt;SimpleConsoleFormatterOptions&gt;</c>: without a formatter name the console logger ignores those
    /// options.
    /// </remarks>
    public static ILoggingBuilder AddErrorIdsToConsole(this ILoggingBuilder logging) =>
        logging.AddSimpleConsole(options => options.IncludeScopes = true);
}
