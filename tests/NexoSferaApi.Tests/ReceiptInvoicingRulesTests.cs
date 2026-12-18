using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using Xunit;
using Candidate = NexoSferaApi.Helpers.ReceiptInvoicingRules.Candidate;

namespace NexoSferaApi.Tests;

/// <summary>
/// Subiekt 63's rule <c>_WymagaFakturowania</c> (<c>FakturyUproszczone.sgd</c>) branch by branch, the request checks and
/// the rows of <c>receipts-to-invoice</c>, without a database.
/// </summary>
public sealed class ReceiptInvoicingRulesTests
{
    private static readonly DateTime Threshold = ReceiptInvoicingRules.Threshold;

    /// <summary>A receipt the rule marks <c>required</c>: buyer given by NIP on the receipt, issued to a company, 4.01.2027.</summary>
    internal static Candidate Receipt(int id = 1) => new()
    {
        Id = id,
        FullNumber = $"PA {id}/01/2027",
        EnteredAt = new DateTime(2027, 1, 4, 10, 15, 0),
        IssuedAt = new DateTime(2027, 1, 4),
        TotalGross = 123.45m,
        Currency = "PLN",
        IsCanceled = false,
        HasUnit = true,
        BranchSymbol = "DMs",
        ConfigurationId = ReceiptInvoicingRules.ReceiptConfigurations[0],
        IssuedToCompany = true,
        BuyerIndication = ReceiptInvoicingRules.BuyerByNip,
        BuyerIdentifier = "525-000-10-09",
    };

    private static Candidate ByCard(string? nip = null, string? formatted = null, string? eu = null) => Receipt() with
    {
        BuyerIndication = ReceiptInvoicingRules.BuyerByCard,
        BuyerIdentifier = null,
        SelectedNip = nip,
        SelectedNipFormatted = formatted,
        SelectedNipEu = eu,
    };

    private static ReceiptInvoicing Status(Candidate receipt) => ReceiptInvoicingRules.Status(receipt, Threshold);

    [Fact]
    public void TheConfigurationsAndThresholdAreSubiekts()
    {
        Assert.Equal(new[]
        {
            new Guid("15B484F1-F4FD-4514-B736-3148361C8C10"),
            new Guid("C59DD1BC-15FD-4276-B001-31A68C8B3831"),
            new Guid("1F30DF50-81BE-4139-87BA-62A4E4B21B22"),
        }, ReceiptInvoicingRules.ReceiptConfigurations);
        Assert.Equal(new DateTime(2027, 1, 1), ReceiptInvoicingRules.Threshold);
        Assert.Equal(1, (byte)ReceiptInvoicing.Required);
        Assert.Equal(2, (byte)ReceiptInvoicing.Invoiced);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void EachReceiptConfigurationIsInTheRule(int configuration)
    {
        Assert.Equal(ReceiptInvoicing.Required,
            Status(Receipt() with { ConfigurationId = ReceiptInvoicingRules.ReceiptConfigurations[configuration] }));
    }

    [Theory]
    [InlineData("7818DEFE-5037-4F8B-B05A-95B8EF6B94D2")] // Faktura uproszczona: in Subiekt's list, not in the rule
    [InlineData("F5CE821F-ED81-4654-A45B-C6BCC5E474DB")] // Faktura detaliczna
    [InlineData("00000000-0000-0000-0000-000000000001")]
    public void AConfigurationOutsideTheThreeIsNotRequired(string configuration)
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with { ConfigurationId = new Guid(configuration) }));
    }

    [Fact]
    public void AReceiptWithoutAConfigurationIsNotInSubiektsListAtAll()
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with { ConfigurationId = null }));
    }

    [Fact]
    public void AReceiptEnteredBeforeTheThresholdIsNotRequired()
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with { EnteredAt = new DateTime(2026, 12, 31, 23, 59, 59) }));
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with
        {
            EnteredAt = new DateTime(2026, 12, 31, 23, 59, 59).AddTicks(9_999_999),
        }));
    }

    [Fact]
    public void AReceiptEnteredAtTheThresholdIsRequired()
    {
        Assert.Equal(ReceiptInvoicing.Required, Status(Receipt() with { EnteredAt = new DateTime(2027, 1, 1) }));
    }

    [Fact]
    public void AnUnknownEntryDateDoesNotExcludeAsInSubiektsSql()
    {
        // NULL < '20270101' is unknown, and an unknown OR-branch does not take the WHEN ... THEN NULL.
        Assert.Equal(ReceiptInvoicing.Required, Status(Receipt() with { EnteredAt = null }));
    }

    [Fact]
    public void TheThresholdIsAParameter()
    {
        var november = Receipt() with { EnteredAt = new DateTime(2026, 11, 15) };

        Assert.Equal(ReceiptInvoicing.NotRequired, ReceiptInvoicingRules.Status(november, Threshold));
        Assert.Equal(ReceiptInvoicing.Required, ReceiptInvoicingRules.Status(november, new DateTime(2026, 11, 1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void AReceiptNotIssuedToACompanyIsNotRequired(bool? issuedToCompany)
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with { IssuedToCompany = issuedToCompany }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABuyerGivenByAnEmptyNipIsNotRequired(string? identifier)
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with { BuyerIdentifier = identifier }));
    }

    [Fact]
    public void ABuyerGivenByANipIsRequired()
    {
        Assert.Equal(ReceiptInvoicing.Required, Status(Receipt() with { BuyerIdentifier = "5250001009" }));
    }

    [Fact]
    public void ACardWithTheNipIsRequired()
    {
        Assert.Equal(ReceiptInvoicing.Required, Status(ByCard(nip: "5250001009")));
    }

    [Fact]
    public void ACardWithOnlyTheFormattedNipIsRequired()
    {
        Assert.Equal(ReceiptInvoicing.Required, Status(ByCard(formatted: "525-000-10-09")));
    }

    [Fact]
    public void ACardWithOnlyTheEuNipIsRequired()
    {
        Assert.Equal(ReceiptInvoicing.Required, Status(ByCard(eu: "DE123456789")));
    }

    [Fact]
    public void ACardWithoutAnyNipIsNotRequired()
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(ByCard()));
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(ByCard(nip: "", formatted: " ", eu: "  ")));
    }

    [Fact]
    public void TheNipMustComeFromTheWayTheBuyerWasGiven()
    {
        // A card's NIP does not count for a buyer given by NIP, nor a typed NIP for a buyer given by a card.
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with { BuyerIdentifier = "", SelectedNip = "5250001009" }));
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(ByCard() with { BuyerIdentifier = "5250001009" }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData((byte)0)]
    [InlineData((byte)3)] // PESEL
    [InlineData((byte)4)] // REGON
    public void AnotherWayOfGivingTheBuyerIsNotRequired(byte? indication)
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with
        {
            BuyerIndication = indication,
            BuyerIdentifier = "5250001009",
            SelectedNip = "5250001009",
        }));
    }

    [Fact]
    public void AReceiptWithItsInvoiceIsInvoiced()
    {
        Assert.Equal(ReceiptInvoicing.Invoiced, Status(Receipt() with { InvoiceId = 9001, InvoiceFound = true }));
        // The rule reads the receipt's own column; whether the invoice row is still there does not matter.
        Assert.Equal(ReceiptInvoicing.Invoiced, Status(Receipt() with { InvoiceId = 9001, InvoiceFound = false }));
    }

    [Fact]
    public void AnInvoicedReceiptOutsideTheRuleIsStillNotRequired()
    {
        Assert.Equal(ReceiptInvoicing.NotRequired, Status(Receipt() with
        {
            EnteredAt = new DateTime(2026, 6, 1),
            InvoiceId = 9001,
            InvoiceFound = true,
        }));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("   ", false)]
    [InlineData(" x", true)]
    [InlineData("\t", true)] // SQL Server pads with spaces only
    [InlineData("0", true)]
    public void EmptinessIsSqlServers(string? value, bool nonEmpty)
    {
        Assert.Equal(nonEmpty, ReceiptInvoicingRules.SqlNonEmpty(value));
    }

    [Fact]
    public void ARequestNeedsDateFrom()
    {
        var errors = ReceiptInvoicingRules.CheckRequest(null, null, new DateTime(2027, 1, 20), out var range);

        Assert.Equal(new[] { "dateFrom: required (yyyy-MM-dd)" }, errors);
        Assert.Null(range);
    }

    [Theory]
    [InlineData("2027-1-5", null, "dateFrom: expected yyyy-MM-dd")]
    [InlineData("2027-01-05T00:00", null, "dateFrom: expected yyyy-MM-dd")]
    [InlineData("05.01.2027", null, "dateFrom: expected yyyy-MM-dd")]
    [InlineData("2027-01-05", "2027-02-30", "dateTo: expected yyyy-MM-dd")]
    [InlineData("2027-01-05", "", "dateTo: expected yyyy-MM-dd")]
    [InlineData("2027-01-05", "2027-01-04", "dateTo: before dateFrom")]
    [InlineData("2027-01-01", "2028-01-02", "dateFrom..dateTo: at most 366 days")]
    public void ABadRangeIsRefused(string dateFrom, string? dateTo, string error)
    {
        var errors = ReceiptInvoicingRules.CheckRequest(dateFrom, dateTo, new DateTime(2027, 1, 20), out var range);

        Assert.Equal(new[] { error }, errors);
        Assert.Null(range);
    }

    [Fact]
    public void ARangeOf366DaysIsTaken()
    {
        // WolfFire asks from today - 365 days to today.
        var errors = ReceiptInvoicingRules.CheckRequest("2027-01-01", "2028-01-01", new DateTime(2027, 1, 20), out var range);

        Assert.Empty(errors);
        Assert.Equal(new DateTime(2027, 1, 1), range!.From);
        Assert.Equal(new DateTime(2028, 1, 2), range.ToExclusive);
    }

    [Fact]
    public void DateToDefaultsToToday()
    {
        var errors = ReceiptInvoicingRules.CheckRequest("2027-01-01", null, new DateTime(2027, 1, 20, 7, 20, 0), out var range);

        Assert.Empty(errors);
        Assert.Equal(new DateTime(2027, 1, 20), range!.To);
        Assert.Equal(new DateTime(2027, 1, 21), range.ToExclusive);
    }

    [Fact]
    public void RowsListRequiredReceiptsOnlyByDefault()
    {
        var receipts = new[]
        {
            Receipt(1),
            Receipt(2) with { InvoiceId = 9002, InvoiceFound = true, InvoiceFullNumber = "FS 2/01/2027", InvoiceHasUnit = true, InvoiceBranchSymbol = "DMs" },
            Receipt(3) with { IssuedToCompany = false },
        };

        var rows = ReceiptInvoicingRules.Rows(receipts, Threshold, includeInvoiced: false, Array.Empty<string>());

        var row = Assert.Single(rows);
        Assert.Equal(1, row.Id);
        Assert.Equal("required", row.ReceiptInvoicing);
        Assert.Null(row.InvoiceForReceipt);
    }

    [Fact]
    public void RowsListInvoicedReceiptsWhenAsked()
    {
        var receipts = new[]
        {
            Receipt(1),
            Receipt(2) with { InvoiceId = 9002, InvoiceFound = true, InvoiceFullNumber = "FS 2/01/2027", InvoiceHasUnit = true, InvoiceBranchSymbol = "DMs" },
            Receipt(3) with { IssuedToCompany = false },
        };

        var rows = ReceiptInvoicingRules.Rows(receipts, Threshold, includeInvoiced: true, Array.Empty<string>());

        Assert.Equal(new[] { 1, 2 }, rows.Select(r => r.Id));
        Assert.Equal(new[] { "required", "invoiced" }, rows.Select(r => r.ReceiptInvoicing));
        Assert.Equal(9002, rows[1].InvoiceForReceipt!.Id);
        Assert.Equal("FS 2/01/2027", rows[1].InvoiceForReceipt!.FullNumber);
    }

    [Fact]
    public void ARowCarriesTheContractFields()
    {
        var row = Assert.Single(ReceiptInvoicingRules.Rows(new[]
        {
            Receipt(7) with { IssuedAt = null, IsCanceled = true, Currency = "EUR", TotalGross = 450m },
        }, Threshold, false, Array.Empty<string>()));

        Assert.Equal(7, row.Id);
        Assert.Equal("PA 7/01/2027", row.FullNumber);
        Assert.Equal("2027-01-04", row.EnteredAt);
        Assert.Equal("2027-01-04", row.IssueDate); // no DataWydaniaWystawienia: the entry day, as GET /api/documents/{id}
        Assert.Equal(450m, row.TotalGross);
        Assert.Equal("EUR", row.Currency);
        Assert.True(row.IsCanceled);
        Assert.Equal("DMs", row.BranchSymbol);
        Assert.Equal(new[] { "Id", "FullNumber", "EnteredAt", "IssueDate", "TotalGross", "Currency", "IsCanceled",
                "ReceiptInvoicing", "InvoiceForReceipt", "BranchSymbol" },
            typeof(ReceiptToInvoiceDto).GetProperties().Select(p => p.Name));
    }

    [Fact]
    public void RowsAreInEntryOrder()
    {
        var rows = ReceiptInvoicingRules.Rows(new[]
        {
            Receipt(3) with { EnteredAt = new DateTime(2027, 1, 5) },
            Receipt(2) with { EnteredAt = new DateTime(2027, 1, 4) },
            Receipt(1) with { EnteredAt = new DateTime(2027, 1, 4) },
        }, Threshold, false, Array.Empty<string>());

        Assert.Equal(new[] { 1, 2, 3 }, rows.Select(r => r.Id));
    }

    [Fact]
    public void AKeyLimitedToBranchesSeesOnlyTheirReceipts()
    {
        var receipts = new[]
        {
            Receipt(1) with { BranchSymbol = "DMs" },
            Receipt(2) with { BranchSymbol = "IT" },
            Receipt(3) with { BranchSymbol = "XX" },
            Receipt(4) with { HasUnit = false, BranchSymbol = null }, // no unit: no branch owns it, every key reads it
            Receipt(5) with { HasUnit = true, BranchSymbol = null },  // a unit without a symbol: fail closed
            Receipt(6) with { HasUnit = true, BranchSymbol = "" },
        };

        var limited = ReceiptInvoicingRules.Rows(receipts, Threshold, false, new[] { "DMs", "IT" });
        var unlimited = ReceiptInvoicingRules.Rows(receipts, Threshold, false, Array.Empty<string>());

        Assert.Equal(new[] { 1, 2, 4 }, limited.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, unlimited.Select(r => r.Id));
        Assert.Null(unlimited.Single(r => r.Id == 6).BranchSymbol);
    }

    [Fact]
    public void AnInvoiceOutsideTheKeysBranchesIsNotShown()
    {
        var receipt = Receipt() with
        {
            InvoiceId = 9001,
            InvoiceFound = true,
            InvoiceFullNumber = "FS 9/01/2027/IT",
            InvoiceHasUnit = true,
            InvoiceBranchSymbol = "IT",
        };

        var limited = Assert.Single(ReceiptInvoicingRules.Rows(new[] { receipt }, Threshold, true, new[] { "DMs" }));
        var granted = Assert.Single(ReceiptInvoicingRules.Rows(new[] { receipt }, Threshold, true, new[] { "DMs", "IT" }));

        Assert.Equal("invoiced", limited.ReceiptInvoicing);
        Assert.Null(limited.InvoiceForReceipt);
        Assert.Equal("FS 9/01/2027/IT", granted.InvoiceForReceipt!.FullNumber);
    }

    [Fact]
    public void AnInvoiceThatIsGoneIsNotShown()
    {
        var row = Assert.Single(ReceiptInvoicingRules.Rows(new[]
        {
            Receipt() with { InvoiceId = 9001, InvoiceFound = false },
        }, Threshold, true, Array.Empty<string>()));

        Assert.Equal("invoiced", row.ReceiptInvoicing);
        Assert.Null(row.InvoiceForReceipt);
    }

    [Theory]
    [InlineData("PA", true)]
    [InlineData("PAi", true)]
    [InlineData("FS", false)]
    [InlineData("KFS", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyReceiptsCarryTheDocumentFields(string? symbol, bool applies)
    {
        Assert.Equal(applies, ReceiptInvoicingRules.AppliesTo(symbol));
    }

    [Fact]
    public void TheDocumentReadGetsTheSameStatus()
    {
        var required = new DocumentDto { Id = 1, Symbol = "PA" };
        var invoiced = new DocumentDto { Id = 2, Symbol = "PA" };
        var ownConfiguration = new DocumentDto { Id = 3, Symbol = "PA" };
        var gone = new DocumentDto { Id = 4, Symbol = "PA" };

        ReceiptInvoicingRules.Fill(required, Receipt(1), Array.Empty<string>());
        ReceiptInvoicingRules.Fill(invoiced, Receipt(2) with
        {
            InvoiceId = 9002, InvoiceFound = true, InvoiceFullNumber = "FS 2/01/2027", InvoiceHasUnit = true, InvoiceBranchSymbol = "DMs",
        }, new[] { "DMs" });
        ReceiptInvoicingRules.Fill(ownConfiguration, Receipt(3) with { ConfigurationId = Guid.NewGuid() }, Array.Empty<string>());
        ReceiptInvoicingRules.Fill(gone, null, Array.Empty<string>());

        Assert.Equal("required", required.ReceiptInvoicing);
        Assert.Null(required.InvoiceForReceipt);
        Assert.Equal("invoiced", invoiced.ReceiptInvoicing);
        Assert.Equal(9002, invoiced.InvoiceForReceipt!.Id);
        Assert.Equal("notRequired", ownConfiguration.ReceiptInvoicing);
        Assert.Null(gone.ReceiptInvoicing);
        Assert.Null(gone.InvoiceForReceipt);
    }

    [Fact]
    public void EveryValueOfTheQueriesIsAParameter()
    {
        foreach (var sql in new[] { ReceiptInvoicingReader.RangeSql, ReceiptInvoicingReader.OneSql })
        {
            Assert.DoesNotContain("'", sql);
            Assert.DoesNotContain("15B484F1", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("2027", sql);
        }

        foreach (var parameter in new[] { "@configuration0", "@configuration1", "@configuration2", "@threshold", "@from", "@to" })
        {
            Assert.Contains(parameter, ReceiptInvoicingReader.RangeSql);
        }

        Assert.Contains("d.Id = @id", ReceiptInvoicingReader.OneSql);
        Assert.Equal(3, ReceiptInvoicingRules.ReceiptConfigurations.Count);
    }

    [Fact]
    public void TheQueriesOnlyRead()
    {
        foreach (var sql in new[] { ReceiptInvoicingReader.RangeSql, ReceiptInvoicingReader.OneSql })
        {
            Assert.StartsWith("SELECT", sql.TrimStart());
            foreach (var write in new[] { "INSERT", "UPDATE", "DELETE", "MERGE", "EXEC", ";" })
            {
                Assert.DoesNotContain(write, sql, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
