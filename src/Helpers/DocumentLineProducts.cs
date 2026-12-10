using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The lines of <c>POST /api/documents/purchase-invoice</c> (FZ) and <c>POST /api/documents/customer-order</c> (ZK),
/// checked and matched to product cards before the document is created, so a line that cannot be written refuses the whole
/// request (400, nothing created) instead of being skipped.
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
/// <c>warehouseSymbol</c>.
/// </para>
/// </remarks>
public static class DocumentLineProducts
{
    /// <summary>
    /// Checks of the lines that need no SDK, one message per problem. Empty when the lines may be matched to cards.
    /// </summary>
    public static List<string> CheckRequest(IReadOnlyList<CreateDocumentItemRequest>? items, string endpoint)
    {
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

            if (item.PriceNet.HasValue && item.PriceGross.HasValue)
            {
                errors.Add($"{name}: send priceNet or priceGross, not both.");
            }

            if (item.DiscountPercent is decimal discount && discount != 0m)
            {
                errors.Add($"{name}.discountPercent: not applied by {endpoint}; send the price after the discount.");
            }

            NotApplied(errors, name, "vatRate", item.VatRate, endpoint, "the card's VAT rate is used");
            NotApplied(errors, name, "name", item.Name, endpoint, "the card's name is used");
            NotApplied(errors, name, "description", item.Description, endpoint, null);
            NotApplied(errors, name, "warehouseSymbol", item.WarehouseSymbol, endpoint, "lines take the document's warehouse");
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

    /// <summary>A line matched to its card, with the card's unit when one was asked for.</summary>
    public sealed record Line(CreateDocumentItemRequest Item, Asortyment Product, object? Unit);

    /// <summary>
    /// Every line matched to its card and unit, in request order; null with <paramref name="errors"/> filled when any line
    /// cannot be. Two SQL queries. Must run on the SDK thread.
    /// </summary>
    public static List<Line>? Resolve(Uchwyt sfera, IReadOnlyList<CreateDocumentItemRequest>? items, List<string> errors)
    {
        if (items == null || items.Count == 0)
        {
            return new List<Line>();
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

            lines.Add(new Line(item, product, unit));
        }

        return errors.Count == 0 ? lines : null;
    }

    private static void NotApplied(List<string> errors, string name, string field, string? value, string endpoint, string? why)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{name}.{field}: not applied by {endpoint}" + (why == null ? "." : $" ({why})."));
        }
    }
}
