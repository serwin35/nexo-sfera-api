using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// Settling what already exists: a bank operation (for example imported from a statement) with documents, up to what is
/// left on it; and two documents against each other, a compensation (FS/KFS with FZ/KFZ) or a correction (FS with KFS,
/// FZ with KFZ). Every refusal comes before Nexo is asked to settle.
/// </summary>
public sealed class ExistingSettlementRulesTests
{
    private static readonly string[] NoBranches = Array.Empty<string>();

    private static BankSettlementRules.OperationFacts Operation(
        decimal amount = 150m,
        decimal? remaining = 150m,
        int? contractor = 7,
        int installments = 1,
        bool income = true) =>
        new(4411, income, amount, "PLN", contractor, "ACME", remaining, installments);

    private static BankSettlementRules.DocumentFacts Document(
        int id,
        string symbol,
        byte type,
        decimal remaining = 100m,
        int? payer = 7,
        string? currency = "PLN",
        DateTime? arose = null,
        string? branch = "DMs") =>
        new(id, symbol, $"{symbol} {id}/2022", false, 500 + id, type, payer, "ACME", remaining, 1, currency, branch,
            arose ?? new DateTime(2022, 3, 1));

    private static SettleBankOperationRequest Lines(params (int DocumentId, decimal Amount)[] lines) => new()
    {
        Settlements = lines.Select(l => new PaymentSettlementRequest { DocumentId = l.DocumentId, Amount = l.Amount }).ToList(),
    };

    [Fact]
    public void AnOperationSettlementNamesItsDocuments()
    {
        Assert.Equal(
            new[] { "settlements: required, at least one document." },
            BankSettlementRules.CheckOperationRequest(new SettleBankOperationRequest()));
        Assert.Empty(BankSettlementRules.CheckOperationRequest(Lines((12, 100m), (13, 50m))));
    }

    [Fact]
    public void AnOperationSettlementTakesOneContractorFieldAndAPlainReference()
    {
        var request = Lines((12, 100.001m), (12, 5m));
        request.ContractorId = 7;
        request.ContractorNIP = "5250001009";
        request.ExternalReference = " ILUO-9";

        Assert.Equal(
            new[]
            {
                "contractorId, contractorNIP: send one of them.",
                "externalReference: must not be empty or start or end with a space.",
                "settlements[0].amount: at most 2 decimal places.",
                "settlements: document 12 is listed 2 times; send one line per document.",
            },
            BankSettlementRules.CheckOperationRequest(request));
    }

    [Fact]
    public void AnOperationSettlesUpToWhatIsLeftOnIt()
    {
        var (errors, contractor, assign) = BankSettlementRules.CheckOperation(Operation(remaining: 50.01m), 50.01m, null);

        Assert.Empty(errors);
        Assert.Equal(7, contractor);
        Assert.False(assign);
    }

    [Fact]
    public void AnOperationRefusesMoreThanIsLeftOnIt()
    {
        var (errors, contractor, _) = BankSettlementRules.CheckOperation(Operation(remaining: 50m), 50.01m, null);

        Assert.Equal(
            new[] { "settlements: the amounts add up to 50.01, more than what is left to settle on the BP (50.00 of 150.00)." },
            errors);
        Assert.Null(contractor);
    }

    [Fact]
    public void AnOperationWithoutASettlementYetHasItsWholeAmountLeft()
    {
        var operation = Operation(amount: 80m, remaining: null);

        Assert.Equal(80m, operation.Unsettled);
        Assert.Empty(BankSettlementRules.CheckOperation(operation, 80m, null).Errors);
    }

    [Fact]
    public void ASettledOperationOrOneWithInstalmentsIsRefused()
    {
        var (errors, _, _) = BankSettlementRules.CheckOperation(Operation(remaining: 0m, installments: 2, income: false), 1m, null);

        Assert.Equal(
            new[]
            {
                "bank operation 4411: its settlement has 2 instalments; only operations with one are settled.",
                "bank operation 4411: the BW is settled in full already.",
            },
            errors);
    }

    [Fact]
    public void AnotherContractorThanTheOperationsIsRefused()
    {
        var (errors, contractor, _) = BankSettlementRules.CheckOperation(Operation(), 10m, 8);

        Assert.Equal(new[] { "contractor: the BP is contractor 7 (ACME)'s; the request names 8." }, errors);
        Assert.Null(contractor);
    }

    [Fact]
    public void AnOperationWithoutAContractorNeedsOneAndGetsIt()
    {
        var unknown = Operation(contractor: null);

        var (missing, _, _) = BankSettlementRules.CheckOperation(unknown, 10m, null);
        Assert.Equal(
            new[]
            {
                "contractorId or contractorNIP: the BP has no contractor in Nexo; name the documents' payer, and it is " +
                "assigned to the operation.",
            },
            missing);

        var (errors, contractor, assign) = BankSettlementRules.CheckOperation(unknown, 10m, 8);
        Assert.Empty(errors);
        Assert.Equal(8, contractor);
        Assert.True(assign);
    }

    [Fact]
    public void AKeyWithoutBranchesActsForTheWholeCompany()
    {
        Assert.True(RequestBranch.CoversCompany(Array.Empty<string>(), null, out var missing));
        Assert.Empty(missing);
    }

    [Fact]
    public void AKeyGrantedEveryBranchActsForTheWholeCompany()
    {
        Assert.True(RequestBranch.CoversCompany(new[] { "IT", "DMs" }, new[] { "DMs", "IT" }, out var missing));
        Assert.Empty(missing);
    }

    [Fact]
    public void AKeyGrantedSomeBranchesDoesNot()
    {
        Assert.False(RequestBranch.CoversCompany(new[] { "DMs" }, new[] { "DMs", "IT" }, out var missing));
        Assert.Equal(new[] { "IT" }, missing);
    }

    [Fact]
    public void ABranchAddedLaterAndNotGrantedLimitsTheKeyAgain()
    {
        Assert.False(RequestBranch.CoversCompany(new[] { "DMs", "IT" }, new[] { "DMs", "IT", "WAW" }, out var missing));
        Assert.Equal(new[] { "WAW" }, missing);
    }

    [Fact]
    public void BranchesAreMatchedExactlyAndAnUnknownListNeverCovers()
    {
        Assert.False(RequestBranch.CoversCompany(new[] { "dms", "IT" }, new[] { "DMs", "IT" }, out var caseMissing));
        Assert.Equal(new[] { "DMs" }, caseMissing);

        Assert.False(RequestBranch.CoversCompany(new[] { "DMs", "IT" }, new[] { "DMs", null }, out var unnamed));
        Assert.Equal(new[] { "(a unit without a symbol)" }, unnamed);

        Assert.False(RequestBranch.CoversCompany(new[] { "DMs" }, null, out var unknown));
        Assert.Empty(unknown);
        Assert.False(RequestBranch.CoversCompany(new[] { "DMs" }, Array.Empty<string?>(), out _));
    }

    [Fact]
    public void ADocumentPairNamesTwoDocumentsAndAnAmountInCents()
    {
        var errors = BankSettlementRules.CheckDocumentsRequest(new SettleDocumentsRequest { DocumentId = 12, AgainstDocumentId = 12, Amount = 0.001m });

        Assert.Equal(
            new[] { "againstDocumentId: must be another document than documentId.", "amount: at most 2 decimal places." },
            errors);
        Assert.Equal(
            new[] { "documentId: required.", "againstDocumentId: required.", "amount: required." },
            BankSettlementRules.CheckDocumentsRequest(new SettleDocumentsRequest()));
    }

    [Theory]
    [InlineData("FS", "FZ", BankSettlementRules.Compensation)]
    [InlineData("KFZ", "FS", BankSettlementRules.Compensation)]
    [InlineData("KFS", "KFZ", BankSettlementRules.Compensation)]
    [InlineData("FS", "KFS", BankSettlementRules.Correction)]
    [InlineData("KFZ", "FZ", BankSettlementRules.Correction)]
    [InlineData("FS", "FS", null)]
    [InlineData("KFZ", "KFZ", null)]
    [InlineData("FS", "PA", null)]
    public void APairIsACompensationOrACorrection(string first, string second, string? kind)
    {
        Assert.Equal(kind, BankSettlementRules.Kind(
            Document(1, first, BankSettlementRules.Receivable),
            Document(2, second, BankSettlementRules.Payable)));
    }

    [Fact]
    public void ACompensationOfOneContractorPasses()
    {
        var (errors, kind) = BankSettlementRules.CheckPair(
            Document(12, "FS", BankSettlementRules.Receivable, remaining: 300m),
            Document(13, "FZ", BankSettlementRules.Payable, remaining: 120m, arose: new DateTime(2022, 3, 10)),
            120m,
            new DateTime(2022, 3, 31),
            NoBranches);

        Assert.Empty(errors);
        Assert.Equal(BankSettlementRules.Compensation, kind);
    }

    [Fact]
    public void ACompensationNeedsADateNotBeforeEitherSettlement()
    {
        var invoice = Document(12, "FS", BankSettlementRules.Receivable);
        var purchase = Document(13, "FZ", BankSettlementRules.Payable, arose: new DateTime(2022, 3, 10));

        Assert.Equal(
            new[] { "date: required for a compensation (its issue and completion date)." },
            BankSettlementRules.CheckPair(invoice, purchase, 10m, null, NoBranches).Errors);
        Assert.Equal(
            new[] { "date: 2022-03-09 is before documentId 13 (FZ 13/2022)'s settlement arose (2022-03-10)." },
            BankSettlementRules.CheckPair(invoice, purchase, 10m, new DateTime(2022, 3, 9), NoBranches).Errors);
    }

    [Fact]
    public void ACorrectionTakesItsDateFromNexo()
    {
        var invoice = Document(12, "FS", BankSettlementRules.Receivable);
        var correction = Document(13, "KFS", BankSettlementRules.Payable, remaining: 20m);

        Assert.Empty(BankSettlementRules.CheckPair(invoice, correction, 20m, null, NoBranches).Errors);
        Assert.Equal(
            new[] { "date: a correction's settlement takes the later of the two documents' dates from Nexo; leave it out." },
            BankSettlementRules.CheckPair(invoice, correction, 20m, new DateTime(2022, 4, 1), NoBranches).Errors);
    }

    [Fact]
    public void ACorrectionThatRaisesItsInvoiceIsNotSettledAgainstIt()
    {
        var (errors, _) = BankSettlementRules.CheckPair(
            Document(12, "FS", BankSettlementRules.Receivable),
            Document(13, "KFS", BankSettlementRules.Receivable),
            10m,
            null,
            NoBranches);

        Assert.Equal(
            new[]
            {
                "documentId 12 (FS 12/2022), documentId 13 (KFS 13/2022): both settlements are receivables; only a " +
                "receivable settles a payable (a correction that raises its invoice adds to it).",
            },
            errors);
    }

    [Fact]
    public void TwoContractorsDocumentsAreNotSettledAgainstEachOther()
    {
        var (errors, _) = BankSettlementRules.CheckPair(
            Document(12, "FS", BankSettlementRules.Receivable),
            Document(13, "FZ", BankSettlementRules.Payable, payer: 8),
            10m,
            new DateTime(2022, 3, 31),
            NoBranches);

        Assert.Equal(
            new[]
            {
                "documentId 12 (FS 12/2022), documentId 13 (FZ 13/2022): their payers differ (contractor 7 (ACME), " +
                "contractor 8 (ACME)); only one contractor's documents are settled against each other.",
            },
            errors);
    }

    [Fact]
    public void APairNeverSettlesMoreThanEitherBalanceOrOutsideTheGrantedBranches()
    {
        var (errors, _) = BankSettlementRules.CheckPair(
            Document(12, "FS", BankSettlementRules.Receivable, remaining: 100m),
            Document(13, "FZ", BankSettlementRules.Payable, remaining: 40m, branch: "IT", currency: "EUR"),
            50m,
            new DateTime(2022, 3, 31),
            new[] { "DMs" });

        Assert.Equal(
            new[]
            {
                "documentId 12 (FS 12/2022), documentId 13 (FZ 13/2022): their settlements are in PLN and EUR.",
                "documentId 13 (FZ 13/2022): amount 50.00 exceeds its open balance 40.00.",
                "documentId 13 (FZ 13/2022): it is in branch IT, which this API key was not granted (granted: DMs).",
            },
            errors);
    }

    [Fact]
    public void TheBankListFiltersByAnAmountInCents()
    {
        Assert.Equal(
            new[] { "amount: greater than 0, at most 2 decimal places." },
            BankOperationReader.Validate(new BankOperationReader.Query { Amount = 10.001m }));
        Assert.Empty(BankOperationReader.Validate(new BankOperationReader.Query { Amount = 10.01m, UnsettledOnly = true }));
    }

    [Theory]
    [InlineData((byte)1, "manual")]
    [InlineData((byte)2, "mt940")]
    [InlineData((byte)3, "csv")]
    [InlineData((byte)4, "online")]
    [InlineData((byte)5, "custom")]
    [InlineData((byte)9, "9")]
    public void AnOperationsSourceIsNamed(byte source, string name)
    {
        Assert.Equal(name, BankOperationReader.SourceName(source));
    }
}
