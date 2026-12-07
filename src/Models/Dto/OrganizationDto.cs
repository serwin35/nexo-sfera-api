namespace NexoSferaApi.Models.Dto;

/// <summary>
/// An organisational unit of my company (<c>JednostkaOrganizacyjna</c>): the head office (<c>Centrala</c>) or a branch
/// (<c>Oddzial</c>). A document's <c>branchId</c> is one of these ids.
/// </summary>
public class BranchDto
{
    public int Id { get; set; }

    /// <summary>Head office: my company's short name (<c>Podmiot.NazwaSkrocona</c>), else its full name; branch: <c>Oddzial.Nazwa</c>.</summary>
    public string? Name { get; set; }

    /// <summary><c>JednostkaOrganizacyjna.Symbol</c>, as on documents (<c>branchSymbol</c>).</summary>
    public string? Symbol { get; set; }

    /// <summary>
    /// One line: Nexo's own <c>Adres.LiniaCalosc</c>, else built from the address details or lines. Head office: my
    /// company's main address (<c>Podmiot.AdresPodstawowy</c>); branch: <c>Oddzial.Adres</c>. Null without an address.
    /// </summary>
    public string? Address { get; set; }

    /// <summary>
    /// Nexo has no active flag for organisational units. True, except a branch whose entity header carries a deletion
    /// time (<c>Oddzial.Naglowek.Usunieto</c>). The head office is always true.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>True for the head office (<c>Centrala</c>, exactly one), false for a branch.</summary>
    public bool IsHeadOffice { get; set; }

    /// <summary>Branch: the head office's id (<c>Oddzial.Centrala</c>); head office: null.</summary>
    public int? ParentId { get; set; }
}

/// <summary>
/// Cost Center (Centrum Kosztow) DTO
/// </summary>
public class CostCenterDto
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? Symbol { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
}
