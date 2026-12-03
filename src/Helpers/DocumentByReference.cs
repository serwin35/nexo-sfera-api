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

        /// <summary>Every document with the key (up to <see cref="Limit"/>), by id.</summary>
        public List<ShopSaleExistingDocumentDto> Matches { get; init; } = new();

        /// <summary>The document when exactly one has the key.</summary>
        public ShopSaleDocumentDto? Document { get; init; }
    }

    /// <summary>The documents with <paramref name="key"/>, by id. Throws when the search fails.</summary>
    public static List<Dokument> Find(Uchwyt sfera, string key) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.NumerReferencyjny == key)
            .OrderBy(d => d.Id)
            .Take(Limit)
            .ToList();

    /// <summary>The search of <c>GET by-reference</c>: a failed search is reported, never returned as "not found".</summary>
    public static ReferenceLookup Lookup(Uchwyt sfera, string key, ILogger logger)
    {
        List<Dokument> found;
        try
        {
            found = Find(sfera, key);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[shop-sale] Searching documents by key {Key} failed", key);
            return new ReferenceLookup { SearchFailed = true };
        }

        return new ReferenceLookup
        {
            Matches = found.Select(Summary).ToList(),
            Document = found.Count == 1 ? Read(found[0]) : null,
        };
    }

    /// <summary>What a 409 and <see cref="ShopSaleRules.Decide"/> need: id, number, type, buyer and cancellation.</summary>
    public static ShopSaleExistingDocumentDto Summary(Dokument document) => new()
    {
        Id = document.Id,
        FullNumber = SdkMember.Text(() => document.NumerWewnetrzny.PelnaSygnatura),
        DocumentType = SdkMember.Text(() => document.Symbol),
        CustomerId = SdkMember.Read(() => document.PodmiotId, null),
        IsCanceled = Canceled(document),
    };

    /// <summary>The document with its lines, as <c>POST shop-sale</c> and <c>GET by-reference</c> return it.</summary>
    public static ShopSaleDocumentDto Read(Dokument document)
    {
        var dto = new ShopSaleDocumentDto
        {
            Id = document.Id,
            FullNumber = SdkMember.Text(() => document.NumerWewnetrzny.PelnaSygnatura),
            DocumentType = SdkMember.Text(() => document.Symbol),
            ReferenceKey = SdkMember.Text(() => document.NumerReferencyjny),
            CustomerId = SdkMember.Read(() => document.PodmiotId, null),
            IssueDate = Day(SdkMember.Read(() => document.DataWydaniaWystawienia, null)),
            SaleDate = document is DokumentHandlowy trade ? Day(SdkMember.Read<DateTime?>(() => trade.DataSprzedazy, null)) : null,
            ExternalNumber = SdkMember.Text(() => document.NumerZewnetrzny),
            TotalNet = SdkMember.Read(() => document.Wartosc.NettoPoRabacie, 0m),
            TotalGross = SdkMember.Read(() => document.Wartosc.BruttoPoRabacie, 0m),
            AmountToPay = SdkMember.Read(() => document.KwotaDoZaplaty, 0m),
            InvoiceForm = InvoiceForm.Read(document).Form,
            IsCanceled = Canceled(document),
        };

        var positions = SdkMember.Read(() => document.Pozycje.OrderBy(p => p.LP).ToList(), new List<PozycjaDokumentu>());
        foreach (var position in positions)
        {
            dto.Items.Add(new ShopSaleDocumentItemDto
            {
                Id = position.Id,
                Lp = SdkMember.Read(() => position.LP, 0),
                ItemRef = SdkMember.Text(() => position.NumerReferencyjny),
                ProductId = SdkMember.Read(() => position.AsortymentAktualnyId, null),
                Quantity = SdkMember.Read(() => position.Ilosc, 0m),
                PriceGross = SdkMember.Read(() => position.Cena.BruttoPoRabacie, 0m),
                ValueGross = SdkMember.Read(() => position.Wartosc.BruttoPoRabacie, 0m),
            });
        }

        return dto;
    }

    private static bool? Canceled(Dokument document) =>
        SdkMember.Read(() => document.StatusDokumentu == null ? (bool?)null : document.StatusDokumentu.Uniewazniony, null);

    private static string? Day(DateTime? value) =>
        value?.ToString(StockAtDate.DateFormat, CultureInfo.InvariantCulture);
}
