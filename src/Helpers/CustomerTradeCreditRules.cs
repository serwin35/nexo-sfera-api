using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Merchant credit on a contractor card (<c>Podmiot.ZezwalajNaKredytKupiecki</c>, "Zezwalaj na kredyt kupiecki"), written
/// by <c>POST /api/customers</c> and <c>PUT /api/customers/{id}</c> as <c>allowTradeCredit</c>, and the fields
/// <c>PUT</c> writes. No SDK access: the write itself is in <see cref="CustomerCreator"/> and the controller.
/// </summary>
/// <remarks>
/// SDK 62.0.0.9537 (InsERT.Moria.Klienci, <c>PodmiotBO</c>): the property has no Changing handler. Its Validating rule
/// (<c>ZezwalajNaKredytKupieckiOfPodmiotValidating</c> → <c>WalidujDomyslnePlatnosciOdroczoneBezZezwoleniaNaKredytKupiecki</c>)
/// refuses the save while it is false and the card has a deferred default payment form
/// (<c>DomyslnaFormaPlatnosciOdroczonaBezZgodyNaKredytKupieckiBlad</c>); adding such a form sets it to true
/// (<c>DomyslneFormyPlatnosciOfPodmiotAddedTo</c>). Editing it is one of the credit fields the right
/// <c>KlienciCheckPoints.PrzyznawanieLimituKredytowego</c> unlocks (<c>BlokujEdycjeLimituKredytowego</c>). The credit
/// limit (<c>tradeCreditLimit</c>) stays unsupported.
/// </remarks>
public static class CustomerTradeCreditRules
{
    /// <summary>Operations that write <c>allowTradeCredit</c>: <c>POST /api/customers</c> and <c>PUT /api/customers/{id}</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedOperations = new[] { "create", "update" };

    /// <summary>Fields <c>PUT /api/customers/{id}</c> writes (JSON names), as its refusals list them.</summary>
    public static readonly IReadOnlyList<string> WritableUpdateFields = new[] { "shortName", "fullName", "nip", "regon", "allowTradeCredit" };

    /// <summary>
    /// The value <c>POST</c> writes: <c>true</c> only. <c>false</c> or an absent field writes nothing, so the card keeps
    /// what Nexo gives a new contractor, as before.
    /// </summary>
    public static bool? ValueToCreate(CreateCustomerRequest request) => request.AllowTradeCredit ? true : null;

    /// <summary>JSON names of the <see cref="UpdateCustomerRequest"/> fields <c>PUT</c> does not write and that were sent.</summary>
    public static List<string> UnsupportedUpdateFields(UpdateCustomerRequest r)
    {
        var fields = new List<string>();
        void Check(bool present, string name) { if (present) fields.Add(name); }

        Check(r.EuTaxId != null, "euTaxId");
        Check(r.SUN != null, "sun");
        Check(r.Email != null, "email");
        Check(r.Phone != null, "phone");
        Check(r.Website != null, "website");
        Check(r.ContractorType.HasValue, "contractorType");
        Check(r.IsActive.HasValue, "isActive");
        Check(r.IsOneTime.HasValue, "isOneTime");
        Check(r.Address != null, "address");
        Check(r.BankAccount != null, "bankAccount");
        Check(r.BankName != null, "bankName");
        Check(r.PaymentTermSales.HasValue, "paymentTermSales");
        Check(r.PaymentTermPurchase.HasValue, "paymentTermPurchase");
        Check(r.TradeCreditLimit.HasValue, "tradeCreditLimit");
        Check(r.IsEuTaxpayer.HasValue, "isEuTaxpayer");
        Check(r.AlwaysUseEuVat.HasValue, "alwaysUseEuVat");
        Check(r.VatDeductible.HasValue, "vatDeductible");
        Check(r.AgriculturalProducer.HasValue, "agriculturalProducer");
        Check(r.DocumentBlock.HasValue, "documentBlock");
        Check(r.DisplayMessage.HasValue, "displayMessage");
        Check(r.MessageText != null, "messageText");
        Check(r.Notes != null, "notes");
        Check(r.LoyaltyProgramParticipant.HasValue, "loyaltyProgramParticipant");

        return fields;
    }

    /// <summary>The refusal of one field <c>PUT</c> does not write.</summary>
    public static string UnsupportedUpdateField(string field) =>
        $"{field}: not supported by PUT /api/customers/{{id}} (writable: {string.Join(", ", WritableUpdateFields)})";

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
