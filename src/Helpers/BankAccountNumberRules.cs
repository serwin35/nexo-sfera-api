namespace NexoSferaApi.Helpers;

/// <summary>
/// The bank account number a contractor card gets (<c>bankAccount</c>): a Polish account number (NRB, 26 digits) or an
/// IBAN, checked by its check digits (ISO 13616, modulo 97) before anything reaches Nexo. No SDK access.
/// </summary>
/// <remarks>
/// <para>
/// The number is stored compact: NRB as 26 digits, a foreign IBAN as upper-case letters and digits. A Polish IBAN ("PL"
/// and 26 digits) is the same account as its NRB and is stored as the NRB. Spaces and '-' between groups are accepted
/// and removed; any other character is refused.
/// </para>
/// <para>
/// SDK 62.0.0.9537 (InsERT.Moria.Bank, <c>RachunekBankowyPart.WalidujNumerRachunku</c>): Nexo itself accepts a
/// contractor's number when it is a valid NRB, can be turned into one, or is a valid IBAN, and otherwise refuses it
/// (<c>RachunekBankowyNieJestNRBBlad</c>, <c>RachunekBankowyNieJestIBANBlad</c>). It compares accounts by
/// <c>RachunekBankowy.NumerBezSeparatorow</c>, which it derives from <c>Numer</c>. This rule refuses earlier, with the
/// field named, and gives the key the bridge compares a card's accounts by (<see cref="Key"/>).
/// </para>
/// </remarks>
public static class BankAccountNumberRules
{
    /// <summary>Digits of a Polish account number (NRB).</summary>
    public const int NrbLength = 26;

    /// <summary>Longest IBAN (ISO 13616).</summary>
    public const int MaxIbanLength = 34;

    /// <summary>Shortest IBAN in use (Norway).</summary>
    public const int MinIbanLength = 15;

    /// <summary>
    /// Longest value a request may send: an IBAN of <see cref="MaxIbanLength"/> characters with a separator between each
    /// group of four.
    /// </summary>
    public const int MaxInputLength = 42;

    /// <summary>The number to store, or why it is refused (one of them is null).</summary>
    public sealed record Parsed(string? Number, string? Error);

    /// <summary>
    /// The number to store for <paramref name="raw"/>: the NRB (26 digits) of a Polish number, with or without "PL", or a
    /// foreign IBAN, compact and upper case. Refused: blank, other characters than letters, digits, spaces and '-', a
    /// length that is neither an NRB nor an IBAN, wrong check digits. <paramref name="field"/> names the field in the
    /// message.
    /// </summary>
    public static Parsed Parse(string? raw, string field = "bankAccount")
    {
        if (raw == null) return new Parsed(null, null);

        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return Refused($"{field}: must not be blank; omit it to keep the card's accounts.");
        if (trimmed.Length > MaxInputLength) return Refused($"{field}: at most {MaxInputLength} characters.");
        if (trimmed.Any(c => !IsAsciiLetterOrDigit(c) && c != ' ' && c != '-'))
        {
            return Refused($"{field}: only digits, letters, spaces and '-' are allowed (\"{trimmed}\").");
        }

        var compact = Compact(trimmed);

        if (compact.Length == NrbLength && compact.All(IsAsciiDigit))
        {
            return IsValidNrb(compact)
                ? new Parsed(compact, null)
                : Refused($"{field}: {compact} is not a valid Polish account number (NRB check digits).");
        }

        if (compact.Length == NrbLength + 2 && compact.StartsWith("PL", StringComparison.Ordinal) && compact.Skip(2).All(IsAsciiDigit))
        {
            var nrb = compact[2..];
            return IsValidNrb(nrb)
                ? new Parsed(nrb, null)
                : Refused($"{field}: {compact} is not a valid Polish IBAN (check digits).");
        }

        if (compact.All(IsAsciiDigit))
        {
            return Refused($"{field}: {compact.Length} digits is not a Polish account number (NRB: {NrbLength} digits); " +
                           "send an IBAN for a foreign account.");
        }

        if (!LooksLikeIban(compact))
        {
            return Refused($"{field}: \"{trimmed}\" is neither a Polish account number (NRB: {NrbLength} digits) nor an IBAN " +
                           "(two letters of the country, two check digits, then the account).");
        }

        if (compact.StartsWith("PL", StringComparison.Ordinal))
        {
            return Refused($"{field}: a Polish IBAN has {NrbLength + 2} characters, PL and {NrbLength} digits (\"{compact}\").");
        }

        return IsValidIban(compact)
            ? new Parsed(compact, null)
            : Refused($"{field}: {compact} is not a valid IBAN (check digits).");
    }

    /// <summary>
    /// The comparison key of a stored or requested number: letters and digits only, upper case, without "PL" before 26
    /// digits. Null when nothing is left. Two numbers with the same key are the same account.
    /// </summary>
    public static string? Key(string? number)
    {
        if (number == null) return null;

        var compact = Compact(number);
        if (compact.Length == NrbLength + 2 && compact.StartsWith("PL", StringComparison.Ordinal) && compact.Skip(2).All(IsAsciiDigit))
        {
            compact = compact[2..];
        }

        return compact.Length == 0 ? null : compact;
    }

    /// <summary>True when the 26 digits are an NRB with valid check digits (the IBAN check with "PL" in front).</summary>
    public static bool IsValidNrb(string digits) =>
        digits.Length == NrbLength && digits.All(IsAsciiDigit) && IsValidIban("PL" + digits);

    /// <summary>
    /// True when the compact, upper-case <paramref name="iban"/> passes the ISO 13616 check: the first four characters
    /// moved to the end, letters as 10-35, the number modulo 97 is 1.
    /// </summary>
    public static bool IsValidIban(string iban)
    {
        if (!LooksLikeIban(iban)) return false;

        var rearranged = iban[4..] + iban[..4];
        var remainder = 0;
        foreach (var c in rearranged)
        {
            var value = IsAsciiDigit(c) ? c - '0' : c - 'A' + 10;
            remainder = value < 10 ? (remainder * 10 + value) % 97 : (remainder * 100 + value) % 97;
        }

        return remainder == 1;
    }

    private static bool LooksLikeIban(string compact) =>
        compact.Length is >= MinIbanLength and <= MaxIbanLength
        && IsAsciiUpper(compact[0]) && IsAsciiUpper(compact[1])
        && IsAsciiDigit(compact[2]) && IsAsciiDigit(compact[3])
        && compact.All(IsAsciiLetterOrDigit);

    private static string Compact(string value) =>
        new(value.Where(IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static Parsed Refused(string error) => new(null, error);

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    private static bool IsAsciiUpper(char c) => c is >= 'A' and <= 'Z';

    private static bool IsAsciiLetterOrDigit(char c) => IsAsciiDigit(c) || c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
}
