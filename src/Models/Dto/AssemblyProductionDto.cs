namespace NexoSferaApi.Models.Dto;

/// <summary>Answer of <c>POST /api/assembly/production</c>: what the order holds, and what a save left in Nexo.</summary>
public sealed class AssemblyProductionDto
{
    public bool Apply { get; set; }
    public int KitId { get; set; }
    public string? KitSymbol { get; set; }
    public decimal Quantity { get; set; }
    public string? WarehouseSymbol { get; set; }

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

    /// <summary>
    /// nothingSaved | realized | savedWithDifferences | orderWithoutRwAndPw | orderWithoutRw | orderWithoutPw.
    /// </summary>
    public string State { get; set; } = "nothingSaved";

    /// <summary>The assembly order (ZPM) as the database holds it; its lines are the components.</summary>
    public AssemblyProductionDocumentDto? Order { get; set; }

    /// <summary>The RW of the components (<c>DokumentZPM.DokumentRozchodujacy</c>).</summary>
    public AssemblyProductionDocumentDto? Issue { get; set; }

    /// <summary>The PW of the kit (<c>DokumentZPM.DokumentPrzychodujacyPW</c>).</summary>
    public AssemblyProductionDocumentDto? Receipt { get; set; }

    /// <summary>After a save: what was read back and differs from the request or from the order.</summary>
    public List<string> Differences { get; set; } = new();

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

    /// <summary>Sum of the lines' <c>KosztMagazynowy</c>: what left the stock (RW) or came into it (PW).</summary>
    public decimal WarehouseCost { get; set; }

    /// <summary>Sum of the lines' net value (<c>Wartosc.NettoPoRabacie</c>), which follows the price level of the document.</summary>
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

    public decimal? WarehouseCost { get; set; }
    public decimal? NetValue { get; set; }
}
