namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Warehouse (Magazyn) DTO
/// </summary>
public class WarehouseDto
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; }
}

/// <summary>
/// Stock level DTO. Always <c>Quantity = Reserved + Available</c>; the rule is <see cref="Helpers.StockFigures"/>.
/// </summary>
public class StockDto
{
    public int ProductId { get; set; }
    public string ProductSymbol { get; set; } = string.Empty;
    public int WarehouseId { get; set; }
    public string WarehouseSymbol { get; set; } = string.Empty;

    /// <summary>Physical stock (<c>IloscDostepna</c>), reserved goods included.</summary>
    public decimal Quantity { get; set; }

    /// <summary>Everything that holds goods back: <see cref="ReservedByQuantity"/> + <see cref="ReservedForDeliveries"/> + <see cref="Allocated"/>.</summary>
    public decimal Reserved { get; set; }

    /// <summary>Free to issue: <see cref="Quantity"/> - <see cref="Reserved"/>. Below zero when Nexo's counters hold back more than there is.</summary>
    public decimal Available { get; set; }

    /// <summary>Quantity reservations (<c>IloscZarezerwowanaIlosciowo</c>).</summary>
    public decimal ReservedByQuantity { get; set; }

    /// <summary>Reservations of particular deliveries (<c>IloscZarezerwowanaDostawowo</c>).</summary>
    public decimal ReservedForDeliveries { get; set; }

    /// <summary>Taken by documents being issued right now (<c>IloscZadysponowana</c>).</summary>
    public decimal Allocated { get; set; }
}
