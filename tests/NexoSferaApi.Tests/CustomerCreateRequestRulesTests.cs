using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The body of <c>POST /api/customers</c> (<see cref="CustomerCreator.Validate"/>): a JSON property the model does not
/// have is refused by name, as on <c>PUT</c>, and <c>documentBlock: true</c> is refused because Nexo does not use the
/// field. Both used to be accepted while the card was created without them.
/// </summary>
public class CustomerCreateRequestRulesTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static CreateCustomerRequest Parse(string json) => JsonSerializer.Deserialize<CreateCustomerRequest>(json, Web)!;

    [Fact]
    public void AMisspeltFieldIsRefusedByName()
    {
        var errors = CustomerCreator.Validate(Parse("""{"shortName":"Firma ABC","validate_only":true}"""));

        var refusal = Assert.Single(errors);
        Assert.StartsWith("validate_only: unknown field; POST /api/customers takes ", refusal);
        Assert.Contains("shortName", refusal);
        Assert.DoesNotContain("unknownFields", refusal);
    }

    [Fact]
    public void AnUnknownAddressFieldIsRefusedWithItsPath()
    {
        var errors = CustomerCreator.Validate(Parse(
            """{"shortName":"Firma ABC","address":{"city":"Łódź","postalCode":"90-001","flat":"2"}}"""));

        Assert.Equal(
            $"address.flat: unknown field; the address takes {string.Join(", ", CustomerCreator.AddressFields)}.",
            Assert.Single(errors));
    }

    [Fact]
    public void WolfFiresBodyHasOnlyKnownFields()
    {
        // The body WolfFire sends (CodeTronic-co/WF-ChartApp, develop ed5d56da3).
        var errors = CustomerCreator.Validate(Parse("""
            {"symbol":"WF-1","shortName":"Firma ABC","fullName":"Firma ABC sp. z o.o.","email":"biuro@firma.pl",
             "phone":"600100200","isContractor":true,"isActive":true,"isOneTime":false,
             "address":{"street":"Polna","buildingNumber":"1","city":"Łódź","postalCode":"90-001","country":"Polska"},
             "notes":"Z WolfFire"}
            """));

        Assert.Empty(errors);
    }

    [Fact]
    public void TheMigratorsBodyHasOnlyKnownFields()
    {
        // The body of the ILUO migrator (iluo-to-insert, lib/contractor_resolver.py create_from_iluo, main c8a98e7).
        var errors = CustomerCreator.Validate(Parse("""
            {"shortName":"Firma ABC","fullName":"Firma ABC sp. z o.o.","nip":"PL 123-456-32-18","email":"biuro@firma.pl",
             "phone":"600100200","address":{"street":"Polna 1","city":"Łódź","postalCode":"90-001","country":"Polska"},
             "allowTradeCredit":true}
            """));

        Assert.Empty(errors);
    }

    [Fact]
    public void FieldListsAreTheJsonNames()
    {
        Assert.Contains("nip", CustomerCreator.Fields);
        Assert.Contains("documentBlock", CustomerCreator.Fields);
        Assert.Contains("postalCode", CustomerCreator.AddressFields);
        Assert.DoesNotContain("unknownFields", CustomerCreator.Fields);
        Assert.DoesNotContain("unknownFields", CustomerCreator.AddressFields);
    }

    [Fact]
    public void DocumentBlockTrueIsRefusedBecauseNexoDoesNotUseIt()
    {
        var errors = CustomerCreator.Validate(Parse("""{"shortName":"Firma ABC","documentBlock":true}"""));

        Assert.StartsWith("documentBlock: not supported by POST /api/customers (Podmiot.BlokadaWystawianiaDokumentow is unused in Nexo",
            Assert.Single(errors));
    }

    [Fact]
    public void DocumentBlockFalseWritesNothingAndPasses()
    {
        Assert.Empty(CustomerCreator.Validate(Parse("""{"shortName":"Firma ABC","documentBlock":false}""")));
    }
}
