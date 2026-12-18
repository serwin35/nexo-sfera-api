using System.Globalization;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Whether a receipt (PA) issued to a buyer with a NIP still needs a sales invoice "do paragonu": Subiekt 63's rule
/// <c>_WymagaFakturowania</c> of the list "Paragony i faktury uproszczone" (<c>FakturyUproszczone.sgd</c>, Sgd.pak of SDK
/// 63.0.0.9652), as a pure function over the raw columns <see cref="ReceiptInvoicingReader"/> reads. It serves
/// <c>GET /api/documents/receipts-to-invoice</c> and the <c>receiptInvoicing</c> field of <c>GET /api/documents/{id}</c>.
/// No SDK 63 type is used: the columns exist with the same types in the databases of nexo 62 and 63.
/// </summary>
/// <remarks>
/// <para>Subiekt's expression, with its join <c>_PodmiotWybrany</c> (<c>LEFT JOIN PodmiotHistorie ON Id =
/// Dokumenty.PodmiotWybranyId</c>), NULL first:</para>
/// <code>
/// CASE WHEN KonfiguracjaId NOT IN (Paragon, Paragon imienny, Paragon fiskalny)
///        OR DataWprowadzenia &lt; '20270101'
///        OR ISNULL(DokumentHandlowy_WystawionyNaFirme, 0) = 0
///        OR NOT ((ISNULL(DokumentHandlowy_SposobWskazaniaKontrahenta, 0) = 2
///                 AND ISNULL(DokumentHandlowy_IdentyfikatorKontrahenta, '') &lt;&gt; '')
///             OR (ISNULL(DokumentHandlowy_SposobWskazaniaKontrahenta, 0) = 1
///                 AND (ISNULL(_PodmiotWybrany.NIP, '') &lt;&gt; '' OR ISNULL(_PodmiotWybrany.NIPSformatowany, '') &lt;&gt; ''
///                      OR ISNULL(_PodmiotWybrany.NIPUE, '') &lt;&gt; ''))) THEN NULL
///      WHEN DokumentDS_DokumentPochodny_Id IS NOT NULL THEN 2
///      ELSE 1 END
/// </code>
/// <para>
/// SQL semantics kept here: the list itself holds only documents whose <c>KonfiguracjaId</c> is in its own list, so a
/// receipt without a configuration never reaches the rule (<see cref="ReceiptInvoicing.NotRequired"/>); an unknown
/// <c>DataWprowadzenia</c> makes <c>&lt; '20270101'</c> unknown, which does not exclude; SQL Server compares strings with
/// trailing spaces ignored, so a value of spaces only counts as empty (<see cref="SqlNonEmpty"/>). A sales invoice issued
/// separately, not "do paragonu", leaves <c>DokumentDS_DokumentPochodny_Id</c> empty and the receipt
/// <see cref="ReceiptInvoicing.Required"/>, as in Subiekt.
/// </para>
/// </remarks>
public static class ReceiptInvoicingRules
{
    /// <summary>
    /// The first day of the rule (<c>'20270101'</c> in Subiekt's SQL): from 1 January 2027 a receipt with the buyer's NIP is
    /// no longer a simplified invoice. A constant, not configuration; tests and the database check pass another one.
    /// </summary>
    public static readonly DateTime Threshold = new(2027, 1, 1);

    /// <summary>Configurations of a receipt in Subiekt's rule: Paragon, Paragon imienny, Paragon fiskalny.</summary>
    public static readonly IReadOnlyList<Guid> ReceiptConfigurations = new[]
    {
        new Guid("15B484F1-F4FD-4514-B736-3148361C8C10"),
        new Guid("C59DD1BC-15FD-4276-B001-31A68C8B3831"),
        new Guid("1F30DF50-81BE-4139-87BA-62A4E4B21B22"),
    };

    /// <summary><c>DokumentHandlowy_SposobWskazaniaKontrahenta</c>: the buyer is a card (its NIP in <c>PodmiotHistorie</c>).</summary>
    public const byte BuyerByCard = 1;

    /// <summary><c>DokumentHandlowy_SposobWskazaniaKontrahenta</c>: the buyer is only a NIP typed on the receipt.</summary>
    public const byte BuyerByNip = 2;

    /// <summary>The widest range <c>receipts-to-invoice</c> takes, in days, both ends included.</summary>
    public const int MaxRangeDays = 366;

    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>The raw columns of one receipt (one SQL row of <see cref="ReceiptInvoicingReader"/>).</summary>
    public sealed record Candidate
    {
        public int Id { get; init; }
        public string? FullNumber { get; init; }

        /// <summary><c>DataWprowadzenia</c>, local time as Nexo stores it.</summary>
        public DateTime? EnteredAt { get; init; }

        /// <summary><c>DataWydaniaWystawienia</c>.</summary>
        public DateTime? IssuedAt { get; init; }

        /// <summary><c>Wartosc_BruttoPoRabacie</c>.</summary>
        public decimal TotalGross { get; init; }

        public string? Currency { get; init; }

        /// <summary><c>StatusyDokumentow.Uniewazniony</c>; null without a status.</summary>
        public bool? IsCanceled { get; init; }

        /// <summary>Whether <c>MiejsceWprowadzeniaId</c> is set, and the unit's symbol.</summary>
        public bool HasUnit { get; init; }

        public string? BranchSymbol { get; init; }

        public Guid? ConfigurationId { get; init; }

        /// <summary><c>DokumentHandlowy_WystawionyNaFirme</c>.</summary>
        public bool? IssuedToCompany { get; init; }

        /// <summary><c>DokumentHandlowy_SposobWskazaniaKontrahenta</c>.</summary>
        public byte? BuyerIndication { get; init; }

        /// <summary><c>DokumentHandlowy_IdentyfikatorKontrahenta</c>.</summary>
        public string? BuyerIdentifier { get; init; }

        /// <summary><c>PodmiotHistorie.NIP</c> of <c>PodmiotWybranyId</c>.</summary>
        public string? SelectedNip { get; init; }

        /// <summary><c>PodmiotHistorie.NIPSformatowany</c> of <c>PodmiotWybranyId</c>.</summary>
        public string? SelectedNipFormatted { get; init; }

        /// <summary><c>PodmiotHistorie.NIPUE</c> of <c>PodmiotWybranyId</c>.</summary>
        public string? SelectedNipEu { get; init; }

        /// <summary><c>DokumentDS_DokumentPochodny_Id</c>: the sales invoice issued "do paragonu".</summary>
        public int? InvoiceId { get; init; }

        /// <summary>Whether the invoice <see cref="InvoiceId"/> points to exists.</summary>
        public bool InvoiceFound { get; init; }

        public string? InvoiceFullNumber { get; init; }
        public bool InvoiceHasUnit { get; init; }
        public string? InvoiceBranchSymbol { get; init; }
    }

    /// <summary>A valid request: the first and last day of <c>DataWprowadzenia</c>, both included.</summary>
    public sealed record Range(DateTime From, DateTime To)
    {
        /// <summary>The first moment after the range, for <c>DataWprowadzenia &lt; @to</c>.</summary>
        public DateTime ToExclusive => To.AddDays(1);
    }

    /// <summary>The status of a receipt under Subiekt's rule (the class remarks), as of <paramref name="threshold"/>.</summary>
    public static ReceiptInvoicing Status(Candidate receipt, DateTime threshold)
    {
        var buyerHasNip = (receipt.BuyerIndication == BuyerByNip && SqlNonEmpty(receipt.BuyerIdentifier))
            || (receipt.BuyerIndication == BuyerByCard
                && (SqlNonEmpty(receipt.SelectedNip) || SqlNonEmpty(receipt.SelectedNipFormatted) || SqlNonEmpty(receipt.SelectedNipEu)));

        var outsideRule = receipt.ConfigurationId is not Guid configuration
            || !ReceiptConfigurations.Contains(configuration)
            || (receipt.EnteredAt is DateTime entered && entered < threshold)
            || receipt.IssuedToCompany != true
            || !buyerHasNip;

        if (outsideRule)
        {
            return ReceiptInvoicing.NotRequired;
        }

        return receipt.InvoiceId != null ? ReceiptInvoicing.Invoiced : ReceiptInvoicing.Required;
    }

    /// <summary><c>ISNULL(value, '') &lt;&gt; ''</c> as SQL Server compares it: trailing spaces do not count.</summary>
    public static bool SqlNonEmpty(string? value) => value != null && value.TrimEnd(' ').Length > 0;

    /// <summary>The JSON value of a status: <c>notRequired</c>, <c>required</c>, <c>invoiced</c>.</summary>
    public static string Name(ReceiptInvoicing status) => status switch
    {
        ReceiptInvoicing.Required => "required",
        ReceiptInvoicing.Invoiced => "invoiced",
        _ => "notRequired",
    };

    /// <summary>
    /// Checks the query of <c>receipts-to-invoice</c>: <paramref name="dateFrom"/> required, both days as yyyy-MM-dd,
    /// <paramref name="dateTo"/> (default <paramref name="today"/>) not before <paramref name="dateFrom"/>, at most
    /// <see cref="MaxRangeDays"/> days. Returns the errors; <paramref name="range"/> is set only without any.
    /// </summary>
    public static List<string> CheckRequest(string? dateFrom, string? dateTo, DateTime today, out Range? range)
    {
        range = null;
        var errors = new List<string>();
        DateTime? from = null;
        DateTime? to = today.Date;

        if (string.IsNullOrWhiteSpace(dateFrom))
        {
            errors.Add($"dateFrom: required ({DateFormat})");
        }
        else
        {
            from = ParseDay(dateFrom);
            if (from == null)
            {
                errors.Add($"dateFrom: expected {DateFormat}");
            }
        }

        if (dateTo != null)
        {
            to = ParseDay(dateTo);
            if (to == null)
            {
                errors.Add($"dateTo: expected {DateFormat}");
            }
        }

        if (from is DateTime first && to is DateTime last)
        {
            if (last < first)
            {
                errors.Add("dateTo: before dateFrom");
            }
            else if ((last - first).Days + 1 > MaxRangeDays)
            {
                errors.Add($"dateFrom..dateTo: at most {MaxRangeDays} days");
            }
        }

        if (errors.Count == 0)
        {
            range = new Range(from!.Value, to!.Value);
        }

        return errors;
    }

    /// <summary>
    /// The rows of <c>receipts-to-invoice</c>: receipts the rule marks <see cref="ReceiptInvoicing.Required"/> (and
    /// <see cref="ReceiptInvoicing.Invoiced"/> with <paramref name="includeInvoiced"/>), only those a key granted
    /// <paramref name="grantedBranches"/> may read (<see cref="DocumentReadScope.Readable"/>, as
    /// <c>GET /api/documents/{id}</c>), by entry time and id.
    /// </summary>
    public static List<ReceiptToInvoiceDto> Rows(IEnumerable<Candidate> receipts, DateTime threshold, bool includeInvoiced,
        IReadOnlyCollection<string> grantedBranches)
    {
        var rows = new List<ReceiptToInvoiceDto>();
        foreach (var receipt in receipts.OrderBy(r => r.EnteredAt).ThenBy(r => r.Id))
        {
            var status = Status(receipt, threshold);
            var listed = status == ReceiptInvoicing.Required || (includeInvoiced && status == ReceiptInvoicing.Invoiced);
            if (!listed || !DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(receipt.HasUnit, receipt.BranchSymbol)))
            {
                continue;
            }

            rows.Add(new ReceiptToInvoiceDto
            {
                Id = receipt.Id,
                FullNumber = receipt.FullNumber,
                EnteredAt = Day(receipt.EnteredAt),
                IssueDate = Day(receipt.IssuedAt ?? receipt.EnteredAt),
                TotalGross = receipt.TotalGross,
                Currency = receipt.Currency,
                IsCanceled = receipt.IsCanceled,
                ReceiptInvoicing = Name(status),
                InvoiceForReceipt = Invoice(receipt, grantedBranches),
                BranchSymbol = OrganizationUnits.Symbol(receipt.BranchSymbol),
            });
        }

        return rows;
    }

    /// <summary>
    /// Whether <c>GET /api/documents/{id}</c> carries <c>receiptInvoicing</c> for a document of this type symbol: a receipt
    /// (PA, also a named one). Every other document has both fields null.
    /// </summary>
    public static bool AppliesTo(string? symbol) => symbol != null && symbol.StartsWith("PA", StringComparison.Ordinal);

    /// <summary>
    /// Fills <c>receiptInvoicing</c> and <c>invoiceForReceipt</c> of a receipt read by <c>GET /api/documents/{id}</c>
    /// (<see cref="AppliesTo"/>), as of <see cref="Threshold"/>. A receipt the read did not find keeps both null.
    /// </summary>
    public static void Fill(DocumentDto dto, Candidate? receipt, IReadOnlyCollection<string> grantedBranches)
    {
        if (receipt == null)
        {
            return;
        }

        dto.ReceiptInvoicing = Name(Status(receipt, Threshold));
        dto.InvoiceForReceipt = Invoice(receipt, grantedBranches);
    }

    /// <summary>
    /// The invoice issued "do paragonu", when it exists and the key may read it; else null (fail closed, as a linked
    /// document of <c>GET /api/documents/{id}</c>). The status stays <c>invoiced</c> either way.
    /// </summary>
    private static InvoiceForReceiptDto? Invoice(Candidate receipt, IReadOnlyCollection<string> grantedBranches)
    {
        if (receipt.InvoiceId is not int invoiceId || !receipt.InvoiceFound
            || !DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(receipt.InvoiceHasUnit, receipt.InvoiceBranchSymbol)))
        {
            return null;
        }

        return new InvoiceForReceiptDto { Id = invoiceId, FullNumber = receipt.InvoiceFullNumber };
    }

    private static DateTime? ParseDay(string value) =>
        DateTime.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;

    private static string? Day(DateTime? value) => value?.ToString(DateFormat, CultureInfo.InvariantCulture);
}

/// <summary>
/// The status of a receipt under Subiekt's rule. The numbers are those of Subiekt 63's
/// <c>InsERT.Moria.Dokumenty.Logistyka.StatusFakturowaniaParagonu</c> (1 Wymaga, 2 Zafakturowano), which the bridge does
/// not reference; <see cref="NotRequired"/> is the rule's NULL.
/// </summary>
public enum ReceiptInvoicing : byte
{
    NotRequired = 0,
    Required = 1,
    Invoiced = 2,
}
