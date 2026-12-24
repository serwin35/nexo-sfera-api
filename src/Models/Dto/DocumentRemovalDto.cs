using System.Text.Json.Serialization;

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

    /// <summary>
    /// true once <c>Zapisz()</c> succeeded (also with 500 <c>notKept</c>: saved, but not as Nexo planned); false when
    /// nothing was saved (every 400, 404, 409, <c>validateOnly</c>); absent when <c>Zapisz()</c> threw and the outcome is
    /// unknown (read the document before retrying).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Saved { get; set; } = false;

    /// <summary>The reason the request gave, as written to the audit log.</summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Cancel: the line added to the document's notes (<c>Uwagi</c>) with the reason, read back after a save; with
    /// <c>validateOnly</c> only on Nexo's discarded copy.
    /// </summary>
    public string? CancelNote { get; set; }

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

    /// <summary>The document's settlements; in this version any settlement or payment refuses the request.</summary>
    public List<DocumentRemovalSettlementDto> Settlements { get; set; } = new();

    /// <summary>
    /// A receipt (PZ) in stock: the free quantity of each product its removal takes out; less free than taken out refuses.
    /// </summary>
    public List<DocumentRemovalFreeStockDto> FreeStock { get; set; } = new();

    /// <summary>
    /// Documents Nexo links to this one; any link refuses the request and is listed here, one in a branch the API key was
    /// not granted with its symbol and relation only (<see cref="DocumentPartyLinkDto.Accessible"/>).
    /// </summary>
    public List<DocumentPartyLinkDto> LinkedDocuments { get; set; } = new();

    /// <summary>Nexo's own info and warnings, read from the entities when it can be saved.</summary>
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

/// <summary>The free quantity of one product a removed receipt takes out of one warehouse, base unit.</summary>
public class DocumentRemovalFreeStockDto
{
    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? WarehouseSymbol { get; set; }

    /// <summary>What the removal takes out (the receipt's quantity in the base unit).</summary>
    public decimal TakenOut { get; set; }

    /// <summary><c>IMagazynier.IloscWolna</c> at the end of the receipt's day.</summary>
    public decimal FreeOnDay { get; set; }

    /// <summary><c>IMagazynier.IloscWolna</c> with no date.</summary>
    public decimal FreeAnyDay { get; set; }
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
