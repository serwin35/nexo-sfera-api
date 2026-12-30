using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The one NIP comparison of the bridge (<see cref="CustomerNipRules"/>): normalisation on both sides, the SQL digit
/// prefilter, and which card a lookup takes when several cards hold the NIP.
/// </summary>
public class CustomerNipRulesTests
{
    private static CustomerNipOwnerDto Card(int id, bool active = true, string? symbol = null, string? nip = "1234567890") =>
        new() { Id = id, Symbol = symbol, ShortName = $"Firma {id}", NIP = nip, IsActive = active };

    [Theory]
    [InlineData("1234567890", "1234567890")]
    [InlineData("123-456-78-90", "1234567890")]
    [InlineData("123 456 78 90", "1234567890")]
    [InlineData(" 123.456.78.90 ", "1234567890")]
    [InlineData("123_456_78_90", "1234567890")]
    [InlineData("123/456/78/90", "1234567890")]
    [InlineData("PL1234567890", "1234567890")]
    [InlineData("pl 123-456-78-90", "1234567890")]
    [InlineData("PL-123-456-78-90", "1234567890")]
    [InlineData("1234567890\t", "1234567890")]
    [InlineData("DE123456789", "DE123456789")]
    [InlineData("de 123 456 789", "DE123456789")]
    [InlineData("CZ12345678", "CZ12345678")]
    public void ANipIsComparedByItsNormalisedKey(string nip, string key)
    {
        Assert.Equal(key, CustomerNipRules.Normalize(nip));
    }

    [Theory]
    [InlineData("PL123456789")] // nine digits: not a Polish NIP with a prefix, kept as it is
    [InlineData("PL12345678901")] // eleven digits
    [InlineData("PLX234567890")]
    public void PlStaysUnlessTenDigitsFollow(string nip)
    {
        Assert.StartsWith("PL", CustomerNipRules.Normalize(nip));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" - . _ / ")]
    public void NothingLeftIsNoNip(string? nip)
    {
        Assert.Null(CustomerNipRules.Normalize(nip));
    }

    [Fact]
    public void StoredAndRequestedFormatsMatch()
    {
        Assert.True(CustomerNipRules.Matches("PL1234567890", "1234567890"));
        Assert.True(CustomerNipRules.Matches("123-456-78-90", CustomerNipRules.Normalize("PL 123 456 78 90")!));
        Assert.False(CustomerNipRules.Matches("1234567891", "1234567890"));
        Assert.False(CustomerNipRules.Matches(null, "1234567890"));
    }

    [Fact]
    public void ThePrefilterUsesEachDigitOnce()
    {
        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, CustomerNipRules.PrefilterDigits("1123344555"));
        Assert.Equal(new[] { "1", "2", "3" }, CustomerNipRules.PrefilterDigits("DE123"));
        Assert.Empty(CustomerNipRules.PrefilterDigits("ABC"));
    }

    [Theory]
    [InlineData("123-456-78-90")]
    [InlineData("PL 123 456 78 90")]
    [InlineData("123.456.78.90")]
    public void EveryStoredFormatOfTheKeyPassesThePrefilter(string stored)
    {
        // The SQL filter is "NIP contains each digit"; normalising only removes characters, so no match is dropped.
        var key = CustomerNipRules.Normalize("1234567890")!;
        Assert.All(CustomerNipRules.PrefilterDigits(key), digit => Assert.Contains(digit, stored));
    }

    [Fact]
    public void OneCardIsTakenActiveOrNot()
    {
        var resolution = CustomerNipRules.Resolve(new[] { Card(7, active: false) });

        Assert.Equal(7, resolution.Customer?.Id);
        Assert.False(resolution.Ambiguous);
        Assert.Empty(resolution.IgnoredInactive);
    }

    [Fact]
    public void OfSeveralCardsTheOnlyActiveOneIsTaken()
    {
        var resolution = CustomerNipRules.Resolve(new[] { Card(110914, active: false, symbol: "K-2"), Card(102480, symbol: "K-1") });

        Assert.Equal(102480, resolution.Customer?.Id);
        Assert.False(resolution.Ambiguous);
        Assert.Equal(new[] { 110914 }, resolution.IgnoredInactive.Select(o => o.Id));
        Assert.Equal(
            "NIP also on inactive contractor(s) 110914 (K-2, inactive); the active contractor 102480 was taken.",
            CustomerNipRules.IgnoredInactiveMessage(resolution));
    }

    [Fact]
    public void TwoActiveCardsAreAmbiguousAndListedById()
    {
        var resolution = CustomerNipRules.Resolve(new[] { Card(110914, symbol: "K-2"), Card(102480, symbol: "K-1") });

        Assert.True(resolution.Ambiguous);
        Assert.Null(resolution.Customer);
        Assert.Equal(new[] { 102480, 110914 }, resolution.Owners.Select(o => o.Id));
        Assert.Equal(
            "nip: NIP 123-456-78-90 belongs to 2 contractors (102480 (K-1), 110914 (K-2)); check whether they are the same " +
            "buyer before changing anything: a gmina and its units may share one NIP (Podmiot3 on KSeF invoices). Only for a " +
            "true duplicate, deactivate it (PUT /api/customers/{id} with isActive false) or merge it in Subiekt; otherwise " +
            "look the contractor up by id.",
            CustomerNipRules.AmbiguousMessage("nip", " 123-456-78-90 ", resolution.Owners));
        Assert.Equal(
            "customerNIP: NIP 1234567890 belongs to 2 contractors (102480 (K-1), 110914 (K-2)); send customerId.",
            CustomerNipRules.AmbiguousMessage("customerNIP", "1234567890", resolution.Owners, "customerId"));
    }

    [Fact]
    public void SeveralInactiveCardsAreAmbiguous()
    {
        var resolution = CustomerNipRules.Resolve(new[] { Card(1, active: false), Card(2, active: false) });

        Assert.True(resolution.Ambiguous);
        Assert.Null(CustomerNipRules.IgnoredInactiveMessage(resolution));
    }

    [Fact]
    public void NoCardIsNotAmbiguous()
    {
        var resolution = CustomerNipRules.Resolve(Array.Empty<CustomerNipOwnerDto>());

        Assert.True(resolution.None);
        Assert.False(resolution.Ambiguous);
        Assert.Null(resolution.Customer);
    }

    [Fact]
    public void ATakenNipNamesEveryCard()
    {
        Assert.Equal("nip: 1234567890 already belongs to contractor 7.",
            CustomerNipRules.TakenMessage("1234567890", new[] { Card(7) }));
        Assert.Equal("nip: 1234567890 already belongs to contractors 7 (K-7), 8 (inactive).",
            CustomerNipRules.TakenMessage("1234567890", new[] { Card(7, symbol: "K-7"), Card(8, active: false) }));
    }

    [Fact]
    public void CreateStoresAndChecksTheNormalisedNip()
    {
        Assert.Equal("1234567890", CustomerCreator.NormalizeNip("PL 123-456-78-90"));
        Assert.Null(CustomerCreator.InvalidPolishNip("5260250274")); // valid check digit
        Assert.Equal("nip: 1234567890 is not a valid NIP (check digit).", CustomerCreator.InvalidPolishNip("1234567890"));
        Assert.Null(CustomerCreator.InvalidPolishNip("DE123456789"));
    }

    [Fact]
    public void CreateValidatesAPrefixedNipByItsDigits()
    {
        var invalid = new CreateCustomerRequest { ShortName = "Firma", NIP = "PL1234567890" };
        var valid = new CreateCustomerRequest { ShortName = "Firma", NIP = "PL 526-025-02-74" };

        Assert.Equal("nip: 1234567890 is not a valid NIP (check digit).", Assert.Single(CustomerCreator.Validate(invalid)));
        Assert.Empty(CustomerCreator.Validate(valid));
    }

    [Fact]
    public void TheCapabilityListsTheNormalisedOperations()
    {
        Assert.Equal(new[]
        {
            "by-nip", "create", "update", "customer-order", "bank-payment",
            "documents/sales-invoice", "documents/customer-order", "documents/purchase-invoice",
            "documents/sales-invoice-correction", "documents/receipt",
            "documents/advance-invoice", "documents/vat-margin-invoice",
            "warehouse-documents/wz", "warehouse-documents/pz",
            "orders/supplier", "orders/offers",
            "payments/cash/kp", "payments/cash/kw",
        }, CustomerNipRules.NormalizedOperations);
    }

    [Theory]
    [InlineData(7, "1234567890", CustomerNipRules.ContractorLookup.ById)] // an id wins over a NIP sent with it
    [InlineData(7, null, CustomerNipRules.ContractorLookup.ById)]
    [InlineData(null, "PL 123-456-78-90", CustomerNipRules.ContractorLookup.ByNip)]
    [InlineData(null, " ", CustomerNipRules.ContractorLookup.None)]
    [InlineData(null, null, CustomerNipRules.ContractorLookup.None)]
    public void ADocumentNamesItsContractorByIdFirst(int? id, string? nip, CustomerNipRules.ContractorLookup lookup)
    {
        Assert.Equal(lookup, CustomerNipRules.LookupOf(id, nip));
    }

    [Fact]
    public void DocumentEndpointsNameTheContractorTheyRefuse()
    {
        Assert.Equal("customerId: contractor 77 not found.", CustomerNipRules.IdNotFoundMessage("customerId", 77));
        Assert.Equal("contractorNIP: no contractor with NIP 123-456-78-90.", CustomerNipRules.NipNotFoundMessage("contractorNIP", " 123-456-78-90 "));
        Assert.Equal(
            "contractorNIP: NIP 5890010583 belongs to 2 contractors (102480, 110914); send contractorId.",
            CustomerNipRules.AmbiguousMessage("contractorNIP", "5890010583", new[] { Card(102480), Card(110914) }, "contractorId"));
    }

    [Theory]
    [InlineData(7, new[] { 7 })]
    [InlineData(7, new[] { 6, 7 })] // the id tells the cards with one symbol apart
    [InlineData(null, new[] { 7 })]
    public void ASymbolThatMeansOneCardIsTaken(int? contractorId, int[] owners)
    {
        Assert.Null(CustomerNipRules.SymbolRefusal("contractorSymbol", "contractorId", "K-7", owners, contractorId));
    }

    [Theory]
    [InlineData(null, new int[0], "contractorSymbol: no contractor with symbol K-7.")]
    [InlineData(null, new[] { 6, 7 }, "contractorSymbol: K-7 is the symbol of several contractors (6, 7); send contractorId.")]
    [InlineData(5, new[] { 7 }, "contractorSymbol: K-7 is not the symbol of contractor 5; send the id, the NIP or the symbol of " +
                                "one card. Nothing was saved.")]
    public void ASymbolThatDoesNotMeanOneCardIsRefused(int? contractorId, int[] owners, string refusal)
    {
        Assert.Equal(refusal, CustomerNipRules.SymbolRefusal("contractorSymbol", "contractorId", "K-7", owners, contractorId));
    }

    [Fact]
    public void NexosRefusalOfAResolvedContractorIsPassedOnNotOverridden()
    {
        Assert.Equal(
            "customerNIP: Nexo refused contractor 110914 on the document (Podmiot jest nieaktywny.); nothing was saved.",
            CustomerNipRules.RefusedOnDocumentMessage("customerNIP", 110914, " Podmiot jest nieaktywny. "));
    }

    [Theory]
    [InlineData("1234567890", null)]
    [InlineData("1234567890", "PL 123-456-78-90")]
    [InlineData(null, "  ")]
    public void AnIdAndANipOfOneCardAgree(string? cardNip, string? requestedNip)
    {
        Assert.Null(CustomerNipRules.IdNipMismatchMessage("customerNip", 77, cardNip, requestedNip));
    }

    [Fact]
    public void AnIdAndANipOfDifferentCardsAreRefused()
    {
        Assert.Equal("customerNip: contractor 77 has NIP 123-456-78-90, not 9876543210; send the id or the NIP of one card. " +
                     "Nothing was saved.",
            CustomerNipRules.IdNipMismatchMessage("customerNip", 77, "123-456-78-90", " 9876543210 "));
        Assert.Equal("customerNip: contractor 77 has no NIP, not 9876543210; send the id or the NIP of one card. " +
                     "Nothing was saved.",
            CustomerNipRules.IdNipMismatchMessage("customerNip", 77, null, "9876543210"));
    }
}
