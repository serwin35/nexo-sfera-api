using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>How <c>POST /api/documents/shop-sale</c> ended.</summary>
public enum ShopSaleResult
{
    /// <summary>201: the document was saved.</summary>
    Created,

    /// <summary>200: the key was already on a document of the same type and buyer; nothing was created.</summary>
    Replayed,

    /// <summary>409: the key is on another type or buyer, or on several documents; nothing was created.</summary>
    Conflict,

    /// <summary>422: the request cannot become the document it asks for; nothing was saved and no number was used.</summary>
    Refused,

    /// <summary>503: the key could not be searched, so nothing was attempted.</summary>
    SearchFailed,

    /// <summary>500: <c>Zapisz()</c> threw; details are in the log only.</summary>
    SaveFailed,
}

/// <summary>Result of <see cref="ShopSaleCreator.Create"/>.</summary>
public sealed class ShopSaleOutcome
{
    public ShopSaleResult Result { get; init; }

    /// <summary>The saved or replayed document.</summary>
    public ShopSaleDocumentDto? Document { get; init; }

    /// <summary>The documents that hold the key, for a conflict.</summary>
    public List<ShopSaleExistingDocumentDto> Existing { get; init; } = new();

    /// <summary>Why the request was refused, one message per problem.</summary>
    public List<string> Reasons { get; init; } = new();

    public static ShopSaleOutcome Saved(ShopSaleDocumentDto document) => new() { Result = ShopSaleResult.Created, Document = document };

    public static ShopSaleOutcome Replay(ShopSaleDocumentDto document) => new() { Result = ShopSaleResult.Replayed, Document = document };

    public static ShopSaleOutcome Conflicting(List<ShopSaleExistingDocumentDto> existing) =>
        new() { Result = ShopSaleResult.Conflict, Existing = existing };

    public static ShopSaleOutcome Refusal(List<string> reasons) => new() { Result = ShopSaleResult.Refused, Reasons = reasons };

    public static ShopSaleOutcome SearchFailure() => new() { Result = ShopSaleResult.SearchFailed };

    public static ShopSaleOutcome SaveFailure() => new() { Result = ShopSaleResult.SaveFailed };
}

/// <summary>
/// Typed write path of <c>POST /api/documents/shop-sale</c>: one FS (<c>UtworzFaktureSprzedazy</c>) or PA
/// (<c>UtworzParagon</c>) for one shop order, without a ZK, with the key in <c>Dokument.NumerReferencyjny</c>.
/// </summary>
/// <remarks>
/// <para>
/// Runs as one work item on the SDK thread (<c>ExecuteWithLockAsync(Func&lt;T&gt;)</c>, never the async overload, which
/// pumps messages and lets another request run between two steps). The key check and <c>Zapisz()</c> are therefore one
/// step for every request of this bridge. They are not one step for Subiekt or another program writing to the database.
/// </para>
/// <para>
/// All-or-nothing: every lookup is by id in SQL, every problem is collected, and the document is saved only when the list
/// is empty. Disposing the unsaved business object discards it, and the number is given only by <c>Zapisz()</c>. The
/// comparisons live in <see cref="ShopSaleRules"/>; this class only reads the values Nexo computed.
/// </para>
/// <para>
/// The document is calculated from gross (<c>OperacjePrzeliczaniaPozycji.Brutto_ID</c>), lines are in the base unit of
/// the card, and the sale date is not synchronised with the issue date (<c>SynchronizacjaDatySprzedazy.Brak</c>). Nothing
/// the request asked for is changed to make the document fit: a customer discount or a fixed price is a refusal.
/// </para>
/// </remarks>
public static class ShopSaleCreator
{
    private const string Tag = "shop-sale";

    /// <summary>
    /// Issues the document, or explains why not. <paramref name="now"/> is the moment the free stock is read at.
    /// </summary>
    public static ShopSaleOutcome Create(Uchwyt sfera, ShopSale sale, DateTime now, ILogger logger)
    {
        List<Dokument> existing;
        List<ShopSaleExistingDocumentDto> holders;
        try
        {
            existing = DocumentByReference.Find(sfera, sale.ReferenceKey);
            holders = existing.Select(DocumentByReference.Summary).ToList();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[{Tag}] {Key}: searching documents by key failed; nothing was attempted", Tag, sale.ReferenceKey);
            return ShopSaleOutcome.SearchFailure();
        }

        switch (ShopSaleRules.Decide(holders, sale))
        {
            case ShopSaleDecision.Replay:
                logger.LogInformation("[{Tag}] {Key}: already on {Symbol} {Id}; replayed", Tag, sale.ReferenceKey, holders[0].Symbol, holders[0].Id);
                var replayed = DocumentByReference.Map(existing[0]);
                replayed.Replayed = true;
                return ShopSaleOutcome.Replay(replayed);
            case ShopSaleDecision.Conflict:
                logger.LogWarning("[{Tag}] {Key}: conflict with documents {Ids}", Tag, sale.ReferenceKey, string.Join(", ", holders.Select(h => h.Id)));
                return ShopSaleOutcome.Conflicting(holders);
        }

        var reasons = new List<string>();
        var warehouse = sfera.Magazyny().Dane.Wszystkie().FirstOrDefault(m => m.Symbol == sale.WarehouseSymbol);
        if (warehouse == null)
        {
            reasons.Add($"warehouseSymbol: warehouse {sale.WarehouseSymbol} not found.");
        }

        Podmiot? customer = null;
        if (sale.CustomerId is int customerId)
        {
            customer = sfera.Podmioty().Dane.Wszystkie().FirstOrDefault(p => p.Id == customerId);
            if (customer == null)
            {
                reasons.Add($"customerId: contractor {customerId} not found.");
            }
        }

        var productIds = sale.Lines.Select(line => line.ProductId).Distinct().ToList();
        var products = sfera.Asortymenty().Dane.Wszystkie().Where(a => productIds.Contains(a.Id)).ToList().ToDictionary(a => a.Id);
        reasons.AddRange(sale.Lines
            .Where(line => !products.ContainsKey(line.ProductId))
            .Select(line => $"items[{line.Lp - 1}].productId: product {line.ProductId} not found."));

        var paymentForm = sfera.FormyPlatnosci().Dane.Wszystkie().FirstOrDefault(f => f.Id == sale.Payment.MethodId);
        var deferredForm = paymentForm == null ? null : SdkMember.Read<bool?>(() => paymentForm.TypPlatnosci.Odroczony, null);
        if (paymentForm == null || !paymentForm.Aktywna)
        {
            reasons.Add($"payment.methodId: payment form {sale.Payment.MethodId} not found or inactive in Nexo.");
        }
        else if (deferredForm == null)
        {
            reasons.Add($"payment.methodId: payment form {sale.Payment.MethodId} has no payment type in Nexo.");
        }
        else if (ShopSaleRules.PaymentKindMismatch(sale.Payment, deferredForm.Value) is string kindMismatch)
        {
            reasons.Add(kindMismatch);
        }

        if (reasons.Count > 0 || warehouse == null || paymentForm == null)
        {
            return Refuse(logger, sale, reasons);
        }

        using var document = sale.Type == ShopSaleDocumentType.Invoice
            ? sfera.DokumentySprzedazy().UtworzFaktureSprzedazy()
            : sfera.DokumentySprzedazy().UtworzParagon();
        var header = document.Dane;

        header.Magazyn = warehouse;
        if (customer != null)
        {
            // The SDK way (as sales-invoice): it sets the buyer with its addresses and roles, not only Dokument.Podmiot.
            var buyer = document.PodmiotyDokumentu.SprobujUstawicNabywceWedlugId(customer.Id);
            // The navigation, not PodmiotId: the foreign key of an unsaved entity may not be fixed up yet.
            var kept = SdkMember.Read(() => header.Podmiot == null ? (int?)null : header.Podmiot.Id, null);
            if (!buyer.Wynik)
            {
                reasons.Add($"customerId: Nexo did not set contractor {customer.Id} as the buyer: {buyer.Komunikat ?? "no reason given"}.");
            }
            else if (kept != customer.Id)
            {
                // A replay compares Dokument.PodmiotId with customerId, so a document with another contractor could never be replayed.
                reasons.Add($"customerId: Nexo put contractor {kept?.ToString() ?? "none"} on the document instead of {customer.Id}.");
            }
        }

        // After the buyer: setting the buyer may put the buyer's default calculation on the document.
        header.OperacjePrzeliczaniaPozycji = OperacjePrzeliczaniaPozycji.Brutto_ID;
        header.SynchronizacjaDatySprzedazy = (byte)SynchronizacjaDatySprzedazy.Brak;
        header.DataSprzedazy = sale.SaleDate;
        header.NumerReferencyjny = sale.ReferenceKey;
        if (sale.ExternalNumber != null)
        {
            header.NumerZewnetrzny = sale.ExternalNumber;
        }

        if (sale.Notes != null)
        {
            header.Uwagi = sale.Notes;
        }

        var lines = new List<(ShopSaleLine Line, PozycjaDokumentu Position)>();
        foreach (var line in sale.Lines)
        {
            var product = products[line.ProductId];
            var position = document.Pozycje.Dodaj(product, line.Quantity, product.PodstawowaJednostkaMiaryAsortymentu);
            if (position == null)
            {
                reasons.Add($"items[{line.Lp - 1}]: Nexo did not add the line.");
                continue;
            }

            position.Cena.BruttoPrzedRabatem = line.PriceGross;
            if (line.ItemRef != null)
            {
                position.NumerReferencyjny = line.ItemRef;
            }

            lines.Add((line, position));
        }

        if (reasons.Count > 0)
        {
            return Refuse(logger, sale, reasons);
        }

        document.Przelicz();

        // WyliczenieVAT is a stored column Nexo derives from this plugin, so before the save the plugin is what to read back.
        if (header.OperacjePrzeliczaniaPozycji != OperacjePrzeliczaniaPozycji.Brutto_ID)
        {
            reasons.Add("document: Nexo did not keep the calculation from gross (OperacjePrzeliczaniaPozycji).");
        }

        if (header.DataSprzedazy.Date != sale.SaleDate)
        {
            reasons.Add($"saleDate: Nexo kept {header.DataSprzedazy:yyyy-MM-dd}, the request {sale.SaleDate:yyyy-MM-dd}.");
        }

        // Read what Nexo computed, never the price this method wrote (Cena.BruttoPrzedRabatem).
        reasons.AddRange(ShopSaleRules.PriceMismatches(
            lines.Select(entry => (entry.Line, entry.Position.Cena.BruttoPoRabacie, entry.Position.Wartosc.BruttoPoRabacie))));
        reasons.AddRange(ShopSaleRules.TotalMismatches(sale.TotalGross, header.Wartosc.BruttoPoRabacie, header.KwotaDoZaplaty));

        // Service cards (personalisation, shipping) have no stock; an unreadable kind is checked like goods.
        var services = products.Values
            .Where(product => SdkMember.Read(() => product.Rodzaj != null && product.Rodzaj.CzyUsluga(), false))
            .Select(product => product.Id)
            .ToHashSet();
        var demand = ShopSaleRules.GoodsDemand(sale.Lines, services);
        if (demand.Count > 0)
        {
            var stock = sfera.PodajObiektTypu<IMagazynier>();
            var free = demand.Keys.ToDictionary(id => id, id => StockAtDate.Free(stock, now, products[id], warehouse));
            reasons.AddRange(ShopSaleRules.StockShortages(demand, free, products.ToDictionary(entry => entry.Key, entry => entry.Value.Symbol)));
        }

        // The payment is for what the shop charged; the totals above already refuse a document Nexo totals differently.
        var added = new List<PlatnoscDokumentu>();
        if (!document.Platnosci.CzyMoznaDodacPlatnosc(paymentForm))
        {
            reasons.Add($"payment.methodId: Nexo does not allow payment form {sale.Payment.MethodId} on this document.");
        }
        else if (sale.Payment.Paid)
        {
            added.Add(document.Platnosci.DodajPlatnoscNatychmiastowa(paymentForm, sale.TotalGross));
        }
        else
        {
            foreach (var deferred in document.Platnosci.DodajPlatnoscOdroczona(paymentForm, sale.TotalGross))
            {
                deferred.Termin = sale.Payment.DueDate;
                added.Add(deferred);
            }
        }

        // Read back after the add: the document's payments as Nexo holds them now (a default from the buyer's card, one
        // Nexo changed or removed), plus the ones just added in case the collection does not list them before the save.
        var payments = header.PlatnosciDokumentow.Concat(added).Distinct().ToList();
        reasons.AddRange(ShopSaleRules.PaymentMismatches(
            payments
                .Select(p => (SdkMember.Read(() => p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id, null), p.KwotaDokumentu, p.Termin))
                .ToList(),
            sale.Payment,
            sale.TotalGross));

        // Last before the save, as on sales-invoice: the form is read back, a refusal is a reason.
        if (sale.InvoiceForm != null && InvoiceForm.Apply(header, sale.InvoiceForm) is string formRefusal)
        {
            reasons.Add(formRefusal + ".");
        }

        if (reasons.Count > 0)
        {
            return Refuse(logger, sale, reasons);
        }

        bool saved;
        try
        {
            saved = document.Zapisz();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[{Tag}] {Key}: Zapisz() threw; the outcome is in the log only", Tag, sale.ReferenceKey);
            return ShopSaleOutcome.SaveFailure();
        }

        if (!saved)
        {
            var errors = document is IObiektBiznesowy businessObject ? SdkErrors.Of(businessObject) : new List<string>();
            if (errors.Count == 0)
            {
                errors.Add("Nexo refused to save the document.");
            }

            return Refuse(logger, sale, errors);
        }

        var created = DocumentByReference.Map(header);
        created.Replayed = false;
        logger.LogInformation("[{Tag}] {Key}: created {Symbol} {Id} {Number}", Tag, sale.ReferenceKey, created.Symbol, created.Id, created.FullNumber);
        // Saved by now, so these are errors in the log for the W-4 trials, not refusals: the save might recalculate.
        var calculation = SdkMember.Read<int?>(() => header.WyliczenieVAT, null);
        if (calculation != (int)WyliczeniaVAT.Brutto)
        {
            logger.LogError("[{Tag}] {Key}: {Symbol} {Id} saved with WyliczenieVAT {Calculation}, not gross", Tag, sale.ReferenceKey,
                created.Symbol, created.Id, calculation);
        }

        if (ShopSaleRules.TotalMismatches(sale.TotalGross, created.TotalGross, created.AmountToPay) is { Count: > 0 } drift)
        {
            logger.LogError("[{Tag}] {Key}: {Symbol} {Id} totals changed on save: {Drift}", Tag, sale.ReferenceKey,
                created.Symbol, created.Id, string.Join(" | ", drift));
        }

        return ShopSaleOutcome.Saved(created);
    }

    private static ShopSaleOutcome Refuse(ILogger logger, ShopSale sale, List<string> reasons)
    {
        logger.LogWarning("[{Tag}] {Key}: refused, nothing saved: {Reasons}", Tag, sale.ReferenceKey, string.Join(" | ", reasons));
        return ShopSaleOutcome.Refusal(reasons);
    }
}
