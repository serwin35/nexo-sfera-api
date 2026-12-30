using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The lines of every <c>/api/documents</c> endpoint that creates a document (FS, PA, FZ, ZK, advance and VAT margin
/// invoice), of <c>POST /api/orders/supplier</c>, <c>POST /api/orders/offers</c>, <c>POST /api/offers</c> and of the MCP
/// document tools, checked and matched to product cards before the document is created, so a line that cannot be written
/// refuses the whole request (400, nothing created) instead of being skipped.
/// </summary>
/// <remarks>
/// <para>
/// The endpoints used to look each product up in a scan of every card, skip a line whose product was not found (or whose
/// <c>Pozycje.Dodaj</c> returned null), log it and save the document with the lines that were left. Now every line is
/// matched in two SQL queries (ids, symbols) first, and a line Nexo then does not take aborts the request unsaved.
/// </para>
/// <para>
/// Refused per line, each with its index: no <c>productId</c> and no <c>productSymbol</c> (<c>productEan</c> is not looked
/// up), a product that does not exist, a symbol carried by several cards, a <c>productId</c> whose card has another symbol
/// than <c>productSymbol</c>, a <c>unit</c> the card does not have (the line used to fall back to the card's base unit
/// with the quantity unchanged), both <c>priceNet</c> and <c>priceGross</c> (only the net one was written), and the fields
/// these endpoints never applied: <c>discountPercent</c> (written to <c>PozycjaDokumentu.RabatProcent</c>, which does not
/// exist; the discount is <c>Cena.RabatProcent</c>), <c>vatRate</c>, <c>name</c>, <c>description</c> and
/// <c>warehouseSymbol</c>. The sales invoice, the receipt and the offers write some of them (<see cref="Applied"/>).
/// </para>
/// </remarks>
public static partial class DocumentLineProducts
{
    /// <summary>A line matched to its card, with the card's unit and the line's warehouse when they were asked for.</summary>
    public sealed record Line(CreateDocumentItemRequest Item, Asortyment Product, object? Unit, Magazyn? Warehouse = null);

    /// <summary>
    /// Every line matched to its card, unit and warehouse, in request order; null when any line cannot be, or when
    /// <paramref name="errors"/> already held one (a warehouse the document names, for example). Two SQL queries, and one
    /// per line that names a warehouse. <paramref name="anyLetterCase"/>: see <see cref="Match"/>. Must run on the SDK
    /// thread.
    /// </summary>
    public static List<Line>? Resolve(Uchwyt sfera, IReadOnlyList<CreateDocumentItemRequest>? items, List<string> errors,
        bool anyLetterCase = false)
    {
        if (items == null || items.Count == 0)
        {
            return errors.Count == 0 ? new List<Line>() : null;
        }

        var ids = items.Where(i => i.ProductId.HasValue).Select(i => i.ProductId!.Value).Distinct().ToList();
        var symbols = items.Where(i => i.ProductId == null && !string.IsNullOrWhiteSpace(i.ProductSymbol))
            .Select(i => i.ProductSymbol!.Trim()).Distinct().ToList();

        var asortymenty = sfera.Asortymenty().Dane.Wszystkie();
        var cards = new Dictionary<int, Asortyment>();
        if (ids.Count > 0)
        {
            foreach (var card in asortymenty.Where(a => ids.Contains(a.Id)).ToList()) cards[card.Id] = card;
        }

        var bySymbol = new List<Card>();
        if (symbols.Count > 0)
        {
            foreach (var card in asortymenty.Where(a => symbols.Contains(a.Symbol)).ToList())
            {
                cards[card.Id] = card;
                bySymbol.Add(new Card(card.Id, card.Symbol));
            }
        }

        var byId = cards.Values.Where(c => ids.Contains(c.Id)).Select(c => new Card(c.Id, c.Symbol)).ToList();
        var matched = Match(items, byId, bySymbol, errors, anyLetterCase);

        var lines = new List<Line>();
        for (var i = 0; i < items.Count; i++)
        {
            if (!matched.TryGetValue(i, out var productId))
            {
                continue;
            }

            var item = items[i];
            var product = cards[productId];
            object? unit = null;
            if (!string.IsNullOrWhiteSpace(item.Unit))
            {
                unit = DynamicPropertyHelper.FindProductUnit(product, item.Unit);
                if (unit == null)
                {
                    errors.Add($"items[{i}].unit: {item.Unit.Trim()} is not a unit of product {product.Symbol}.");
                    continue;
                }
            }

            var warehouse = CustomerOrderCreator.ResolveWarehouse(sfera, item.WarehouseSymbol, errors, $"items[{i}].warehouseSymbol");
            lines.Add(new Line(item, product, unit, warehouse));
        }

        return errors.Count == 0 ? lines : null;
    }

    /// <summary>
    /// Adds the lines to a new ZD, offer or MCP document (<paramref name="document"/> is its business object) with
    /// <c>IPozycjeDokumentu.Dodaj(Asortyment, decimal, JednostkaMiaryAsortymentu)</c> and sets each price and discount on
    /// <c>PozycjaDokumentu.Cena</c> as <c>POST /api/customer-orders</c> does (<see cref="CustomerOrderCreator.ApplyPrice"/>).
    /// A line without a unit takes the card's sale unit, or its purchase unit for <paramref name="purchase"/>. Returns one
    /// error per line Nexo did not take; the caller then saves nothing. Call it after the contractor is set, which may bring
    /// its own calculation. Must run on the SDK thread.
    /// </summary>
    public static List<string> Add(object document, IReadOnlyList<Line> lines, bool purchase = false)
    {
        dynamic target = document;
        var errors = new List<string>();
        var fromNet = !SalesCalculation.KeptGross((object)target.Dane);
        for (var i = 0; i < lines.Count; i++)
        {
            var item = lines[i].Item;
            var product = lines[i].Product;
            var unit = lines[i].Unit is { } requested
                ? (JednostkaMiaryAsortymentu)requested
                : (purchase ? product.JednostkaZakupu : null) ?? product.JednostkaSprzedazy ?? product.PodstawowaJednostkaMiaryAsortymentu;

            PozycjaDokumentu? position = target.Pozycje.Dodaj(product, item.Quantity, unit);
            if (position == null)
            {
                errors.Add($"items[{i}]: Nexo did not add a line for product {product.Symbol} (Pozycje.Dodaj returned null).");
                continue;
            }

            CustomerOrderCreator.ApplyPrice(position, new CreateCustomerOrderItemRequest
            {
                PriceNet = item.PriceNet,
                PriceGross = item.PriceGross,
                DiscountPercent = item.DiscountPercent,
            }, fromNet, i, errors);
        }

        return errors;
    }
}
