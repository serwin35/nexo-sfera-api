using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// A back-dated issue and today's quantity reservations (rezerwacje ilościowe, e.g. of a ZK).
/// </summary>
/// <remarks>
/// Nexo applies a quantity reservation that holds stock today to the stock of an issue's own, earlier date. RW
/// MG/24/11/000010 (ILUO backfill, dated 20.11.2024) was refused with "Zadysponowano 0 szt." for DMSUMDP02076_0712:
/// Nexo's own IloscWolna gave 1 free on 20.11.2024, and the card has 2 reserved by quantity today. The refusal
/// stayed when the free piece moved to another delivery, so the delivery was not the cause.
/// <c>IDokumentRozchodujacy.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa</c> ("pozwala na wyłączenie blokad dyspozycji
/// przez rezerwacje stanów") lifts that block for one document. The bridge lifts it for a document dated before
/// today only, and only when today's free stock still covers today's quantity reservations once the document has
/// issued its lines; otherwise the reservation would lose its stock and nothing is saved.
/// </remarks>
public static class QuantityReservationBypass
{
    /// <summary>One product of the document: what it issues and the card's stock today.</summary>
    public sealed record LineStock(string Symbol, decimal Quantity, decimal FreeToday, decimal ReservedToday);

    /// <summary>The block is lifted only for a document dated before today.</summary>
    public static bool Applies(DateTime? issueDate, DateTime today) =>
        issueDate.HasValue && issueDate.Value.Date < today.Date;

    /// <summary>
    /// Products whose quantity reservations of today would no longer be covered by today's free stock after the
    /// issue. Lines of one product are added up.
    /// </summary>
    public static List<string> LineErrors(IEnumerable<LineStock> lines) =>
        lines
            .GroupBy(l => l.Symbol)
            .Select(g => new LineStock(g.Key, g.Sum(l => l.Quantity), g.First().FreeToday, g.First().ReservedToday))
            .Where(l => l.ReservedToday > 0 && l.FreeToday - l.Quantity < l.ReservedToday)
            .Select(l => $"{l.Symbol}: issuing {l.Quantity} leaves {l.FreeToday - l.Quantity} free today for "
                + $"{l.ReservedToday} reserved by quantity today; the reservation would lose its stock")
            .ToList();

    /// <summary>
    /// Reads today's free stock (<c>IMagazynier.IloscWolna</c>) and quantity reservations
    /// (<c>StanMagazynowy.IloscZarezerwowanaIlosciowo</c>) of every requested product in the warehouse.
    /// A product or warehouse that cannot be found is left out: the document's own checks refuse it.
    /// </summary>
    public static List<LineStock> Read(Uchwyt sfera, string warehouseSymbol, IEnumerable<CreateWarehouseDocumentItemRequest> items)
    {
        var lines = new List<LineStock>();
        var magazyn = sfera.Magazyny().Dane.Wszystkie().FirstOrDefault(m => m.Symbol == warehouseSymbol);
        if (magazyn == null)
        {
            return lines;
        }

        var magazynId = magazyn.Id;
        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        foreach (var item in items)
        {
            var asortyment = Find(sfera, item);
            if (asortyment == null)
            {
                continue;
            }

            var asortymentId = asortyment.Id;
            var reserved = sfera.Asortymenty().Dane.Wszystkie()
                .Where(a => a.Id == asortymentId)
                .SelectMany(a => a.StanyMagazynowe)
                .Where(s => s.Magazyn_Id == magazynId)
                .Select(s => (decimal?)s.IloscZarezerwowanaIlosciowo)
                .Sum() ?? 0m;
            lines.Add(new LineStock(asortyment.Symbol, item.Quantity, StockAtDate.Free(magazynier, null, asortyment, magazyn), reserved));
        }

        return lines;
    }

    /// <summary>Lifts the block on the document; false when the business object is not an issuing document.</summary>
    public static bool Lift(object document)
    {
        if (document is not IDokumentRozchodujacy issuing)
        {
            return false;
        }

        issuing.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa = true;
        return true;
    }

    private static Asortyment? Find(Uchwyt sfera, CreateWarehouseDocumentItemRequest item)
    {
        var all = sfera.Asortymenty().Dane.Wszystkie();
        if (item.ProductId is > 0)
        {
            var id = item.ProductId.Value;
            return all.FirstOrDefault(a => a.Id == id);
        }

        if (!string.IsNullOrWhiteSpace(item.ProductSymbol))
        {
            var symbol = item.ProductSymbol;
            return all.FirstOrDefault(a => a.Symbol == symbol);
        }

        return null;
    }
}
