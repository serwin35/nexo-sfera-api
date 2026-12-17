using System.Globalization;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Rules of <c>POST /api/documents/{id}/reservations</c> and <c>GET /api/inventory/reservations</c>, without the SDK.
/// </summary>
/// <remarks>
/// <para>
/// A document line holds up to two reservations (<c>Rezerwacje</c>): <c>PozycjeDokumentu.Rezerwacja_Id</c>, a delivery
/// (<c>Ilosciowa = 0</c>) or stock (<c>Ilosciowa = 1</c>) reservation, and <c>RezerwacjaDopelniajaca_Id</c>, the quantity
/// part a document with a partial reservation status keeps for what its deliveries do not cover.
/// </para>
/// <para>
/// IL of SDK 63.0.0.9652 (<c>InsERT.Moria.Logistyka</c>): <c>ZwolnijRezerwacje(pozycja)</c> drops both in memory
/// (<c>KoordynatorDokumentowoMagazynowy.ZwolnijRezerwacje(pozycja, true)</c> always ends with
/// <c>WycofajRezerwacjeDopelniajaca</c>), but <c>Zapisz()</c> disposes every changed line again by the order's reservation
/// type (<c>AplikujSkutkiMagazynowe_PozycjaDokumentu</c> → <c>PrzeliczIlosciEgzekutoraRozchodowe</c> →
/// <c>ZadysponujPozycje</c>). On "Częściowa rezerwacja dostaw" that creates a new supplementary reservation, so
/// ZK 2026/07/3 was saved on 17.12.2026 with its counters unchanged. Only the reservation type of the order drops every
/// reservation for good: a status sets <c>DokumentZK.TypRezerwacji</c> (<c>StatusDokumentuOfDokumentZKSet</c>), whose
/// handler (<c>TypRezerwacjiOfDokumentZKChanged</c> → <c>ZmienTypRezerwacji</c> → <c>ZmianaTypuRezerwacji(pozycja, null)</c>)
/// removes the supplementary and the main reservation of every line. That is "Bez rezerwacji" in Subiekt.
/// </para>
/// </remarks>
public static class ReservationRules
{
    public const string Release = "release";
    public const string Restore = "restore";

    /// <summary><c>InsERT.Moria.Dokumenty.Logistyka.TypRezerwacji</c>: stock reservation.</summary>
    public const byte StockReservationType = 1;

    /// <summary><c>InsERT.Moria.Dokumenty.Logistyka.TypRezerwacji</c>: delivery reservation.</summary>
    public const byte DeliveryReservationType = 2;

    /// <summary>How the change is made.</summary>
    public enum Method
    {
        /// <summary>Per line: <c>ZwolnijRezerwacje</c> or <c>ZwiekszRezerwacjeDoMaksimum</c>.</summary>
        Lines,

        /// <summary>The order's status: Nexo changes its reservation type and every line with it.</summary>
        Status,
    }

    /// <summary>A document status as the rules need it (<c>StatusDokumentu</c>).</summary>
    /// <param name="Id"><c>StatusDokumentu.Id</c>.</param>
    /// <param name="Name"><c>Nazwa</c>.</param>
    /// <param name="DocumentTypes"><c>TypyDokumentow</c>: flags of the document types the status is for.</param>
    /// <param name="Cancels"><c>Uniewazniony</c>.</param>
    /// <param name="Closes"><c>Zamkniety</c>.</param>
    /// <param name="ReservationType"><c>TypRezerwacji</c>: null reserves nothing.</param>
    /// <param name="IssueEffect"><c>SkutekMagazynowyWydania</c>: 0 none, 1 reservation, 2 partial reservation, 3 issue.</param>
    public sealed record Status(int Id, string? Name, int DocumentTypes, bool Cancels, bool? Closes, byte? ReservationType, byte? IssueEffect);

    /// <summary>The status chosen, every candidate, or why none.</summary>
    public sealed record StatusChoice(Status? Chosen, IReadOnlyList<Status> Candidates, string? Error);

    /// <summary>Open quantities one document line holds, in the stock unit (<c>Ilosc - IloscZrealizowana</c>).</summary>
    public sealed record LineHold(int LineId, int Lp, string? Symbol, decimal Delivery, decimal Stock, decimal Supplementary)
    {
        public decimal Total => Delivery + Stock + Supplementary;
    }

    /// <summary>The open part of a reservation: <c>Ilosc - IloscZrealizowana</c>, never below 0; 0 without one.</summary>
    public static decimal OpenQuantity(decimal? quantity, decimal? realized) =>
        quantity == null ? 0m : Math.Max(0m, quantity.Value - (realized ?? 0m));

    /// <summary>A status of a customer order that reserves nothing and has no stock effect.</summary>
    public static bool ReservesNothing(Status status) => status.ReservationType == null && (status.IssueEffect ?? 0) == 0;

    public static string ReservationTypeName(byte? type) => type switch
    {
        null => "none",
        StockReservationType => "stock (TypRezerwacji.Ilosciowa)",
        DeliveryReservationType => "delivery (TypRezerwacji.Dostawowa)",
        _ => $"TypRezerwacji {type}",
    };

    /// <summary>
    /// How a release is made. A customer order with a reservation type is released by its status, whole: per line Nexo
    /// reserves the line again at the save. Any other document (or an order whose status reserves nothing, with lines
    /// still held) is released line by line.
    /// </summary>
    public static (Method? Method, string? Refusal) ReleaseMethod(
        string name, bool isCustomerOrder, byte? orderReservationType, bool linesChosen, bool statusNamed)
    {
        if (!isCustomerOrder || orderReservationType == null)
        {
            return statusNamed
                ? (null, $"statusId: {name} is released line by line (it is {(isCustomerOrder ? "a customer order whose status reserves nothing" : "not a customer order")}); send no statusId.")
                : (Method.Lines, null);
        }

        if (linesChosen)
        {
            return (null,
                $"{name} reserves ({ReservationTypeName(orderReservationType)}); Nexo reserves a released line again when the " +
                "order is saved (with a partial reservation status as a supplementary quantity reservation), so a release " +
                "of chosen lines would not hold. Release the whole order: send no symbols, it gets a status without reservation.");
        }

        return (Method.Status, null);
    }

    /// <summary>
    /// How a restore is made. A customer order whose status reserves nothing (e.g. after a release) gets a reserving
    /// status back (<paramref name="statusNamed"/>, whole order); any other document reserves its lines up to their quantity.
    /// </summary>
    public static (Method? Method, string? Refusal) RestoreMethod(
        string name, bool isCustomerOrder, byte? orderReservationType, bool linesChosen, bool statusNamed)
    {
        if (!isCustomerOrder)
        {
            return statusNamed
                ? (null, $"statusId: only a customer order (ZK) is restored by its status; {name} is not one.")
                : (Method.Lines, null);
        }

        if (orderReservationType != null)
        {
            return statusNamed
                ? (null, $"statusId: {name} already reserves ({ReservationTypeName(orderReservationType)}); its lines are " +
                         "restored without a status change, send no statusId.")
                : (Method.Lines, null);
        }

        if (!statusNamed)
        {
            return (null,
                $"{name} has a status without reservation, so Nexo reserves none of its lines; restore it with statusId of a " +
                "reserving customer order status (the statusBefore of its release).");
        }

        return linesChosen
            ? (null, $"statusId sets the status of the whole order {name}; send no symbols.")
            : (Method.Status, null);
    }

    /// <summary>
    /// The status for a release (<paramref name="reserving"/> false: reserves nothing, no stock effect) or a restore
    /// (<paramref name="reserving"/> true: has a reservation type) of a document of <paramref name="documentType"/>
    /// (<c>Konfiguracja.TypDokumentu</c>). Never a cancel or closing status. The one candidate, or the one the request
    /// names among them.
    /// </summary>
    public static StatusChoice ChooseStatus(string name, int? documentType, IEnumerable<Status> statuses, int? requested, bool reserving)
    {
        var what = reserving ? "reserving status" : "status without reservation";
        var whatPlural = reserving ? "reserving statuses" : "statuses without reservation";
        if (documentType is not > 0)
        {
            return new StatusChoice(null, Array.Empty<Status>(),
                $"{name}: its document type (Konfiguracja.TypDokumentu) could not be read, so its {what} cannot be chosen; " +
                "nothing was changed.");
        }

        var candidates = statuses
            .Where(s => (s.DocumentTypes & documentType.Value) != 0 && !s.Cancels && s.Closes != true)
            .Where(s => reserving ? s.ReservationType != null : ReservesNothing(s))
            .OrderBy(s => s.Id)
            .ToList();
        if (candidates.Count == 0)
        {
            return new StatusChoice(null, candidates,
                $"{name}: Nexo has no {what} for its type ({documentType}) that neither cancels nor closes it; nothing was changed.");
        }

        if (requested is int id)
        {
            var match = candidates.FirstOrDefault(s => s.Id == id);
            return match != null
                ? new StatusChoice(match, candidates, null)
                : new StatusChoice(null, candidates, $"statusId {id}: not a {what} of {name}'s type; use one of {List(candidates)}.");
        }

        return candidates.Count == 1
            ? new StatusChoice(candidates[0], candidates, null)
            : new StatusChoice(null, candidates,
                $"statusId: Nexo has {candidates.Count} {whatPlural} for {name}'s type ({List(candidates)}); name one.");
    }

    /// <summary>
    /// A release line by line of a document that still reserves (<c>SkutekMagazynowy</c> 1 reservation or 2 partial
    /// reservation): a chosen line with a supplementary reservation gets one back at the save, so it is refused before
    /// anything is saved. Null: nothing comes back.
    /// </summary>
    public static string? SupplementaryComesBack(string name, byte? stockEffect, IEnumerable<LineHold> lines, IReadOnlySet<string> chosenSymbols)
    {
        if (stockEffect is not (1 or 2))
        {
            return null;
        }

        var held = lines
            .Where(l => l.Supplementary > 0m && (chosenSymbols.Count == 0 || (l.Symbol != null && chosenSymbols.Contains(l.Symbol))))
            .OrderBy(l => l.Lp)
            .Select(l => $"LP {l.Lp} {l.Symbol} ({Describe(l)})")
            .ToList();
        return held.Count == 0
            ? null
            : $"{name} still reserves (stock effect {stockEffect}); Nexo gives a released line its supplementary reservation " +
              $"back when the document is saved: {string.Join("; ", held)}. Give it a status without reservation in Subiekt.";
    }

    /// <summary>
    /// After a release was saved: every released line that still holds a reservation, read back from the database.
    /// Nothing listed means the release held.
    /// </summary>
    public static List<string> NotReleased(IEnumerable<LineHold> after, IReadOnlyCollection<int> releasedLineIds) =>
        after
            .Where(l => releasedLineIds.Contains(l.LineId) && l.Total > 0m)
            .OrderBy(l => l.Lp)
            .Select(l => $"LP {l.Lp} {l.Symbol}: still holds {Describe(l)} after the save.")
            .ToList();

    /// <summary>What a line holds, e.g. "delivery 2, supplementary 4".</summary>
    public static string Describe(LineHold line)
    {
        var parts = new List<string>();
        if (line.Delivery > 0m) parts.Add($"delivery {Q(line.Delivery)}");
        if (line.Stock > 0m) parts.Add($"stock {Q(line.Stock)}");
        if (line.Supplementary > 0m) parts.Add($"supplementary {Q(line.Supplementary)}");
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    /// <summary>Reserved quantity counters of one product, summed over its warehouses (<c>StanyMagazynowe</c>).</summary>
    public sealed record ProductCounters(int ProductId, string? Symbol, decimal ReservedByQuantity, decimal ReservedByDelivery)
    {
        public decimal Total => ReservedByQuantity + ReservedByDelivery;
    }

    /// <summary>
    /// The listing's checksum: per product, the open quantity of the reservations listed must equal
    /// <c>IloscZarezerwowanaIlosciowo + IloscZarezerwowanaDostawowo</c> summed over its warehouses. Every product with a
    /// difference (only <paramref name="productId"/> when given), so a short listing is never answered as complete.
    /// </summary>
    public static List<string> ChecksumErrors(
        IReadOnlyDictionary<int, decimal> listedByProduct,
        IReadOnlyDictionary<int, ProductCounters> countersByProduct,
        IReadOnlyDictionary<int, string?> symbols,
        int? productId)
    {
        var products = listedByProduct.Keys.Union(countersByProduct.Keys)
            .Where(id => productId == null || id == productId)
            .OrderBy(id => id);
        var errors = new List<string>();
        foreach (var id in products)
        {
            var listed = listedByProduct.TryGetValue(id, out var l) ? l : 0m;
            var counters = countersByProduct.TryGetValue(id, out var c) ? c : null;
            var total = counters?.Total ?? 0m;
            if (Math.Round(listed, 6) == Math.Round(total, 6))
            {
                continue;
            }

            var symbol = counters?.Symbol ?? (symbols.TryGetValue(id, out var s) ? s : null);
            errors.Add($"{symbol ?? "?"} (product {id}): reservations listed {Q(listed)}, stock counters {Q(total)} " +
                       $"(by quantity {Q(counters?.ReservedByQuantity ?? 0m)}, by delivery {Q(counters?.ReservedByDelivery ?? 0m)}).");
        }

        return errors;
    }

    /// <summary>A quantity as text, the same on a Polish Windows as anywhere else.</summary>
    private static string Q(decimal quantity) => quantity.ToString("0.######", CultureInfo.InvariantCulture);

    private static string List(IEnumerable<Status> statuses) => string.Join(", ", statuses.Select(s => $"{s.Id} {s.Name}"));
}
