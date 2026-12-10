using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Nexo's period lock (<c>BlokadaOkresowObrachunkowych</c>) and the date it follows for one document type, read once for
/// a check. Shared by <c>PUT /api/documents/{id}/dates</c> and the purchase corrections.
/// </summary>
/// <remarks>
/// SDK 62.0.0.9537: <c>BlokadyOkresowObrachunkowych().Dane.Wszystkie()</c> (<c>DoSubiekt</c>, <c>Do</c>),
/// <c>Konfiguracje().PobierzParametryKonfiguracji(Dokument)</c>,
/// <c>ParametryDokumentow().RodzajDatyDlaBlokadyOkresu(IKonfiguracjaObowiazujaca)</c> →
/// <c>DataDlaBlokadyOkresu.DataOtrzymania</c> (the receipt date, <c>DataWprowadzenia</c>) or <c>DataOryginalu</c> (the
/// issue date, <c>DataWydaniaWystawienia</c>). Must run on the SDK thread.
/// </remarks>
public static class PeriodLock
{
    /// <summary>
    /// <paramref name="Subiekt"/>: <c>DoSubiekt</c>, documents dated on or before it are locked; <paramref name="Accounting"/>:
    /// <c>Do</c>. <paramref name="Field"/>: the date the lock follows for the document's type
    /// (<see cref="DocumentDatesRules.EntryField"/> or <see cref="DocumentDatesRules.IssueField"/>), null when unknown.
    /// </summary>
    public sealed record State(DateTime? Subiekt, DateTime? Accounting, bool Unreadable, string? Field, bool SettingUnreadable);

    /// <summary>
    /// Reads the lock as a query, so no row means no lock (<c>Znajdz()</c> may throw when there is none); several rows give
    /// the latest dates. A lock that cannot be read is <see cref="State.Unreadable"/>; the callers refuse then.
    /// </summary>
    public static State Read(Uchwyt sfera, Dokument? entity)
    {
        DateTime? subiektLock = null;
        DateTime? accountingLock = null;
        var lockUnreadable = false;
        try
        {
            var locks = sfera.BlokadyOkresowObrachunkowych().Dane.Wszystkie()
                .Select(b => new { b.DoSubiekt, b.Do })
                .ToList();
            subiektLock = locks.Max(b => b.DoSubiekt);
            accountingLock = locks.Max(b => b.Do);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lockUnreadable = true;
        }

        // Nexo locks on one configured date per document type: the receipt date or the original's (issue) date.
        string? lockField = null;
        var lockSettingUnreadable = false;
        try
        {
            var configuration = entity == null ? null : sfera.Konfiguracje().PobierzParametryKonfiguracji(entity);
            var kind = configuration == null ? (DataDlaBlokadyOkresu?)null : sfera.ParametryDokumentow().RodzajDatyDlaBlokadyOkresu(configuration);
            lockField = kind switch
            {
                DataDlaBlokadyOkresu.DataOtrzymania => DocumentDatesRules.EntryField,
                DataDlaBlokadyOkresu.DataOryginalu => DocumentDatesRules.IssueField,
                _ => null,
            };
            lockSettingUnreadable = lockField == null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lockSettingUnreadable = true;
        }

        return new State(subiektLock, accountingLock, lockUnreadable, lockField, lockSettingUnreadable);
    }
}
