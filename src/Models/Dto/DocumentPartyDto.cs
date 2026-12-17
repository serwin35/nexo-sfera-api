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

    /// <summary>Documents Nexo links to this one; a linked document refuses the change and is listed here.</summary>
    public List<RelatedDocumentDto> LinkedDocuments { get; set; } = new();

    /// <summary>Nexo's own info and warnings for the change, read from the entities when it can be saved.</summary>
    public List<string> NexoMessages { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    /// <summary>What Nexo did not keep after the save (with status 500).</summary>
    public List<string> NotKept { get; set; } = new();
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
