namespace NexoSferaApi.Models.Dto;

/// <summary>Outcome of <c>PUT /api/documents/{id}/party</c>.</summary>
public class DocumentPartyDto
{
    public int DocumentId { get; set; }
    public string? Symbol { get; set; }
    public string? Number { get; set; }

    /// <summary>The requested role (<c>buyer</c>, <c>recipient</c>, <c>payer</c>, <c>seller</c>, <c>supplier</c>).</summary>
    public string? Role { get; set; }

    /// <summary>The card the role moves to.</summary>
    public int? ContractorId { get; set; }

    /// <summary>The card the role named before the change, as Nexo reads it.</summary>
    public int? PreviousContractorId { get; set; }

    /// <summary>
    /// The rule the change follows: <c>same-taxpayer</c> (two cards with the same NIP) or
    /// <c>supplier-from-own-company</c> (the supplier of a PZ moves from the own company's card, a placeholder, to the real
    /// supplier). Null when the request was refused before the cards were compared, and on a replay.
    /// </summary>
    public string? ChangeKind { get; set; }

    /// <summary>true: checked only, nothing saved.</summary>
    public bool ValidateOnly { get; set; }

    /// <summary>false when the role already named <see cref="ContractorId"/>: nothing was changed.</summary>
    public bool Changed { get; set; }

    /// <summary>
    /// true once <c>Zapisz()</c> succeeded (also with 500 <c>notKept</c>); false when nothing was saved (every 400, 404,
    /// 409, <c>validateOnly</c>, a replay); absent when <c>Zapisz()</c> threw and the outcome is unknown.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? Saved { get; set; } = false;

    /// <summary>Every party role of the document before the change.</summary>
    public List<DocumentPartyRoleDto> Before { get; set; } = new();

    /// <summary>
    /// Every party role after the change: read back in SQL after a save; with <c>validateOnly</c> (or a refusal after the
    /// change) as Nexo held them in memory before they were discarded.
    /// </summary>
    public List<DocumentPartyRoleDto> After { get; set; } = new();

    /// <summary>
    /// The party data printed on the document (<c>Dokument.PodmiotWybrany</c>, a <c>PodmiotHistoria</c> of the main
    /// contractor's card) before the change.
    /// </summary>
    public DocumentPartyHistoryDto? MainPartyBefore { get; set; }

    /// <summary>The same after the change: read back after a save.</summary>
    public DocumentPartyHistoryDto? MainPartyAfter { get; set; }

    /// <summary>
    /// Roles that were not requested but moved from the previous card to the new one with it, as Nexo does (e.g. the
    /// payer of an FS follows its buyer).
    /// </summary>
    public List<string> FollowedRoles { get; set; } = new();

    /// <summary>The document's settlements and the contractor each names, before and after.</summary>
    public List<DocumentPartySettlementDto> Settlements { get; set; } = new();

    /// <summary>
    /// Fields of the document that still name the previous card after the change. Move them too before the previous card
    /// is deleted.
    /// </summary>
    public List<string> RemainingReferences { get; set; } = new();

    /// <summary>
    /// Documents Nexo links to this one; a linked document refuses the change and is listed here, without its id and number
    /// when it is in a branch the API key was not granted.
    /// </summary>
    public List<DocumentPartyLinkDto> LinkedDocuments { get; set; } = new();

    /// <summary>
    /// A PZ's stock before the change: the lots of its lines, the receipts into them, and every issue (e.g. a WZ) or
    /// reservation taken from them; read again right before a save. Empty for other documents, and on a replay
    /// (<see cref="Changed"/> false), which cannot know the stock before the change.
    /// </summary>
    public List<DocumentPartyStockDto> StockBefore { get; set; } = new();

    /// <summary>
    /// The same, read back after a save. Every record of <see cref="StockBefore"/> must be in it unchanged (else 500,
    /// <see cref="NotKept"/>); an issue or reservation another document took meanwhile is in <see cref="Warnings"/>. On a
    /// replay the stock as it is now, compared with nothing (<see cref="Warnings"/> says so). Empty before a save.
    /// </summary>
    public List<DocumentPartyStockDto> StockAfter { get; set; } = new();

    /// <summary>Nexo's own info and warnings for the change, read from the entities when it can be saved.</summary>
    public List<string> NexoMessages { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    /// <summary>What Nexo did not keep after the save (with status 500).</summary>
    public List<string> NotKept { get; set; } = new();
}

/// <summary>
/// A document linked to the changed, cancelled or deleted one. Outside the API key's branches (<see cref="Accessible"/> false) only its symbol
/// and relation are given, as in <c>GET {id}/line-links</c>.
/// </summary>
public class DocumentPartyLinkDto
{
    /// <summary>Null when <see cref="Accessible"/> is false.</summary>
    public int? Id { get; set; }

    /// <summary>Null when <see cref="Accessible"/> is false.</summary>
    public string? Number { get; set; }

    public string? Symbol { get; set; }
    public string? RelationType { get; set; }

    /// <summary>False: the document is in a branch this API key was not granted; its id and number are withheld.</summary>
    public bool Accessible { get; set; } = true;
}

/// <summary>One party role of a document.</summary>
public class DocumentPartyRoleDto
{
    public string Role { get; set; } = string.Empty;
    public int? ContractorId { get; set; }
    public string? Symbol { get; set; }
    public string? Name { get; set; }
    public string? Nip { get; set; }

    /// <summary>
    /// The <c>Dokument</c> field the role is read from, e.g. <c>Odbiorca</c>, or <c>Podmiot</c> when the document has no
    /// recipient of its own; null when the role is empty.
    /// </summary>
    public string? Source { get; set; }
}

/// <summary>
/// The contractor data the document prints (<c>PodmiotWybrany</c>, a <c>PodmiotHistoria</c>) and its address
/// (<c>AdresKontrahenta.LiniaCalosc</c>).
/// </summary>
public class DocumentPartyHistoryDto
{
    public int? HistoryId { get; set; }
    public int? ContractorId { get; set; }
    public string? Name { get; set; }
    public string? Nip { get; set; }
    public string? Address { get; set; }
}

/// <summary>
/// One stock record of a PZ's line: its lot (<c>Partia</c>), a receipt into it (<c>Przychod</c>), or an issue or
/// reservation taken from it (<c>Rozchod</c>).
/// </summary>
public class DocumentPartyStockDto
{
    /// <summary><c>lot</c>, <c>receipt</c>, <c>issue</c> or <c>reservation</c>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The record's id (<c>Partia.Id</c>, <c>Przychod.Id</c>, <c>Rozchod.Id</c>).</summary>
    public int Id { get; set; }

    /// <summary>The PZ line (<c>PozycjaDokumentu.Id</c>) whose lot it belongs to.</summary>
    public int LineId { get; set; }

    public int? LotId { get; set; }

    /// <summary>The receipt an issue or reservation takes from (<c>Rozchod.PrzychodZrodlowy</c>).</summary>
    public int? ReceiptId { get; set; }

    public decimal Quantity { get; set; }
    public DateTime? Date { get; set; }
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// The document that issued it (an issue only); null with <see cref="DocumentAccessible"/> false when that document is
    /// in a branch the API key was not granted.
    /// </summary>
    public int? DocumentId { get; set; }

    public string? DocumentNumber { get; set; }

    /// <summary>The issue's stock cost (<c>Rozchod.KosztMagazynowy</c>); withheld with the issuing document.</summary>
    public decimal? Cost { get; set; }

    /// <summary>
    /// true: the issuing document is shown; false: it is in a branch the API key was not granted, so its id, number and
    /// the issue's cost are withheld; null: no issuing document (a lot, a receipt, a reservation).
    /// </summary>
    public bool? DocumentAccessible { get; set; }
}

/// <summary>A settlement (<c>Rozrachunek</c>) of the document, its contractor and its repayment bank account.</summary>
public class DocumentPartySettlementDto
{
    public int Id { get; set; }
    public int? ContractorIdBefore { get; set; }

    /// <summary>Read back after a save; null before it.</summary>
    public int? ContractorIdAfter { get; set; }

    /// <summary><c>Rozrachunek.RachunekBankowySplaty</c> before the change.</summary>
    public int? RepaymentAccountIdBefore { get; set; }

    /// <summary>Read back after a save; null before it.</summary>
    public int? RepaymentAccountIdAfter { get; set; }
}
