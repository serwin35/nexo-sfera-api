using System.Security.Claims;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A BP settles receivables and a BW payables of FS, KFS, FZ and KFZ of the payment's contractor, each at most its open
/// balance, the amounts adding up to the payment (or to less, with allowUnsettledRemainder); anything else is refused
/// before Nexo is asked to save.
/// </summary>
public sealed class BankSettlementRulesTests
{
    private static readonly string[] NoBranches = Array.Empty<string>();

    private static CreatePaymentRequest Settling(decimal amount, params (int DocumentId, decimal Amount)[] lines) => new()
    {
        Type = PaymentType.BP,
        Amount = amount,
        BankAccountSymbol = "mBank PLN",
        ContractorId = 7,
        Settlements = lines.Select(l => new PaymentSettlementRequest { DocumentId = l.DocumentId, Amount = l.Amount }).ToList(),
    };

    private static BankSettlementRules.DocumentFacts Invoice(
        string symbol = "FS",
        byte? type = BankSettlementRules.Receivable,
        decimal remaining = 100m,
        int? payer = 7,
        int installments = 1,
        string? currency = "PLN",
        string? branch = "DMs",
        bool canceled = false,
        int? settlementId = 501) =>
        new(12, symbol, $"{symbol} 5/2024", canceled, settlementId, type, payer, "ACME", remaining, installments, currency, branch);

    [Fact]
    public void AnUnsettledBankOperationNeedsNoAccountOrContractor()
    {
        Assert.Empty(BankSettlementRules.CheckRequest(new CreatePaymentRequest { Type = PaymentType.BP, Amount = 100m }, income: true));
    }

    [Fact]
    public void AMatchingSettlementPassesTheRequestChecks()
    {
        Assert.Empty(BankSettlementRules.CheckRequest(Settling(150m, (12, 100m), (13, 50m)), income: true));
    }

    [Fact]
    public void SettlingNeedsTheBankAccountAndTheContractor()
    {
        var request = Settling(100m, (12, 100m));
        request.BankAccountSymbol = null;
        request.ContractorId = null;

        var errors = BankSettlementRules.CheckRequest(request, income: true);

        Assert.Contains("bankAccountId or bankAccountSymbol: required to settle documents.", errors);
        Assert.Contains("contractorId or contractorNIP: required to settle documents; it must be each document's payer.", errors);
    }

    [Fact]
    public void TheAmountsMustAddUpToThePayment()
    {
        var errors = BankSettlementRules.CheckRequest(Settling(150m, (12, 100m), (13, 40m)), income: true);

        Assert.Equal(
            new[]
            {
                "settlements: the amounts add up to 140.00, the payment amount is 150.00; they must be equal (or send " +
                "allowUnsettledRemainder: true to leave the rest unsettled).",
            },
            errors);
    }

    [Fact]
    public void AllowUnsettledRemainderLeavesTheRestOnThePayment()
    {
        var request = Settling(150.01m, (12, 100m), (13, 50m));
        request.AllowUnsettledRemainder = true;

        Assert.Empty(BankSettlementRules.CheckRequest(request, income: true));
    }

    [Fact]
    public void AllowUnsettledRemainderNeverSettlesMoreThanThePayment()
    {
        var request = Settling(100m, (12, 100m), (13, 0.01m));
        request.AllowUnsettledRemainder = true;

        Assert.Equal(
            new[] { "settlements: the amounts add up to 100.01, more than the payment amount 100.00." },
            BankSettlementRules.CheckRequest(request, income: true));
    }

    [Fact]
    public void AllowUnsettledRemainderNeedsSettlements()
    {
        var request = new CreatePaymentRequest { Type = PaymentType.BW, Amount = 10m, AllowUnsettledRemainder = true };

        Assert.Equal(
            new[] { "allowUnsettledRemainder: only with settlements; without them the whole amount stays unsettled." },
            BankSettlementRules.CheckRequest(request, income: false));
    }

    [Fact]
    public void EachLineNamesADocumentAndAPositiveAmountInCents()
    {
        var request = Settling(10m);
        request.Settlements = new List<PaymentSettlementRequest>
        {
            new() { DocumentId = null, Amount = 5m },
            new() { DocumentId = 13, Amount = null },
            new() { DocumentId = 14, Amount = 0m },
            new() { DocumentId = 15, Amount = 1.005m },
        };

        var errors = BankSettlementRules.CheckRequest(request, income: true);

        Assert.Contains("settlements[0].documentId: required.", errors);
        Assert.Contains("settlements[1].amount: required.", errors);
        Assert.Contains("settlements[2].amount: must be greater than 0.", errors);
        Assert.Contains("settlements[3].amount: at most 2 decimal places.", errors);
    }

    [Fact]
    public void AVatAmountIsAPartOfThePayment()
    {
        var request = Settling(100m, (12, 100m));
        request.VatAmount = 18.70m;

        Assert.Empty(BankSettlementRules.CheckRequest(request, income: true));
        Assert.Empty(BankSettlementRules.CheckRequest(request, income: false));
    }

    [Theory]
    [InlineData("0", "vatAmount: must be greater than 0.")]
    [InlineData("-0.01", "vatAmount: must be greater than 0.")]
    [InlineData("18.705", "vatAmount: at most 2 decimal places.")]
    [InlineData("100", "vatAmount: must be less than the payment amount 100.00.")]
    [InlineData("100.01", "vatAmount: must be less than the payment amount 100.00.")]
    public void AnyOtherVatAmountIsRefused(string vatAmount, string refusal)
    {
        var request = Settling(100m, (12, 100m));
        request.VatAmount = decimal.Parse(vatAmount, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(new[] { refusal }, BankSettlementRules.CheckRequest(request, income: true));
        Assert.Equal(new[] { refusal }, BankSettlementRules.CheckRequest(request, income: false));
    }

    [Fact]
    public void ADocumentListedTwiceIsRefused()
    {
        var errors = BankSettlementRules.CheckRequest(Settling(100m, (12, 60m), (12, 40m)), income: false);

        Assert.Contains("settlements: document 12 is listed 2 times; send one line per document.", errors);
    }

    [Fact]
    public void DocumentIdsToSettlePointsToSettlements()
    {
        var request = new CreatePaymentRequest { Type = PaymentType.BW, Amount = 10m, DocumentIdsToSettle = new List<int> { 12 } };

        var errors = BankSettlementRules.CheckRequest(request, income: false);

        Assert.Equal(new[] { "documentIdsToSettle: not supported (it names no amounts); send settlements: [{documentId, amount}]." }, errors);
    }

    [Fact]
    public void FieldsABankOperationCannotHoldAreRefusedNotIgnored()
    {
        var request = new CreatePaymentRequest
        {
            Type = PaymentType.BP,
            Amount = 10m,
            CashRegisterId = 1,
            CashRegisterSymbol = "KASA",
            Notes = "note",
            ContractorName = "Jan",
            ContractorId = 1,
            ContractorNIP = "1234563218",
            BankAccountId = 3,
            BankAccountSymbol = "mBank",
        };

        var errors = BankSettlementRules.CheckRequest(request, income: true);

        Assert.Contains("cashRegisterId: KP and KW only.", errors);
        Assert.Contains("cashRegisterSymbol: KP and KW only.", errors);
        Assert.Contains("notes: a bank operation has no notes in Nexo; send title.", errors);
        Assert.Contains("contractorName: not supported by BP; send contractorId or contractorNIP.", errors);
        Assert.Contains("contractorId, contractorNIP: send one of them.", errors);
        Assert.Contains("bankAccountId, bankAccountSymbol: send one of them.", errors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" ILUO-1")]
    [InlineData("ILUO-1 ")]
    public void AnExternalReferenceIsNotBlankOrPadded(string reference)
    {
        var request = new CreatePaymentRequest { Type = PaymentType.BP, Amount = 10m, ExternalReference = reference };

        Assert.Contains("externalReference: must not be empty or start or end with a space.",
            BankSettlementRules.CheckRequest(request, income: true));
    }

    [Fact]
    public void APaymentAmountInCentsOnly()
    {
        var request = new CreatePaymentRequest { Type = PaymentType.BP, Amount = 10.001m };

        Assert.Equal(new[] { "amount: at most 2 decimal places." }, BankSettlementRules.CheckRequest(request, income: true));
    }

    [Fact]
    public void AtMostOneHundredDocumentsPerPayment()
    {
        var lines = Enumerable.Range(1, BankSettlementRules.MaxSettlements + 1).Select(i => (i, 1m)).ToArray();

        var errors = BankSettlementRules.CheckRequest(Settling(lines.Length, lines), income: true);

        Assert.Contains("settlements: at most 100 documents per payment, 101 sent.", errors);
    }

    [Fact]
    public void CashPaymentsRefuseEverySettlementField()
    {
        var request = new CreatePaymentRequest
        {
            Type = PaymentType.KP,
            Amount = 10m,
            Settlements = new List<PaymentSettlementRequest> { new() { DocumentId = 12, Amount = 10m } },
            AllowUnsettledRemainder = true,
            ExternalReference = "ILUO-1",
            DryRun = true,
            VatAmount = 1.87m,
        };

        Assert.Equal(
            new[]
            {
                CashAmountRefused,
                "settlements: BP and BW only; KP and KW do not settle documents.",
                "allowUnsettledRemainder: BP and BW only.",
                "externalReference: BP and BW only.",
                "dryRun: BP and BW only.",
                "vatAmount: BP and BW only.",
            },
            BankSettlementRules.CheckCashRequest(request));
    }

    private const string CashAmountRefused =
        "amount: KP and KW are not supported; the bridge cannot write the amount of a cash operation. Enter it in Subiekt.";

    /// <summary>The write behind KP and KW never set the amount, so even a request with nothing else wrong is refused.</summary>
    [Theory]
    [InlineData(PaymentType.KP)]
    [InlineData(PaymentType.KW)]
    public void ACashPaymentIsRefusedForItsAmount(PaymentType type)
    {
        var request = new CreatePaymentRequest { Type = type, Amount = 10m, Title = "Wpłata" };

        Assert.Equal(new[] { CashAmountRefused }, BankSettlementRules.CheckCashRequest(request));
    }

    [Fact]
    public void ACashPaymentInAnotherCurrencyNamesTheCurrencyToo()
    {
        var request = new CreatePaymentRequest { Type = PaymentType.KP, Amount = 10m, Currency = "EUR" };

        Assert.Equal(
            new[]
            {
                CashAmountRefused,
                "currency: EUR is not applied by KP and KW, which issues in PLN only; leave it out or send PLN.",
            },
            BankSettlementRules.CheckCashRequest(request));
    }

    [Theory]
    [InlineData("FS")]
    [InlineData("KFS")]
    public void ABpPaysAReceivableOfThePayerWithinItsBalance(string symbol)
    {
        Assert.Empty(BankSettlementRules.CheckDocument(Invoice(symbol), 100m, income: true, 7, "PLN", NoBranches));
    }

    [Theory]
    [InlineData("FZ")]
    [InlineData("KFZ")]
    public void ABwPaysAPayableOfThePayerWithinItsBalance(string symbol)
    {
        var document = Invoice(symbol, type: BankSettlementRules.Payable);

        Assert.Empty(BankSettlementRules.CheckDocument(document, 40m, income: false, 7, "pln", NoBranches));
    }

    [Fact]
    public void ABpPaysASupplierRefundOfAPurchaseCorrection()
    {
        var refund = Invoice("KFZ", BankSettlementRules.Receivable);

        Assert.Empty(BankSettlementRules.CheckDocument(refund, 10m, income: true, 7, "PLN", NoBranches));
    }

    [Fact]
    public void ABwPaysACustomerRefundOfASalesCorrection()
    {
        var refund = Invoice("KFS", BankSettlementRules.Payable);

        Assert.Empty(BankSettlementRules.CheckDocument(refund, 10m, income: false, 7, "PLN", NoBranches));
    }

    [Fact]
    public void ABpRefusesAPayableByName()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice("FZ", BankSettlementRules.Payable), 10m, income: true, 7, "PLN", NoBranches);

        Assert.Equal(new[] { "documentId 12 (FZ 5/2024): its settlement is a payable (owed to the contractor); a BP pays receivables only." }, errors);
    }

    [Fact]
    public void ABwRefusesAReceivableByName()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice("FS"), 10m, income: false, 7, "PLN", NoBranches);

        Assert.Equal(new[] { "documentId 12 (FS 5/2024): its settlement is a receivable (owed by the contractor); a BW pays payables only." }, errors);
    }

    [Fact]
    public void OnlyInvoicesAndTheirCorrectionsAreSettled()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice("PA"), 10m, income: true, 7, "PLN", NoBranches);

        Assert.Equal(new[] { "documentId 12 (PA 5/2024): a BP settles FS, KFS, FZ and KFZ; PA is not one of them." }, errors);
    }

    [Fact]
    public void ABpRefusesACorrectionThatRefundsTheCustomer()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice("KFS", BankSettlementRules.Payable), 10m, income: true, 7, "PLN", NoBranches);

        Assert.Equal(new[] { "documentId 12 (KFS 5/2024): its settlement is a payable (owed to the contractor); a BP pays receivables only." }, errors);
    }

    [Fact]
    public void AnAmountOverTheOpenBalanceIsRefused()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice(remaining: 80m), 100m, income: true, 7, "PLN", NoBranches);

        Assert.Equal(new[] { "documentId 12 (FS 5/2024): amount 100.00 exceeds its open balance 80.00." }, errors);
    }

    [Fact]
    public void ASettledDocumentIsRefused()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice(remaining: 0m), 10m, income: true, 7, "PLN", NoBranches);

        Assert.Equal(new[] { "documentId 12 (FS 5/2024): it is already settled (open balance 0.00)." }, errors);
    }

    [Fact]
    public void AnotherPayerIsRefusedNamingBoth()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice(payer: 9), 10m, income: true, 7, "PLN", NoBranches);

        Assert.Equal(new[] { "documentId 12 (FS 5/2024): its payer is contractor 9 (ACME); the payment's contractor is 7." }, errors);
    }

    [Fact]
    public void InstalmentsAndAnotherCurrencyAreRefused()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice(installments: 3, currency: "EUR"), 10m, income: true, 7, "PLN", NoBranches);

        Assert.Equal(
            new[]
            {
                "documentId 12 (FS 5/2024): its settlement has 3 instalments; only documents with one instalment are settled.",
                "documentId 12 (FS 5/2024): its settlement is in EUR, the bank account in PLN.",
            },
            errors);
    }

    [Fact]
    public void ACancelledDocumentOrOneWithoutASettlementIsRefused()
    {
        Assert.Equal(new[] { "documentId 12 (FS 5/2024): the document is cancelled." },
            BankSettlementRules.CheckDocument(Invoice(canceled: true), 10m, income: true, 7, "PLN", NoBranches));
        Assert.Equal(new[] { "documentId 12 (FS 5/2024): Nexo holds no settlement (rozrachunek) for it." },
            BankSettlementRules.CheckDocument(Invoice(settlementId: null, type: null), 10m, income: true, 7, "PLN", NoBranches));
    }

    [Fact]
    public void AKeyWithoutBranchesSettlesAnyBranch()
    {
        Assert.Empty(BankSettlementRules.CheckDocument(Invoice(branch: "IT"), 10m, income: true, 7, "PLN", NoBranches));
    }

    [Fact]
    public void AKeyGrantedTheBranchSettlesIt()
    {
        Assert.Empty(BankSettlementRules.CheckDocument(Invoice(branch: "IT"), 10m, income: true, 7, "PLN", new[] { "DMs", "IT" }));
    }

    [Fact]
    public void AKeyNotGrantedTheBranchIsRefusedAsIfTheDocumentWereNotThere()
    {
        var errors = BankSettlementRules.CheckDocument(Invoice(branch: "IT"), 10m, income: true, 7, "PLN", new[] { "DMs" });

        Assert.Equal(new[] { "documentId 12: not found, or not in a branch this API key was granted." }, errors);
        Assert.Equal(BankSettlementRules.NotAccessible("documentId", 12), errors.Single());
    }

    [Fact]
    public void ADocumentOutsideTheKeysBranchesRevealsNothingElse()
    {
        // Another payer, another currency, more than its balance and no branch at all: still only the one refusal.
        var errors = BankSettlementRules.CheckDocument(
            Invoice(branch: null), 10_000m, income: true, 99, "EUR", new[] { "DMs" });

        Assert.Equal(new[] { "documentId 12: not found, or not in a branch this API key was granted." }, errors);
        Assert.True(BankSettlementRules.Accessible(Invoice(branch: null), Array.Empty<string>()));
    }

    [Fact]
    public void GrantedBranchesComeFromTheKeysClaims()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("NexoBranch", "DMs"),
            new Claim(RequestBranch.AllowedClaim, "DMs"),
            new Claim(RequestBranch.AllowedClaim, "IT"),
        }));

        Assert.Equal(new[] { "DMs", "IT" }, RequestBranch.Granted(user));
        Assert.Empty(RequestBranch.Granted(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    [Fact]
    public void TheBankListTakesBankTypesAndBoundedPages()
    {
        var errors = BankOperationReader.Validate(new BankOperationReader.Query { Type = PaymentType.KP, Page = 0, PageSize = 501 });

        Assert.Equal(
            new[]
            {
                "page: must be at least 1.",
                "pageSize: must be between 1 and 500.",
                "type: BP or BW (KP and KW are cash operations).",
            },
            errors);
        Assert.Empty(BankOperationReader.Validate(new BankOperationReader.Query { Type = PaymentType.BW }));
    }
}
