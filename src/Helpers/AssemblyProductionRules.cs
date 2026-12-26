using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>One component of a validated request: the quantity for one kit, in <see cref="Unit"/>.</summary>
public sealed record AssemblyProductionComponent(int ProductId, decimal QuantityPerKit, string Unit);

/// <summary>
/// A request after <see cref="AssemblyProductionRules.Validate"/>. <see cref="Components"/> is the whole composition, or
/// null when it comes from the kit card.
/// </summary>
public sealed record AssemblyProductionOrder(
    string ReferenceKey,
    int KitId,
    decimal Quantity,
    string WarehouseSymbol,
    IReadOnlyList<AssemblyProductionComponent>? Components,
    string? Notes,
    bool Apply);

/// <summary>
/// The rules of <c>POST /api/assembly/production</c> that need no SDK: the shape of the request (400), whether an order that
/// already has the key is the requested one, the comparison of the components Nexo holds with the requested ones, and missing
/// stock. <see cref="AssemblyProduction"/> feeds them what it read.
/// </summary>
public static class AssemblyProductionRules
{
    public const string FromCard = "card";
    public const string FromList = "list";

    /// <summary><c>state</c> of an order that was saved but could not be read back: nothing is known of its RW and PW.</summary>
    public const string SavedNotRead = "savedNotRead";

    public const int MaxNotesLength = 4000;

    /// <summary>Each component is added on the one SDK thread, which every other request waits for.</summary>
    public const int MaxComponents = 100;

    /// <summary>Nexo cuts a component's quantity for one kit to 6 decimals before it multiplies it by the kits.</summary>
    private const int QuantityDecimals = 6;

    private static readonly Regex QuantityText = new(@"^\d{1,9}(\.\d{1,6})?$", RegexOptions.CultureInvariant);

    /// <summary>
    /// A component line as Nexo holds it: the quantity for one kit and for all of them, and the decimals Nexo rounds the
    /// total up to (<c>JednostkaMiaryAsortymentu.Precyzja</c>, negative for tens; null when the unit does not round).
    /// </summary>
    public sealed record HeldComponent(int ProductId, string? Unit, decimal PerKit, decimal Total, int? UnitDecimals);

    /// <summary>The order that carries the key, as Nexo holds it; <see cref="Quantity"/> in the base unit of the kit.</summary>
    public sealed record HeldOrder(string? ReferenceKey, int? KitId, decimal Quantity, IReadOnlyCollection<HeldComponent> Components);

    /// <summary>A unit of the dictionary: its symbol and the other names it goes by (<c>szt</c>, also <c>szt.</c>).</summary>
    public sealed record UnitNames(string Symbol, IReadOnlyCollection<string> Aliases);

    /// <summary>
    /// A stock-tracked component: what the RW issues and what was free before the order was built, both in the base unit.
    /// <see cref="Free"/> is null when it was not read.
    /// </summary>
    public sealed record ComponentNeed(int ProductId, string? Symbol, string? Unit, decimal Needed, decimal? Free);

    /// <summary>One message per problem, or the typed order when there is none.</summary>
    public static (List<string> Errors, AssemblyProductionOrder? Order) Validate(AssemblyProductionRequest? request)
    {
        var errors = new List<string>();
        if (request == null)
        {
            errors.Add("body: the request is required.");
            return (errors, null);
        }

        if (!DocumentKey.IsValid(request.ReferenceKey))
        {
            errors.Add($"referenceKey: required, {DocumentKey.Rule}.");
        }

        if (request.KitId is not > 0)
        {
            errors.Add("kitId: required (the Nexo product id of the kit).");
        }

        if (request.Quantity is not > 0)
        {
            errors.Add("quantity: required, greater than 0.");
        }

        if (string.IsNullOrWhiteSpace(request.WarehouseSymbol))
        {
            errors.Add("warehouseSymbol: required.");
        }

        if (request.IssueDate is { ValueKind: not JsonValueKind.Null })
        {
            errors.Add("issueDate: not accepted; the order is dated the day it is saved.");
        }

        if (request.Notes is { Length: > MaxNotesLength })
        {
            errors.Add($"notes: at most {MaxNotesLength} characters.");
        }

        List<AssemblyProductionComponent>? components = null;
        switch (request.Composition)
        {
            case FromCard when request.Components is { Count: > 0 }:
                errors.Add($"components: not allowed with composition {FromCard}.");
                break;
            case FromCard:
                break;
            case FromList:
                components = Components(request.Components, errors);
                break;
            default:
                errors.Add($"composition: required, {FromCard} or {FromList}.");
                break;
        }

        return errors.Count > 0
            ? (errors, null)
            : (errors, new AssemblyProductionOrder(
                request.ReferenceKey!, request.KitId!.Value, request.Quantity!.Value, request.WarehouseSymbol!.Trim(), components,
                string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes, request.Apply));
    }

    /// <summary>
    /// The request with each unit under its main symbol, the one Nexo's documents are read back with. A symbol wins over an
    /// alias; a name no unit has, or several have as an alias, stays as it is and is refused later as a unit the card lacks.
    /// </summary>
    public static AssemblyProductionOrder InMainUnits(AssemblyProductionOrder order, IReadOnlyCollection<UnitNames> dictionary)
    {
        string Main(string unit)
        {
            if (dictionary.Any(known => SameUnit(known.Symbol, unit)))
            {
                return unit;
            }

            var named = dictionary.Where(known => known.Aliases.Any(alias => SameUnit(alias, unit))).Take(2).ToList();
            return named.Count == 1 ? named[0].Symbol : unit;
        }

        return order with { Components = order.Components?.Select(component => component with { Unit = Main(component.Unit) }).ToList() };
    }

    /// <summary>
    /// Whether the one document with the key is the requested order, so that nothing has to be created: exactly this key (the
    /// database compares keys without case), the same kit and quantity, and for a list the same composition. The components
    /// of a <c>card</c> request are not compared: the card may have changed since. A cancelled order is still this order.
    /// </summary>
    public static bool IsReplay(AssemblyProductionOrder request, HeldOrder held) =>
        string.Equals(held.ReferenceKey, request.ReferenceKey, StringComparison.Ordinal)
        && held.KitId == request.KitId
        && held.Quantity == request.Quantity
        && (request.Components == null || CompositionErrors(request.Components, held.Components, held.Quantity).Count == 0);

    /// <summary>
    /// The components whose free stock is below what the RW issues. A product on several lines of the kit card counts once,
    /// with its needs added. One whose stock was not read is no shortage, but <see cref="UnreadStock"/> refuses it.
    /// </summary>
    public static List<AssemblyProductionShortageDto> Shortages(IEnumerable<ComponentNeed> needs) => needs
        .GroupBy(need => need.ProductId)
        .Select(product => product.First() with { Needed = product.Sum(need => need.Needed) })
        .Where(need => need.Free is decimal free && Round(free) < Round(need.Needed))
        .Select(need => new AssemblyProductionShortageDto
        {
            ProductId = need.ProductId,
            Symbol = need.Symbol,
            Unit = need.Unit,
            Needed = Round(need.Needed),
            Free = Round(need.Free!.Value),
        })
        .ToList();

    /// <summary>
    /// A refusal for each component whose free stock was not read before the order was built. Nexo does not stop such an
    /// order: <c>MoznaZapisac</c> was true for 1000 with 7 free (S-6 of COD-5653).
    /// </summary>
    public static List<string> UnreadStock(IEnumerable<ComponentNeed> needs) => needs
        .Where(need => need.Free == null)
        .DistinctBy(need => need.ProductId)
        .Select(need => $"Component {need.ProductId} ({need.Symbol}): its free stock was not read before the order was built.")
        .ToList();

    /// <summary>
    /// The components Nexo holds against the requested ones: each requested product once, in its unit, with exactly its
    /// quantity for one kit, and nothing else. The total may exceed quantity x kits by less than one step of the unit,
    /// because Nexo rounds it up.
    /// </summary>
    public static List<string> CompositionErrors(
        IReadOnlyCollection<AssemblyProductionComponent> requested, IReadOnlyCollection<HeldComponent> held, decimal kits)
    {
        var errors = new List<string>();
        foreach (var component in requested)
        {
            var name = $"Component {component.ProductId}";
            var lines = held.Where(line => line.ProductId == component.ProductId).ToList();
            if (lines.Count != 1)
            {
                errors.Add($"{name}: {lines.Count} lines on the order, expected 1.");
                continue;
            }

            var line = lines[0];
            if (!SameUnit(line.Unit, component.Unit))
            {
                errors.Add($"{name}: in {line.Unit ?? "no unit"}, requested in {component.Unit}.");
            }

            if (Round(line.PerKit) != component.QuantityPerKit)
            {
                errors.Add($"{name}: {Number(line.PerKit)} for one kit, requested {Number(component.QuantityPerKit)}.");
            }

            errors.AddRange(TotalErrors(new[] { line with { PerKit = component.QuantityPerKit } }, kits));
        }

        errors.AddRange(held
            .Where(line => requested.All(component => component.ProductId != line.ProductId))
            .Select(line => $"Component {line.ProductId} is on the order, but was not requested."));
        return errors;
    }

    /// <summary>
    /// The components whose total is not their quantity for one kit x the kits, rounded up by less than one step of the unit.
    /// All there is to check of a <c>card</c> order: a quantity locked on the card (<c>BlokujIlosc</c>) may stay unscaled.
    /// </summary>
    public static List<string> TotalErrors(IEnumerable<HeldComponent> held, decimal kits) => held
        .Select(line => (Line: line, Needed: line.PerKit * kits))
        .Where(total => Round(total.Line.Total - total.Needed) is var excess && (excess < 0 || (excess > 0 && excess >= Step(total.Line.UnitDecimals))))
        .Select(total => $"Component {total.Line.ProductId}: {Number(total.Line.Total)} in total, but {Number(total.Line.PerKit)} x {Number(kits)} is {Number(total.Needed)}.")
        .ToList();

    /// <summary>
    /// The PW receives the kits at the cost of the components the RW issued, so both costs are the same to the grosz.
    /// </summary>
    public static string? CostError(decimal issued, decimal received) =>
        Math.Round(issued, 2, MidpointRounding.AwayFromZero) == Math.Round(received, 2, MidpointRounding.AwayFromZero)
            ? null
            : $"The RW issued components worth {Number(issued)}, but the PW received the kits at {Number(received)}.";

    public static bool SameUnit(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static List<AssemblyProductionComponent> Components(
        List<AssemblyProductionComponentRequest>? requested, List<string> errors)
    {
        var components = new List<AssemblyProductionComponent>();
        if (requested is not { Count: > 0 })
        {
            errors.Add($"components: required with composition {FromList}.");
            return components;
        }

        if (requested.Count > MaxComponents)
        {
            errors.Add($"components: at most {MaxComponents}.");
            return components;
        }

        var products = new HashSet<int>();
        for (var i = 0; i < requested.Count; i++)
        {
            var component = requested[i];
            var before = errors.Count;
            if (component?.ProductId is not > 0)
            {
                errors.Add($"components[{i}].productId: required (a Nexo product id).");
            }
            else if (!products.Add(component.ProductId.Value))
            {
                errors.Add($"components[{i}].productId: {component.ProductId} is already on another component.");
            }

            if (!TryParseQuantity(component?.QuantityPerKit, out var quantity))
            {
                errors.Add($"components[{i}].quantityPerKit: a decimal string greater than 0 with at most {QuantityDecimals} decimal places, such as \"1\" or \"0.024\".");
            }

            if (string.IsNullOrWhiteSpace(component?.Unit))
            {
                errors.Add($"components[{i}].unit: required (the symbol of a unit of the product).");
            }

            if (errors.Count == before)
            {
                components.Add(new AssemblyProductionComponent(component!.ProductId!.Value, quantity, component.Unit!.Trim()));
            }
        }

        return components;
    }

    private static bool TryParseQuantity(string? text, out decimal value)
    {
        value = 0;
        return text != null && QuantityText.IsMatch(text)
            && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && value > 0;
    }

    /// <summary>One step of a unit kept to <paramref name="decimals"/> places: 0.001 for 3, 10 for -1.</summary>
    private static decimal Step(int? decimals)
    {
        if (decimals == null)
        {
            return 0;
        }

        var step = 1m;
        for (var i = 0; i < Math.Abs(decimals.Value); i++)
        {
            step = decimals > 0 ? step / 10 : step * 10;
        }

        return step;
    }

    private static decimal Round(decimal value) => Math.Round(value, QuantityDecimals, MidpointRounding.AwayFromZero);

    private static string Number(decimal value) => Round(value).ToString("0.######", CultureInfo.InvariantCulture);
}
