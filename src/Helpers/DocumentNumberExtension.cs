using InsERT.Moria.ModelDanych;
using InsERT.Moria.Numeracja;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The manual extension of a stated number (<c>documentNumberExtension</c>): <c>IT</c> in <c>FS 2025/03/1/IT</c>. Applied
/// with <see cref="IObiektNumerowany.ZarezerwujNumer(int, string)"/> by <see cref="ExplicitDocumentNumber"/>.
/// </summary>
/// <remarks>
/// <para>
/// Production: the IT invoices of DMservice read FS 2025/03/1/IT while FS 2025/03/1 is a DMs invoice. The "/IT" is not a
/// branch series but the extension a user types by hand (<c>Dokumenty.NumerWewnetrzny_RozszerzenieNumeru</c>,
/// nvarchar(4), "Ręcznie nadane przez użytkownika rozszerzenie numeru"). Nexo counts numbers per extension, so number 2
/// was taken (FS 2025/03/2) without one and free with "IT".
/// </para>
/// <para>
/// What Nexo keeps (SDK 62, <c>ZrodloNumerow</c>): the register must allow it (<see cref="IZrodloNumerow.MoznaRozszerzycNumer"/>,
/// register flag <c>MoznaRozszerzycNr</c>), at most 4 characters after <c>Trim().ToUpper(InvariantCulture)</c>; a blank
/// extension silently reserves the number without one. The number shows it after <c>'/'</c>
/// (<see cref="PodgladNumeru.ZnakRozszerzenia"/>), and the counter key joins it with <c>'%'</c>. So the bridge takes
/// only what Nexo would keep unchanged: 1-4 letters or digits, upper case.
/// </para>
/// </remarks>
public static class DocumentNumberExtension
{
    /// <summary>Request field name, used in error messages.</summary>
    public const string Field = "documentNumberExtension";

    /// <summary>The longest extension Nexo keeps (<c>ZrodloNumerow</c> limit, column nvarchar(4)).</summary>
    public const int MaxLength = 4;

    /// <summary>Endpoints (relative to <c>/api/documents</c>) that apply <see cref="Field"/>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { "sales-invoice" };

    /// <summary>Error for an endpoint that cannot apply <see cref="Field"/>.</summary>
    public static readonly string Unsupported =
        $"{Field} is supported only by POST /api/documents/{string.Join(" and POST /api/documents/", SupportedEndpoints)}";

    /// <summary>
    /// Null when the request may go on: no extension, or one Nexo keeps as sent next to a stated number. Otherwise the
    /// error for the client (400, nothing created).
    /// </summary>
    public static string? Validate(string? extension, int? documentNumber)
    {
        if (extension == null)
        {
            return null;
        }

        if (!documentNumber.HasValue)
        {
            return $"{Field} needs {ExplicitDocumentNumber.Field}: the extension belongs to a stated number";
        }

        if (string.IsNullOrWhiteSpace(extension))
        {
            return $"{Field} must not be empty (leave it out for a number without an extension)";
        }

        if (extension.Length > MaxLength)
        {
            return $"{Field} '{extension}' has {extension.Length} characters; Nexo keeps at most {MaxLength}";
        }

        if (!extension.All(char.IsLetterOrDigit))
        {
            return $"{Field} '{extension}' may hold letters and digits only: no '/', spaces or other signs";
        }

        string stored = extension.ToUpperInvariant();
        return string.Equals(extension, stored, StringComparison.Ordinal)
            ? null
            : $"{Field} '{extension}' must be upper case: Nexo stores it as '{stored}'";
    }

    /// <summary>
    /// Null when the number Nexo shows (<see cref="IObiektNumerowany.PodajPodgladNumeru"/>) carries
    /// <paramref name="requested"/> as its extension, right after the number ("FS 2025/03/2/IT"); otherwise the error.
    /// </summary>
    public static string? Mismatch(string requested, PodgladNumeru? preview)
    {
        string? text = preview?.ToString();
        bool kept = preview != null
            && string.Equals(preview.Rozszerzenie, requested, StringComparison.Ordinal)
            && text != null
            && text.Contains($"{preview.Numer}{preview.ZnakRozszerzenia}{requested}", StringComparison.Ordinal);

        return kept
            ? null
            : $"Nexo shows {(string.IsNullOrEmpty(text) ? "no number" : text)}, not the extension /{requested}";
    }

    /// <summary>The extension of a saved or new document's number (<c>NumerWewnetrzny.RozszerzenieNumeru</c>); null without one.</summary>
    public static string? Read(object? document)
    {
        if (document is not Dokument dokument)
        {
            return null;
        }

        string? extension = SdkMember.Read(() => dokument.NumerWewnetrzny?.RozszerzenieNumeru, null);
        return string.IsNullOrEmpty(extension) ? null : extension;
    }
}
