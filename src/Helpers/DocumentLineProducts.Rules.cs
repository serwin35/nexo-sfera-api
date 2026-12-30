using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The part of <see cref="DocumentLineProducts"/> that needs no SDK: what a line may carry and which card it names. In its
/// own file so that <c>tests/NexoSferaApi.PortableTests</c> can compile it.
/// </summary>
public static partial class DocumentLineProducts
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
    /// whose symbol is exactly that, letter case included, as the endpoints did. The sales invoice took another letter case
    /// too, so with <paramref name="anyLetterCase"/> a symbol no card has exactly takes the one card that differs only in
    /// letter case; several such cards refuse the line. A line with an id takes that card, and a symbol sent with it must
    /// name the same card as the database would (letter case ignored, as its collation does). Every line without a card
    /// adds an error.
    /// </summary>
    public static Dictionary<int, int> Match(
        IReadOnlyList<CreateDocumentItemRequest> items, IReadOnlyCollection<Card> byId, IReadOnlyCollection<Card> bySymbol,
        List<string> errors, bool anyLetterCase = false)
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
                if (found.Count == 0 && anyLetterCase)
                {
                    found = bySymbol.Where(c => string.Equals(c.Symbol, symbol, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                if (found.Count == 0)
                {
                    errors.Add($"items[{i}].productSymbol: product {symbol} not found"
                               + (anyLetterCase ? "." : " (the symbol is compared exactly, letter case included)."));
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

    private static void NotApplied(List<string> errors, string name, string field, string? value, string endpoint, string? why)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{name}.{field}: not applied by {endpoint}" + (why == null ? "." : $" ({why})."));
        }
    }
}
