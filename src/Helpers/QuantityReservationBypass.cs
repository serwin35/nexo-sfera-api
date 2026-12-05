using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;

namespace NexoSferaApi.Helpers;

/// <summary>
/// A back-dated issue and today's quantity reservations (rezerwacje ilościowe, e.g. of a ZK).
/// </summary>
/// <remarks>
/// Nexo applies a quantity reservation that holds stock today to the stock of an issue's own, earlier date. RW
/// MG/24/11/000010 (ILUO backfill, dated 20.11.2024) was refused with "Zadysponowano 0 szt." for DMSUMDP02076_0712:
/// the card has 2 reserved by quantity today, and the refusal stayed both with 1 and with 2 free on 20.11.2024
/// (Nexo's own IloscWolna) and when the free piece moved to another delivery.
/// <c>IDokumentRozchodujacy.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa</c> ("pozwala na wyłączenie blokad dyspozycji
/// przez rezerwacje stanów") lifts that block for one document. The bridge lifts it for a document dated before today
/// only. The check runs on the document's own lines and warehouse, in the card's base unit: today's free stock minus
/// what the document issues must still cover today's quantity reservations, else nothing is saved. A line that cannot
/// be read refuses the document too. Today's stock is read before the lines go in: Nexo disposes a line's stock as the
/// line is added, so a read after that already lacks the document's own quantity.
/// </remarks>
public static class QuantityReservationBypass
{
    /// <summary>What the bridge does with the block once the document's lines are in.</summary>
    public enum Outcome
    {
        /// <summary>No product of the document is reserved by quantity today: Nexo's block stays.</summary>
        KeepBlock,

        /// <summary>Reserved products keep their stock today: the block is lifted.</summary>
        Lift,

        /// <summary>The document is not saved.</summary>
        Refuse,
    }

    /// <summary>One line of the document: what it issues in the base unit and the card's stock today.</summary>
    public sealed record LineStock(string Symbol, decimal Quantity, decimal FreeToday, decimal ReservedToday);

    /// <summary>The block is lifted only for a document dated before today.</summary>
    public static bool Applies(DateTime? issueDate, DateTime today) =>
        issueDate.HasValue && issueDate.Value.Date < today.Date;

    /// <summary>
    /// The line's quantity in the card's base unit, in which free stock and reservations are kept; null when Nexo has
    /// not given it for a line in another unit.
    /// </summary>
    public static decimal? BaseQuantity(decimal quantity, decimal quantityInBaseUnit, bool inBaseUnit) =>
        inBaseUnit ? quantity : quantityInBaseUnit > 0 ? quantityInBaseUnit : null;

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

    /// <summary>The outcome for the document's read lines, with the refusals or the products the lift is for.</summary>
    public static (Outcome Outcome, List<string> Details) Decide(IReadOnlyList<LineStock> lines, IReadOnlyList<string> unreadable)
    {
        if (unreadable.Count > 0)
        {
            return (Outcome.Refuse, unreadable.ToList());
        }

        var errors = LineErrors(lines);
        if (errors.Count > 0)
        {
            return (Outcome.Refuse, errors);
        }

        var reserved = lines.Where(l => l.ReservedToday > 0).Select(l => l.Symbol).Distinct().ToList();
        return reserved.Count > 0 ? (Outcome.Lift, reserved) : (Outcome.KeepBlock, reserved);
    }

    /// <summary>Today's free stock and quantity reservations of one product in the document's warehouse.</summary>
    public readonly record struct StockToday(decimal Free, decimal Reserved);

    /// <summary>
    /// Reads today's free stock (<c>IMagazynier.IloscWolna</c>) and quantity reservations
    /// (<c>StanMagazynowy.IloscZarezerwowanaIlosciowo</c>) of the products named by id or symbol in the document's
    /// warehouse, keyed by product id. Call it before the document's lines go in: Nexo disposes a line's stock as the line is added, so
    /// IloscWolna read after that already lacks the document's own quantity and the check would take it off twice.
    /// RW MG/24/12/000036 (dated 23.12.2024): DMSUDKP00032_0117 has 12 free today and 1 reserved, the RW issues 10,
    /// the read after the lines gave 2 and the RW was refused with "leaves -8". No warehouse: nothing is read.
    /// </summary>
    public static Dictionary<int, StockToday> ReadStockToday(
        Uchwyt sfera, Dokument document, IEnumerable<int> productIds, IEnumerable<string> productSymbols)
    {
        var stock = new Dictionary<int, StockToday>();
        var magazyn = document.Magazyn;
        if (magazyn == null)
        {
            return stock;
        }

        var magazynId = magazyn.Id;
        var ids = productIds.Distinct().ToList();
        var symbols = productSymbols.Distinct().ToList();
        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        var asortymenty = sfera.Asortymenty().Dane.Wszystkie()
            .Where(a => ids.Contains(a.Id) || symbols.Contains(a.Symbol))
            .ToList();
        foreach (var asortyment in asortymenty)
        {
            var asortymentId = asortyment.Id;
            var reserved = sfera.Asortymenty().Dane.Wszystkie()
                .Where(a => a.Id == asortymentId)
                .SelectMany(a => a.StanyMagazynowe)
                .Where(s => s.Magazyn_Id == magazynId)
                .Select(s => (decimal?)s.IloscZarezerwowanaIlosciowo)
                .Sum() ?? 0m;
            stock[asortymentId] = new StockToday(StockAtDate.Free(magazynier, null, asortyment, magazyn), reserved);
        }

        return stock;
    }

    /// <summary>
    /// Reads every line of the document as it will be saved: its product, its quantity in the base unit, and the
    /// product's stock today from <paramref name="stockBeforeLines"/> (<see cref="ReadStockToday"/>, read before the
    /// lines went in). Lines that cannot be read, a product without that stock among them, come back as reasons.
    /// </summary>
    public static (List<LineStock> Lines, List<string> Unreadable) Read(
        Dokument document, IReadOnlyDictionary<int, StockToday> stockBeforeLines)
    {
        var lines = new List<LineStock>();
        var unreadable = new List<string>();
        if (document.Magazyn == null)
        {
            unreadable.Add("The document has no warehouse; today's reservations cannot be checked");
            return (lines, unreadable);
        }

        foreach (var pozycja in document.Pozycje)
        {
            var asortyment = pozycja.AsortymentAktualny;
            if (asortyment == null)
            {
                unreadable.Add($"Line {pozycja.LP} has no product");
                continue;
            }

            var lineUnitId = SdkMember.Read<int?>(() => pozycja.JednostkaMiaryAs.Id, null);
            var baseUnitId = SdkMember.Read<int?>(() => asortyment.PodstawowaJednostkaMiaryAsortymentu.Id, null);
            var inBaseUnit = lineUnitId.HasValue && lineUnitId == baseUnitId;
            var quantity = BaseQuantity(pozycja.Ilosc, SdkMember.Read(() => pozycja.IloscWJednostceBazowej, 0m), inBaseUnit);
            if (quantity == null)
            {
                unreadable.Add($"Line {pozycja.LP} ({asortyment.Symbol}): its quantity in the base unit is unknown");
                continue;
            }

            if (!stockBeforeLines.TryGetValue(asortyment.Id, out var today))
            {
                unreadable.Add($"Line {pozycja.LP} ({asortyment.Symbol}): today's stock was not read before the lines went in");
                continue;
            }

            lines.Add(new LineStock(asortyment.Symbol, quantity.Value, today.Free, today.Reserved));
        }

        return (lines, unreadable);
    }

    /// <summary>
    /// Sets the block's lift on the document and reads it back; false when the business object is not an issuing
    /// document or did not take the value.
    /// </summary>
    public static bool SetLifted(object document, bool lifted)
    {
        if (document is not IDokumentRozchodujacy issuing)
        {
            return false;
        }

        issuing.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa = lifted;
        return issuing.WylaczBlokowanieStanowPrzezRezerwacjeIlosciowa == lifted;
    }
}
