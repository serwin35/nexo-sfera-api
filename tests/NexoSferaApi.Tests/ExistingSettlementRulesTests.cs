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
    public void APairNeverSettlesMoreThanEitherBalance()
    {
        var (errors, _) = BankSettlementRules.CheckPair(
            Document(12, "FS", BankSettlementRules.Receivable, remaining: 100m),
            Document(13, "FZ", BankSettlementRules.Payable, remaining: 40m, currency: "EUR"),
            50m,
            new DateTime(2022, 3, 31),
            new[] { "DMs" });

        Assert.Equal(
            new[]
            {
                "documentId 12 (FS 12/2022), documentId 13 (FZ 13/2022): their settlements are in PLN and EUR.",
                "documentId 13 (FZ 13/2022): amount 50.00 exceeds its open balance 40.00.",
            },
            errors);
    }

    [Fact]
    public void APairWithADocumentOutsideTheKeysBranchesRevealsNothingOfEither()
    {
        // Other branch, other payer, other currency, more than its balance: only the refusal a missing document gets.
        var (errors, kind) = BankSettlementRules.CheckPair(
            Document(12, "FS", BankSettlementRules.Receivable),
            Document(13, "FZ", BankSettlementRules.Payable, remaining: 40m, payer: 8, branch: "IT", currency: "EUR"),
            50m,
            new DateTime(2022, 3, 31),
            new[] { "DMs" });

        Assert.Equal(new[] { "againstDocumentId 13: not found, or not in a branch this API key was granted." }, errors);
        Assert.Null(kind);
        Assert.Equal(
            new[] { "documentId 12: not found, or not in a branch this API key was granted." },
            BankSettlementRules.CheckPair(
                Document(12, "FS", BankSettlementRules.Receivable, branch: null),
                Document(13, "PA", BankSettlementRules.Receivable),
                10m,
                null,
                new[] { "DMs" }).Errors);
    }

    private static readonly DateTime CompensationDate = new(2022, 5, 31);

    private static SettleDocumentsRequest CompensationOf(
        (int DocumentId, decimal Amount)[] receivables,
        (int DocumentId, decimal Amount)[] payables) => new()
    {
        Receivables = receivables.Select(l => new CompensationLineRequest { DocumentId = l.DocumentId, Amount = l.Amount }).ToList(),
        Payables = payables.Select(l => new CompensationLineRequest { DocumentId = l.DocumentId, Amount = l.Amount }).ToList(),
        Date = CompensationDate,
    };

    private static BankSettlementRules.CompensationLine Line(BankSettlementRules.DocumentFacts document, decimal amount, string field) =>
        new(document, amount, field);

    [Fact]
    public void OneInvoiceAgainstFivePurchaseInvoicesIsOneCompensation()
    {
        var request = CompensationOf(
            new[] { (17, 1000m) },
            new[] { (21, 200m), (22, 200m), (23, 200m), (24, 300m), (25, 100m) });
        Assert.True(BankSettlementRules.IsCompensationOfLines(request));
        Assert.Empty(BankSettlementRules.CheckDocumentsRequest(request));

        var errors = BankSettlementRules.CheckCompensation(
            new[] { Line(Document(17, "FS", BankSettlementRules.Receivable, remaining: 1000m), 1000m, "receivables[0]") },
            new[] { 21, 22, 23, 24, 25 }
                .Select((id, i) => Line(Document(id, "FZ", BankSettlementRules.Payable, remaining: 300m), i == 3 ? 300m : i == 4 ? 100m : 200m, $"payables[{i}]"))
                .ToList(),
            CompensationDate,
            NoBranches,
            "PLN");

        Assert.Empty(errors);
    }

    [Fact]
    public void ACompensationOfSeveralDocumentsIsOneShapeWithBothSidesAndADate()
    {
        var request = new SettleDocumentsRequest
        {
            DocumentId = 12,
            Receivables = new List<CompensationLineRequest> { new() { DocumentId = 17, Amount = 10m } },
            Payables = new List<CompensationLineRequest>(),
        };

        Assert.Equal(
            new[]
            {
                "documentId, againstDocumentId, amount: send one pair, or receivables and payables for one compensation of " +
                "several documents; not both.",
                "payables: at least one document whose settlement is a payable.",
                "date: required for a compensation (its issue and completion date).",
            },
            BankSettlementRules.CheckDocumentsRequest(request));
        Assert.False(BankSettlementRules.IsCompensationOfLines(new SettleDocumentsRequest { DocumentId = 12 }));
    }

    [Fact]
    public void ACompensationOffsetsEqualSumsOfDocumentsListedOnce()
    {
        Assert.Equal(
            new[] { "receivables, payables: they total 100.00 and 99.99; a compensation offsets equal sums." },
            BankSettlementRules.CheckDocumentsRequest(CompensationOf(new[] { (17, 100m) }, new[] { (21, 60m), (22, 39.99m) })));
        Assert.Equal(
            new[]
            {
                "receivables: document 17 is listed 2 times; send one line per document.",
                "receivables, payables: document 17 is on both sides; a document is offset on one side only.",
            },
            BankSettlementRules.CheckDocumentsRequest(CompensationOf(new[] { (17, 50m), (17, 50m) }, new[] { (17, 100m) })));
        Assert.Equal(
            new[] { "receivables[0].amount: at most 2 decimal places.", "payables[0].amount: must be greater than 0." },
            BankSettlementRules.CheckDocumentsRequest(CompensationOf(new[] { (17, 0.001m) }, new[] { (21, 0m) })));
    }

    [Fact]
    public void ACompensationTakesAtMostAHundredDocuments()
    {
        var receivables = Enumerable.Range(1, 60).Select(id => (id, 1m)).ToArray();
        var payables = Enumerable.Range(101, 41).Select(id => (id, id == 141 ? 20m : 1m)).ToArray();

        Assert.Equal(
            new[] { "receivables, payables: at most 100 documents per compensation, 101 sent." },
            BankSettlementRules.CheckDocumentsRequest(CompensationOf(receivables, payables)));
    }

    [Fact]
    public void ACompensationListsEachDocumentOnTheSideOfItsSettlement()
    {
        var wrongSide = BankSettlementRules.CheckCompensation(
            new[]
            {
                Line(Document(17, "FS", BankSettlementRules.Receivable, remaining: 1000m), 900m, "receivables[0]"),
                Line(Document(21, "FZ", BankSettlementRules.Payable), 100m, "receivables[1]"),
            },
            new[] { Line(Document(22, "FZ", BankSettlementRules.Payable, remaining: 1000m), 1000m, "payables[0]") },
            CompensationDate,
            NoBranches,
            "PLN");
        Assert.Equal(
            new[] { "receivables[1]: documentId 21 (FZ 21/2022): its settlement is a payable; list it under payables." },
            wrongSide);

        // A supplier's correction that lowers its invoice (KFZ) is a receivable, offset with the sales invoice.
        var refund = BankSettlementRules.CheckCompensation(
            new[]
            {
                Line(Document(17, "FS", BankSettlementRules.Receivable, remaining: 1000m), 500m, "receivables[0]"),
                Line(Document(18, "KFZ", BankSettlementRules.Receivable), 100m, "receivables[1]"),
            },
            new[] { Line(Document(22, "FZ", BankSettlementRules.Payable, remaining: 600m), 600m, "payables[0]") },
            CompensationDate,
            NoBranches,
            "PLN");
        Assert.Empty(refund);
    }

    [Fact]
    public void ACompensationOffsetsSalesAgainstPurchasesOfOneContractorInOneCurrency()
    {
        Assert.Equal(
            new[]
            {
                "receivables, payables: a compensation offsets sales documents (FS, KFS) against purchase documents (FZ, KFZ); " +
                "for an FS with a KFS, or an FZ with a KFZ, send documentId, againstDocumentId and amount.",
            },
            BankSettlementRules.CheckCompensation(
                new[] { Line(Document(17, "FS", BankSettlementRules.Receivable), 100m, "receivables[0]") },
                new[] { Line(Document(18, "KFS", BankSettlementRules.Payable), 100m, "payables[0]") },
                CompensationDate,
                NoBranches,
                "PLN"));

        Assert.Equal(
            new[] { "receivables, payables: one contractor's documents only; these are of contractor 7 (ACME), contractor 8 (ACME)." },
            BankSettlementRules.CheckCompensation(
                new[] { Line(Document(17, "FS", BankSettlementRules.Receivable), 100m, "receivables[0]") },
                new[] { Line(Document(22, "FZ", BankSettlementRules.Payable, payer: 8), 100m, "payables[0]") },
                CompensationDate,
                NoBranches,
                "PLN"));

        Assert.Equal(
            new[] { "receivables, payables: their settlements are in PLN, EUR; a compensation is in one currency." },
            BankSettlementRules.CheckCompensation(
                new[] { Line(Document(17, "FS", BankSettlementRules.Receivable), 100m, "receivables[0]") },
                new[] { Line(Document(22, "FZ", BankSettlementRules.Payable, currency: "EUR"), 100m, "payables[0]") },
                CompensationDate,
                NoBranches,
                "PLN"));
    }

    [Fact]
    public void ACompensationIsInTheSystemCurrencyWhenNexoNamesIt()
    {
        var receivables = new[] { Line(Document(17, "FS", BankSettlementRules.Receivable, currency: "EUR"), 100m, "receivables[0]") };
        var payables = new[] { Line(Document(22, "FZ", BankSettlementRules.Payable, currency: "EUR"), 100m, "payables[0]") };

        Assert.Equal(
            new[]
            {
                "receivables, payables: their settlements are in EUR; the bridge compensates only in the system currency " +
                "(PLN), as it sets no exchange rates.",
            },
            BankSettlementRules.CheckCompensation(receivables, payables, CompensationDate, NoBranches, "PLN"));
        Assert.Empty(BankSettlementRules.CheckCompensation(receivables, payables, CompensationDate, NoBranches, null));

        Assert.Null(BankSettlementRules.CheckSystemCurrency("pln", "PLN"));
        Assert.Null(BankSettlementRules.CheckSystemCurrency("EUR", null));
        Assert.Equal(
            "their settlements are in an unknown currency; the bridge compensates only in the system currency (PLN), as it " +
            "sets no exchange rates.",
            BankSettlementRules.CheckSystemCurrency(null, "PLN"));
    }

    [Fact]
    public void ACompensationsSideCurrencyIsSetOnlyWhenNexoHoldsNone()
    {
        Assert.Equal(BankSettlementRules.CurrencyAction.Set, BankSettlementRules.PlanCurrency(null, "PLN"));
        Assert.Equal(BankSettlementRules.CurrencyAction.Keep, BankSettlementRules.PlanCurrency("PLN", "PLN"));
        Assert.Equal(BankSettlementRules.CurrencyAction.Keep, BankSettlementRules.PlanCurrency("pln", "PLN"));
        Assert.Equal(BankSettlementRules.CurrencyAction.Clash, BankSettlementRules.PlanCurrency("EUR", "PLN"));
        Assert.Equal(BankSettlementRules.CurrencyAction.Clash, BankSettlementRules.PlanCurrency("PLN", null));
        Assert.Equal(
            "Nexo refused the compensation at WalutaNaleznosci: it holds EUR, the documents' settlements are in PLN.",
            BankSettlementRules.CurrencyClash("WalutaNaleznosci", "EUR", "PLN"));
    }

    [Fact]
    public void ARefusalNamesTheStepNexoRefused()
    {
        Assert.Equal(
            "Nexo refused the compensation at WalutaWartosci: Nie można edytować tego pola.",
            BankSettlementRules.RefusedAt("compensation", "WalutaWartosci", "Nie można edytować tego pola."));
        Assert.Equal(
            "Nexo refused the compensation at DodajPozycjeKompensaty (documentId 12): Kwota przekracza saldo.",
            BankSettlementRules.RefusedAt("compensation", BankSettlementRules.PositionStep(12), "Kwota przekracza saldo."));
        Assert.Equal(
            "Nexo refused the settlement at Rozlicz: Rozrachunek jest rozliczony.",
            BankSettlementRules.RefusedAt("settlement", "Rozlicz", "Rozrachunek jest rozliczony."));
    }

    [Fact]
    public void OnlyNexosOwnValueCurrencyIsIgnoredBeforeTheSave()
    {
        var saveOnly = BankSettlementRules.CompensationSaveOnlyMembers;

        Assert.Equal(new[] { "WalutaWartosci" }, saveOnly);
        Assert.True(BankSettlementRules.OnlyMembers(new[] { "WalutaWartosci" }, saveOnly));
        Assert.False(BankSettlementRules.OnlyMembers(new[] { "WalutaWartosci", "WalutaNaleznosci" }, saveOnly));
        Assert.False(BankSettlementRules.OnlyMembers(new[] { "WalutaNaleznosci" }, saveOnly));
        Assert.False(BankSettlementRules.OnlyMembers(new[] { "walutawartosci" }, saveOnly));
        Assert.False(BankSettlementRules.OnlyMembers(Array.Empty<string>(), saveOnly));
        Assert.False(BankSettlementRules.OnlyMembers(new[] { "", " " }, saveOnly));
    }

    [Fact]
    public void EachDocumentOfACompensationIsOpenAndArisenByItsDate()
    {
        var errors = BankSettlementRules.CheckCompensation(
            new[] { Line(Document(17, "FS", BankSettlementRules.Receivable, remaining: 50m, branch: "IT"), 60m, "receivables[0]") },
            new[]
            {
                Line(Document(22, "FZ", BankSettlementRules.Payable, arose: new DateTime(2022, 6, 1)), 60m, "payables[0]"),
                Line(Document(30, "PA", BankSettlementRules.Payable), 1m, "payables[1]"),
            },
            CompensationDate,
            new[] { "DMs", "IT" },
            "PLN");

        Assert.Equal(
            new[]
            {
                "receivables[0]: documentId 17 (FS 17/2022): amount 60.00 exceeds its open balance 50.00.",
                "date: 2022-05-31 is before documentId 22 (FZ 22/2022)'s settlement arose (2022-06-01).",
                "payables[1]: documentId 30 (PA 30/2022): only an FS, KFS, FZ or KFZ is compensated, not PA.",
            },
            errors);
    }

    [Fact]
    public void ACompensationWithADocumentOutsideTheKeysBranchesRevealsNothingOfAny()
    {
        // The other documents' problems (another payer, unequal balance, a date before they arose) stay unsaid.
        var errors = BankSettlementRules.CheckCompensation(
            new[] { Line(Document(17, "FS", BankSettlementRules.Receivable, remaining: 50m, branch: "IT"), 60m, "receivables[0]") },
            new[]
            {
                Line(Document(22, "FZ", BankSettlementRules.Payable, payer: 8, arose: new DateTime(2022, 6, 1)), 60m, "payables[0]"),
                Line(Document(23, "FZ", BankSettlementRules.Payable, branch: null), 1m, "payables[1]"),
            },
            CompensationDate,
            new[] { "DMs" },
            "PLN");

        Assert.Equal(
            new[]
            {
                "receivables[0].documentId 17: not found, or not in a branch this API key was granted.",
                "payables[1].documentId 23: not found, or not in a branch this API key was granted.",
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
