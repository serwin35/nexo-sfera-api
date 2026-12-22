using System.Text.RegularExpressions;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The text of an exception with which Nexo (or the bridge's own validation) refuses a value or an operation: it is
/// written for the user and goes to the client. Anything else is a technical error, see <see cref="ServerError"/>.
/// </summary>
/// <remarks>
/// Allowed only where <c>ExceptionLeakGuardTests</c> lists it (<c>RejectionSites</c>), so a new use shows in review.
/// </remarks>
public static class SdkRejection
{
    public const int MaxLength = 300;

    /// <summary>The answer of <see cref="Text(Exception)"/> to an exception its <c>catch</c> should not have let through.</summary>
    public const string Unnamed = "Nexo rejected the value";

    /// <summary>
    /// The .NET types Nexo's rules and setters refuse with. Every type a <c>catch</c> filter lets through to
    /// <see cref="Text(Exception)"/> is here or in the SDK's namespace.
    /// </summary>
    public static readonly IReadOnlyList<Type> AllowedTypes = new[]
    {
        typeof(ArgumentException),
        typeof(InvalidOperationException),
        typeof(NotSupportedException),
        typeof(FormatException),
    };

    /// <summary>The SDK's own exceptions (<c>NumeracjaException</c>, <c>CheckpointException</c>, ...).</summary>
    private const string SdkNamespace = "InsERT.";

    /// <summary>
    /// The exceptions to the namespace rule: the SDK's wrappers of database errors (<c>DataAccessException</c>,
    /// <c>WrappedDataReaderException</c>), whose text comes from Entity Framework or SQL Server.
    /// </summary>
    private static readonly string[] SdkDatabaseNamespaces = { "InsERT.Mox.DataAccess", "InsERT.Moria.Narzedzia.SqlHelpers" };

    /// <summary>
    /// The assemblies whose <see cref="AllowedTypes"/> are database errors too: Entity Framework (the SDK has its own copy)
    /// throws <c>InvalidOperationException</c> with table and column names.
    /// </summary>
    private static readonly string[] DatabaseAssemblies = { "InsERT.Mox.EntityFramework", "System.Data", "Microsoft.Data" };

    /// <summary>
    /// The refusal in one line, at most <see cref="MaxLength"/> characters. For a <c>catch</c> narrowed to refusals; any
    /// other exception gives <see cref="Unnamed"/>.
    /// </summary>
    public static string Text(Exception exception) => IsForTheUser(exception) ? OneLine(exception.Message) : Unnamed;

    /// <summary>
    /// <see cref="Text(Exception)"/> for a <c>catch</c> that also takes technical errors: one of those is logged with an
    /// error id, and the client gets that id (<see cref="ServerError.Logged(ILogger, Exception, string)"/>). Here an
    /// allowed type thrown by the database layer is technical as well.
    /// </summary>
    public static string Text(Exception exception, ILogger logger, string operation) =>
        IsForTheUser(exception) && !IsFromTheDatabase(exception)
            ? OneLine(exception.Message)
            : ServerError.Logged(logger, exception, operation);

    private static bool IsFromTheDatabase(Exception exception) =>
        exception is ObjectDisposedException
        || DatabaseAssemblies.Any(assembly => exception.Source?.StartsWith(assembly, StringComparison.Ordinal) == true);

    private static bool IsForTheUser(Exception exception)
    {
        var namespaces = new List<string>();
        for (var type = exception.GetType(); type != null; type = type.BaseType)
        {
            namespaces.Add(type.Namespace ?? string.Empty);
        }

        if (namespaces.Any(name => SdkDatabaseNamespaces.Any(database => name.StartsWith(database, StringComparison.Ordinal)))) return false;

        return AllowedTypes.Any(type => type.IsInstanceOfType(exception))
            || namespaces.Any(name => name.StartsWith(SdkNamespace, StringComparison.Ordinal));
    }

    private static string OneLine(string message)
    {
        var line = Regex.Replace(message, @"\s+", " ").Trim();
        return line.Length <= MaxLength ? line : line[..MaxLength];
    }
}
