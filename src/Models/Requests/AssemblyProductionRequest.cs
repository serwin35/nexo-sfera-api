using System.Text.Json;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/assembly/production</c>: one assembly order (ZPM) of a kit, realized on save into an RW and a PW,
/// with the components of the kit card or with the caller's own. Contract: <c>docs/assembly-production.md</c>.
/// </summary>
/// <remarks>
/// Every field is nullable so that <c>AssemblyProductionRules.Validate</c> names each missing or malformed field in one
/// 400, instead of the model binder stopping at the first.
/// </remarks>
public sealed class AssemblyProductionRequest
{
    /// <summary>
    /// Idempotency key, stored in <c>Dokument.NumerReferencyjny</c> of the order: up to 50 of <c>A-Z a-z 0-9 : _ -</c>.
    /// </summary>
    public string? ReferenceKey { get; set; }

    /// <summary>Nexo product id of the kit (<c>Asortyment.Id</c>).</summary>
    public int? KitId { get; set; }

    /// <summary>Number of kits, in the base unit of the kit card.</summary>
    public decimal? Quantity { get; set; }

    /// <summary>Symbol of the warehouse of the kit and of its components.</summary>
    public string? WarehouseSymbol { get; set; }

    /// <summary>
    /// <c>card</c>: the components of the kit card. <c>list</c>: <see cref="Components"/> are the whole composition, a
    /// component of the card that is not listed is left out.
    /// </summary>
    public string? Composition { get; set; }

    /// <summary>Required for <c>list</c>, refused for <c>card</c>.</summary>
    public List<AssemblyProductionComponentRequest>? Components { get; set; }

    /// <summary>Remarks on the order (<c>Dokument.Uwagi</c>, up to 4000 characters).</summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Refused when present: the date is the day of the save, so a retry on the next day is still the same request. Bound
    /// only to detect the field, which model binding would otherwise drop without a word.
    /// </summary>
    public JsonElement? IssueDate { get; set; }

    /// <summary>False (default): a dry run, the order is built and checked, then discarded unsaved.</summary>
    public bool Apply { get; set; }
}

public sealed class AssemblyProductionComponentRequest
{
    /// <summary>Nexo product id (<c>Asortyment.Id</c>).</summary>
    public int? ProductId { get; set; }

    /// <summary>
    /// Quantity for one kit, in <see cref="Unit"/>: a decimal string greater than 0 with at most 6 decimal places.
    /// </summary>
    public string? QuantityPerKit { get; set; }

    /// <summary>
    /// Symbol of a unit the product card has, for example <c>szt</c> or <c>mb</c>, or an alias of it in the unit dictionary.
    /// </summary>
    public string? Unit { get; set; }
}
