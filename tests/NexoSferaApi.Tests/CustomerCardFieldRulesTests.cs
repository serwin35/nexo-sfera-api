using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Action = NexoSferaApi.Helpers.CustomerCardFieldRules.BankAccountAction;
using Account = NexoSferaApi.Helpers.CustomerCardFieldRules.CardAccount;

namespace NexoSferaApi.Tests;

/// <summary>
/// The contractor card fields of <c>PUT</c> and <c>POST /api/customers</c> without the SDK
/// (<see cref="CustomerCardFieldRules"/>): request checks, checks against the card, the bank account plan, and the
/// comparison before and after <c>Zapisz()</c>.
/// </summary>
public class CustomerCardFieldRulesTests
{
    private const string Nrb = "61109010140000071219812874";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static UpdateCustomerRequest Update(string json) => JsonSerializer.Deserialize<UpdateCustomerRequest>(json, Web)!;

    private static CreateCustomerRequest Create(string json) => JsonSerializer.Deserialize<CreateCustomerRequest>(json, Web)!;

    private static (CustomerCardFieldRules.CardFields Fields, List<string> Errors) FromUpdate(string json)
    {
        var errors = new List<string>();
        return (CustomerCardFieldRules.FromUpdate(Update(json), errors), errors);
    }

    [Fact]
    public void NoCardFieldIsNoWrite()
    {
        var (fields, errors) = FromUpdate("""{"shortName":"ABC","allowTradeCredit":true}""");

        Assert.Empty(errors);
        Assert.False(fields.Writes);
    }

    [Fact]
    public void EveryFieldIsTakenAsSent()
    {
        var (fields, errors) = FromUpdate("""
            {"bankAccount":"PL61 1090 1014 0000 0712 1981 2874","paymentTermSales":0,"paymentTermPurchase":999,
             "tradeCreditLimit":0,"maxCreditPaymentTerm":45,"alwaysUseEuVat":false,"vatDeductible":false,
             "agriculturalProducer":true,"displayMessage":false,"messageText":"  Tylko przedpłata  ","notes":" Z ILUO ",
             "isOneTime":true,"loyaltyProgramParticipant":true}
            """);

        Assert.Empty(errors);
        Assert.True(fields.Writes);
        Assert.Equal(Nrb, fields.BankAccount);
        Assert.Equal(0, fields.PaymentTermSales);
        Assert.Equal(999, fields.PaymentTermPurchase);
        Assert.Equal(0m, fields.TradeCreditLimit);
        Assert.Equal(45, fields.MaxCreditPaymentTerm);
        Assert.False(fields.AlwaysUseEuVat);
        Assert.False(fields.VatDeductible);
        Assert.True(fields.AgriculturalProducer);
        Assert.False(fields.DisplayMessage);
        Assert.Equal("Tylko przedpłata", fields.MessageText);
        Assert.Equal("Z ILUO", fields.Notes);
        Assert.True(fields.IsOneTime);
        Assert.True(fields.LoyaltyProgramParticipant);
        Assert.Null(fields.IsEuTaxpayer);
        Assert.Null(fields.CreditLimitCurrency);
    }

    [Fact]
    public void AVatinIsNormalisedAndMakesTheCardAnEuTaxpayer()
    {
        var (fields, errors) = FromUpdate("""{"euTaxId":" de 123.456-789 "}""");

        Assert.Empty(errors);
        Assert.Equal("DE123456789", fields.EuTaxId);
        Assert.True(fields.IsEuTaxpayer);
    }

    [Theory]
    [InlineData("""{"euTaxId":"  "}""", "euTaxId: must not be blank; omit it when there is no VATIN to set.")]
    [InlineData("""{"euTaxId":"123456789"}""", "euTaxId: a VATIN starts with the two letters of its country (\"123456789\").")]
    [InlineData("""{"euTaxId":"DE/123"}""", "euTaxId: only letters, digits, spaces, '-' and '.' are allowed (\"DE/123\").")]
    [InlineData("""{"euTaxId":"DE123456789012345678901"}""", "euTaxId: at most 20 letters and digits.")]
    [InlineData("""{"euTaxId":"DE123456789","isEuTaxpayer":false}""", "isEuTaxpayer: false contradicts euTaxId; a VATIN makes the card an EU taxpayer (Podmiot.PodatnikUE).")]
    [InlineData("""{"paymentTermSales":-1}""", "paymentTermSales: from 0 to 999 days.")]
    [InlineData("""{"paymentTermPurchase":1000}""", "paymentTermPurchase: from 0 to 999 days.")]
    [InlineData("""{"maxCreditPaymentTerm":-5}""", "maxCreditPaymentTerm: from 0 to 999 days.")]
    [InlineData("""{"tradeCreditLimit":-0.01}""", "tradeCreditLimit: from 0 to 999999999999.99.")]
    [InlineData("""{"tradeCreditLimit":1000000000000}""", "tradeCreditLimit: from 0 to 999999999999.99.")]
    [InlineData("""{"tradeCreditLimit":10.005}""", "tradeCreditLimit: at most 2 decimal places.")]
    [InlineData("""{"messageText":" "}""", "messageText: must not be blank; omit it to keep the current value.")]
    [InlineData("""{"notes":""}""", "notes: must not be blank; omit it to keep the current value.")]
    [InlineData("""{"bankAccount":"61109010140000071219812875"}""", "bankAccount: 61109010140000071219812875 is not a valid Polish account number (NRB check digits).")]
    public void ABadValueIsRefusedWithItsField(string json, string error)
    {
        var (_, errors) = FromUpdate(json);

        Assert.Equal(error, Assert.Single(errors));
    }

    [Fact]
    public void TooLongTextIsRefused()
    {
        var errors = new List<string>();
        CustomerCardFieldRules.FromUpdate(new UpdateCustomerRequest
        {
            MessageText = new string('m', CustomerCardFieldRules.MaxMessageLength + 1),
            Notes = new string('n', CustomerCardFieldRules.MaxNotesLength + 1),
        }, errors);

        Assert.Equal(new[] { "messageText: at most 2000 characters.", "notes: at most 256 characters." }, errors);
    }

    [Fact]
    public void CreateWritesOnlyWhatDiffersFromANewCard()
    {
        var errors = new List<string>();
        var defaults = CustomerCardFieldRules.FromCreate(Create("""{"shortName":"ABC"}"""), errors);

        Assert.Empty(errors);
        Assert.False(defaults.Writes);

        var changed = CustomerCardFieldRules.FromCreate(Create("""
            {"shortName":"ABC","bankAccount":"PL61109010140000071219812874","paymentTermSales":14,"tradeCreditLimit":2500,
             "maxCreditPaymentTerm":30,"alwaysUseEuVat":true,"vatDeductible":false,"agriculturalProducer":true,
             "displayMessage":true,"messageText":"Uwaga","loyaltyProgramParticipant":true,"notes":"x","isOneTime":true}
            """), errors);

        Assert.Empty(errors);
        Assert.Equal(Nrb, changed.BankAccount);
        Assert.Equal(14, changed.PaymentTermSales);
        Assert.Equal(2500m, changed.TradeCreditLimit);
        Assert.Equal(30, changed.MaxCreditPaymentTerm);
        Assert.True(changed.AlwaysUseEuVat);
        Assert.False(changed.VatDeductible);
        Assert.True(changed.AgriculturalProducer);
        Assert.True(changed.DisplayMessage);
        Assert.Equal("Uwaga", changed.MessageText);
        Assert.True(changed.LoyaltyProgramParticipant);
        // POST writes notes, isOneTime and the VATIN itself, as before.
        Assert.Null(changed.Notes);
        Assert.Null(changed.IsOneTime);
        Assert.Null(changed.EuTaxId);
    }

    [Fact]
    public void CreateValidatesTheCardFieldsAgainstTheRequest()
    {
        Assert.Equal(
            "bankAccount: 3 digits is not a Polish account number (NRB: 26 digits); send an IBAN for a foreign account.",
            Assert.Single(CustomerCreator.Validate(Create("""
                {"shortName":"ABC","alwaysUseEuVat":true,"displayMessage":true,"bankAccount":"123"}
                """))));
        Assert.Equal(new[]
        {
            "alwaysUseEuVat: the card has no VATIN to use (Podmiot.NIPUE); send euTaxId too.",
            "displayMessage: the card has no message text (Podmiot.TekstKomunikatu); send messageText too.",
        }, CustomerCreator.Validate(Create("""{"shortName":"ABC","alwaysUseEuVat":true,"displayMessage":true}""")));
        Assert.Empty(CustomerCreator.Validate(Create("""
            {"shortName":"ABC","euTaxId":"DE123456789","alwaysUseEuVat":true,"displayMessage":true,"messageText":"Uwaga"}
            """)));
    }

    [Fact]
    public void CreateGivesOneMessageForABlankMessageText()
    {
        Assert.Equal("messageText: must not be blank; omit it to keep the current value.",
            Assert.Single(CustomerCreator.Validate(Create("""{"shortName":"ABC","displayMessage":true,"messageText":"  "}"""))));
        Assert.Equal("euTaxId: must not be blank; omit it when there is no VATIN to set.",
            Assert.Single(CustomerCreator.Validate(Create("""{"shortName":"ABC","alwaysUseEuVat":true,"euTaxId":" "}"""))));
    }

    [Fact]
    public void CreateChecksTheVatinAsUpdateDoes()
    {
        Assert.Equal("euTaxId: a VATIN starts with the two letters of its country (\"123456789\").",
            Assert.Single(CustomerCreator.Validate(Create("""{"shortName":"ABC","euTaxId":"123456789"}"""))));
        Assert.Empty(CustomerCreator.Validate(Create("""{"shortName":"ABC","euTaxId":"de 123 456 789"}""")));
    }

    [Fact]
    public void AnEuTaxpayerNeedsAVatinOnTheCardOrInTheRequest()
    {
        var fields = new CustomerCardFieldRules.CardFields { IsEuTaxpayer = true };

        Assert.Equal(
            "isEuTaxpayer: Nexo requires a VATIN on an EU taxpayer (JestPodatnikiemUEWPowiazaniuZNIPUEBlad) and the card has none; send euTaxId too.",
            Assert.Single(CustomerCardFieldRules.CardStateRefusals(fields, cardVatin: " ", cardMessageText: null)));
        Assert.Empty(CustomerCardFieldRules.CardStateRefusals(fields, cardVatin: "DE123456789", cardMessageText: null));
        Assert.Empty(CustomerCardFieldRules.CardStateRefusals(
            new CustomerCardFieldRules.CardFields { IsEuTaxpayer = true, EuTaxId = "DE123456789" }, cardVatin: null, cardMessageText: null));
    }

    [Fact]
    public void TheEuTaxpayerFlagIsNotClearedUnderAVatin()
    {
        var fields = new CustomerCardFieldRules.CardFields { IsEuTaxpayer = false };

        Assert.StartsWith("isEuTaxpayer: the card holds VATIN DE123456789",
            Assert.Single(CustomerCardFieldRules.CardStateRefusals(fields, cardVatin: "DE123456789", cardMessageText: null)));
        Assert.Empty(CustomerCardFieldRules.CardStateRefusals(fields, cardVatin: null, cardMessageText: null));
    }

    [Fact]
    public void AMessageIsShownOnlyWithText()
    {
        var show = new CustomerCardFieldRules.CardFields { DisplayMessage = true };

        Assert.Single(CustomerCardFieldRules.CardStateRefusals(show, cardVatin: null, cardMessageText: "  "));
        Assert.Empty(CustomerCardFieldRules.CardStateRefusals(show, cardVatin: null, cardMessageText: "Tylko przedpłata"));
        Assert.Empty(CustomerCardFieldRules.CardStateRefusals(
            new CustomerCardFieldRules.CardFields { DisplayMessage = true, MessageText = "Uwaga" }, cardVatin: null, cardMessageText: null));
        Assert.Empty(CustomerCardFieldRules.CardStateRefusals(
            new CustomerCardFieldRules.CardFields { DisplayMessage = false }, cardVatin: null, cardMessageText: null));
    }

    [Fact]
    public void ANewNumberIsAdded()
    {
        var plan = CustomerCardFieldRules.PlanBankAccount(Nrb, new[]
        {
            new Account("10 1050 0099 7603 1234 5678 9123", Active: true, Main: true),
        });

        Assert.Equal(new CustomerCardFieldRules.BankAccountPlan(Action.Add, -1, false), plan);
        Assert.Equal(Action.Add, CustomerCardFieldRules.PlanBankAccount(Nrb, Array.Empty<Account>()).Action);
    }

    [Fact]
    public void TheMainAccountWithTheNumberStays()
    {
        var plan = CustomerCardFieldRules.PlanBankAccount(Nrb, new[]
        {
            new Account("PL61 1090 1014 0000 0712 1981 2874", Active: false, Main: false),
            new Account("61 1090 1014 0000 0712 1981 2874", Active: true, Main: true),
        });

        Assert.Equal(new CustomerCardFieldRules.BankAccountPlan(Action.AlreadyMain, 1, false), plan);
    }

    [Fact]
    public void AnInactiveMainAccountWithTheNumberIsReactivated()
    {
        var plan = CustomerCardFieldRules.PlanBankAccount(Nrb, new[] { new Account(Nrb, Active: false, Main: true) });

        Assert.Equal(new CustomerCardFieldRules.BankAccountPlan(Action.AlreadyMain, 0, true), plan);
    }

    [Fact]
    public void AnActiveAccountWithTheNumberBecomesMainBeforeAnInactiveOne()
    {
        var plan = CustomerCardFieldRules.PlanBankAccount(Nrb, new[]
        {
            new Account("10105000997603123456789123", Active: true, Main: true),
            new Account(Nrb, Active: false, Main: false),
            new Account("PL" + Nrb, Active: true, Main: false),
        });

        Assert.Equal(new CustomerCardFieldRules.BankAccountPlan(Action.MakeMain, 2, false), plan);
    }

    [Fact]
    public void AnInactiveAccountWithTheNumberIsReactivatedAndBecomesMain()
    {
        var plan = CustomerCardFieldRules.PlanBankAccount(Nrb, new[]
        {
            new Account("10105000997603123456789123", Active: true, Main: true),
            new Account(Nrb, Active: false, Main: false),
        });

        Assert.Equal(new CustomerCardFieldRules.BankAccountPlan(Action.MakeMain, 1, true), plan);
    }

    [Fact]
    public void ASecondAccountIsRefusedWhenTheOnlyOneIsNotMain()
    {
        // Nexo's RachunekOfWlascicielAdded reads RachunekPodstawowy.Aktywny when the card reaches two accounts.
        var plan = CustomerCardFieldRules.PlanBankAccount(Nrb, new[] { new Account("10 1050 0099 7603 1234 5678 9123", Active: true, Main: false) });

        Assert.Equal(Action.Add, plan.Action);
        Assert.Equal(
            "bankAccount: the card's only bank account (10105000997603123456789123) is not its main account, and Nexo fails " +
            "when a second account is added to such a card (RachunekBankowyPart.RachunekOfWlascicielAdded). Send that " +
            "account's number first to make it the main one, or set the main account in Subiekt; nothing was saved.",
            plan.Refusal);
    }

    [Fact]
    public void OtherCardsWithoutAMainAccountAreNotRefused()
    {
        // Promoting the only account is what the refusal suggests.
        Assert.Null(CustomerCardFieldRules.PlanBankAccount(Nrb, new[] { new Account(Nrb, Active: true, Main: false) }).Refusal);
        // A first account becomes main in Nexo itself; from the third on Nexo does not read the main account.
        Assert.Null(CustomerCardFieldRules.PlanBankAccount(Nrb, Array.Empty<Account>()).Refusal);
        Assert.Null(CustomerCardFieldRules.PlanBankAccount(Nrb, new[]
        {
            new Account("10105000997603123456789123", Active: true, Main: false),
            new Account("PL10105000997603123456789124", Active: true, Main: false),
        }).Refusal);
        Assert.Null(CustomerCardFieldRules.PlanBankAccount(Nrb, new[] { new Account("10105000997603123456789123", Active: false, Main: true) }).Refusal);
    }

    [Fact]
    public void AccountsWithoutANumberNeverMatch()
    {
        var plan = CustomerCardFieldRules.PlanBankAccount(Nrb, new[] { new Account(null, Active: true, Main: true) });

        Assert.Equal(Action.Add, plan.Action);
    }

    [Fact]
    public void ValuesHeldAsWrittenPass()
    {
        var expected = new CustomerCardFieldRules.CardFields
        {
            BankAccount = Nrb,
            PaymentTermSales = 14,
            TradeCreditLimit = 5000m,
            CreditLimitCurrency = "PLN",
            EuTaxId = "DE123456789",
            IsEuTaxpayer = true,
            MessageText = "Uwaga",
            DisplayMessage = true,
            Notes = "Z ILUO",
            VatDeductible = false,
        };
        var held = new CustomerCardFieldRules.CardFields
        {
            BankAccount = "61 1090 1014 0000 0712 1981 2874",
            PaymentTermSales = 14,
            TradeCreditLimit = 5000.00m,
            CreditLimitCurrency = "pln",
            EuTaxId = "de 123456789",
            IsEuTaxpayer = true,
            MessageText = " Uwaga ",
            DisplayMessage = true,
            Notes = "Z ILUO",
            VatDeductible = false,
            // Not written: whatever the card holds does not matter.
            PaymentTermPurchase = 30,
            IsOneTime = true,
        };

        Assert.Empty(CustomerCardFieldRules.Mismatches(expected, held));
    }

    [Fact]
    public void EveryValueNotHeldIsNamed()
    {
        var expected = new CustomerCardFieldRules.CardFields
        {
            BankAccount = Nrb,
            PaymentTermSales = 14,
            TradeCreditLimit = 5000m,
            MaxCreditPaymentTerm = 30,
            CreditLimitCurrency = "PLN",
            Notes = "Z ILUO",
            LoyaltyProgramParticipant = true,
        };
        var held = new CustomerCardFieldRules.CardFields
        {
            BankAccount = "10105000997603123456789123",
            TradeCreditLimit = 0m,
            MaxCreditPaymentTerm = 30,
            Notes = "inna",
            LoyaltyProgramParticipant = false,
        };

        Assert.Equal(new[]
        {
            new CustomerUpdateRules.Mismatch("bankAccount", $"\"{Nrb}\"", "\"10105000997603123456789123\""),
            new CustomerUpdateRules.Mismatch("paymentTermSales", "14", "no value"),
            new CustomerUpdateRules.Mismatch("tradeCreditLimit", "5000.00", "0.00"),
            new CustomerUpdateRules.Mismatch("tradeCreditLimit (currency)", "\"PLN\"", "no value"),
            new CustomerUpdateRules.Mismatch("notes", "\"Z ILUO\"", "\"inna\""),
            new CustomerUpdateRules.Mismatch("loyaltyProgramParticipant", "true", "false"),
        }, CustomerCardFieldRules.Mismatches(expected, held));
    }

    [Fact]
    public void LineEndsDoNotMakeAMismatch()
    {
        var expected = new CustomerCardFieldRules.CardFields { MessageText = "Tylko przedpłata\nod 2027", Notes = "a\r\nb" };
        var held = new CustomerCardFieldRules.CardFields { MessageText = "Tylko przedpłata\r\nod 2027\r\n", Notes = "a\rb" };

        Assert.Empty(CustomerCardFieldRules.Mismatches(expected, held));
        Assert.Equal("a\nb", CustomerCardFieldRules.ComparableText(" a\r\nb\r "));
        Assert.Single(CustomerCardFieldRules.Mismatches(expected,
            new CustomerCardFieldRules.CardFields { MessageText = "Tylko przedpłata od 2027", Notes = "a\nb" }));
    }

    [Fact]
    public void AMismatchReadsAsTheOtherCustomerFields()
    {
        var mismatch = Assert.Single(CustomerCardFieldRules.Mismatches(
            new CustomerCardFieldRules.CardFields { VatDeductible = false },
            new CustomerCardFieldRules.CardFields { VatDeductible = true }));

        Assert.Equal("vatDeductible: Nexo holds true after the change, the request false; nothing was saved.",
            CustomerUpdateRules.NotHeldBeforeSave(mismatch));
    }

    [Theory]
    [InlineData("de 123.456-789", "DE123456789")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void AVatinComparesByLettersAndDigits(string? vatin, string? key)
    {
        Assert.Equal(key, CustomerCardFieldRules.NormalizeVatin(vatin));
    }
}
