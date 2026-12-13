using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The audit log of <c>POST {id}/cancel</c> and <c>DELETE {id}</c>: one JSON line per event, appended, never rewritten,
/// so the reason for a deleted document outlives the document.
/// </summary>
public sealed class DocumentRemovalAuditTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "nexo-removal-audit-" + Guid.NewGuid().ToString("N"));

    private static DocumentRemovalAudit.Entry Entry(string @event, string? reason = "duplicate entry") =>
        new(new DateTimeOffset(2026, 12, 14, 8, 5, 0, TimeSpan.Zero), @event, DocumentRemovalRules.Delete, 130001, "PZ",
            "PZ 12/12/2026", 1230m, null, reason, "WolfFire", null);

    [Fact]
    public void EachEntryIsOneJsonLineAppendedAfterTheEarlierOnes()
    {
        var path = Path.Combine(_directory, "nested", "document-removal.jsonl");

        DocumentRemovalAudit.Append(path, Entry(DocumentRemovalAudit.Attempt));
        var first = File.ReadAllText(path);
        DocumentRemovalAudit.Append(path, Entry(DocumentRemovalAudit.Saved));

        var text = File.ReadAllText(path);
        Assert.StartsWith(first, text);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        using var json = JsonDocument.Parse(lines[1]);
        var root = json.RootElement;
        Assert.Equal("saved", root.GetProperty("event").GetString());
        Assert.Equal("delete", root.GetProperty("operation").GetString());
        Assert.Equal(130001, root.GetProperty("documentId").GetInt32());
        Assert.Equal("PZ 12/12/2026", root.GetProperty("number").GetString());
        Assert.Equal(1230m, root.GetProperty("grossTotal").GetDecimal());
        Assert.Equal("duplicate entry", root.GetProperty("reason").GetString());
        Assert.Equal("WolfFire", root.GetProperty("apiKey").GetString());
        Assert.Equal("2026-12-14T08:05:00+00:00", root.GetProperty("at").GetString());
    }

    [Fact]
    public void QuotesAndLineBreaksStayInsideOneLine()
    {
        var line = DocumentRemovalAudit.Line(Entry(DocumentRemovalAudit.Attempt, "a \"quoted\"\r\nreason"));

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        using var json = JsonDocument.Parse(line);
        Assert.Equal("a \"quoted\"\r\nreason", json.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public void AnUnwritableLogThrows()
    {
        Directory.CreateDirectory(_directory);

        // The path is a directory: no line can be appended, and the caller refuses the save.
        Assert.ThrowsAny<Exception>(() => DocumentRemovalAudit.Append(_directory, Entry(DocumentRemovalAudit.Attempt)));
    }

    [Fact]
    public void ThePathIsConfiguredOrUnderProgramData()
    {
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DocumentRemovalAudit.PathKey] = " D:\\audit\\removal.jsonl " })
            .Build();
        var empty = new ConfigurationBuilder().Build();

        Assert.Equal("DocumentRemoval:AuditLog", DocumentRemovalAudit.PathKey);
        Assert.Equal("D:\\audit\\removal.jsonl", DocumentRemovalAudit.PathFrom(configured));
        Assert.EndsWith(Path.Combine("NexoSferaApi", "audit", "document-removal.jsonl"), DocumentRemovalAudit.PathFrom(empty));
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), DocumentRemovalAudit.PathFrom(empty));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
