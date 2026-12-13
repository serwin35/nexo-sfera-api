using System.Globalization;
using System.Text.RegularExpressions;
using InsERT.Moria.Numeracja;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The number a client states outright for a new sales invoice or receipt (<c>documentNumber</c>): typed Nexo manual
/// numbering through <see cref="IObiektNumerowany"/>, which <c>DokumentSprzedazyBO</c> implements publicly.
/// </summary>
/// <remarks>
/// <para>
/// Historical imports (ILUO → Nexo) need the number the customer got. Without it a document missing below a number
/// Nexo already has (FS 24 when the series has FS 28) can only take the next free number.
/// </para>
/// <para>
/// Fails loudly, never silently: the series must allow manual numbers (<see cref="IZrodloNumerow.MoznaNadacNumerRecznie"/>),
/// <see cref="IObiektNumerowany.ZarezerwujNumer(int)"/> must not throw or warn, and the preview must show the requested
/// number. A number that is reserved but surely not saved is given back (<see cref="IObiektNumerowany.ZwolnijNumer"/>)
/// when the reservation is disposed: on a refusal before <c>Zapisz()</c> or when <c>Zapisz()</c> returned false, so a
/// refused save leaves no hole and the number can be tried again. When <c>Zapisz()</c> threw, disposing keeps the
/// number: the commit may have happened, and a number given back under a saved document could be given twice. The caller
/// resolves the outcome from the database (<see cref="SavedNumberLookup"/>, <see cref="SaveThrewException.Resolve"/>) and
/// gives the number back with <see cref="ReleaseAfterFailedSave"/> only when no document holds it: the reservation is its
/// own committed row in Nexo, so a number never given back is refused as taken on every retry.
/// </para>
/// <para>
/// Usage: create one per document (<c>using var</c>) after the business object, call <see cref="Reserve"/> after the
/// dates are set (the series follows the date), <see cref="CheckBeforeSave"/> last before <c>Zapisz()</c>,
/// <see cref="MarkSaveAttempted"/> right before it, then <see cref="MarkSaved"/> once <c>Zapisz()</c> succeeded or
/// <see cref="MarkNotSaved"/> when it returned false. Must run on the SDK thread.
/// </para>
/// </remarks>
public sealed class ExplicitDocumentNumber : IDisposable
{
    /// <summary>Request field name, used in error messages.</summary>
    public const string Field = "documentNumber";

    /// <summary>Endpoints (relative to <c>/api/documents</c>) that apply <see cref="Field"/>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { "sales-invoice", "receipt" };

    /// <summary>Error for an endpoint that cannot apply <see cref="Field"/>.</summary>
    public static readonly string Unsupported =
        $"{Field} is supported only by POST /api/documents/{string.Join(" and POST /api/documents/", SupportedEndpoints)}";

    /// <summary>Error for a stated number without <c>issueDate</c>.</summary>
    public const string NeedsIssueDate = Field + " needs issueDate: the series of the number follows the issue date";

    private readonly ILogger _logger;
    private readonly string _tag;
    private IObiektNumerowany? _document;
    private bool _saved;
    private bool _saveAttempted;

    public ExplicitDocumentNumber(ILogger logger, string tag)
    {
        _logger = logger;
        _tag = tag;
    }

    /// <summary>The requested number once it is reserved; null before (or without) a stated number.</summary>
    public int? Number { get; private set; }

    /// <summary>The manual extension reserved with the number ("IT" in FS 2025/03/1/IT); null without one.</summary>
    public string? Extension { get; private set; }

    /// <summary>
    /// The full number Nexo showed for the reserved number right before the save ("FS 2024/06/24"), once
    /// <see cref="CheckBeforeSave"/> accepted it; null before, or without a stated number.
    /// </summary>
    public string? NumberBeforeSave { get; private set; }

    /// <summary>
    /// True once a stated number is reserved. The save path must then refuse instead of trying saves without
    /// validation, which could keep a number Nexo refused.
    /// </summary>
    public bool IsReserved => _document != null;

    /// <summary>
    /// Reserves <paramref name="number"/> in the series of <paramref name="document"/>.
    /// Returns null when the number is reserved, or the error for the client (nothing is reserved then).
    /// With <paramref name="issueDate"/>, the period in the reserved number (year and month) must be the issue date's.
    /// With <paramref name="extension"/> (validated by <see cref="DocumentNumberExtension.Validate"/>), the number is
    /// reserved with that manual extension (<see cref="IObiektNumerowany.ZarezerwujNumer(int, string)"/>), which has its
    /// own counter; the register must allow extensions, and the reserved number must show it. Never falls back to the
    /// number without the extension.
    /// </summary>
    public string? Reserve(object document, int number, DateTime? issueDate = null, string? extension = null)
    {
        if (_document != null)
        {
            throw new InvalidOperationException("A number is already reserved for this document.");
        }

        if (number < 1)
        {
            return $"{Field} must be 1 or more, got {number}";
        }

        if (extension != null && DocumentNumberExtension.Validate(extension, number) is { } extensionError)
        {
            return extensionError;
        }

        string requested = extension == null ? $"{number}" : $"{number}/{extension}";

        if (document is not IObiektNumerowany numbered)
        {
            _logger.LogWarning("[{Tag}] {Type} does not implement IObiektNumerowany", _tag, document?.GetType().FullName ?? "(null)");
            return $"{Field}: this document type cannot take a stated number";
        }

        IZrodloNumerow? source;
        bool manualAllowed;
        bool extensionAllowed = false;
        try
        {
            source = numbered.ZrodloNumerowRezerwujace;
            manualAllowed = source?.MoznaNadacNumerRecznie ?? false;
            if (extension != null)
            {
                extensionAllowed = source?.MoznaRozszerzycNumer ?? false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{Tag}] Reading the numbering of the series failed", _tag);
            return $"{Field} {requested}: the numbering of the series could not be read";
        }

        if (source == null)
        {
            return $"{Field} {requested}: the document has no numbering source";
        }

        if (!manualAllowed)
        {
            return $"{Field} {requested}: the numbering of this series does not allow manual numbers " +
                   "(allow manual numbering for the document type in Nexo, or leave documentNumber out)";
        }

        if (extension != null && !extensionAllowed)
        {
            // Nexo would refuse it too (RejestrNieMoznaNadacRozszerzeniaWlasnego); the number alone is never taken instead.
            return $"{Field} {requested}: the numbering of this series does not allow a number extension " +
                   $"(allow extending numbers for the document type in Nexo, or leave {DocumentNumberExtension.Field} out)";
        }

        try
        {
            if (extension == null)
            {
                numbered.ZarezerwujNumer(number);
            }
            else
            {
                numbered.ZarezerwujNumer(number, extension);
            }
        }
        catch (NumeracjaException ex)
        {
            // A numbering refusal from Nexo (for example a taken number); its message is for the user.
            _logger.LogWarning(ex, "[{Tag}] Nexo refused number {Number}", _tag, requested);
            TryRelease(numbered, number);
            return $"{Field} {requested}: Nexo refused the number: {ex.Message}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{Tag}] Reserving number {Number} failed", _tag, requested);
            TryRelease(numbered, number);
            return $"{Field} {requested}: the number could not be reserved";
        }

        string? warnings = null;
        PodgladNumeru? podglad = null;
        string? preview = null;
        int? reserved = null;
        try
        {
            warnings = numbered.SprawdzOstrzezeniaRezerwacji();
            podglad = numbered.PodajPodgladNumeru();
            preview = podglad?.ToString();
            reserved = ParseNumber(podglad?.Numer);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{Tag}] Checking the reservation of number {Number} failed", _tag, requested);
            TryRelease(numbered, number);
            return $"{Field} {requested}: the reserved number could not be confirmed";
        }

        if (!string.IsNullOrWhiteSpace(warnings))
        {
            _logger.LogWarning("[{Tag}] Reservation of number {Number} has warnings: {Warnings}", _tag, requested, warnings);
            TryRelease(numbered, number);
            return $"{Field} {requested}: Nexo reported a problem with the number: {warnings.Trim()}";
        }

        if (reserved != number)
        {
            _logger.LogError("[{Tag}] Requested number {Number}, Nexo reserved {Preview}", _tag, requested, preview ?? "(none)");
            TryRelease(numbered, number);
            return $"{Field} {requested}: Nexo reserved {preview ?? "no number"} instead";
        }

        if (extension != null && DocumentNumberExtension.Mismatch(extension, podglad) is { } extensionMismatch)
        {
            _logger.LogError("[{Tag}] Requested number {Number}, Nexo reserved {Preview}", _tag, requested, preview ?? "(none)");
            TryRelease(numbered, number);
            return $"{Field} {requested}: {extensionMismatch}";
        }

        var period = issueDate.HasValue ? PeriodMismatch(preview, issueDate.Value) : null;
        if (period != null)
        {
            _logger.LogError("[{Tag}] Number {Preview} is not in the period of {IssueDate:yyyy-MM-dd}", _tag, preview, issueDate);
            TryRelease(numbered, number);
            return $"{Field} {requested}: {period}";
        }

        _document = numbered;
        Number = number;
        Extension = extension;
        _logger.LogInformation("[{Tag}] Reserved stated number {Number}: {Preview}", _tag, requested, preview);
        return null;
    }

    /// <summary>
    /// Reads the number Nexo shows right before <c>Zapisz()</c> and returns the error (the caller saves nothing; disposing
    /// gives the number back) when it is no longer the reserved number and extension; null when it is, or when no number
    /// was reserved here. Logs the number.
    /// </summary>
    public string? CheckBeforeSave()
    {
        if (_document == null)
        {
            return null;
        }

        string requested = Extension == null ? $"{Number}" : $"{Number}/{Extension}";
        PodgladNumeru? podglad;
        try
        {
            podglad = _document.PodajPodgladNumeru();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{Tag}] Reading the number before the save failed", _tag);
            return $"{Field} {requested}: the number could not be read before the save; nothing saved";
        }

        string? preview = podglad?.ToString();
        _logger.LogInformation("[{Tag}] Number before the save: {Preview} (stated {Requested})", _tag, preview ?? "(none)", requested);

        if (ParseNumber(podglad?.Numer) != Number)
        {
            return $"{Field} {requested}: Nexo shows {preview ?? "no number"} before the save; nothing saved";
        }

        if (Extension != null && DocumentNumberExtension.Mismatch(Extension, podglad) is { } extensionMismatch)
        {
            return $"{Field} {requested}: {extensionMismatch} before the save; nothing saved";
        }

        NumberBeforeSave = string.IsNullOrWhiteSpace(preview) ? null : preview.Trim();
        return null;
    }

    /// <summary>
    /// Marks the document as saved, so the number stays. Logs an error when the saved document shows a different number;
    /// the document is saved by then, so the client must check the number in the response.
    /// </summary>
    public void MarkSaved()
    {
        if (_document == null)
        {
            return;
        }

        _saved = true;
        try
        {
            var podglad = _document.PodajPodgladNumeru();
            if (ParseNumber(podglad?.Numer) != Number
                || (Extension != null && DocumentNumberExtension.Mismatch(Extension, podglad) != null))
            {
                _logger.LogError("[{Tag}] Saved with {Saved}, requested number {Number}", _tag, podglad?.ToString() ?? "(none)",
                    Extension == null ? $"{Number}" : $"{Number}/{Extension}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{Tag}] Reading the saved number failed", _tag);
        }
    }

    /// <summary>
    /// Call right before <c>Zapisz()</c>: from here on the outcome may be unknown, so disposing keeps the number unless
    /// <see cref="MarkNotSaved"/> says Nexo refused the save.
    /// </summary>
    public void MarkSaveAttempted() => _saveAttempted = true;

    /// <summary>Call when <c>Zapisz()</c> returned false: nothing was saved, so disposing gives the number back.</summary>
    public void MarkNotSaved() => _saveAttempted = false;

    /// <summary>
    /// After <c>Zapisz()</c> threw and the database shows no document with the number: gives it back now, once. True when
    /// it was given back; false when nothing is reserved here, the document was saved, or giving it back failed (logged;
    /// disposing does not try again).
    /// </summary>
    public bool ReleaseAfterFailedSave()
    {
        if (_document == null || _saved)
        {
            return false;
        }

        var released = TryRelease(_document, Number);
        _document = null;
        return released;
    }

    /// <summary>
    /// Gives the number back when it was reserved here and the document was surely not saved: never saved and no
    /// <c>Zapisz()</c> whose outcome is unknown (<see cref="MarkSaveAttempted"/> without <see cref="MarkNotSaved"/>).
    /// </summary>
    public void Dispose()
    {
        if (_document != null && !_saved && !_saveAttempted)
        {
            TryRelease(_document, Number);
        }
        else if (_document != null && !_saved)
        {
            _logger.LogWarning("[{Tag}] Number {Number} kept: Zapisz() threw and the number was not given back", _tag, Number);
        }

        _document = null;
    }

    private static readonly Regex YearMonth = new(@"(?<!\d)(?<year>\d{4})/(?<month>\d{1,2})(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex MonthYear = new(@"(?<!\d)(?<month>\d{1,2})/(?<year>\d{4})(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex ShortYearMonth = new(@"(?<!\d)(?<year>\d{2})/(?<month>\d{1,2})(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex YearOnly = new(@"(?<!\d)(?<year>(19|20)\d{2})(?!\d)", RegexOptions.CultureInvariant);

    /// <summary>
    /// The error when the period in a number preview ("FS 2024/06/24", "FS 24/06/2024", "FS 24/06/7") is not the one
    /// of <paramref name="issueDate"/>; null when it matches or the preview shows no period.
    /// </summary>
    /// <remarks>
    /// The period of the issue date in any of these forms (yyyy/MM, MM/yyyy, yy/MM) settles it first, so a sequence
    /// number of 1000 or more in "number/month/year" ("FS 1234/06/2024") is not read as a year. Otherwise the first
    /// plausible period (year 2000-2099, month 1-12) found in the order yyyy/MM, MM/yyyy, yy/MM decides, then a lone
    /// year. DMservice numbers read year/month/number ("FS 2024/06/24").
    /// </remarks>
    public static string? PeriodMismatch(string? preview, DateTime issueDate)
    {
        if (string.IsNullOrWhiteSpace(preview))
        {
            return null;
        }

        var periods = new[] { YearMonth, MonthYear, ShortYearMonth }
            .SelectMany(pattern => pattern.Matches(preview).Cast<Match>())
            .Select(match => (year: int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture),
                              month: int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture)))
            .Select(period => (year: period.year < 100 ? period.year + 2000 : period.year, period.month))
            .Where(period => period.month is >= 1 and <= 12 && period.year is >= 2000 and <= 2099)
            .ToList();

        if (periods.Any(period => period.year == issueDate.Year && period.month == issueDate.Month))
        {
            return null;
        }

        if (periods.Count > 0)
        {
            var (year, month) = periods[0];
            return $"the number {preview.Trim()} belongs to {year:D4}-{month:D2}, the issue date to {issueDate:yyyy-MM}";
        }

        var lone = YearOnly.Match(preview);
        if (lone.Success && int.Parse(lone.Groups["year"].Value, CultureInfo.InvariantCulture) != issueDate.Year)
        {
            return $"the number {preview.Trim()} belongs to {lone.Groups["year"].Value}, the issue date to {issueDate:yyyy}";
        }

        return null;
    }

    /// <summary>Digits of <see cref="PodgladNumeru.Numer"/> as a number ("00024" → 24); null when it has none.</summary>
    public static int? ParseNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private bool TryRelease(IObiektNumerowany document, int? number)
    {
        try
        {
            document.ZwolnijNumer();
            _logger.LogInformation("[{Tag}] Released number {Number}", _tag, number);
            return true;
        }
        catch (Exception ex)
        {
            // A reservation that stays can block the number; the log is the only trace of it.
            _logger.LogError(ex, "[{Tag}] Releasing number {Number} failed", _tag, number);
            return false;
        }
    }
}
