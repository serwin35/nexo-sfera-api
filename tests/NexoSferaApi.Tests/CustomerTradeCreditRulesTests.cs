using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>allowTradeCredit</c> (merchant credit, <c>Podmiot.ZezwalajNaKredytKupiecki</c>) on <c>POST /api/customers</c> and
/// <c>PUT /api/customers/{id}</c> (<see cref="CustomerTradeCreditRules"/>, <see cref="CustomerCreator.Validate"/>,
/// <see cref="CustomerUpdateRules"/>).
/// </summary>
public class CustomerTradeCreditRulesTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static CreateCustomerRequest Company(bool allowTradeCredit = false) => new()
    {
        ShortName = "Firma ABC",
        AllowTradeCredit = allowTradeCredit,
    };

    [Fact]
    public void CreateAcceptsAllowTradeCredit()
    {
        Assert.Empty(CustomerCreator.Validate(Company(allowTradeCredit: true)));
    }

    [Fact]
    public void CreateAcceptsACreditLimitNextToMerchantCredit()
    {
        var request = Company(allowTradeCredit: true);
        request.TradeCreditLimit = 5000m;

        Assert.Empty(CustomerCreator.Validate(request));
    }

    [Fact]
    public void CreateStillRefusesTheBankName()
    {
        var request = Company(allowTradeCredit: true);
        request.BankName = "mBank";

        Assert.StartsWith("bankName: not supported by POST /api/customers (the bank of an account is a bank's own card",
            Assert.Single(CustomerCreator.Validate(request)));
    }

    [Fact]
    public void CreateWritesTrueOnly()
    {
        Assert.True(CustomerTradeCreditRules.ValueToCreate(Company(allowTradeCredit: true)));
        // false or no field: nothing is written, the card keeps what Nexo gives a new contractor, as before.
        Assert.Null(CustomerTradeCreditRules.ValueToCreate(Company(allowTradeCredit: false)));
        Assert.Null(CustomerTradeCreditRules.ValueToCreate(
            JsonSerializer.Deserialize<CreateCustomerRequest>("{\"shortName\":\"Firma ABC\"}", Web)!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpdateAcceptsAllowTradeCreditEitherWay(bool value)
    {
        var request = new UpdateCustomerRequest { AllowTradeCredit = value };

        Assert.Empty(CustomerUpdateRules.UnsupportedFields(request));
    }

    [Fact]
    public void UpdateBindsFalseAsAValueAndNoFieldAsNone()
    {
        var withFalse = JsonSerializer.Deserialize<UpdateCustomerRequest>("{\"allowTradeCredit\":false}", Web)!;
        var without = JsonSerializer.Deserialize<UpdateCustomerRequest>("{\"shortName\":\"ABC\"}", Web)!;

        Assert.False(withFalse.AllowTradeCredit);
        Assert.Null(without.AllowTradeCredit);
    }

    [Fact]
    public void UpdateStillRefusesEveryOtherUnwrittenField()
    {
        var request = new UpdateCustomerRequest { AllowTradeCredit = true, TradeCreditLimit = 5000m, SUN = "x", DocumentBlock = true };

        Assert.Equal(new[] { "sun", "documentBlock" }, CustomerUpdateRules.UnsupportedFields(request));
    }

    [Fact]
    public void TheUpdateRefusalGivesTheReasonAndListsTheWritableFields()
    {
        var refusal = CustomerUpdateRules.UnsupportedField("sun");

        Assert.StartsWith("sun: not supported by PUT /api/customers/{id}: Nexo keeps Podmiot.SUN read-only", refusal);
        Assert.EndsWith($"(writable: {string.Join(", ", CustomerUpdateRules.WritableFields)})", refusal);
        Assert.Contains("tradeCreditLimit", CustomerUpdateRules.WritableFields);
    }

    [Fact]
    public void AValueHeldBeforeTheSavePasses()
    {
        Assert.Null(CustomerTradeCreditRules.NotHeldBeforeSave(requested: true, held: true));
        Assert.Null(CustomerTradeCreditRules.NotHeldBeforeSave(requested: false, held: false));
    }

    [Fact]
    public void AValueNexoDidNotTakeIsRefusedBeforeTheSave()
    {
        Assert.Equal("allowTradeCredit: Nexo holds false after the change, the request true; nothing was saved.",
            CustomerTradeCreditRules.NotHeldBeforeSave(requested: true, held: false));
    }

    [Fact]
    public void TheValueReadBackAfterTheSaveIsCompared()
    {
        Assert.Null(CustomerTradeCreditRules.NotKeptAfterSave(77, requested: true, saved: true));
        Assert.Equal(
            "allowTradeCredit: contractor 77 was saved, but Nexo keeps false (the request true); check ZezwalajNaKredytKupiecki in Subiekt and send PUT /api/customers/77 again.",
            CustomerTradeCreditRules.NotKeptAfterSave(77, requested: true, saved: false));
        Assert.Equal(
            "allowTradeCredit: contractor 77 was saved, but Nexo keeps no value (the request false); check ZezwalajNaKredytKupiecki in Subiekt and send PUT /api/customers/77 again.",
            CustomerTradeCreditRules.NotKeptAfterSave(77, requested: false, saved: null));
    }

    [Fact]
    public void ReadBackAndSetterFailuresAreNamed()
    {
        Assert.Equal("allowTradeCredit: contractor 77 was saved, but reading the value back failed (timeout); check it with GET /api/customers/77.",
            CustomerTradeCreditRules.ReadBackFailed(77, "timeout"));
        Assert.Equal("allowTradeCredit: Nexo rejected the value (locked).", CustomerTradeCreditRules.Rejected("locked"));
    }

    [Fact]
    public void TheCapabilityListsCreateAndUpdate()
    {
        Assert.Equal(new[] { "create", "update" }, CustomerTradeCreditRules.SupportedOperations);
    }
}
