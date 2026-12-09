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
            new[] { "shortName", "fullName", "nip", "regon", "allowTradeCredit", "email", "phone", "website", "address", "isActive" },
            CustomerUpdateRules.WritableFields);
    }

    [Fact]
    public void FieldsNotWrittenAreStillRefused()
    {
        var request = Parse("""{"euTaxId":"DE1","isOneTime":true,"bankAccount":"PL1","documentBlock":true}""");

        Assert.Equal(new[] { "euTaxId", "isOneTime", "bankAccount", "documentBlock" }, CustomerUpdateRules.UnsupportedFields(request));
        Assert.Equal(4, CustomerUpdateRules.Validate(request).Count(e => e.Contains("not supported by PUT")));
    }

    [Fact]
    public void AnAbsentFieldIsNotTouched()
    {
        var request = Parse("""{"shortName":"ABC"}""");

        Assert.Null(request.Email);
        Assert.Null(request.IsActive);
        Assert.Null(request.Address);
        Assert.False(CustomerUpdateRules.Expected(request, createsAddress: false).Writes);
    }

    [Fact]
    public void FalseIsAValueForIsActive()
    {
        var expected = CustomerUpdateRules.Expected(Parse("""{"isActive":false}"""), createsAddress: false);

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
            "address: send at least one field (street, buildingNumber, apartmentNumber, city, postalCode, country).",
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
        Assert.Null(CustomerUpdateRules.Expected(new UpdateCustomerRequest { NIP = "" }, createsAddress: false).Nip);
    }

    [Fact]
    public void ANewAddressNeedsCityAndPostalCode()
    {
        var streetOnly = new UpdateAddressRequest { Street = "Polna 1" };
        var cityAndCode = new UpdateAddressRequest { City = "Łódź", PostalCode = "90-001" };

        Assert.Null(CustomerUpdateRules.NewAddressDetailsMissing(streetOnly, addressExists: true, detailsExist: true));
        Assert.Equal("address: the card has no main address; send city and postalCode (country defaults to Polska).",
            CustomerUpdateRules.NewAddressDetailsMissing(streetOnly, addressExists: false, detailsExist: false));
        Assert.Equal("address: the main address has no details in Nexo (lines only); send city and postalCode with the other fields.",
            CustomerUpdateRules.NewAddressDetailsMissing(streetOnly, addressExists: true, detailsExist: false));
        Assert.Null(CustomerUpdateRules.NewAddressDetailsMissing(cityAndCode, addressExists: false, detailsExist: false));
    }

    [Fact]
    public void TheExpectedValuesAreTrimmedAndTheNipIsItsKey()
    {
        var expected = CustomerUpdateRules.Expected(new UpdateCustomerRequest
        {
            NIP = "PL 123-456-78-90",
            Email = " biuro@firma.pl ",
            Address = new UpdateAddressRequest { Street = " Polna ", City = "Łódź" },
        }, createsAddress: false);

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

        Assert.Equal("Polska", CustomerUpdateRules.Expected(request, createsAddress: true).Country);
        request.Address.Country = "Niemcy";
        Assert.Equal("Niemcy", CustomerUpdateRules.Expected(request, createsAddress: true).Country);
        Assert.Null(CustomerUpdateRules.Expected(new UpdateCustomerRequest { Email = "a@b.pl" }, createsAddress: true).Country);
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
        var held = new CustomerUpdateRules.CardValues { IsActive = true, Email = "Biuro@firma.pl", Phone = null, Country = "Polska" };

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
            "email: Nexo holds \"Biuro@firma.pl\" after the change, the request \"biuro@firma.pl\"; nothing was saved.",
            CustomerUpdateRules.NotHeldBeforeSave(mismatches[1]));
    }

    [Fact]
    public void AFailedReadBackIsNamed()
    {
        Assert.Equal(
            "contractor 77 was saved, but reading the written fields back failed (timeout); check it with GET /api/customers/77.",
            CustomerUpdateRules.ReadBackFailed(77, "timeout"));
    }
}
