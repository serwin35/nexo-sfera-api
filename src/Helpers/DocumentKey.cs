using System.Text.RegularExpressions;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The shape of the idempotency keys this bridge stores in <c>Dokument.NumerReferencyjny</c> (<c>shop-sale</c>,
/// <c>assembly/production</c>). Free of the SDK.
/// </summary>
public static class DocumentKey
{
    public const int MaxLength = 50;

    /// <summary>The rule in words, for a 400.</summary>
    public const string Rule = "1 to 50 of A-Z a-z 0-9 : _ -";

    // \z, not $: $ also matches before a trailing line break.
    private static readonly Regex Shape = new($@"\A[A-Za-z0-9:_-]{{1,{MaxLength}}}\z", RegexOptions.CultureInvariant);

    public static bool IsValid(string? value) => value != null && Shape.IsMatch(value);
}
