using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The append-only audit log of <c>POST /api/documents/{id}/cancel</c> and <c>DELETE /api/documents/{id}</c>: one JSON
/// line per event, written to disk before the call returns. A deleted document leaves no row in Nexo to carry its reason,
/// so the reason is kept here; a cancelled one also carries it in its notes (<c>Uwagi</c>).
/// </summary>
/// <remarks>
/// <para>
/// Every save writes <see cref="Attempt"/> first; if that line cannot be written, nothing is saved. After the save one of
/// <see cref="Saved"/>, <see cref="NotKept"/>, <see cref="SaveFailed"/> or <see cref="SaveRefused"/> follows; a failure
/// to write it is logged and reported as a warning, never hiding the save. <c>validateOnly</c> writes nothing.
/// </para>
/// <para>
/// The file lives outside the application folder, which a deploy replaces: <see cref="PathKey"/>, or
/// <c>%ProgramData%\NexoSferaApi\audit\document-removal.jsonl</c>. Nothing in a line is secret: the API key's name, never
/// the key.
/// </para>
/// </remarks>
public static class DocumentRemovalAudit
{
    /// <summary>The configuration key of the log's path.</summary>
    public const string PathKey = "DocumentRemoval:AuditLog";

    public const string Attempt = "attempt";
    public const string Saved = "saved";
    public const string NotKept = "notKept";
    public const string SaveFailed = "saveFailed";
    public const string SaveRefused = "saveRefused";

    private static readonly object Gate = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>One event of one request.</summary>
    /// <param name="At">When, UTC offset included.</param>
    /// <param name="Event"><see cref="Attempt"/>, <see cref="Saved"/>, <see cref="NotKept"/>, <see cref="SaveFailed"/> or <see cref="SaveRefused"/>.</param>
    /// <param name="Operation"><c>cancel</c> or <c>delete</c>.</param>
    /// <param name="DocumentId">The document's id.</param>
    /// <param name="Symbol">Its symbol (FZ, PZ, WZ).</param>
    /// <param name="Number">Its full number as the facts read it.</param>
    /// <param name="GrossTotal">Its gross total after discounts.</param>
    /// <param name="StatusId">The cancel status set; null for delete.</param>
    /// <param name="Reason">The reason the request gave.</param>
    /// <param name="ApiKey">The name of the API key that asked (claim <c>ApiKeyName</c>).</param>
    /// <param name="Message">The outcome's message, or why it failed.</param>
    public sealed record Entry(
        DateTimeOffset At,
        string Event,
        string Operation,
        int DocumentId,
        string? Symbol,
        string? Number,
        decimal? GrossTotal,
        int? StatusId,
        string? Reason,
        string? ApiKey,
        string? Message);

    /// <summary>Where the log goes and who asks, as the controller knows them.</summary>
    public sealed record Context(string Path, string? ApiKey);

    /// <summary>The configured path, or <c>%ProgramData%\NexoSferaApi\audit\document-removal.jsonl</c>.</summary>
    public static string PathFrom(IConfiguration configuration)
    {
        var configured = configuration[PathKey];
        return string.IsNullOrWhiteSpace(configured)
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NexoSferaApi", "audit",
                "document-removal.jsonl")
            : configured.Trim();
    }

    /// <summary>The entry as one line of JSON (line breaks inside values are escaped).</summary>
    public static string Line(Entry entry) => JsonSerializer.Serialize(entry, Options);

    /// <summary>
    /// Appends the entry as one line and flushes it to disk; creates the folder. Throws when it cannot: the caller decides
    /// whether that stops the save.
    /// </summary>
    public static void Append(string path, Entry entry)
    {
        var bytes = Encoding.UTF8.GetBytes(Line(entry) + "\n");
        lock (Gate)
        {
            var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
    }
}
