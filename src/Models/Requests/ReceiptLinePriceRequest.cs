using System.ComponentModel.DataAnnotations;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/warehouse-documents/{id}/line-price</c>: a new net price, or a new net value, for one line of a
/// saved internal receipt (PW). The <c>expected…</c> fields state the line as it is now; anything else there refuses the
/// request, so a stale line id or a line someone changed in between is never touched.
/// </summary>
public class ReceiptLinePriceRequest
{
    /// <summary>Id of the PW line (<c>PozycjaDokumentu.Id</c>).</summary>
    public int LineId { get; set; }

    /// <summary>The product the line holds now.</summary>
    [MaxLength(100)]
    public string ExpectedProductSymbol { get; set; } = "";

    /// <summary>The line's quantity now.</summary>
    public decimal? ExpectedQuantity { get; set; }

    /// <summary>The line's net unit price now (<c>Cena.NettoPrzedRabatem</c>).</summary>
    public decimal? ExpectedPriceNet { get; set; }

    /// <summary>
    /// The new net unit price (<c>Cena.NettoPrzedRabatem</c>). Nexo rounds it to the document's price precision and
    /// computes the value from it. Exactly one of <see cref="PriceNet"/> and <see cref="ValueNet"/>.
    /// </summary>
    public decimal? PriceNet { get; set; }

    /// <summary>
    /// The new net value of the line (<c>Wartosc.NettoPoRabacie</c>). Nexo keeps the value (rounded to the currency's
    /// precision) and derives the price from it (value / quantity, rounded to the price precision), as when the value is
    /// typed in Subiekt. Exactly one of <see cref="PriceNet"/> and <see cref="ValueNet"/>.
    /// </summary>
    public decimal? ValueNet { get; set; }

    /// <summary>False (default): a dry run, the change is discarded.</summary>
    public bool Apply { get; set; }
}
