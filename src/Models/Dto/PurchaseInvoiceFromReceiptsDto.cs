namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Result of <c>POST /api/documents/purchase-invoice/from-receipts</c>: the purchase invoice (FZ) as filled from the PZ,
/// checked, and saved unless <see cref="ValidateOnly"/>. A refusal carries what was filled up to it.
/// </summary>
public class PurchaseInvoiceFromReceiptsDto
{
    public bool ValidateOnly { get; set; }

    /// <summary>True only when <c>Zapisz()</c> saved the invoice.</summary>
    public bool Saved { get; set; }

    /// <summary>The saved invoice's id; null unless saved.</summary>
    public int? DocumentId { get; set; }

    /// <summary>The saved invoice's number, or the number Nexo would give it now (<see cref="NumberIsPreview"/>).</summary>
    public string? Number { get; set; }

    public bool NumberIsPreview { get; set; }

    public int? SupplierId { get; set; }
    public string? SupplierName { get; set; }
    public string? BranchSymbol { get; set; }
    public string? WarehouseSymbol { get; set; }
    public string? Currency { get; set; }

    /// <summary>The trade transaction on the invoice (<c>TransakcjaHandlowa</c>), e.g. the one for WNT.</summary>
    public string? TradeTransactionSymbol { get; set; }

    public string? TradeTransactionName { get; set; }

    public DateTime? IssueDate { get; set; }
    public DateTime? EntryDate { get; set; }
    public DateTime? SaleDate { get; set; }
    public string? ExternalNumber { get; set; }

    /// <summary>The PZ the invoice realizes, as requested.</summary>
    public List<PurchaseInvoiceReceiptDto> Receipts { get; set; } = new();

    /// <summary>The invoice lines before the save, in order.</summary>
    public List<PurchaseInvoiceLineDto> Lines { get; set; } = new();

    /// <summary>How the lines were matched to the PZ lines before the save: <c>links</c> or <c>product-and-quantity</c>.</summary>
    public string? LinesMatchedBy { get; set; }

    public decimal TotalNet { get; set; }
    public decimal TotalVat { get; set; }
    public decimal TotalGross { get; set; }
    public decimal AmountToPay { get; set; }

    /// <summary>The PZ totals (<c>Wartosc</c>), for comparison with the lines taken from them.</summary>
    public decimal ReceiptsTotalNet { get; set; }

    public decimal ReceiptsTotalGross { get; set; }

    public decimal? ExpectedTotalGross { get; set; }
    public decimal? TotalGrossTolerance { get; set; }

    /// <summary>Nexo's gross total minus <see cref="ExpectedTotalGross"/>.</summary>
    public decimal? TotalGrossDifference { get; set; }

    /// <summary>The payment before the save; after it, read back in SQL as <c>GET /api/documents/{id}</c> shows it.</summary>
    public List<DocumentPaymentDto> Payments { get; set; } = new();

    public DocumentSettlementDto? Settlement { get; set; }

    /// <summary>The documents the saved invoice realizes, read back in SQL.</summary>
    public List<int> RealizedReceiptIds { get; set; } = new();

    /// <summary>The saved invoice as <c>GET /api/documents/{id}</c> returns it.</summary>
    public DocumentDto? Document { get; set; }

    public List<string> Warnings { get; set; } = new();
}

/// <summary>One requested PZ.</summary>
public class PurchaseInvoiceReceiptDto
{
    public int Id { get; set; }
    public string? Number { get; set; }
    public DateTime? IssueDate { get; set; }
    public string? ExternalNumber { get; set; }
    public decimal TotalNet { get; set; }
    public decimal TotalGross { get; set; }
    public int Lines { get; set; }
}

/// <summary>One invoice line before the save.</summary>
public class PurchaseInvoiceLineDto
{
    public int LineNumber { get; set; }
    public int? ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? ProductName { get; set; }
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public decimal PriceNet { get; set; }
    public string? VatRate { get; set; }
    public decimal Net { get; set; }
    public decimal Vat { get; set; }
    public decimal Gross { get; set; }

    /// <summary>True for a line from <c>additionalItems</c>; false for one taken from a PZ.</summary>
    public bool Additional { get; set; }

    /// <summary>The PZ lines it realizes, when Nexo shows them before the save.</summary>
    public List<int> RealizedReceiptLineIds { get; set; } = new();

    public int? ReceiptId { get; set; }
}
