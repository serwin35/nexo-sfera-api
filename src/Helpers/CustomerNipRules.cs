using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The one NIP comparison of the bridge: the requested NIP and the NIP a card stores are compared by
/// <see cref="Normalize"/>, so "123-456-78-90", "PL 1234567890" and "123.456.78.90" are the same NIP. The customer order
/// and bank payment lookups used to strip every non-alphanumeric character of the request; the key keeps that. Used by
/// <c>GET /api/customers/by-nip/{nip}</c>, the duplicate checks of <c>POST</c> and <c>PUT /api/customers</c>, and the
/// customer / contractor lookups by NIP of customer orders and bank payments. No SDK access: the query is
/// <see cref="CustomerReader.NipOwners"/>.
/// </summary>
/// <remarks>
/// SDK 62.0.0.9537: when the NIP is set through the business object, Nexo keeps the typed value in
/// <c>Podmiot.NIPSformatowany</c> and writes <c>Podmiot.NIP</c> without ' ', '-' and '_'
/// (<c>PodmiotPart.NIPOfPodmiotChanged</c> → <c>InsERT.Moria.Narzedzia.Klienci.Nip.UsunZnakiSpecjalne</c>). A "PL" prefix,
/// dots and lower-case letters stay, and cards imported other ways may hold anything, so both sides are normalised.
/// Nexo's own uniqueness check (<c>IPodmiot.CzyUnikalnyNIP</c>, setting <c>PrzestrzegajUnikalnosciNIPu</c>) compares
/// <c>Podmiot.NIP</c> by plain equality.
/// </remarks>
public static class CustomerNipRules
{
    /// <summary>
    /// Operations that compare NIPs by <see cref="Normalize"/> and never pick one of several cards silently
    /// (<c>GET /api/documents/capabilities</c> → <c>customerNipNormalized</c>): the customer card operations, the customer
    /// order and bank payment lookups, then every document endpoint that takes a contractor NIP, as its path under
    /// <c>/api</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> NormalizedOperations = new[]
    {
        "by-nip", "create", "update", "customer-order", "bank-payment",
        "documents/sales-invoice", "documents/customer-order", "documents/purchase-invoice",
        "documents/sales-invoice-correction", "documents/receipt",
        "documents/advance-invoice", "documents/vat-margin-invoice",
        "warehouse-documents/wz", "warehouse-documents/pz",
        "orders/supplier", "orders/offers",
        "payments/cash/kp", "payments/cash/kw",
    };

    /// <summary>How a request names its contractor.</summary>
    public enum ContractorLookup
    {
        /// <summary>Neither an id nor a NIP: the endpoint goes on without one, as before.</summary>
        None,

        /// <summary>By id; a NIP sent with it must be the card's (<see cref="IdNipMismatchMessage"/>), else refused.</summary>
        ById,

        /// <summary>By NIP, compared normalised (<see cref="Resolve"/>).</summary>
        ByNip,
    }

    /// <summary>Which lookup a request that may name its contractor by id and/or NIP takes.</summary>
    public static ContractorLookup LookupOf(int? id, string? nip) =>
        id.HasValue ? ContractorLookup.ById : string.IsNullOrWhiteSpace(nip) ? ContractorLookup.None : ContractorLookup.ByNip;

    /// <summary>The refusal of a contractor id that does not exist.</summary>
    public static string IdNotFoundMessage(string idField, int id) => $"{idField}: contractor {id} not found.";

    /// <summary>
    /// The refusal of a contractor id and a NIP sent together that do not name the same card: the NIP of card
    /// <paramref name="contractorId"/> (<paramref name="cardNip"/>) differs from <paramref name="requestedNip"/> after
    /// <see cref="Normalize"/>, or the card has none. Null when they agree or no NIP was sent.
    /// </summary>
    public static string? IdNipMismatchMessage(string nipField, int contractorId, string? cardNip, string? requestedNip)
    {
        var requested = Normalize(requestedNip);
        if (requested == null || Normalize(cardNip) == requested) return null;

        var held = string.IsNullOrWhiteSpace(cardNip) ? "no NIP" : $"NIP {cardNip.Trim()}";
        return $"{nipField}: contractor {contractorId} has {held}, not {requestedNip!.Trim()}; send the id or the NIP of one " +
               "card. Nothing was saved.";
    }

    /// <summary>The refusal of a NIP no card holds.</summary>
    public static string NipNotFoundMessage(string field, string nip) => $"{field}: no contractor with NIP {nip.Trim()}.";

    /// <summary>
    /// The refusal of a contractor symbol held by the cards <paramref name="owners"/>: no card, not the card
    /// <paramref name="contractorId"/> the request names by id or NIP, or several cards when it names none. Null when one
    /// card is meant.
    /// </summary>
    public static string? SymbolRefusal(string symbolField, string idField, string symbol, IReadOnlyCollection<int> owners, int? contractorId)
    {
        if (owners.Count == 0) return $"{symbolField}: no contractor with symbol {symbol}.";

        if (contractorId is int id)
        {
            return owners.Contains(id)
                ? null
                : $"{symbolField}: {symbol} is not the symbol of contractor {id}; send the id, the NIP or the symbol of one card. Nothing was saved.";
        }

        return owners.Count == 1
            ? null
            : $"{symbolField}: {symbol} is the symbol of several contractors ({string.Join(", ", owners)}); send {idField}.";
    }

    /// <summary>
    /// The refusal of a resolved contractor that Nexo would not put on the document (its <c>Ustaw*WedlugId</c> threw, e.g.
    /// <c>NieUdaloSieUstawicPodmiotuException</c> for an inactive card or a card blocked for documents). Nothing is saved:
    /// the bridge does not assign <c>Dokument.Podmiot</c> past Nexo's refusal.
    /// </summary>
    public static string RefusedOnDocumentMessage(string field, int contractorId, string reason) =>
        $"{field}: Nexo refused contractor {contractorId} on the document ({reason.Trim()}); nothing was saved.";

    /// <summary>
    /// The comparison key of a NIP: letters and digits only (whitespace, '-', '.', '_', '/' and every other separator
    /// removed), upper case, and without a leading "PL" when ten digits follow it. Other EU VAT numbers keep their country
    /// prefix ("DE123456789"). Null when nothing is left.
    /// </summary>
    public static string? Normalize(string? nip)
    {
        if (nip == null) return null;

        var key = new string(nip
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());

        if (key.Length == 12 && key.StartsWith("PL", StringComparison.Ordinal) && key.Skip(2).All(IsAsciiDigit))
        {
            key = key[2..];
        }

        return key.Length == 0 ? null : key;
    }

    /// <summary>True when the stored NIP is the NIP of <paramref name="key"/> (a <see cref="Normalize"/> result).</summary>
    public static bool Matches(string? storedNip, string key) => Normalize(storedNip) == key;

    /// <summary>
    /// The distinct digits of <paramref name="key"/>. A stored NIP with this key contains each of them (normalising only
    /// removes characters and changes the case of letters), so the query filters on them in SQL before the exact
    /// comparison in memory.
    /// </summary>
    public static IReadOnlyList<string> PrefilterDigits(string key) =>
        key.Where(IsAsciiDigit).Distinct().Select(c => c.ToString()).ToList();

    /// <summary>The cards that hold one NIP and the card the lookup takes, if any.</summary>
    public sealed class Resolution
    {
        /// <summary>Every card with the NIP, by id.</summary>
        public IReadOnlyList<CustomerNipOwnerDto> Owners { get; init; } = Array.Empty<CustomerNipOwnerDto>();

        /// <summary>The card the lookup takes: the only one, or the only active one. Null when none or ambiguous.</summary>
        public CustomerNipOwnerDto? Customer { get; init; }

        /// <summary>Inactive cards with the same NIP that were passed over for <see cref="Customer"/>.</summary>
        public IReadOnlyList<CustomerNipOwnerDto> IgnoredInactive { get; init; } = Array.Empty<CustomerNipOwnerDto>();

        public bool None => Owners.Count == 0;

        /// <summary>Several cards and not exactly one of them active: the caller must choose (409).</summary>
        public bool Ambiguous => Owners.Count > 0 && Customer == null;
    }

    /// <summary>
    /// The card a lookup by NIP takes: the only card with the NIP, or, of several, the only active one (a duplicate merged
    /// away and deactivated does not block the lookup). Several active cards, or several inactive ones and no active
    /// one: ambiguous.
    /// </summary>
    public static Resolution Resolve(IEnumerable<CustomerNipOwnerDto> owners)
    {
        var all = owners.OrderBy(o => o.Id).ToList();
        if (all.Count == 1) return new Resolution { Owners = all, Customer = all[0] };

        var active = all.Where(o => o.IsActive).ToList();
        return active.Count == 1
            ? new Resolution { Owners = all, Customer = active[0], IgnoredInactive = all.Where(o => !o.IsActive).ToList() }
            : new Resolution { Owners = all };
    }

    /// <summary>"102480 (K-12, inactive)": the id, the symbol and whether the card is inactive.</summary>
    public static string Describe(CustomerNipOwnerDto owner)
    {
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(owner.Symbol)) details.Add(owner.Symbol.Trim());
        if (!owner.IsActive) details.Add("inactive");
        return details.Count == 0 ? owner.Id.ToString() : $"{owner.Id} ({string.Join(", ", details)})";
    }

    /// <summary>The cards listed for a message: "102480 (K-12), 110914 (K-13, inactive)".</summary>
    public static string DescribeAll(IEnumerable<CustomerNipOwnerDto> owners) => string.Join(", ", owners.Select(Describe));

    /// <summary>
    /// The refusal of a lookup that found several cards and cannot choose. <paramref name="idField"/>: the request field
    /// that names the contractor instead (customerId, contractorId), or null for a plain lookup.
    /// </summary>
    public static string AmbiguousMessage(string field, string nip, IReadOnlyList<CustomerNipOwnerDto> owners, string? idField = null) =>
        $"{field}: NIP {nip.Trim()} belongs to {owners.Count} contractors ({DescribeAll(owners)}); " +
        (idField == null
            ? "check whether they are the same buyer before changing anything: a gmina and its units may share one NIP " +
              "(Podmiot3 on KSeF invoices). Only for a true duplicate, deactivate it (PUT /api/customers/{id} with isActive " +
              "false) or merge it in Subiekt; otherwise look the contractor up by id."
            : $"send {idField}.");

    /// <summary>The note of a lookup that passed over inactive cards with the same NIP; null when there were none.</summary>
    public static string? IgnoredInactiveMessage(Resolution resolution) => resolution.IgnoredInactive.Count == 0
        ? null
        : $"NIP also on inactive contractor(s) {DescribeAll(resolution.IgnoredInactive)}; the active contractor " +
          $"{resolution.Customer!.Id} was taken.";

    /// <summary>The refusal of a new card, or of a NIP change, whose NIP other cards already hold.</summary>
    public static string TakenMessage(string nip, IReadOnlyList<CustomerNipOwnerDto> owners) => owners.Count == 1
        ? $"nip: {nip} already belongs to contractor {Describe(owners[0])}."
        : $"nip: {nip} already belongs to contractors {DescribeAll(owners)}.";

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
}
