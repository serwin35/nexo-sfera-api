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
public static class DocumentLineProducts
{
    /// <summary>
    /// What an endpoint writes besides the product, the quantity, the unit and one price: the line's VAT rate, the line's
    /// warehouse, the gross price of a line that sends both (a document calculated from gross), and the discount.
    /// </summary>
    public sealed record Applied(bool VatRate = false, bool Warehouse = false, bool GrossOfBothPrices = false, bool Discount = false);

    /// <summary>
    /// Checks of the lines that need no SDK, one message per problem. Empty when the lines may be matched to cards.
    /// <paramref name="applied"/> null: the endpoint writes none of <see cref="Applied"/>.
    /// </summary>
    public static List<string> CheckRequest(IReadOnlyList<CreateDocumentItemRequest>? items, string endpoint, Applied? applied = null)
    {
        applied ??= new Applied();
        var errors = new List<string>();
        if (items == null)
        {
            return errors;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var name = $"items[{i}]";
            if (item == null)
            {
                errors.Add($"{name}: empty line.");
                continue;
            }

            if (item.ProductId == null && string.IsNullOrWhiteSpace(item.ProductSymbol))
            {
                errors.Add($"{name}: productId or productSymbol is required (productEan is not looked up by {endpoint}).");
            }

            if (item.ProductId is <= 0)
            {
                errors.Add($"{name}.productId: must be greater than 0.");
            }

            // The REST models check these three themselves; the offers of /api/offers and the MCP tools do not.
            if (item.Quantity <= 0m)
            {
                errors.Add($"{name}.quantity: must be greater than 0.");
            }

            if (item.PriceNet < 0m || item.PriceGross < 0m)
            {
                errors.Add($"{name}: a price must not be negative.");
            }

            if (item.PriceNet.HasValue && item.PriceGross.HasValue && !applied.GrossOfBothPrices)
            {
                errors.Add($"{name}: send priceNet or priceGross, not both.");
            }

            if (item.DiscountPercent is decimal discount && discount != 0m)
            {
                if (!applied.Discount)
                {
                    errors.Add($"{name}.discountPercent: not applied by {endpoint}; send the price after the discount.");
                }
                else if (discount is < 0m or > 100m)
                {
                    errors.Add($"{name}.discountPercent: must be between 0 and 100.");
                }
            }

            if (!applied.VatRate) NotApplied(errors, name, "vatRate", item.VatRate, endpoint, "the card's VAT rate is used");
            NotApplied(errors, name, "name", item.Name, endpoint, "the card's name is used");
            NotApplied(errors, name, "description", item.Description, endpoint, null);
            if (!applied.Warehouse) NotApplied(errors, name, "warehouseSymbol", item.WarehouseSymbol, endpoint, "lines take the document's warehouse");
        }

        return errors;
    }

    /// <summary>A product card as the matching needs it.</summary>
    public sealed record Card(int Id, string? Symbol);

    /// <summary>
    /// The card id of every line, by index, from the cards found by id (<paramref name="byId"/>) and by symbol
    /// (<paramref name="bySymbol"/>, any letter case: the database ignores it). A line with only a symbol takes the card
    /// whose symbol is exactly that, letter case included, as the endpoints did. A line with an id takes that card, and a
    /// symbol sent with it must name the same card as the database would (letter case ignored, as its collation does).
    /// Every line without a card adds an error.
    /// </summary>
    public static Dictionary<int, int> Match(
        IReadOnlyList<CreateDocumentItemRequest> items, IReadOnlyCollection<Card> byId, IReadOnlyCollection<Card> bySymbol,
        List<string> errors)
    {
        var result = new Dictionary<int, int>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var symbol = string.IsNullOrWhiteSpace(item.ProductSymbol) ? null : item.ProductSymbol.Trim();
            if (item.ProductId is int productId)
            {
                var card = byId.FirstOrDefault(c => c.Id == productId);
                if (card == null)
                {
                    errors.Add($"items[{i}].productId: product {productId} not found.");
                }
                else if (symbol != null && !string.Equals(card.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"items[{i}]: productId {productId} is product {card.Symbol}, not productSymbol {symbol}.");
                }
                else
                {
                    result[i] = card.Id;
                }
            }
            else if (symbol != null)
            {
                var found = bySymbol.Where(c => string.Equals(c.Symbol, symbol, StringComparison.Ordinal)).ToList();
                if (found.Count == 0)
                {
                    errors.Add($"items[{i}].productSymbol: product {symbol} not found (the symbol is compared exactly, letter case included).");
                }
                else if (found.Count > 1)
                {
                    errors.Add($"items[{i}].productSymbol: {symbol} belongs to several products ({string.Join(", ", found.Select(c => c.Id))}).");
                }
                else
                {
                    result[i] = found[0].Id;
                }
            }
        }

        return result;
    }

    /// <summary>A line matched to its card, with the card's unit and the line's warehouse when they were asked for.</summary>
    public sealed record Line(CreateDocumentItemRequest Item, Asortyment Product, object? Unit, Magazyn? Warehouse = null);

    /// <summary>
    /// Every line matched to its card, unit and warehouse, in request order; null when any line cannot be, or when
    /// <paramref name="errors"/> already held one (a warehouse the document names, for example). Two SQL queries, and one
    /// per line that names a warehouse. Must run on the SDK thread.
    /// </summary>
    public static List<Line>? Resolve(Uchwyt sfera, IReadOnlyList<CreateDocumentItemRequest>? items, List<string> errors)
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
        var matched = Match(items, byId, bySymbol, errors);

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

    private static void NotApplied(List<string> errors, string name, string field, string? value, string endpoint, string? why)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{name}.{field}: not applied by {endpoint}" + (why == null ? "." : $" ({why})."));
        }
    }
}
