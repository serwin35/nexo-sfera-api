namespace NexoSferaApi.Services;

/// <summary>What a request does to one part (branch or warehouse) of a pooled connection's working context.</summary>
public enum WorkingContextAction
{
    /// <summary>The connection is in the value the request needs.</summary>
    Keep,

    /// <summary>Switch the connection to <see cref="WorkingContextSwitch.Target"/> before the request runs.</summary>
    Switch,

    /// <summary>The value the request needs cannot be known: do not run the request.</summary>
    Refuse
}

/// <summary>
/// The decision for one part (branch or warehouse) of a pooled connection's working context before a request runs.
/// Pure, so it is unit tested without nexo; <see cref="SferaService.ApplyRequestContext"/> applies it.
/// </summary>
/// <remarks>
/// <para>
/// The value a request needs: the API key's own (<c>DefaultBranch</c> / <c>DefaultWarehouse</c>), else the connection's
/// configured default (<c>Sfera:DefaultBranch</c> / <c>Sfera:DefaultWarehouse</c>), else the value the connection started
/// with (read from the Sfera context after connect). So a key without a branch puts back what a key with a branch
/// changed, also when <c>Sfera:DefaultBranch</c> is empty; one tenant's branch never stays for the next request.
/// </para>
/// <para>
/// Fails closed: when the starting value could not be read and a request left the connection elsewhere, or a switch
/// failed so the SDK may hold anything, a request that needs the starting value is refused instead of run in a context
/// nobody chose.
/// </para>
/// </remarks>
public readonly record struct WorkingContextSwitch(WorkingContextAction Action, string? Target, string? Refusal)
{
    /// <param name="part">"branch" or "warehouse", for the refusal text.</param>
    /// <param name="requested">The API key's value (claim <c>NexoBranch</c> / <c>NexoWarehouse</c>); null when the key has none.</param>
    /// <param name="configuredDefault">The connection's <c>Sfera:DefaultBranch</c> / <c>Sfera:DefaultWarehouse</c>.</param>
    /// <param name="connectionStart">The value the connection started with; null when it could not be read.</param>
    /// <param name="current">The value the connection was last set to (the starting value until a switch).</param>
    /// <param name="currentKnown">False after a switch failed: the SDK context may then hold any value.</param>
    public static WorkingContextSwitch Decide(
        string part,
        string? requested,
        string? configuredDefault,
        string? connectionStart,
        string? current,
        bool currentKnown)
    {
        string? target = FirstSet(requested, configuredDefault, connectionStart);

        if (target == null)
        {
            // Nothing to switch to. Fine while the connection is still where it started; otherwise the starting value
            // is lost and the request would run in another tenant's context.
            return currentKnown && current == null
                ? new WorkingContextSwitch(WorkingContextAction.Keep, null, null)
                : new WorkingContextSwitch(WorkingContextAction.Refuse, null,
                    $"The Nexo {part} of this connection cannot be restored: its starting {part} is unknown and the " +
                    $"connection is now in {(currentKnown ? $"{part} {current}" : $"an unknown {part}")}. The request was not run.");
        }

        return currentKnown && string.Equals(target, current, StringComparison.Ordinal)
            ? new WorkingContextSwitch(WorkingContextAction.Keep, target, null)
            : new WorkingContextSwitch(WorkingContextAction.Switch, target, null);
    }

    private static string? FirstSet(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrEmpty(value));
}
