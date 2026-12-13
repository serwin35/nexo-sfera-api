namespace NexoSferaApi.Helpers;

/// <summary>
/// A number reserved for a new document (<c>ZarezerwujNumer()</c>, <c>reserveNumber</c>) and when to give it back.
/// Disposing gives it back only when the document is surely not saved: a refusal before <c>Zapisz()</c>, or
/// <c>Zapisz()</c> returned false. When <c>Zapisz()</c> threw, the commit may have happened, so the number is kept: given
/// back under a saved document, it could be given to another one. The caller answers that as an unknown outcome
/// (<see cref="SaveOutcomeUnknownException"/>).
/// </summary>
/// <remarks>
/// Usage: <c>using var</c> right after the business object; <see cref="Reserved"/> once the number is reserved,
/// <see cref="SaveAttempted"/> right before <c>Zapisz()</c>, then <see cref="Saved"/> or <see cref="NotSaved"/> by what
/// <c>Zapisz()</c> returned. A throw between <see cref="SaveAttempted"/> and either of them leaves the number reserved.
/// </remarks>
public sealed class NumberReservation : IDisposable
{
    private readonly Action _release;
    private bool _held;
    private bool _saveAttempted;

    public NumberReservation(Action release) => _release = release;

    /// <summary>The number is reserved: from here on disposing gives it back unless a save keeps it.</summary>
    public void Reserved() => _held = true;

    /// <summary>Right before <c>Zapisz()</c>: the outcome may be unknown from here on, so the number is kept.</summary>
    public void SaveAttempted() => _saveAttempted = true;

    /// <summary><c>Zapisz()</c> returned false: nothing was saved, so disposing gives the number back.</summary>
    public void NotSaved() => _saveAttempted = false;

    /// <summary><c>Zapisz()</c> returned true: the number belongs to the saved document.</summary>
    public void Saved() => _held = false;

    /// <summary>Gives the number back, once, when it is reserved and no <c>Zapisz()</c> left the outcome unknown.</summary>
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
/// <c>Zapisz()</c> threw while a new document was being saved: the commit may or may not have happened. The controller
/// answers it as 500 without <c>saved</c> (unknown), the message naming where to look the document up before retrying; a
/// reserved number is kept (<see cref="NumberReservation"/>, <see cref="ExplicitDocumentNumber"/>).
/// </summary>
public sealed class SaveOutcomeUnknownException : Exception
{
    /// <param name="what">The document in words: "the sales invoice".</param>
    /// <param name="number">The full number reserved for it (kept), or null when none was reserved.</param>
    /// <param name="messages">What the business object said, if anything.</param>
    /// <param name="inner">What <c>Zapisz()</c> threw (logged by the caller, never sent to the client).</param>
    public SaveOutcomeUnknownException(string what, string? number, IEnumerable<string> messages, Exception inner)
        : base(Describe(what, number), inner)
    {
        Number = number;
        var errors = new List<string>();
        if (number != null)
        {
            errors.Add($"number: {number} (kept)");
        }

        errors.Add("Zapisz() threw; the details are in the bridge log.");
        errors.AddRange(messages);
        Errors = errors;
    }

    /// <summary>The number kept for the document, or null.</summary>
    public string? Number { get; }

    /// <summary>The errors for the response: the kept number, that <c>Zapisz()</c> threw, the business object's messages.</summary>
    public IReadOnlyList<string> Errors { get; }

    private static string Describe(string what, string? number) => number == null
        ? $"Saving {what} threw: the outcome is unknown, it may be saved. Check GET /api/documents before retrying."
        : $"Saving {what} threw: the outcome is unknown, it may be saved as {number}. Check GET " +
          $"/api/documents/by-number/{Uri.EscapeDataString(number)} before retrying; the number is kept, not given back.";
}
