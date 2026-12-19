namespace NexoSferaApi.Models.Dto;

/// <summary>
/// One receipt (PA) of <c>GET /api/documents/receipts-to-invoice</c>. No buyer name or NIP: the list says which receipts
/// need an invoice, the document read says for whom.
/// </summary>
public class ReceiptToInvoiceDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }

    /// <summary>The local day of <c>DataWprowadzenia</c>, yyyy-MM-dd: the day the range filters on.</summary>
    public string? EnteredAt { get; set; }

    /// <summary><c>DataWydaniaWystawienia</c>, else the entry day, yyyy-MM-dd (as <c>issueDate</c> of the document read).</summary>
    public string? IssueDate { get; set; }

    /// <summary><c>Wartosc.BruttoPoRabacie</c> in <see cref="Currency"/>.</summary>
    public decimal TotalGross { get; set; }

    public string? Currency { get; set; }

    /// <summary>The status is an invalidation status (<c>StatusDokumentu.Uniewazniony</c>); null without a status.</summary>
    public bool? IsCanceled { get; set; }

    /// <summary><c>required</c>, or <c>invoiced</c> when the request asked for those too (<c>includeInvoiced=true</c>).</summary>
    public string ReceiptInvoicing { get; set; } = string.Empty;

    /// <summary>The invoice issued "do paragonu"; null when there is none or it is outside the API key's branches.</summary>
    public InvoiceForReceiptDto? InvoiceForReceipt { get; set; }

    /// <summary>The unit the receipt was entered in; null when it has none.</summary>
    public string? BranchSymbol { get; set; }
}

/// <summary>The sales invoice issued "do paragonu" for a receipt.</summary>
public class InvoiceForReceiptDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
}
