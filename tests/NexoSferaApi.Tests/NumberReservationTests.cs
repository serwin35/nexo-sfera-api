using System.Text.RegularExpressions;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A number reserved for a new document (<c>ZarezerwujNumer</c>) is given back only when the document is surely not
/// saved: on a refusal before <c>Zapisz()</c> or when <c>Zapisz()</c> returns false. When <c>Zapisz()</c> throws, the
/// outcome is resolved from the database (a fresh read for a document with the reserved number): found → saved, with its
/// id; not found → the number is given back and a retry is safe; the read fails → unknown, the number is kept.
/// </summary>
public sealed class NumberReservationTests
{
    private static Func<bool> Counting(Action count, bool succeeds = true) => () =>
    {
        count();
        return succeeds;
    };

    [Fact]
    public void ANumberReservedForADocumentThatNeverReachedTheSaveIsGivenBack()
    {
        var released = 0;
        using (var reservation = new NumberReservation(Counting(() => released++)))
        {
            reservation.Reserved();
        }

        Assert.Equal(1, released);
    }

    [Fact]
    public void NothingIsGivenBackWithoutAReservation()
    {
        var released = 0;
        using (var reservation = new NumberReservation(Counting(() => released++)))
        {
            reservation.SaveAttempted();
            reservation.NotSaved();
            Assert.False(reservation.ReleaseAfterFailedSave());
        }

        Assert.Equal(0, released);
    }

    [Fact]
    public void ASavedDocumentKeepsItsNumber()
    {
        var released = 0;
        using (var reservation = new NumberReservation(Counting(() => released++)))
        {
            reservation.Reserved();
            reservation.SaveAttempted();
            reservation.Saved();
        }

        Assert.Equal(0, released);
    }

    [Fact]
    public void ASaveNexoRefusedGivesTheNumberBack()
    {
        var released = 0;
        using (var reservation = new NumberReservation(Counting(() => released++)))
        {
            reservation.Reserved();
            reservation.SaveAttempted();
            reservation.NotSaved();
        }

        Assert.Equal(1, released);
    }

    [Fact]
    public void ASaveThatThrewKeepsTheNumberUntilTheOutcomeIsKnown()
    {
        var released = 0;
        void SaveThatThrows()
        {
            using var reservation = new NumberReservation(Counting(() => released++));
            reservation.Reserved();
            reservation.SaveAttempted();
            throw new InvalidOperationException("Zapisz() threw after the commit");
        }

        Assert.Throws<InvalidOperationException>(SaveThatThrows);
        Assert.Equal(0, released);
    }

    [Fact]
    public void ASaveThatThrewWithoutADocumentGivesTheNumberBackOnce()
    {
        var released = 0;
        using (var reservation = new NumberReservation(Counting(() => released++)))
        {
            reservation.Reserved();
            reservation.SaveAttempted();
            Assert.True(reservation.ReleaseAfterFailedSave());
            Assert.False(reservation.ReleaseAfterFailedSave());
        }

        Assert.Equal(1, released);
    }

    [Fact]
    public void AFailedGiveBackIsReportedAndNotRetriedOnDispose()
    {
        var released = 0;
        using (var reservation = new NumberReservation(Counting(() => released++, succeeds: false)))
        {
            reservation.Reserved();
            reservation.SaveAttempted();
            Assert.False(reservation.ReleaseAfterFailedSave());
        }

        Assert.Equal(1, released);
    }

    [Fact]
    public void TheNumberIsGivenBackOnce()
    {
        var released = 0;
        var reservation = new NumberReservation(Counting(() => released++));
        reservation.Reserved();

        reservation.Dispose();
        reservation.Dispose();

        Assert.Equal(1, released);
    }

    // --- the outcome of a Zapisz() that threw ---

    private static readonly TimeoutException Timeout = new("SQL timeout");

    [Fact]
    public void ADocumentFoundWithTheNumberIsSavedAndNamedByItsId()
    {
        var released = 0;
        var threw = SaveThrewException.Resolve("the sales invoice", "FS 2024/06/24", new[] { 120731 },
            Counting(() => released++), new[] { "Nexo: a message" }, Timeout);

        Assert.Equal(SaveThrewException.Outcome.Saved, threw.Result);
        Assert.True(threw.Saved);
        Assert.Equal(120731, threw.DocumentId);
        Assert.Equal(0, released);
        Assert.Equal(
            "Saving the sales invoice threw, but Nexo holds it as FS 2024/06/24 (id 120731): saved, not as confirmed. " +
            "Check it with GET /api/documents/120731; do not send it again.",
            threw.Message);
        Assert.Equal(new[] { "documentId: 120731 (FS 2024/06/24)", "Zapisz() threw; the details are in the bridge log.", "Nexo: a message" },
            threw.Errors);
        Assert.Same(Timeout, threw.InnerException);
    }

    [Fact]
    public void NoDocumentWithTheNumberGivesTheNumberBackSoARetryIsSafe()
    {
        var released = 0;
        var threw = SaveThrewException.Resolve("the receipt", "PA 2024/06/7", Array.Empty<int>(),
            Counting(() => released++), Array.Empty<string>(), Timeout);

        Assert.Equal(SaveThrewException.Outcome.NotSaved, threw.Result);
        Assert.False(threw.Saved);
        Assert.Null(threw.DocumentId);
        Assert.Equal(1, released);
        Assert.Equal(
            "Saving the receipt threw and Nexo holds no document numbered PA 2024/06/7: not saved. The number was given back; " +
            "sending the request again is safe.",
            threw.Message);
        Assert.Equal(new[] { "number: PA 2024/06/7 (given back)", "Zapisz() threw; the details are in the bridge log." }, threw.Errors);
    }

    [Fact]
    public void NoDocumentButAFailedGiveBackSaysTheNumberIsStillTaken()
    {
        var threw = SaveThrewException.Resolve("the receipt", "PA 2024/06/7", Array.Empty<int>(),
            Counting(() => { }, succeeds: false), Array.Empty<string>(), Timeout);

        Assert.Equal(SaveThrewException.Outcome.NotSaved, threw.Result);
        Assert.False(threw.Saved);
        Assert.Equal(
            "Saving the receipt threw and Nexo holds no document numbered PA 2024/06/7: not saved. Giving the number back " +
            "failed, so Nexo refuses it as taken until the bridge's session ends: POST /api/health/reconnect with this key " +
            "or a graceful restart (never a kill), then send the same request again (README: \"Numer, gdy Zapisz() rzuci " +
            "wyjątek\").",
            threw.Message);
        Assert.Equal("number: PA 2024/06/7 (still reserved)", threw.Errors[0]);
    }

    [Fact]
    public void AFailedLookupLeavesTheOutcomeUnknownAndKeepsTheNumber()
    {
        var released = 0;
        var threw = SaveThrewException.Resolve("the sales invoice", "FS 2024/06/24", null,
            Counting(() => released++), Array.Empty<string>(), Timeout);

        Assert.Equal(SaveThrewException.Outcome.Unknown, threw.Result);
        Assert.Null(threw.Saved);
        Assert.Equal(0, released);
        Assert.Equal(
            "Saving the sales invoice threw and the database did not show for sure whether it was saved: the outcome is unknown, it may " +
            "be saved as FS 2024/06/24, and the number is kept. Check GET /api/documents/by-number/FS%202024%2F06%2F24: " +
            "found, it is saved; not found, free the number with POST /api/health/reconnect with this key or a graceful " +
            "restart (never a kill), then send the same request again (README: \"Numer, gdy Zapisz() rzuci wyjątek\").",
            threw.Message);
        Assert.Equal(new[] { "number: FS 2024/06/24 (kept)", "Zapisz() threw; the details are in the bridge log." }, threw.Errors);
    }

    [Fact]
    public void TwoDocumentsWithTheNumberLeaveTheOutcomeUnknown()
    {
        var released = 0;
        var threw = SaveThrewException.Resolve("the customer order", "ZK 2024/06/5", new[] { 7, 9 },
            Counting(() => released++), Array.Empty<string>(), Timeout);

        Assert.Equal(SaveThrewException.Outcome.Unknown, threw.Result);
        Assert.Null(threw.Saved);
        Assert.Equal(0, released);
        Assert.Equal(
            "Saving the customer order threw and documents 7, 9 hold ZK 2024/06/5: the outcome is unknown. Check them " +
            "(GET /api/documents/by-number/ZK%202024%2F06%2F5) before retrying; the number is kept.",
            threw.Message);
    }

    [Fact]
    public void WithoutAReservedNumberNothingIsLookedUpAndTheOutcomeIsUnknown()
    {
        var released = 0;
        var threw = SaveThrewException.Resolve("the customer order", null, Array.Empty<int>(),
            Counting(() => released++), Array.Empty<string>(), Timeout);

        Assert.Equal(SaveThrewException.Outcome.Unknown, threw.Result);
        Assert.Null(threw.Saved);
        Assert.Equal(0, released);
        Assert.Equal(
            "Saving the customer order threw: the outcome is unknown, it may be saved. Check GET /api/documents before retrying.",
            threw.Message);
        Assert.Equal(new[] { "Zapisz() threw; the details are in the bridge log." }, threw.Errors);
    }

    [Fact]
    public void EverySaveThatThrowsIsResolvedFromTheDatabase()
    {
        // Source scan (comments aside): ZK, FZ, FS and PA resolve a throwing Zapisz() through a fresh read for the
        // reserved number and give it back through the same reservation object.
        var code = string.Join("\n", File.ReadAllLines(Path.Combine(SourceRoot(), "Controllers", "DocumentsController.cs"))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.Equal(4, Regex.Matches(code, @"SaveThrewException\.Resolve\(").Count);
        Assert.Equal(4, Regex.Matches(code, @"SavedNumberLookup\.Find\(").Count);
        Assert.Equal(2, Regex.Matches(code, @"reservation\.ReleaseAfterFailedSave\b").Count);
        Assert.Equal(2, Regex.Matches(code, @"explicitNumber\.ReleaseAfterFailedSave\b").Count);
        Assert.DoesNotContain("SaveOutcomeUnknownException", code);
    }

    private static string SourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj")))
            {
                return Path.Combine(current.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test output; set NEXO_SOURCE_ROOT");
    }
}
