using System.Globalization;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Documents by their key, <c>Dokument.NumerReferencyjny</c>: the idempotency check of
/// <c>POST /api/documents/shop-sale</c> and <c>GET /api/documents/by-reference/{key}</c>.
/// </summary>
/// <remarks>
/// One typed SQL query over every document type, so a key that some other document carries (one typed in Subiekt)
/// is a conflict too. A failed search throws: it is never read as "no document" (no <c>SafeGetAll</c>), because a
/// missed document would be issued twice. Must run on the SDK thread.
/// </remarks>
public static class DocumentByReference
{
    /// <summary>Most documents read for one key; more than one is already a conflict.</summary>
    public const int Limit = 10;

    /// <summary>Result of <see cref="Lookup"/>.</summary>
    public sealed class ReferenceLookup
    {
        /// <summary>The search failed: nothing is known about the key.</summary>
        public bool SearchFailed { get; init; }

        /// <summary>Every document with the key in any letter case (up to <see cref="Limit"/>), by id.</summary>
        public List<ShopSaleExistingDocumentDto> Matches { get; init; } = new();

        /// <summary>
        /// The document when exactly one carries the key, in exactly this case. Null with one match means the key differs
        /// in case: a conflict, not this key's document.
        /// </summary>
        public ShopSaleDocumentDto? Document { get; init; }
    }

    /// <summary>
    /// The documents with <paramref name="key"/>, by id. The database collation ignores case, so a key that differs only in
    /// case is found too; callers compare <c>NumerReferencyjny</c> exactly. Throws when the search fails.
    /// </summary>
    public static List<Dokument> Find(Uchwyt sfera, string key) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.NumerReferencyjny == key)
            .OrderBy(d => d.Id)
            .Take(Limit)
            .ToList();

    /// <summary>
    /// The search of <c>GET by-reference</c>: a failed search or read is reported, never returned as "not found" or as a
    /// document with default values.
    /// </summary>
    public static ReferenceLookup Lookup(Uchwyt sfera, string key, ILogger logger)
    {
        try
        {
            var found = Find(sfera, key);
            var exact = found.Count == 1 && string.Equals(found[0].NumerReferencyjny, key, StringComparison.Ordinal);
            return new ReferenceLookup
            {
                Matches = found.Select(Summary).ToList(),
                Document = exact ? Map(found[0]) : null,
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[shop-sale] Reading documents by key {Key} failed", key);
            return new ReferenceLookup { SearchFailed = true };
        }
    }

    /// <summary>
    /// What a 409 and <see cref="ShopSaleRules.Decide"/> need: id, number, type, buyer and cancellation. Throws when a member
    /// cannot be read: the decision is never taken on a default value.
    /// </summary>
    public static ShopSaleExistingDocumentDto Summary(Dokument document) => new()
    {
        Id = document.Id,
        FullNumber = Text(document.NumerWewnetrzny?.PelnaSygnatura),
        Symbol = Text(document.Symbol),
        ReferenceKey = document.NumerReferencyjny,
        CustomerId = document.PodmiotId,
        IsCanceled = Canceled(document),
    };

    /// <summary>
    /// The document with its lines, as <c>POST shop-sale</c> (saved or replayed) and <c>GET by-reference</c> return it.
    /// Throws when a member cannot be read: a client links and settles on these values, so none falls back to 0, null or
    /// an empty list. Only <c>invoiceForm</c> is best effort (null when unavailable), as on every document response.
    /// </summary>
    public static ShopSaleDocumentDto Map(Dokument document) => new()
    {
        Id = document.Id,
        FullNumber = Text(document.NumerWewnetrzny?.PelnaSygnatura),
        Symbol = Text(document.Symbol),
        ReferenceKey = document.NumerReferencyjny,
        CustomerId = document.PodmiotId,
        IssueDate = Day(document.DataWydaniaWystawienia),
        SaleDate = document is DokumentHandlowy trade ? Day(trade.DataSprzedazy) : null,
        ExternalNumber = Text(document.NumerZewnetrzny),
        TotalNet = document.Wartosc.NettoPoRabacie,
        TotalGross = document.Wartosc.BruttoPoRabacie,
        AmountToPay = document.KwotaDoZaplaty,
        InvoiceForm = InvoiceForm.Read(document).Form,
        IsCanceled = Canceled(document),
        Items = document.Pozycje
            .OrderBy(position => position.LP)
            .Select(position => new ShopSaleDocumentItemDto
            {
                Id = position.Id,
                Lp = position.LP,
                ItemRef = Text(position.NumerReferencyjny),
                ProductId = position.AsortymentAktualnyId,
                Quantity = position.Ilosc,
                PriceGross = position.Cena.BruttoPoRabacie,
                ValueGross = position.Wartosc.BruttoPoRabacie,
            })
            .ToList(),
    };

    /// <summary>Invalidated (<c>StatusDokumentu.Uniewazniony</c>); null for a document without a status.</summary>
    private static bool? Canceled(Dokument document) => document.StatusDokumentu?.Uniewazniony;

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Day(DateTime? value) =>
        value?.ToString(StockAtDate.DateFormat, CultureInfo.InvariantCulture);
}
