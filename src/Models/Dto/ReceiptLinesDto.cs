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

    /// <summary>
    /// The stock of the receipt's lines before the change, read again right before a save: the lots, the receipts into them,
    /// every issue (e.g. a WZ or RW) and reservation taken from them, and the delivery's cost records (<c>cost</c>,
    /// <c>extra-cost</c>). The shape of <c>party</c>'s <c>stockBefore</c>.
    /// </summary>
    public List<ReceiptLineStockDto> StockBefore { get; set; } = new();

    /// <summary>
    /// The same, read back after a save: every issue, reservation and return as before, each changed or new line received and
    /// costed as saved, nothing left of a removed line (else 500, <see cref="NotKept"/>); an issue another document took
    /// meanwhile is in <see cref="Warnings"/>. Empty before a save.
    /// </summary>
    public List<ReceiptLineStockDto> StockAfter { get; set; } = new();

    /// <summary>What Nexo did not keep after the save (with status 500); the same as the response's errors.</summary>
    public List<string> NotKept { get; set; } = new();

    /// <summary>Nexo's own info and warnings for the change, read from the entities when it can be saved.</summary>
    public List<string> NexoMessages { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    /// <summary>
    /// True once <c>Zapisz()</c> succeeded; false when nothing was saved (also after an error before the save); null when
    /// <c>Zapisz()</c> threw (outcome unknown).
    /// </summary>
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

/// <summary>
/// One stock record of a receipt's line: its lot (<c>Partia</c>), a receipt into it (<c>Przychod</c>), an issue or
/// reservation taken from it (<c>Rozchod</c>), or a cost record of its delivery (<c>KosztPrzyjecia</c>,
/// <c>KosztDodatkowy</c>). The fields of <c>DocumentPartyStockDto</c>, plus <see cref="Return"/> and <see cref="Order"/>.
/// </summary>
public class ReceiptLineStockDto
{
    /// <summary><c>lot</c>, <c>receipt</c>, <c>issue</c>, <c>reservation</c>, <c>cost</c> or <c>extra-cost</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The record's id (<c>Partia.Id</c>, <c>Przychod.Id</c>, <c>Rozchod.Id</c>, <c>KosztPrzyjecia.Id</c>, <c>KosztDodatkowy.Id</c>).</summary>
    public int Id { get; set; }

    /// <summary>The PZ line (<c>PozycjaDokumentu.Id</c>) whose delivery it belongs to.</summary>
    public int LineId { get; set; }

    public int? LotId { get; set; }

    /// <summary>The receipt an issue or reservation takes from (<c>Rozchod.PrzychodZrodlowy</c>); a receipt's own id.</summary>
    public int? ReceiptId { get; set; }

    /// <summary>In the card's base unit; for <c>extra-cost</c> 0.</summary>
    public decimal Quantity { get; set; }

    public DateTime? Date { get; set; }
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// The document that issued it (an issue only); null with <see cref="DocumentAccessible"/> false when that document is
    /// in a branch the API key was not granted.
    /// </summary>
    public int? DocumentId { get; set; }

    public string? DocumentNumber { get; set; }

    /// <summary>
    /// An issue's stock cost (<c>Rozchod.KosztMagazynowy</c>), withheld with the issuing document; the value of a
    /// <c>cost</c> or <c>extra-cost</c> record.
    /// </summary>
    public decimal? Cost { get; set; }

    /// <summary>
    /// true: the issuing document is shown; false: it is in a branch the API key was not granted, so its id, number and
    /// the issue's cost are withheld; null: no issuing document.
    /// </summary>
    public bool? DocumentAccessible { get; set; }

    /// <summary>A receipt only: true for a return or a transfer's receipt into the lot, false for the line's own delivery.</summary>
    public bool? Return { get; set; }

    /// <summary>A <c>cost</c> record's <c>Lp</c>: 0 the original cost, the highest the cost now.</summary>
    public int? Order { get; set; }
}
