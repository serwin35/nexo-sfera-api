namespace NexoSferaApi.Models.Dto;

/// <summary>Outcome of <c>POST /api/documents/{id}/cancel</c> and <c>DELETE /api/documents/{id}</c>.</summary>
public class DocumentRemovalDto
{
    public int DocumentId { get; set; }
    public string? Symbol { get; set; }
    public string? Number { get; set; }

    /// <summary><c>cancel</c> or <c>delete</c>.</summary>
    public string Operation { get; set; } = string.Empty;

    /// <summary>true: checked only, nothing saved.</summary>
    public bool ValidateOnly { get; set; }

    /// <summary>true once <c>Zapisz()</c> succeeded: the document is cancelled or deleted.</summary>
    public bool Saved { get; set; }

    /// <summary>The reason the request gave, as logged.</summary>
    public string? Reason { get; set; }

    /// <summary>The gross total after discounts (<c>Wartosc.BruttoPoRabacie</c>) before the change.</summary>
    public decimal? GrossTotal { get; set; }

    /// <summary>The document's status before the change.</summary>
    public DocumentRemovalStatusDto? StatusBefore { get; set; }

    /// <summary>
    /// Cancel: the cancel status; read back after a save, as Nexo held it in memory with <c>validateOnly</c>.
    /// </summary>
    public DocumentRemovalStatusDto? StatusAfter { get; set; }

    /// <summary>Cancel: Nexo's cancel statuses for the document's type, when the request must choose one.</summary>
    public List<DocumentRemovalStatusDto> CancelStatuses { get; set; } = new();

    /// <summary>
    /// <c>Dokument.SkutekMagazynowy</c> before the change: <c>Brak</c>, <c>Rezerwacja</c>, <c>RezerwacjaCzesciowa</c>,
    /// <c>SkutekMagazynowy</c>.
    /// </summary>
    public string? StockEffectBefore { get; set; }

    /// <summary>Cancel: the stock effect Nexo gives the cancelled document (read back after a save).</summary>
    public string? StockEffectAfter { get; set; }

    /// <summary>What happens to the document's number.</summary>
    public string? NumberEffect { get; set; }

    /// <summary>What happens to its stock: deliveries, issues, reservations.</summary>
    public List<string> StockEffects { get; set; } = new();

    /// <summary>The document's settlements (open ones only; a settled one refuses the request).</summary>
    public List<DocumentRemovalSettlementDto> Settlements { get; set; } = new();

    /// <summary>Documents Nexo links to this one; any link refuses the request and is listed here.</summary>
    public List<RelatedDocumentDto> LinkedDocuments { get; set; } = new();

    /// <summary>Nexo's own info and warnings (<c>Bledy</c> when it can be saved).</summary>
    public List<string> NexoMessages { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    /// <summary>What Nexo did not do as planned after the save (with status 500).</summary>
    public List<string> NotKept { get; set; } = new();
}

/// <summary>A document status (<c>StatusDokumentu</c>).</summary>
public class DocumentRemovalStatusDto
{
    public int Id { get; set; }
    public string? Name { get; set; }

    /// <summary><c>StatusDokumentu.Uniewazniony</c>.</summary>
    public bool Cancels { get; set; }
}

/// <summary>A settlement of the document (<c>Rozrachunek</c>).</summary>
public class DocumentRemovalSettlementDto
{
    public int Id { get; set; }
    public decimal Amount { get; set; }
    public decimal Remaining { get; set; }

    /// <summary>After a save: true when the settlement is still there (read back in SQL).</summary>
    public bool? ExistsAfter { get; set; }

    /// <summary>After a save: its remaining amount, when it is still there.</summary>
    public decimal? RemainingAfter { get; set; }
}
