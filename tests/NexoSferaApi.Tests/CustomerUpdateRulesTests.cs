using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>PUT /api/customers/{id}</c> without the SDK (<see cref="CustomerUpdateRules"/>): which fields it writes, the request
/// checks, the values it expects on the card, and the comparison before and after <c>Zapisz()</c>.
/// </summary>
public class CustomerUpdateRulesTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static UpdateCustomerRequest Parse(string json) => JsonSerializer.Deserialize<UpdateCustomerRequest>(json, Web)!;

    [Fact]
    public void ContactsAddressAndActiveFlagAreWritable()
    {
        var request = Parse("""
            {"email":"biuro@firma.pl","phone":"+48 600 100 200","website":"https://firma.pl",
             "address":{"street":"Polna","city":"Łódź","postalCode":"90-001","country":"Polska"},"isActive":false}
            """);

        Assert.Empty(CustomerUpdateRules.UnsupportedFields(request));
        Assert.Empty(CustomerUpdateRules.Validate(request));
        Assert.Equal(
            new[]
            {
                "shortName", "fullName", "nip", "regon", "allowTradeCredit", "email", "phone", "website", "address", "isActive",
                "bankAccount", "paymentTermSales", "paymentTermPurchase", "tradeCreditLimit", "maxCreditPaymentTerm", "euTaxId",
                "isEuTaxpayer", "alwaysUseEuVat", "vatDeductible", "agriculturalProducer", "displayMessage", "messageText",
                "notes", "isOneTime", "loyaltyProgramParticipant",
            },
            CustomerUpdateRules.WritableFields);
    }

    [Fact]
    public void TheCardFieldsAreWritable()
    {
        var request = Parse("""
            {"bankAccount":"61 1090 1014 0000 0712 1981 2874","paymentTermSales":14,"paymentTermPurchase":30,
             "tradeCreditLimit":5000.50,"maxCreditPaymentTerm":60,"euTaxId":"DE 123456789","isEuTaxpayer":true,
             "alwaysUseEuVat":true,"vatDeductible":false,"agriculturalProducer":false,"displayMessage":true,
             "messageText":"Płatność tylko przelewem","notes":"Z ILUO","isOneTime":false,"loyaltyProgramParticipant":false}
            """);

        Assert.Empty(CustomerUpdateRules.UnsupportedFields(request));
        Assert.Empty(CustomerUpdateRules.Validate(request));
    }

    [Fact]
    public void FieldsNotWrittenAreStillRefused()
    {
        var request = Parse("""{"sun":"X","contractorType":1,"bankName":"mBank","documentBlock":true}""");

        Assert.Equal(new[] { "sun", "contractorType", "bankName", "documentBlock" }, CustomerUpdateRules.UnsupportedFields(request));
        Assert.Equal(4, CustomerUpdateRules.Validate(request).Count(e => e.Contains("not supported by PUT")));
    }

    [Fact]
    public void ValidateChecksTheCardFields()
    {
        var errors = CustomerUpdateRules.Validate(Parse("""{"bankAccount":"61 1090 1014 0000 0712 1981 2875","paymentTermSales":-1}"""));

        Assert.Equal(new[]
        {
            "bankAccount: 61109010140000071219812875 is not a valid Polish account number (NRB check digits).",
            "paymentTermSales: from 0 to 999 days.",
        }, errors);
    }

    [Fact]
    public void UnknownFieldsAreRefusedNotDropped()
    {
        var request = Parse("""{"shortName":"ABC","validate_only":true,"bankName2":"x","address":{"city":"Łódź","zip":"90-001"}}""");

        Assert.Equal(new[] { "validate_only", "bankName2", "address.zip" }, CustomerUpdateRules.UnknownFields(request));
        var errors = CustomerUpdateRules.Validate(request);
        Assert.Equal(3, errors.Count);
        Assert.StartsWith("validate_only: unknown field; PUT /api/customers/{id} takes shortName, ", errors[0]);
        Assert.Contains("loyaltyProgramParticipant, validateOnly (and refuses sun, contractorType, bankName, documentBlock).", errors[0]);
        Assert.Equal("address.zip: unknown field; the address takes street, buildingNumber, apartmentNumber, city, postalCode, " +
                     "postOffice, country.", errors[2]);
    }

    [Fact]
    public void KnownFieldsBindInAnyLetterCase()
    {
        var request = Parse("""{"ValidateOnly":true,"NIP":"1234567890","Address":{"City":"Łódź"}}""");

        Assert.True(request.ValidateOnly);
        Assert.Empty(CustomerUpdateRules.UnknownFields(request));
    }

    [Fact]
    public void ValidateOnlyDefaultsToFalse()
    {
        Assert.False(Parse("""{"shortName":"ABC"}""").ValidateOnly);
        Assert.True(Parse("""{"shortName":"ABC","validateOnly":true}""").ValidateOnly);
    }

    [Fact]
    public void AnAbsentFieldIsNotTouched()
    {
        var request = Parse("""{"shortName":"ABC"}""");

        Assert.Null(request.Email);
        Assert.Null(request.IsActive);
        Assert.Null(request.Address);
        Assert.False(CustomerUpdateRules.Expected(request, addressBefore: CustomerUpdateRules.AddressState.Details).Writes);
    }

    [Fact]
    public void FalseIsAValueForIsActive()
    {
        var expected = CustomerUpdateRules.Expected(Parse("""{"isActive":false}"""), addressBefore: CustomerUpdateRules.AddressState.Details);

        Assert.False(expected.IsActive);
        Assert.True(expected.Writes);
    }

    [Fact]
    public void BlankContactsAreRefusedNotCleared()
    {
        var errors = CustomerUpdateRules.Validate(new UpdateCustomerRequest { Email = " ", Phone = "", Website = new string('w', 257) });

        Assert.Equal(new[]
        {
            "email: must not be blank; omit it to keep the current value.",
            "phone: must not be blank; omit it to keep the current value.",
            "website: at most 256 characters.",
        }, errors);
    }

    [Fact]
    public void AnEmptyOrBlankAddressIsRefused()
    {
        Assert.Equal(
            "address: send at least one field (street, buildingNumber, apartmentNumber, city, postalCode, postOffice, country).",
            Assert.Single(CustomerUpdateRules.Validate(Parse("""{"address":{}}"""))));
        Assert.Equal(
            new[] { "address.city: must not be blank; omit it to keep the current value.", "address.postalCode: at most 10 characters." },
            CustomerUpdateRules.Validate(new UpdateCustomerRequest { Address = new UpdateAddressRequest { City = "  ", PostalCode = "12345678901" } }));
    }

    [Fact]
    public void ABlankNipIsRefusedAndAnEmptyOneIsIgnoredAsBefore()
    {
        Assert.Equal("nip: must not be blank; omit it to keep the current NIP.",
            Assert.Single(CustomerUpdateRules.Validate(new UpdateCustomerRequest { NIP = " - " })));
        Assert.Empty(CustomerUpdateRules.Validate(new UpdateCustomerRequest { NIP = "" }));
        Assert.Null(CustomerUpdateRules.Expected(new UpdateCustomerRequest { NIP = "" }, addressBefore: CustomerUpdateRules.AddressState.Details).Nip);
    }

    [Fact]
    public void ANewAddressNeedsCityAndPostalCode()
    {
        var streetOnly = new UpdateAddressRequest { Street = "Polna 1" };
        var cityAndCode = new UpdateAddressRequest { City = "Łódź", PostalCode = "90-001" };

        Assert.Null(CustomerUpdateRules.AddressRefusal(streetOnly, CustomerUpdateRules.AddressState.Details, null));
        Assert.Equal("address: the card has no main address; send city and postalCode (country defaults to Polska).",
            CustomerUpdateRules.AddressRefusal(streetOnly, CustomerUpdateRules.AddressState.None, null));
        Assert.Null(CustomerUpdateRules.AddressRefusal(cityAndCode, CustomerUpdateRules.AddressState.None, null));
    }

    private const string LinesRefusal =
        "writing details rewrites the lines from the details alone, so send the whole address: buildingNumber, city and " +
        "postalCode, and street, apartmentNumber and postOffice when the address has them. Nothing was saved.";

    [Theory]
    [InlineData("Długa", null, "Łódź", "90-001")]
    [InlineData("Długa", "5", null, "90-001")]
    [InlineData("Długa", "5", "Łódź", null)]
    public void AnAddressHeldAsLinesIsReplacedOnlyWhole(string? street, string? building, string? city, string? postalCode)
    {
        // "ul. Długa 5 m. 3" lives only in the lines: details from a partial request would make Nexo rewrite the lines
        // without it, and the checks of the sent fields would not notice.
        var partial = new UpdateAddressRequest { Street = street, BuildingNumber = building, City = city, PostalCode = postalCode };

        Assert.Equal(
            "address: the main address is held as lines in Nexo (\"ul. Długa 5 m. 3, 90-001 Łódź\"); " + LinesRefusal,
            CustomerUpdateRules.AddressRefusal(partial, CustomerUpdateRules.AddressState.Lines, " ul. Długa 5 m. 3, 90-001 Łódź "));
    }

    [Fact]
    public void AWholeAddressReplacesLinesAndExpectsTheUnsentPartsEmpty()
    {
        var whole = new UpdateAddressRequest { Street = "Długa", BuildingNumber = "5", City = "Łódź", PostalCode = "90-001" };
        var request = new UpdateCustomerRequest { Address = whole };

        Assert.Null(CustomerUpdateRules.AddressRefusal(whole, CustomerUpdateRules.AddressState.Lines, "ul. Długa 5 m. 3, 90-001 Łódź"));
        var replaced = CustomerUpdateRules.Expected(request, CustomerUpdateRules.AddressState.Lines);
        Assert.Equal(string.Empty, replaced.ApartmentNumber);
        Assert.Equal(string.Empty, replaced.PostOffice);
        Assert.Equal("Długa", replaced.Street);
        var partial = CustomerUpdateRules.Expected(request, CustomerUpdateRules.AddressState.Details);
        Assert.Null(partial.ApartmentNumber);
        Assert.Null(partial.PostOffice);

        whole.ApartmentNumber = "3";
        Assert.Equal("3", CustomerUpdateRules.Expected(request, CustomerUpdateRules.AddressState.Lines).ApartmentNumber);
        Assert.Equal("address: the main address is held as lines in Nexo; " + LinesRefusal,
            CustomerUpdateRules.AddressRefusal(new UpdateAddressRequest { City = "Łódź" }, CustomerUpdateRules.AddressState.Lines, null));
    }

    [Fact]
    public void AVillageAddressNeedsNoStreetAndKeepsItsPostOffice()
    {
        // "Wysoka 12, 55-200 Oława": no street, the post office in another town.
        var village = new UpdateAddressRequest { BuildingNumber = "12", City = "Wysoka", PostalCode = "55-200", PostOffice = " Oława " };
        var request = new UpdateCustomerRequest { Address = village };

        Assert.Null(CustomerUpdateRules.AddressRefusal(village, CustomerUpdateRules.AddressState.Lines, "Wysoka 12, 55-200 Oława"));
        Assert.Empty(CustomerUpdateRules.Validate(request));
        var expected = CustomerUpdateRules.Expected(request, CustomerUpdateRules.AddressState.Lines);
        Assert.Equal(string.Empty, expected.Street);
        Assert.Equal("Oława", expected.PostOffice);

        var held = new CustomerUpdateRules.CardValues { BuildingNumber = "12", City = "Wysoka", PostalCode = "55-200", PostOffice = "Olawa" };
        expected.Street = null;
        Assert.Equal(new[] { "address.postOffice" }, CustomerUpdateRules.Mismatches(expected, held).Select(m => m.Field));
    }

    [Fact]
    public void ABlankOrTooLongPostOfficeIsRefused()
    {
        Assert.Equal("address.postOffice: must not be blank; omit it to keep the current value.",
            Assert.Single(CustomerUpdateRules.Validate(new UpdateCustomerRequest { Address = new UpdateAddressRequest { PostOffice = " " } })));
        Assert.Equal("address.postOffice: at most 64 characters.",
            Assert.Single(CustomerUpdateRules.Validate(new UpdateCustomerRequest
            {
                Address = new UpdateAddressRequest { PostOffice = new string('p', 65) },
            })));
    }

    [Fact]
    public void LinesRewrittenFromTheDetailsPass()
    {
        Assert.Null(CustomerUpdateRules.LinesNotRewritten(new[] { "ul. Długa 5/3", "90-001 Łódź" }, "ul. Długa 5/3 ", "90-001 Łódź", null));
        Assert.Null(CustomerUpdateRules.LinesNotRewritten(new[] { "Wysoka 12", "55-200 Oława" }, "Wysoka 12", "55-200 Oława", ""));
    }

    [Fact]
    public void LinesNexoDidNotRewriteAreRefused()
    {
        Assert.Equal(
            "address: Nexo did not rewrite the address lines from the new details (lines \"ul. Długa 5 m. 3 | 90-001 Łódź\", " +
            "the details give \"ul. Długa 5 | 90-001 Łódź\"); nothing was saved. Address details may be filled in by hand for " +
            "this card: correct the address in Subiekt.",
            CustomerUpdateRules.LinesNotRewritten(new[] { "ul. Długa 5", "90-001 Łódź" }, "ul. Długa 5 m. 3", "90-001 Łódź", null));
        Assert.Equal(
            "address: the bridge could not compute the address lines Nexo writes from the details " +
            "(AdresFormatter.NaFormatPocztowy); nothing was saved.",
            CustomerUpdateRules.LinesNotRewritten(null, "ul. Długa 5", "90-001 Łódź", null));
    }

    [Fact]
    public void AnApartmentExpectedEmptyMustBeEmpty()
    {
        var expected = new CustomerUpdateRules.CardValues { ApartmentNumber = string.Empty };

        Assert.Empty(CustomerUpdateRules.Mismatches(expected, new CustomerUpdateRules.CardValues { ApartmentNumber = " " }));
        var left = Assert.Single(CustomerUpdateRules.Mismatches(expected, new CustomerUpdateRules.CardValues { ApartmentNumber = "3" }));
        Assert.Equal("address.apartmentNumber: Nexo holds \"3\" after the change, the request no value; nothing was saved.",
            CustomerUpdateRules.NotHeldBeforeSave(left));
    }

    [Fact]
    public void TheExpectedValuesAreTrimmedAndTheNipIsItsKey()
    {
        var expected = CustomerUpdateRules.Expected(new UpdateCustomerRequest
        {
            NIP = "PL 123-456-78-90",
            Email = " biuro@firma.pl ",
            Address = new UpdateAddressRequest { Street = " Polna ", City = "Łódź" },
        }, addressBefore: CustomerUpdateRules.AddressState.Details);

        Assert.Equal("1234567890", expected.Nip);
        Assert.Equal("biuro@firma.pl", expected.Email);
        Assert.Equal("Polna", expected.Street);
        Assert.Null(expected.PostalCode);
        Assert.Null(expected.Country); // an existing address keeps its country unless one is sent
    }

    [Fact]
    public void ANewAddressExpectsTheDefaultCountry()
    {
        var request = new UpdateCustomerRequest { Address = new UpdateAddressRequest { City = "Łódź", PostalCode = "90-001" } };

        Assert.Equal("Polska", CustomerUpdateRules.Expected(request, addressBefore: CustomerUpdateRules.AddressState.None).Country);
        request.Address.Country = "Niemcy";
        Assert.Equal("Niemcy", CustomerUpdateRules.Expected(request, addressBefore: CustomerUpdateRules.AddressState.None).Country);
        Assert.Null(CustomerUpdateRules.Expected(new UpdateCustomerRequest { Email = "a@b.pl" }, addressBefore: CustomerUpdateRules.AddressState.None).Country);
    }

    [Fact]
    public void HeldValuesThatMatchPass()
    {
        var expected = new CustomerUpdateRules.CardValues { IsActive = false, Email = "biuro@firma.pl", City = "Łódź", Nip = "1234567890" };
        var held = new CustomerUpdateRules.CardValues { IsActive = false, Email = " biuro@firma.pl", City = "Łódź", Nip = "1234567890", Phone = "other" };

        Assert.Empty(CustomerUpdateRules.Mismatches(expected, held));
    }

    [Fact]
    public void TheCountryIsComparedByNameIgnoringCase()
    {
        var expected = new CustomerUpdateRules.CardValues { Country = "polska" };

        Assert.Empty(CustomerUpdateRules.Mismatches(expected, new CustomerUpdateRules.CardValues { Country = "Polska" }));
        Assert.Single(CustomerUpdateRules.Mismatches(expected, new CustomerUpdateRules.CardValues { Country = "Niemcy" }));
    }

    [Fact]
    public void EveryDifferentWrittenValueIsReported()
    {
        var expected = new CustomerUpdateRules.CardValues { IsActive = false, Email = "biuro@firma.pl", Phone = "600", Country = "Niemcy" };
        var held = new CustomerUpdateRules.CardValues { IsActive = true, Email = "kasa@firma.pl", Phone = null, Country = "Polska" };

        var mismatches = CustomerUpdateRules.Mismatches(expected, held);

        Assert.Equal(new[] { "isActive", "email", "phone", "address.country" }, mismatches.Select(m => m.Field));
        Assert.Equal(
            "isActive: Nexo holds true after the change, the request false; nothing was saved.",
            CustomerUpdateRules.NotHeldBeforeSave(mismatches[0]));
        Assert.Equal(
            "phone: contractor 77 was saved, but Nexo keeps no value (the request \"600\"); check the card in Subiekt and " +
            "send PUT /api/customers/77 again.",
            CustomerUpdateRules.NotKeptAfterSave(77, mismatches[2]));
        Assert.Equal(
            "email: Nexo holds \"kasa@firma.pl\" after the change, the request \"biuro@firma.pl\"; nothing was saved.",
            CustomerUpdateRules.NotHeldBeforeSave(mismatches[1]));
    }

    [Fact]
    public void EmailAndWebsiteIgnoreCaseAndPhonesDoNot()
    {
        var expected = new CustomerUpdateRules.CardValues { Email = "biuro@firma.pl", Website = "https://firma.pl", Phone = "600 100 200" };
        var held = new CustomerUpdateRules.CardValues { Email = "Biuro@Firma.PL", Website = "HTTPS://FIRMA.PL", Phone = "600100200" };

        Assert.Equal(new[] { "phone" }, CustomerUpdateRules.Mismatches(expected, held).Select(m => m.Field));
    }

    [Fact]
    public void AFailedReadBackIsNamed()
    {
        Assert.Equal(
            "contractor 77 was saved, but reading the written fields back failed (timeout); check it with GET /api/customers/77.",
            CustomerUpdateRules.ReadBackFailed(77, "timeout"));
    }
}
