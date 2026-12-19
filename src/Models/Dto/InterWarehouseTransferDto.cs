namespace NexoSferaApi.Models.Dto;

/// <summary>
/// <c>POST /api/warehouse-documents/mm</c>: a one-step inter-warehouse transfer, the issue (MMW) and the receipt (MMP)
/// saved together. Every figure is read from the database after the save, not echoed from the request.
/// </summary>
public sealed class InterWarehouseTransferDto
{
    /// <summary>The issue from the source warehouse (MMW).</summary>
    public InterWarehouseDocumentDto? Issue { get; set; }

    /// <summary>The receipt into the target warehouse (MMP).</summary>
    public InterWarehouseDocumentDto? Receipt { get; set; }

    /// <summary>Whether Nexo holds the pair as one transfer (<c>DokumentMMP.PrzesuniecieJednokrokowe</c>).</summary>
    public bool OneStep { get; set; }

    public string? WarehouseSymbol { get; set; }
    public string? TargetWarehouseSymbol { get; set; }

    /// <summary>
    /// The MMP's <c>DataWprowadzenia</c>: the date Nexo issues, numbers and books the transfer by. Compare this one with
    /// the requested <c>issueDate</c>.
    /// </summary>
    public DateTime? EntryDate { get; set; }

    /// <summary>The MMP's <c>DataWydaniaWystawienia</c>, set to the same day as <see cref="EntryDate"/>.</summary>
    public DateTime? IssueDate { get; set; }

    public string? Notes { get; set; }

    /// <summary>The lines of the request, as quantity per product symbol (exact symbols, summed).</summary>
    public List<InterWarehouseTransferLineDto> RequestedLines { get; set; } = new();

    /// <summary>
    /// With 500 after the save: how the saved pair differs from the request (lines, warehouses, notes, both dates). Stop
    /// the series and read both documents before anything else.
    /// </summary>
    public List<string> Differences { get; set; } = new();

    /// <summary>Nexo's warnings and info on the receipt when it could save (<c>SdkErrors.Notes</c>).</summary>
    public List<string> NexoMessages { get; set; } = new();
}

/// <summary>One document of the transfer as Nexo holds it after the save.</summary>
public sealed class InterWarehouseDocumentDto
{
    public int Id { get; set; }

    /// <summary>The full number (<c>NumerWewnetrzny.PelnaSygnatura</c>), e.g. "MMW MG/2026/12/1".</summary>
    public string? Number { get; set; }

    public string? Symbol { get; set; }
    public string? WarehouseSymbol { get; set; }

    /// <summary>MMW only: the warehouse the goods go to.</summary>
    public string? TargetWarehouseSymbol { get; set; }

    public string? BranchSymbol { get; set; }

    /// <summary><c>DataWprowadzenia</c>: the date Nexo issues, numbers and books the document by.</summary>
    public DateTime? EntryDate { get; set; }

    /// <summary><c>DataWydaniaWystawienia</c>.</summary>
    public DateTime? IssueDate { get; set; }

    public string? Notes { get; set; }

    /// <summary>The saved lines, as quantity per product symbol (exact symbols, summed over lines).</summary>
    public List<InterWarehouseTransferLineDto> Lines { get; set; } = new();
}

public sealed class InterWarehouseTransferLineDto
{
    public string ProductSymbol { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
}
