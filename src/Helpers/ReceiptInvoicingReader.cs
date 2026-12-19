using System.Data;
using Microsoft.Data.SqlClient;
using Candidate = NexoSferaApi.Helpers.ReceiptInvoicingRules.Candidate;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Reads the raw columns of receipts for <see cref="ReceiptInvoicingRules"/>: one SQL query over the request's Nexo
/// database (<c>ISferaService.GetConnectionString</c>), read only, off the SDK thread, as lot-trace does. Every value is a
/// parameter. The SQL only picks candidates; the rule decides.
/// </summary>
/// <remarks>
/// Columns from the database documentation of nexo 62.0.0 and 63.0.0 (same names and types in both):
/// <c>Dokumenty</c> (<c>KonfiguracjaId</c>, <c>DataWprowadzenia</c>, <c>DataWydaniaWystawienia</c>,
/// <c>DokumentHandlowy_WystawionyNaFirme</c>, <c>DokumentHandlowy_SposobWskazaniaKontrahenta</c>,
/// <c>DokumentHandlowy_IdentyfikatorKontrahenta</c>, <c>PodmiotWybranyId</c>, <c>DokumentDS_DokumentPochodny_Id</c>,
/// <c>Dokument_Waluta_Id</c>, <c>StatusDokumentuId</c>, <c>MiejsceWprowadzeniaId</c>, <c>Wartosc_BruttoPoRabacie</c>),
/// <c>PodmiotHistorie</c> (<c>NIP</c>, <c>NIPSformatowany</c>, <c>NIPUE</c>), <c>Waluty.Symbol</c>,
/// <c>StatusyDokumentow.Uniewazniony</c>, <c>JednostkiOrganizacyjne.Symbol</c>. The joins are Subiekt's own
/// (<c>FakturyUproszczone.sgd</c>), left joins here so a missing row leaves nulls instead of dropping the receipt.
/// </remarks>
public static class ReceiptInvoicingReader
{
    private const string Schema = "ModelDanychContainer";

    /// <summary>The seconds one query may take before it fails (and the endpoint answers 503).</summary>
    public const int CommandTimeoutSeconds = 60;

    private const string Select = $@"
SELECT d.Id, d.NumerWewnetrzny_PelnaSygnatura, d.DataWprowadzenia, d.DataWydaniaWystawienia,
       d.Wartosc_BruttoPoRabacie, w.Symbol, s.Uniewazniony,
       CAST(CASE WHEN d.MiejsceWprowadzeniaId IS NULL THEN 0 ELSE 1 END AS bit), jo.Symbol,
       d.KonfiguracjaId, d.DokumentHandlowy_WystawionyNaFirme, d.DokumentHandlowy_SposobWskazaniaKontrahenta,
       d.DokumentHandlowy_IdentyfikatorKontrahenta, ph.NIP, ph.NIPSformatowany, ph.NIPUE,
       d.DokumentDS_DokumentPochodny_Id, fd.Id, fd.NumerWewnetrzny_PelnaSygnatura,
       CAST(CASE WHEN fd.MiejsceWprowadzeniaId IS NULL THEN 0 ELSE 1 END AS bit), fjo.Symbol
  FROM {Schema}.Dokumenty d
  LEFT JOIN {Schema}.PodmiotHistorie ph ON ph.Id = d.PodmiotWybranyId
  LEFT JOIN {Schema}.Waluty w ON w.Id = d.Dokument_Waluta_Id
  LEFT JOIN {Schema}.StatusyDokumentow s ON s.Id = d.StatusDokumentuId
  LEFT JOIN {Schema}.JednostkiOrganizacyjne jo ON jo.Id = d.MiejsceWprowadzeniaId
  LEFT JOIN {Schema}.Dokumenty fd ON fd.Id = d.DokumentDS_DokumentPochodny_Id
  LEFT JOIN {Schema}.JednostkiOrganizacyjne fjo ON fjo.Id = fd.MiejsceWprowadzeniaId";

    /// <summary>
    /// Candidates of <c>receipts-to-invoice</c>: a receipt configuration of the rule, entered on or after the threshold and
    /// within the range (<c>@from</c> included, <c>@to</c> excluded, local time as Nexo stores it).
    /// </summary>
    public const string RangeSql = Select + @"
 WHERE d.KonfiguracjaId IN (@configuration0, @configuration1, @configuration2)
   AND d.DataWprowadzenia >= @threshold
   AND d.DataWprowadzenia >= @from
   AND d.DataWprowadzenia < @to
 ORDER BY d.DataWprowadzenia, d.Id";

    /// <summary>One document by id, whatever its configuration and date: the rule decides (<c>GET /api/documents/{id}</c>).</summary>
    public const string OneSql = Select + @"
 WHERE d.Id = @id";

    /// <summary>The candidates entered in <paramref name="range"/>, as of <paramref name="threshold"/>.</summary>
    public static async Task<List<Candidate>> ReadRangeAsync(string connectionString, ReceiptInvoicingRules.Range range,
        DateTime threshold, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(RangeSql, connection) { CommandTimeout = CommandTimeoutSeconds };
        for (var i = 0; i < ReceiptInvoicingRules.ReceiptConfigurations.Count; i++)
        {
            command.Parameters.Add(new SqlParameter($"@configuration{i}", SqlDbType.UniqueIdentifier)
            {
                Value = ReceiptInvoicingRules.ReceiptConfigurations[i],
            });
        }

        command.Parameters.Add(new SqlParameter("@threshold", SqlDbType.DateTime2) { Value = threshold });
        command.Parameters.Add(new SqlParameter("@from", SqlDbType.DateTime2) { Value = range.From });
        command.Parameters.Add(new SqlParameter("@to", SqlDbType.DateTime2) { Value = range.ToExclusive });
        return await ReadAll(command, cancellationToken);
    }

    /// <summary>The document <paramref name="id"/>; null when there is none.</summary>
    public static async Task<Candidate?> ReadOneAsync(string connectionString, int id, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(OneSql, connection) { CommandTimeout = CommandTimeoutSeconds };
        command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = id });
        return (await ReadAll(command, cancellationToken)).FirstOrDefault();
    }

    private static async Task<List<Candidate>> ReadAll(SqlCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<Candidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new Candidate
            {
                Id = reader.GetInt32(0),
                FullNumber = Text(reader, 1),
                EnteredAt = reader.IsDBNull(2) ? null : reader.GetDateTime(2),
                IssuedAt = reader.IsDBNull(3) ? null : reader.GetDateTime(3),
                TotalGross = reader.IsDBNull(4) ? 0m : reader.GetDecimal(4),
                Currency = Text(reader, 5)?.Trim(),
                IsCanceled = reader.IsDBNull(6) ? null : reader.GetBoolean(6),
                HasUnit = reader.GetBoolean(7),
                BranchSymbol = Text(reader, 8),
                ConfigurationId = reader.IsDBNull(9) ? null : reader.GetGuid(9),
                IssuedToCompany = reader.IsDBNull(10) ? null : reader.GetBoolean(10),
                BuyerIndication = reader.IsDBNull(11) ? null : reader.GetByte(11),
                BuyerIdentifier = Text(reader, 12),
                SelectedNip = Text(reader, 13),
                SelectedNipFormatted = Text(reader, 14),
                SelectedNipEu = Text(reader, 15),
                InvoiceId = reader.IsDBNull(16) ? null : reader.GetInt32(16),
                InvoiceFound = !reader.IsDBNull(17),
                InvoiceFullNumber = Text(reader, 18),
                InvoiceHasUnit = reader.GetBoolean(19),
                InvoiceBranchSymbol = Text(reader, 20),
            });
        }

        return rows;
    }

    private static string? Text(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
