using System.Reflection;
using InsERT.Moria.ModelDanych;
using InsERT.Mox.BusinessObjects;
using InsERT.Mox.DataAccess;
using InsERT.Mox.ObiektyBiznesowe;
using InsERT.Mox.Validation;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed read of the validation entries of an SDK business object: its errors (<see cref="Of(IObiektBiznesowy)"/>,
/// <c>IObiektBiznesowy.Bledy</c>, for a refusal or a failed <c>Zapisz()</c> or <c>Usun()</c>) and, when Nexo can save,
/// its warnings and info for the client (<see cref="Notes"/>, read from the entities).
/// </summary>
/// <remarks>
/// <para>
/// The late-bound readers in the controllers look up <c>Errors</c> / <c>MemberErrors</c> by reflection, but the entities
/// implement <c>ITypedDataErrorInfo</c> explicitly, so those lookups find nothing; and <c>dynamic</c> never binds the
/// <c>PodajBledy</c> extension method. Both come back empty. Best effort: a failure to read the errors yields an empty list.
/// </para>
/// <para>
/// What <c>Bledy</c> holds (<c>BusinessObject.InvalidData</c>, same IL in SDK 62.0.0.9537 and 63.0.0.9652): only the
/// entities with at least one entry of severity Error, and for each of them all its entries, warnings and info included.
/// An entity with only warnings is not there, and <c>MoznaZapisac</c> is <c>!InvalidData.Any()</c>. So a non-empty list
/// is Nexo's own "cannot save"; only a caller that drops some entries (ignored members) has to look at the severity of
/// what is left (<see cref="BySeverity"/>).
/// </para>
/// <para>
/// So <c>Bledy</c> is empty once Nexo can save, and Nexo's warnings and info for the client come from the entities
/// themselves (<see cref="Notes"/>).
/// </para>
/// </remarks>
public static class SdkErrors
{
    private readonly record struct Entry(string Text, bool Blocks);

    public static List<string> Of(IObiektBiznesowy businessObject) => Of(businessObject, Array.Empty<string>());

    /// <summary>
    /// The errors, without those only on <paramref name="ignoredMembers"/>
    /// (<see cref="BankSettlementRules.OnlyMembers"/>): members Nexo itself fills on save.
    /// </summary>
    public static List<string> Of(IObiektBiznesowy businessObject, IReadOnlyCollection<string> ignoredMembers)
        => Entries(businessObject, ignoredMembers).Select(e => e.Text).ToList();

    /// <summary>
    /// <see cref="Of(IObiektBiznesowy, IReadOnlyCollection{string})"/> split by severity, for a check that ignores
    /// members. An entity is in <c>Bledy</c> because of its errors; when the only error is on an ignored member, what is
    /// left can be warnings or info of the same entity, which do not stop <c>Zapisz()</c> (compensation dry run, where
    /// <c>WalutaWartosci</c> is filled only on save).
    /// </summary>
    public static (List<string> Blocking, List<string> Notes) BySeverity(
        IObiektBiznesowy businessObject, IReadOnlyCollection<string> ignoredMembers)
    {
        var entries = Entries(businessObject, ignoredMembers);
        return (entries.Where(e => e.Blocks).Select(e => e.Text).ToList(),
            entries.Where(e => !e.Blocks).Select(e => e.Text).ToList());
    }

    /// <summary>
    /// Whether an entry is an error for Nexo: the <c>[DefaultSeverity]</c> on its exact type is Error, or the type has
    /// none. Nexo reads it the same way (<c>ValidationMetadataStore.CreateEntryForType</c>: the attribute with
    /// <c>inherit: false</c>; none → Error), so a type deriving from a warning without its own attribute is an error.
    /// An installation override of a severity is not seen here; <c>Zapisz()</c> still decides.
    /// </summary>
    public static bool Blocks(IDataError? error)
    {
        if (error == null) return true;

        try
        {
            var attribute = error.GetType().GetCustomAttribute<DefaultSeverityAttribute>(inherit: false);
            return attribute == null || attribute.DefaultSeverity == DataErrorSeverity.Error;
        }
        catch
        {
            // Unreadable metadata: count it as an error.
            return true;
        }
    }

    /// <summary>
    /// Nexo's warnings and info on what <paramref name="businessObject"/> is about to save, for the client
    /// (<c>nexoMessages</c>): every entry on its entities that does not block by its type (<see cref="Blocks"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The entities are walked as <c>BusinessObject.InvalidData</c> walks them, <c>DataDomain.TraverseData</c> from
    /// <c>IBusinessObject.Data</c> (63.0.0.9652), without its filter on Error. The walk covers this business object and
    /// every other one of its unit of work (<c>UnitOfWork.Participants</c>, the set <c>Zapisz()</c> saves):
    /// <c>Rozlicz</c> settles a copy of the other settlement loaded there, and SDK 63 puts its KSeF collective-identifier
    /// warnings (<c>RozliczeniaSpozaIdentyfikatoraZbiorczegoOstrzezenie</c> and the like) on that copy.
    /// </para>
    /// <para>
    /// Nexo validates an entity when a related collection or reference changes (<c>AfterRelatedCollectionAddPrivate</c>),
    /// so the entries are there after the change, before <c>Zapisz()</c>; <c>MoznaZapisac</c> adds the whole validation
    /// of the business object (<c>ValidateEntireDomain</c>). Read them after the last change. An entry that blocks by
    /// its type is left out: before a save it is Nexo's to refuse, and a member Nexo fills only on save (a compensation's
    /// <c>WalutaWartosci</c>) is not a message. An installation that lowers an error type to a warning is not seen here,
    /// so such a warning is left out too. Best effort: what cannot be read is skipped.
    /// </para>
    /// <para>
    /// The unit of work belongs to the business object the request opened (<c>Zapisz()</c> refuses one that does not own
    /// it), so it holds what that request opened and what Nexo loaded for it, never another request's objects. An entry
    /// of a settlement (<c>Rozrachunek</c>) is prefixed with its source document (<c>DokumentZrodlowy</c>): a payment that
    /// settles several invoices tells which one a warning is about.
    /// </para>
    /// </remarks>
    public static List<string> Notes(IObiektBiznesowy businessObject)
    {
        var entries = new List<Entry>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var participant in BusinessObjectsOf(businessObject))
        {
            try
            {
                if (participant is not IGetDataDomain { DataDomain: { } domain }
                    || participant is not IBusinessObject { Data: { } data })
                {
                    continue;
                }

                domain.TraverseData(data, node =>
                {
                    try
                    {
                        if (node is ITypedDataErrorInfo { HasErrors: true } entity)
                        {
                            AddEntity(entries, entity, Array.Empty<string>(), SourceOf(node));
                        }
                    }
                    catch
                    {
                        // An unreadable entity is skipped; the walk goes on.
                    }

                    return true;
                }, visited);
            }
            catch
            {
                // Messages are informative only: an unreadable business object is skipped, the others are still read.
            }
        }

        return entries.Where(e => !e.Blocks).Select(e => e.Text).ToList();
    }

    /// <summary>The prefix of an entity's messages: a settlement's source document ("FS 12/2026: "), else none.</summary>
    private static string SourceOf(object entity) =>
        entity is Rozrachunek { DokumentZrodlowy: { } source } && !string.IsNullOrWhiteSpace(source) ? $"{source.Trim()}: " : string.Empty;

    /// <summary><paramref name="businessObject"/>, then the other business objects of its unit of work.</summary>
    private static List<object> BusinessObjectsOf(IObiektBiznesowy businessObject)
    {
        var all = new List<object> { businessObject };
        try
        {
            if (businessObject is IGetUnitOfWork { UnitOfWork: { } unitOfWork })
            {
                all.AddRange(unitOfWork.Participants.Where(p => p != null && !ReferenceEquals(p, businessObject)));
            }
        }
        catch
        {
            // Without the unit of work only the business object itself is read.
        }

        return all;
    }

    private static List<Entry> Entries(IObiektBiznesowy businessObject, IReadOnlyCollection<string> ignoredMembers)
    {
        var entries = new List<Entry>();
        try
        {
            foreach (var entity in businessObject.Bledy ?? Enumerable.Empty<ITypedDataErrorInfo>())
            {
                if (entity != null) AddEntity(entries, entity, ignoredMembers);
            }
        }
        catch
        {
            // Error details are informative only; the caller reports the failed save anyway.
        }

        return entries;
    }

    private static void AddEntity(
        List<Entry> entries, ITypedDataErrorInfo entity, IReadOnlyCollection<string> ignoredMembers, string prefix = "")
    {
        foreach (var error in entity.Errors ?? Enumerable.Empty<IDataError>())
        {
            Add(entries, error?.ToString(), error, prefix);
        }

        foreach (var memberError in entity.MemberErrors ?? Enumerable.Empty<IGrouping<IDataError, string>>())
        {
            if (ignoredMembers.Count > 0 && BankSettlementRules.OnlyMembers(memberError, ignoredMembers)) continue;

            var members = string.Join(", ", memberError.Where(m => !string.IsNullOrWhiteSpace(m)));
            var text = memberError.Key?.ToString();
            Add(entries, string.IsNullOrEmpty(members) ? text : $"{members}: {text}", memberError.Key, prefix);
        }
    }

    private static void Add(List<Entry> entries, string? text, IDataError? error, string prefix)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        var trimmed = prefix + text.Trim();
        var blocks = Blocks(error);
        var existing = entries.FindIndex(e => e.Text == trimmed);
        if (existing < 0)
        {
            entries.Add(new Entry(trimmed, blocks));
            return;
        }

        // Same text twice (a warning and an error can share it): the message is listed once and blocks if either does.
        if (blocks && !entries[existing].Blocks) entries[existing] = entries[existing] with { Blocks = true };
    }
}
