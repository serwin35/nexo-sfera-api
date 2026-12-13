namespace NexoSferaApi.Helpers;

/// <summary>
/// A number reserved for a new document (<c>ZarezerwujNumer()</c>, <c>reserveNumber</c>) and when to give it back.
/// Disposing gives it back only when the document is surely not saved: a refusal before <c>Zapisz()</c>, or
/// <c>Zapisz()</c> returned false. When <c>Zapisz()</c> threw, disposing keeps it: the caller resolves the outcome from
/// the database (<see cref="SaveThrewException.Resolve"/>) and gives it back with <see cref="ReleaseAfterFailedSave"/>
/// only when no document holds it. A reservation is its own committed row in Nexo (<c>ZrodloNumerow.Zarezerwuj</c>), so a
/// number never given back is refused as taken on every retry.
/// </summary>
/// <remarks>
/// Usage: <c>using var</c> right after the business object; <see cref="Reserved"/> once the number is reserved,
/// <see cref="SaveAttempted"/> right before <c>Zapisz()</c>, then <see cref="Saved"/> or <see cref="NotSaved"/> by what
/// <c>Zapisz()</c> returned.
/// </remarks>
public sealed class NumberReservation : IDisposable
{
    private readonly Func<bool> _release;
    private bool _held;
    private bool _saveAttempted;

    /// <param name="release">Gives the number back (<c>ZwolnijNumer()</c>); true when it did, false when it failed (logged).</param>
    public NumberReservation(Func<bool> release) => _release = release;

    /// <summary>The number is reserved: from here on disposing gives it back unless a save keeps it.</summary>
    public void Reserved() => _held = true;

    /// <summary>Right before <c>Zapisz()</c>: the outcome may be unknown from here on, so disposing keeps the number.</summary>
    public void SaveAttempted() => _saveAttempted = true;

    /// <summary><c>Zapisz()</c> returned false: nothing was saved, so disposing gives the number back.</summary>
    public void NotSaved() => _saveAttempted = false;

    /// <summary><c>Zapisz()</c> returned true: the number belongs to the saved document.</summary>
    public void Saved() => _held = false;

    /// <summary>
    /// After <c>Zapisz()</c> threw and the database shows no document with the number: gives it back now, once. True when
    /// it was given back; false when nothing was reserved or giving it back failed (disposing does not try again).
    /// </summary>
    public bool ReleaseAfterFailedSave()
    {
        if (!_held)
        {
            return false;
        }

        _held = false;
        return _release();
    }

    /// <summary>Gives the number back, once, when it is reserved and no <c>Zapisz()</c> left the outcome open.</summary>
    public void Dispose()
    {
        if (_held && !_saveAttempted)
        {
            _held = false;
            _release();
        }
    }
}

/// <summary>
/// <c>Zapisz()</c> threw while a new document was being saved, and what a fresh read of the database says about it
/// (<see cref="Resolve"/>). The controller answers 500 with <see cref="Saved"/>: true (a document holds the reserved number:
/// saved, not as confirmed, with its id), false (none does: not saved, the number given back, a retry is safe) or absent
/// (unknown: no reserved number to look for, the read failed, or several documents hold it; the number is kept).
/// </summary>
public sealed class SaveThrewException : Exception
{
    private const string Logged = "Zapisz() threw; the details are in the bridge log.";
    private const string ReadmeSection = "README: \"Numer, gdy Zapisz() rzuci wyjątek\"";

    // The manual way to free a reservation nothing confirmed: the session-delete trigger drops it (IL/SQL).
    private const string FreeByReconnect =
        "POST /api/health/reconnect with this key or a graceful restart (never a kill), then send the same request again";

    /// <summary>What the database says about the document after the throw.</summary>
    public enum Outcome
    {
        /// <summary>One document holds the reserved number: it was saved.</summary>
        Saved,

        /// <summary>No document holds it: nothing was saved.</summary>
        NotSaved,

        /// <summary>Not known: nothing to look for, the read failed, or more than one document holds the number.</summary>
        Unknown,
    }

    private SaveThrewException(Outcome result, string message, string? number, int? documentId, IReadOnlyList<string> errors, Exception inner)
        : base(message, inner)
    {
        Result = result;
        Number = number;
        DocumentId = documentId;
        Errors = errors;
    }

    public Outcome Result { get; }

    /// <summary>For <c>ApiResponse.Saved</c>: true, false, or null when unknown.</summary>
    public bool? Saved => Result switch
    {
        Outcome.Saved => true,
        Outcome.NotSaved => false,
        _ => null,
    };

    /// <summary>The full number reserved for the document, or null when none was reserved.</summary>
    public string? Number { get; }

    /// <summary>The saved document's id when <see cref="Result"/> is <see cref="Outcome.Saved"/>.</summary>
    public int? DocumentId { get; }

    /// <summary>The errors for the response: the number or id first, that <c>Zapisz()</c> threw, the business object's messages.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>The outcome of a <c>Zapisz()</c> that threw, from a fresh read of the database.</summary>
    /// <param name="what">The document in words: "the sales invoice".</param>
    /// <param name="number">The full number reserved for the document; null when none was reserved.</param>
    /// <param name="matches">
    /// Ids of the documents holding <paramref name="number"/> (same symbol and branch), read in SQL after the throw; null
    /// when the read failed (<see cref="SavedNumberLookup.Find"/>).
    /// </param>
    /// <param name="release">Gives the reserved number back; runs only when no document holds it.</param>
    /// <param name="messages">What the business object said, if anything.</param>
    /// <param name="inner">What <c>Zapisz()</c> threw (logged by the caller, never sent to the client).</param>
    public static SaveThrewException Resolve(
        string what,
        string? number,
        IReadOnlyCollection<int>? matches,
        Func<bool> release,
        IEnumerable<string> messages,
        Exception inner)
    {
        var rest = new List<string> { Logged };
        rest.AddRange(messages);
        if (number == null)
        {
            return new SaveThrewException(Outcome.Unknown,
                $"Saving {what} threw: the outcome is unknown, it may be saved. Check GET /api/documents before retrying.",
                null, null, rest, inner);
        }

        if (matches is { Count: 1 })
        {
            var id = matches.First();
            return new SaveThrewException(Outcome.Saved,
                $"Saving {what} threw, but Nexo holds it as {number} (id {id}): saved, not as confirmed. Check it with " +
                $"GET /api/documents/{id}; do not send it again.",
                number, id, Prepend($"documentId: {id} ({number})", rest), inner);
        }

        if (matches is { Count: 0 })
        {
            return release()
                ? new SaveThrewException(Outcome.NotSaved,
                    $"Saving {what} threw and Nexo holds no document numbered {number}: not saved. The number was given back; " +
                    "sending the request again is safe.",
                    number, null, Prepend($"number: {number} (given back)", rest), inner)
                : new SaveThrewException(Outcome.NotSaved,
                    $"Saving {what} threw and Nexo holds no document numbered {number}: not saved. Giving the number back " +
                    $"failed, so Nexo refuses it as taken until the bridge's session ends: {FreeByReconnect} ({ReadmeSection}).",
                    number, null, Prepend($"number: {number} (still reserved)", rest), inner);
        }

        var byNumber = $"GET /api/documents/by-number/{Uri.EscapeDataString(number)}";
        var message = matches == null
            ? $"Saving {what} threw and the database did not show for sure whether it was saved: the outcome is unknown, " +
              $"it may be saved as {number}, and the number is kept. Check {byNumber}: found, it is saved; not found, free " +
              $"the number with {FreeByReconnect} ({ReadmeSection})."
            : $"Saving {what} threw and documents {string.Join(", ", matches.OrderBy(i => i))} hold {number}: the outcome " +
              $"is unknown. Check them ({byNumber}) before retrying; the number is kept.";
        return new SaveThrewException(Outcome.Unknown, message, number, null, Prepend($"number: {number} (kept)", rest), inner);
    }

    private static List<string> Prepend(string first, IEnumerable<string> rest)
    {
        var list = new List<string> { first };
        list.AddRange(rest);
        return list;
    }
}
