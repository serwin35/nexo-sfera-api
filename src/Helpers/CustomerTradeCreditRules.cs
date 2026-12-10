using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Merchant credit on a contractor card (<c>Podmiot.ZezwalajNaKredytKupiecki</c>, "Zezwalaj na kredyt kupiecki"), written
/// by <c>POST /api/customers</c> and <c>PUT /api/customers/{id}</c> as <c>allowTradeCredit</c>. No SDK access: the write
/// itself is in <see cref="CustomerCreator"/> and <see cref="CustomerUpdater"/>; the fields <c>PUT</c> writes are
/// <see cref="CustomerUpdateRules"/>.
/// </summary>
/// <remarks>
/// SDK 62.0.0.9537 (InsERT.Moria.Klienci, <c>PodmiotBO</c>): the property has no Changing handler. Its Validating rule
/// (<c>ZezwalajNaKredytKupieckiOfPodmiotValidating</c> → <c>WalidujDomyslnePlatnosciOdroczoneBezZezwoleniaNaKredytKupiecki</c>)
/// refuses the save while it is false and the card has a deferred default payment form
/// (<c>DomyslnaFormaPlatnosciOdroczonaBezZgodyNaKredytKupieckiBlad</c>); adding such a form sets it to true
/// (<c>DomyslneFormyPlatnosciOfPodmiotAddedTo</c>). Editing it is one of the credit fields the right
/// <c>KlienciCheckPoints.PrzyznawanieLimituKredytowego</c> unlocks (<c>BlokujEdycjeLimituKredytowego</c>). The credit
/// limit (<c>tradeCreditLimit</c>) is a separate field, <see cref="CustomerCardFieldRules"/>.
/// </remarks>
public static class CustomerTradeCreditRules
{
    /// <summary>Operations that write <c>allowTradeCredit</c>: <c>POST /api/customers</c> and <c>PUT /api/customers/{id}</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedOperations = new[] { "create", "update" };

    /// <summary>
    /// The value <c>POST</c> writes: <c>true</c> only. <c>false</c> or an absent field writes nothing, so the card keeps
    /// what Nexo gives a new contractor, as before.
    /// </summary>
    public static bool? ValueToCreate(CreateCustomerRequest request) => request.AllowTradeCredit ? true : null;

    /// <summary>The value on the card after the change, before <c>Zapisz()</c>: null when it is the requested one.</summary>
    public static string? NotHeldBeforeSave(bool requested, bool held) => held == requested
        ? null
        : $"allowTradeCredit: Nexo holds {Format(held)} after the change, the request {Format(requested)}; nothing was saved.";

    /// <summary>The value read back after <c>Zapisz()</c>: null when Nexo kept the requested one.</summary>
    public static string? NotKeptAfterSave(int customerId, bool requested, bool? saved) => saved == requested
        ? null
        : $"allowTradeCredit: contractor {customerId} was saved, but Nexo keeps {(saved.HasValue ? Format(saved.Value) : "no value")} " +
          $"(the request {Format(requested)}); check ZezwalajNaKredytKupiecki in Subiekt and send PUT /api/customers/{customerId} again.";

    /// <summary>The saved value could not be read back.</summary>
    public static string ReadBackFailed(int customerId, string message) =>
        $"allowTradeCredit: contractor {customerId} was saved, but reading the value back failed ({message}); " +
        $"check it with GET /api/customers/{customerId}.";

    /// <summary>The value Nexo refused while it was set (an exception from the setter).</summary>
    public static string Rejected(string message) => $"allowTradeCredit: Nexo rejected the value ({message}).";

    private static string Format(bool value) => value ? "true" : "false";
}
