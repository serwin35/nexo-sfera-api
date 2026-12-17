using System.Reflection;
using InsERT.Mox.ObiektyBiznesowe;
using InsERT.Mox.Validation;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed read of the validation errors of an SDK business object after a failed <c>Zapisz()</c> or <c>Usun()</c>:
/// <c>IObiektBiznesowy.Bledy</c>, with the errors of each entity and of its members.
/// </summary>
/// <remarks>
/// The late-bound readers in the controllers look up <c>Errors</c> / <c>MemberErrors</c> by reflection, but the entities
/// implement <c>ITypedDataErrorInfo</c> explicitly, so those lookups find nothing; and <c>dynamic</c> never binds the
/// <c>PodajBledy</c> extension method. Both come back empty. Best effort: a failure to read the errors yields an empty list.
/// </remarks>
public static class SdkErrors
{
    public static List<string> Of(IObiektBiznesowy businessObject) => Of(businessObject, Array.Empty<string>());

    /// <summary>
    /// The errors, without those only on <paramref name="ignoredMembers"/>
    /// (<see cref="BankSettlementRules.OnlyMembers"/>): members Nexo itself fills on save.
    /// </summary>
    public static List<string> Of(IObiektBiznesowy businessObject, IReadOnlyCollection<string> ignoredMembers)
        => Collect(businessObject, ignoredMembers, _ => true);

    /// <summary>
    /// <see cref="Of(IObiektBiznesowy, IReadOnlyCollection{string})"/> split by the severity of each entry, for a check
    /// before <c>Zapisz()</c>. Nexo lists errors, warnings and info together; a warning does not stop <c>Zapisz()</c>.
    /// SDK 63 adds KSeF collective-identifier warnings to settlements and bank operations
    /// (<c>RozliczeniaBezNumeruKSeFOstrzezenie</c>, <c>RozliczeniaSpozaIdentyfikatoraZbiorczegoOstrzezenie</c>,
    /// <c>BrakIdentyfikatoraZbiorczegoTytulOstrzezenie</c>, <c>NiezgodnyIdentyfikatorZbiorczyTytulOstrzezenie</c>), so a
    /// check that refuses on any entry would refuse saves Nexo accepts. See <see cref="Blocks"/>.
    /// </summary>
    public static (List<string> Blocking, List<string> Notes) BySeverity(
        IObiektBiznesowy businessObject, IReadOnlyCollection<string>? ignoredMembers = null)
    {
        var ignored = ignoredMembers ?? Array.Empty<string>();
        return (Collect(businessObject, ignored, Blocks), Collect(businessObject, ignored, error => !Blocks(error)));
    }

    /// <summary>
    /// Whether an entry stops a save: yes unless its type, or the nearest base type that says, is marked
    /// <c>[DefaultSeverity]</c> Warning, Info or Trace (Nexo's <c>...Ostrzezenie</c> and <c>...Informacja</c>). The
    /// attribute is not inherited by reflection, so the base types are walked by hand. An installation that raises a
    /// warning to an error is not seen here; <c>Zapisz()</c> still refuses it and the caller reports that.
    /// </summary>
    public static bool Blocks(IDataError? error)
    {
        if (error == null) return true;

        try
        {
            for (var type = error.GetType(); type != null; type = type.BaseType)
            {
                var attribute = type.GetCustomAttribute<DefaultSeverityAttribute>(inherit: false);
                if (attribute != null)
                {
                    return attribute.DefaultSeverity is not
                        (DataErrorSeverity.Warning or DataErrorSeverity.Info or DataErrorSeverity.Trace);
                }
            }
        }
        catch
        {
            // Unreadable metadata: count it as an error, as before.
        }

        return true;
    }

    private static List<string> Collect(
        IObiektBiznesowy businessObject, IReadOnlyCollection<string> ignoredMembers, Func<IDataError?, bool> include)
    {
        var messages = new List<string>();
        try
        {
            foreach (var entity in businessObject.Bledy ?? Enumerable.Empty<ITypedDataErrorInfo>())
            {
                if (entity == null) continue;

                foreach (var error in entity.Errors ?? Enumerable.Empty<IDataError>())
                {
                    if (!include(error)) continue;
                    Add(messages, error?.ToString());
                }

                foreach (var memberError in entity.MemberErrors ?? Enumerable.Empty<IGrouping<IDataError, string>>())
                {
                    if (ignoredMembers.Count > 0 && BankSettlementRules.OnlyMembers(memberError, ignoredMembers)) continue;
                    if (!include(memberError.Key)) continue;

                    var members = string.Join(", ", memberError.Where(m => !string.IsNullOrWhiteSpace(m)));
                    var text = memberError.Key?.ToString();
                    Add(messages, string.IsNullOrEmpty(members) ? text : $"{members}: {text}");
                }
            }
        }
        catch
        {
            // Error details are informative only; the caller reports the failed save anyway.
        }

        return messages;
    }

    private static void Add(List<string> messages, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        var trimmed = text.Trim();
        if (!messages.Contains(trimmed)) messages.Add(trimmed);
    }
}
