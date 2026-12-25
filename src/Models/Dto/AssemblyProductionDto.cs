namespace NexoSferaApi.Models.Dto;

/// <summary>
/// An assembly order (ZPM) with the RW and the PW Nexo made of it, as the database holds them: the answer of
/// <c>GET /api/assembly/by-reference/{key}</c> and the saved part of <c>POST /api/assembly/production</c>.
/// </summary>
public class AssemblyOrderDto
{
    /// <summary>The key as stored, <c>Dokument.NumerReferencyjny</c>.</summary>
    public string? ReferenceKey { get; set; }

    public int? KitId { get; set; }
    public string? KitSymbol { get; set; }

    /// <summary>Number of kits, in the base unit of the kit card.</summary>
    public decimal Quantity { get; set; }

    public string? WarehouseSymbol { get; set; }

    /// <summary>Issue date of the order, <c>yyyy-MM-dd</c>; null while nothing is saved.</summary>
    public string? IssueDate { get; set; }

    /// <summary>
    /// True when the order is invalidated (<c>StatusDokumentu.Uniewazniony</c>): it holds no material, so its key is not a
    /// finished assembly. Null while nothing is saved, or for an order without a status.
    /// </summary>
    public bool? IsCanceled { get; set; }

    /// <summary>
    /// nothingSaved | realized | savedWithDifferences | orderWithoutRwAndPw | orderWithoutRw | orderWithoutPw | savedNotRead
    /// (saved, but reading it back failed: nothing is known of its RW and PW).
    /// </summary>
    public string State { get; set; } = "nothingSaved";

    /// <summary>The assembly order (ZPM); its lines are the components.</summary>
    public AssemblyProductionDocumentDto? Order { get; set; }

    /// <summary>The RW of the components (<c>DokumentZPM.DokumentRozchodujacy</c>).</summary>
    public AssemblyProductionDocumentDto? Issue { get; set; }

    /// <summary>The PW of the kit (<c>DokumentZPM.DokumentPrzychodujacyPW</c>).</summary>
    public AssemblyProductionDocumentDto? Receipt { get; set; }

    /// <summary>What was read from the database and differs from the request or between the order, its RW and its PW.</summary>
    public List<string> Differences { get; set; } = new();
}

/// <summary>Answer of <c>POST /api/assembly/production</c>: what the order holds, and what a save left in Nexo.</summary>
public sealed class AssemblyProductionDto : AssemblyOrderDto
{
    public bool Apply { get; set; }

    /// <summary>
    /// True when the key was already on this order and nothing was created. Read <see cref="AssemblyOrderDto.IsCanceled"/>
    /// before linking it.
    /// </summary>
    public bool Replayed { get; set; }

    /// <summary><c>card</c> or <c>list</c>.</summary>
    public string Composition { get; set; } = string.Empty;

    /// <summary>What <c>Montuj</c> took from the kit card, before a <c>list</c> replaced it.</summary>
    public List<AssemblyProductionLineDto> CardComponents { get; set; } = new();

    /// <summary>The components of the order after <c>Przelicz()</c>, just before the (skipped or real) save.</summary>
    public List<AssemblyProductionLineDto> Components { get; set; } = new();

    /// <summary>Status the new order had from its default configuration.</summary>
    public string? StatusBefore { get; set; }

    /// <summary>Status the order is saved with; it must create the RW and the PW.</summary>
    public string? Status { get; set; }

    /// <summary><c>IObiektBiznesowy.MoznaZapisac</c> just before the (skipped or real) save.</summary>
    public bool? CanSave { get; set; }

    /// <summary>True when the order is in Nexo after the run.</summary>
    public bool Saved { get; set; }

    /// <summary>Components without enough free stock in the warehouse; any of them refuses the order.</summary>
    public List<AssemblyProductionShortageDto> Shortages { get; set; } = new();

    /// <summary>Why nothing was saved.</summary>
    public List<string> Refusals { get; set; } = new();

    /// <summary>Nexo's own warnings and info on the order; they do not stop a save.</summary>
    public List<string> NexoMessages { get; set; } = new();
}

/// <summary>A saved document: the order, its RW or its PW.</summary>
public sealed class AssemblyProductionDocumentDto
{
    public int Id { get; set; }
    public string? Number { get; set; }
    public string? Symbol { get; set; }
    public string? Status { get; set; }

    /// <summary><c>StatusDokumentu.Uniewazniony</c>; null for a document without a status.</summary>
    public bool? IsCanceled { get; set; }

    /// <summary>Sum of the lines' <c>KosztMagazynowy</c>: what left the stock (RW) or came into it (PW).</summary>
    public decimal WarehouseCost { get; set; }

    /// <summary>
    /// Sum of the lines' net value (<c>Wartosc.NettoPoRabacie</c>), which follows the price level of the document: 0 for
    /// cards without an evidence price. The cost is <see cref="WarehouseCost"/>.
    /// </summary>
    public decimal NetValue { get; set; }

    public List<AssemblyProductionLineDto> Lines { get; set; } = new();
}

public sealed class AssemblyProductionLineDto
{
    public int? ProductId { get; set; }
    public string? Symbol { get; set; }
    public string? Unit { get; set; }

    /// <summary>A component of the order only: its quantity for one kit (<c>PozycjaSkladnik.Ilosc</c>).</summary>
    public decimal? QuantityPerKit { get; set; }

    /// <summary>Quantity for the whole document (<c>IloscSumaryczna</c> of a component, else <c>Ilosc</c>).</summary>
    public decimal Quantity { get; set; }

    public decimal WarehouseCost { get; set; }
    public decimal NetValue { get; set; }
}

/// <summary>A component without enough free stock; both quantities in the base unit of its card.</summary>
public sealed class AssemblyProductionShortageDto
{
    public int ProductId { get; set; }
    public string? Symbol { get; set; }
    public string? Unit { get; set; }
    public decimal Needed { get; set; }
    public decimal Free { get; set; }
}

/// <summary>One assembly order (ZPM) of a kit, a row of <c>GET /api/assembly/by-kit/{kitId}</c>.</summary>
public sealed class AssemblyOfKitDto
{
    public int Id { get; set; }
    public string? Number { get; set; }

    /// <summary><c>yyyy-MM-dd</c>.</summary>
    public string? IssueDate { get; set; }

    /// <summary>Number of kits, in the base unit of the kit card.</summary>
    public decimal Quantity { get; set; }

    /// <summary>
    /// <c>Dokument.NumerReferencyjny</c>. Never empty in practice: Nexo gives an order entered in Subiekt a GUID of its own.
    /// </summary>
    public string? ReferenceKey { get; set; }

    /// <summary><c>StatusDokumentu.Uniewazniony</c>; null for an order without a status.</summary>
    public bool? IsCanceled { get; set; }

    public int? IssueId { get; set; }
    public int? ReceiptId { get; set; }
}

/// <summary>
/// Answer of <c>GET /api/assembly/documents</c>: whether the order, its RW and its PW are still in Nexo. A document that was
/// not asked for is null.
/// </summary>
public sealed class AssemblyDocumentsDto
{
    public AssemblyDocumentStateDto? Order { get; set; }
    public AssemblyDocumentStateDto? Issue { get; set; }
    public AssemblyDocumentStateDto? Receipt { get; set; }
}

public sealed class AssemblyDocumentStateDto
{
    public int Id { get; set; }

    /// <summary>False only after a search that worked: Nexo holds no document with this id.</summary>
    public bool Exists { get; set; }

    public string? Number { get; set; }

    /// <summary><c>StatusDokumentu.Uniewazniony</c>; null for a missing document or one without a status.</summary>
    public bool? IsCanceled { get; set; }
}
