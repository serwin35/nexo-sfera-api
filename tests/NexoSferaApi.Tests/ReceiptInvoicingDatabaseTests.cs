using System.Globalization;
using Microsoft.Data.SqlClient;
using NexoSferaApi.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace NexoSferaApi.Tests;

/// <summary>
/// <see cref="ReceiptInvoicingReader"/> and <see cref="ReceiptInvoicingRules"/> on a real Nexo database (a restored copy,
/// read only), compared receipt by receipt with Subiekt 63's own SQL expression. Skipped unless
/// <c>NEXO_RECEIPTS_TEST_CONNECTION</c> holds a connection string; <c>NEXO_RECEIPTS_TEST_THRESHOLD</c> (yyyy-MM-dd, default
/// 2026-11-01) moves the threshold back so the copy has receipts on both sides of it. Output: counts and configuration
/// ids only, no numbers, names or NIPs.
/// </summary>
/// <remarks>
/// Run: <c>dotnet test --filter FullyQualifiedName~ReceiptInvoicingDatabaseTests --logger "console;verbosity=detailed"</c>.
/// </remarks>
public sealed class ReceiptInvoicingDatabaseTests(ITestOutputHelper output)
{
    private const string ConnectionVariable = "NEXO_RECEIPTS_TEST_CONNECTION";
    private const string ThresholdVariable = "NEXO_RECEIPTS_TEST_THRESHOLD";

    /// <summary>
    /// Subiekt's list "Paragony i faktury uproszczone" (<c>FakturyUproszczone.sgd</c>, SDK 63.0.0.9652): its base
    /// (<c>WyrazenieBazowe</c>) and the join <c>_WymagaFakturowania</c> verbatim, the date literal '20270101' replaced by
    /// <c>@threshold</c>. Test code only: Subiekt's literals are kept to compare with them.
    /// </summary>
    private const string SubiektSql = @"
SELECT _Dokument.Id, _WymagaFakturowania.Wartosc
  FROM [ModelDanychContainer].[Dokumenty] _Dokument
  LEFT JOIN [ModelDanychContainer].[PodmiotHistorie] _PodmiotWybrany ON _PodmiotWybrany.Id = _Dokument.PodmiotWybranyId
  OUTER APPLY (SELECT CAST(CASE
           WHEN _Dokument.KonfiguracjaId NOT IN ('15B484F1-F4FD-4514-B736-3148361C8C10', 'C59DD1BC-15FD-4276-B001-31A68C8B3831', '1F30DF50-81BE-4139-87BA-62A4E4B21B22')
                OR _Dokument.DataWprowadzenia < @threshold
                OR ISNULL(_Dokument.DokumentHandlowy_WystawionyNaFirme, 0) = 0
                OR NOT ((ISNULL(_Dokument.DokumentHandlowy_SposobWskazaniaKontrahenta, 0) = 2
                         AND ISNULL(_Dokument.DokumentHandlowy_IdentyfikatorKontrahenta, '') <> '')
                    OR (ISNULL(_Dokument.DokumentHandlowy_SposobWskazaniaKontrahenta, 0) = 1
                        AND (ISNULL(_PodmiotWybrany.NIP, '') <> ''
                            OR ISNULL(_PodmiotWybrany.NIPSformatowany, '') <> ''
                            OR ISNULL(_PodmiotWybrany.NIPUE, '') <> ''))) THEN NULL
           WHEN _Dokument.DokumentDS_DokumentPochodny_Id IS NOT NULL THEN 2
           ELSE 1
       END AS tinyint) AS Wartosc) _WymagaFakturowania
 WHERE _Dokument.__MdmDiscriminator__ = 'DokumentDS'
   AND _Dokument.KonfiguracjaId IN ('15B484F1-F4FD-4514-B736-3148361C8C10', 'C59DD1BC-15FD-4276-B001-31A68C8B3831',
                                    '1F30DF50-81BE-4139-87BA-62A4E4B21B22', '7818DEFE-5037-4F8B-B05A-95B8EF6B94D2',
                                    'F5CE821F-ED81-4654-A45B-C6BCC5E474DB')
   AND _Dokument.DataWprowadzenia >= @from AND _Dokument.DataWprowadzenia < @to";

    /// <summary>Receipts of a period by built-in and real configuration (own configurations keep the built-in id).</summary>
    private const string ConfigurationsSql = @"
SELECT d.KonfiguracjaId, d.KonfiguracjaRzeczywistaId, k.Symbol, COUNT(*)
  FROM [ModelDanychContainer].[Dokumenty] d
  LEFT JOIN [ModelDanychContainer].[Konfiguracje] k ON k.Id = d.KonfiguracjaRzeczywistaId
 WHERE d.Symbol LIKE N'PA%' AND d.DataWprowadzenia >= @from AND d.DataWprowadzenia < @to
 GROUP BY d.KonfiguracjaId, d.KonfiguracjaRzeczywistaId, k.Symbol
 ORDER BY COUNT(*) DESC";

    [NexoDatabaseFact]
    public async Task TheRuleMatchesSubiektsSqlReceiptByReceipt()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable)!;
        var threshold = DateTime.ParseExact(Environment.GetEnvironmentVariable(ThresholdVariable) ?? "2026-11-01",
            "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var today = DateTime.Today;
        var range = new ReceiptInvoicingRules.Range(threshold, today < threshold ? threshold : today);

        var candidates = await ReceiptInvoicingReader.ReadRangeAsync(connection, range, threshold, CancellationToken.None);
        var ours = candidates.ToDictionary(c => c.Id, c => ReceiptInvoicingRules.Status(c, threshold));
        var subiekt = await Subiekt(connection, threshold, range);

        // Every receipt Subiekt marks is a candidate with the same status, and every candidate's status is Subiekt's.
        foreach (var (id, value) in subiekt.Where(s => s.Value != null))
        {
            Assert.True(ours.TryGetValue(id, out var status), $"document {id}: marked by Subiekt, not read by the bridge");
            Assert.Equal((ReceiptInvoicing)value!.Value, status);
        }

        foreach (var (id, status) in ours)
        {
            Assert.Equal(status == ReceiptInvoicing.NotRequired ? (byte?)null : (byte)status, subiekt.GetValueOrDefault(id));
        }

        output.WriteLine($"threshold {threshold:yyyy-MM-dd}, entered {range.From:yyyy-MM-dd}..{range.To:yyyy-MM-dd}");
        output.WriteLine($"Subiekt's list: {subiekt.Count} documents, {subiekt.Count(s => s.Value == 1)} required, " +
                         $"{subiekt.Count(s => s.Value == 2)} invoiced");
        output.WriteLine($"bridge: {candidates.Count} candidates, {ours.Count(o => o.Value == ReceiptInvoicing.Required)} required, " +
                         $"{ours.Count(o => o.Value == ReceiptInvoicing.Invoiced)} invoiced, " +
                         $"{candidates.Count(c => c.IsCanceled == true && ours[c.Id] == ReceiptInvoicing.Required)} of the required cancelled");
    }

    [NexoDatabaseFact]
    public async Task ReceiptsOf2026ByConfiguration()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable)!;
        await using var sql = new SqlConnection(connection);
        await sql.OpenAsync();
        await using var command = new SqlCommand(ConfigurationsSql, sql) { CommandTimeout = 120 };
        command.Parameters.Add(new SqlParameter("@from", System.Data.SqlDbType.DateTime2) { Value = new DateTime(2026, 1, 1) });
        command.Parameters.Add(new SqlParameter("@to", System.Data.SqlDbType.DateTime2) { Value = new DateTime(2027, 1, 1) });
        await using var reader = await command.ExecuteReaderAsync();

        output.WriteLine("KonfiguracjaId | KonfiguracjaRzeczywistaId | Konfiguracje.Symbol | receipts of 2026 | in the rule");
        while (await reader.ReadAsync())
        {
            Guid? builtIn = reader.IsDBNull(0) ? null : reader.GetGuid(0);
            var inRule = builtIn is Guid id && ReceiptInvoicingRules.ReceiptConfigurations.Contains(id);
            output.WriteLine($"{builtIn} | {(reader.IsDBNull(1) ? null : reader.GetGuid(1))} | " +
                             $"{(reader.IsDBNull(2) ? null : reader.GetString(2))} | {reader.GetInt32(3)} | {(inRule ? "yes" : "no")}");
        }
    }

    private static async Task<Dictionary<int, byte?>> Subiekt(string connection, DateTime threshold, ReceiptInvoicingRules.Range range)
    {
        var values = new Dictionary<int, byte?>();
        await using var sql = new SqlConnection(connection);
        await sql.OpenAsync();
        await using var command = new SqlCommand(SubiektSql, sql) { CommandTimeout = 120 };
        command.Parameters.Add(new SqlParameter("@threshold", System.Data.SqlDbType.DateTime2) { Value = threshold });
        command.Parameters.Add(new SqlParameter("@from", System.Data.SqlDbType.DateTime2) { Value = range.From });
        command.Parameters.Add(new SqlParameter("@to", System.Data.SqlDbType.DateTime2) { Value = range.ToExclusive });
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values[reader.GetInt32(0)] = reader.IsDBNull(1) ? null : reader.GetByte(1);
        }

        return values;
    }
}

/// <summary>A fact that runs only when <c>NEXO_RECEIPTS_TEST_CONNECTION</c> is set (a Nexo database to read).</summary>
public sealed class NexoDatabaseFactAttribute : FactAttribute
{
    public NexoDatabaseFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NEXO_RECEIPTS_TEST_CONNECTION")))
        {
            Skip = "NEXO_RECEIPTS_TEST_CONNECTION is not set (a read-only connection string to a copy of a Nexo database).";
        }
    }
}
