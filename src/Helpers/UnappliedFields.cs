namespace NexoSferaApi.Helpers;

/// <summary>
/// Request fields an endpoint takes in its model but does not write to Nexo. Each one sent refuses the request (400)
/// before anything is created: they used to be ignored, so an invoice asked for in EUR was issued in PLN with the same
/// figures, and the answer was a success.
/// </summary>
public static class UnappliedFields
{
    /// <summary>The only currency the document and cash endpoints issue in.</summary>
    public const string Currency = "PLN";

    /// <summary>
    /// One error per field. <paramref name="currency"/>: left out, blank or PLN (any letter case) passes. The other
    /// <paramref name="fields"/>: null, a blank text or false asks for nothing.
    /// </summary>
    public static List<string> Check(string endpoint, string? currency, params (string Name, object? Value)[] fields)
    {
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(currency) && !string.Equals(currency.Trim(), Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"currency: {currency.Trim()} is not applied by {endpoint}, which issues in {Currency} only; leave it out or send {Currency}.");
        }

        foreach (var (name, value) in fields)
        {
            if (value is not (null or false) && !(value is string text && string.IsNullOrWhiteSpace(text)))
            {
                errors.Add($"{name}: not applied by {endpoint}; leave it out.");
            }
        }

        return errors;
    }
}
