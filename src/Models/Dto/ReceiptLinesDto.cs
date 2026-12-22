namespace NexoSferaApi.Models.Dto;

/// <summary>Result of <c>PUT /api/warehouse-documents/{id}/receipt-lines</c>: the receipt's lines before and after.</summary>
public class ReceiptLinesDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
    public string? Warehouse { get; set; }
    public DateTime? IssueDate { get; set; }
    public DateTime? EntryDate { get; set; }
    public bool ValidateOnly { get; set; }

    /// <summary>Every line as it was, with what was taken from its delivery and its issues.</summary>
    public List<ReceiptLineEditDto> LinesBefore { get; set; } = new();

    /// <summary>
    /// Every line as Nexo holds it after the operations: on its unsaved copy (<c>validateOnly</c>, or a refusal after
    /// Nexo recalculated), or as read back after the save. New lines have no <c>lineId</c> until saved.
    /// </summary>
    public List<ReceiptLineEditDto> LinesAfter { get; set; } = new();

    /// <summary>The <c>expectedLines</c> a save of the receipt as it is now needs: every line, its product, quantity and net price.</summary>
    public List<ReceiptLineSnapshotDto> ExpectedLines { get; set; } = new();

    public decimal TotalNetBefore { get; set; }
    public decimal TotalGrossBefore { get; set; }
    public decimal? TotalNetAfter { get; set; }
    public decimal? TotalGrossAfter { get; set; }

    /// <summary>Documents linked with the receipt that do not block the change (associations, related documents); listed for the record.</summary>
    public List<string> LinkedDocuments { get; set; } = new();

    /// <summary>
    /// When a line the operations name has issues: the <c>POST /api/inventory/cost-correction</c> range those issues need
    /// once they were moved (<c>lot-swap</c>) and the price changed. This endpoint never runs it.
    /// </summary>
    public CostCorrectionHintDto? CostCorrection { get; set; }

    public bool? CanSave { get; set; }

    /// <summary>Nexo's own info and warnings for the change, read from the entities when it can be saved.</summary>
    public List<string> NexoMessages { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    /// <summary>True once <c>Zapisz()</c> succeeded; null when it threw (outcome unknown).</summary>
    public bool? Saved { get; set; }
}

/// <summary>One line of a receipt as the line edit reads it.</summary>
public class ReceiptLineEditDto
{
    /// <summary>Null for a new line before the save.</summary>
    public int? LineId { get; set; }
    public string? ProductSymbol { get; set; }
    public decimal Quantity { get; set; }
    public string? Unit { get; set; }
    public string? Vat { get; set; }
    public decimal PriceNet { get; set; }
    public decimal ValueNet { get; set; }
    public decimal ValueGross { get; set; }

    /// <summary>
    /// <c>change</c>, <c>add</c> or <c>remove</c> when an operation names the line (in <c>linesBefore</c>: the operation on
    /// it; in <c>linesAfter</c>: changed or added); null when it stays as it was.
    /// </summary>
    public string? Operation { get; set; }

    /// <summary>
    /// <c>linesBefore</c> only: what was already taken from the line's delivery (issues and dispositions), in the card's
    /// base unit. A line with anything taken keeps its price and cannot go below it or be removed.
    /// </summary>
    public decimal? Taken { get; set; }

    /// <summary><c>linesBefore</c> only: the issues that took from the line's delivery and their warehouse cost now.</summary>
    public List<ReceiptLineIssueDto>? Issues { get; set; }
}

/// <summary>One line as <c>expectedLines</c> takes it.</summary>
public class ReceiptLineSnapshotDto
{
    public int LineId { get; set; }
    public string? ProductSymbol { get; set; }
    public decimal Quantity { get; set; }
    public decimal PriceNet { get; set; }
}
