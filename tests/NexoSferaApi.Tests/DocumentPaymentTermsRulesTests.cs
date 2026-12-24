using System.Text.Json;
using NexoSferaApi.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.DocumentPaymentTermsRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// A saved FS, KFS, FZ or KFZ gets one deferred payment instead of its immediate one only when the finance document of
/// that payment settles it and nothing else; anything else is refused before Nexo is asked to save.
/// </summary>
public sealed class DocumentPaymentTermsRulesTests
{
    private const int DocumentSettlement = 900;
    private const int KwSettlement = 950;
    private static readonly string[] NoBranches = Array.Empty<string>();

    /// <summary>FZ 2022/02/8: paid at issue by a KW in cash, 1742.20, which settles only this invoice.</summary>
    private static Rules.DocumentFacts PaidAtIssue(
        string symbol = "FZ",
        Rules.FinanceDocument? finance = null,
        IReadOnlyList<Rules.Link>? links = null,
        decimal amount = 1742.20m,
        string? currency = "PLN",
        string? branch = "DMs",
        bool canceled = false,
        bool fromFiscalDevice = false,
        string? ksefNumber = null,
        string? ksefStatus = "NieDotyczy",
        int installments = 1,
        IReadOnlyList<Rules.Payment>? payments = null) =>
        new(
            12, symbol, $"{symbol} 2022/02/8", canceled, fromFiscalDevice, currency, branch, ksefNumber, ksefStatus, amount,
            DocumentSettlement, installments,
            payments ?? new[] { new Rules.Payment(31, Rules.Immediate, 1, "Gotówka", amount, null, null, finance ?? Kw(amount)) },
            links ?? OwnSettlement(amount));

    private static Rules.FinanceDocument Kw(
        decimal amount = 1742.20m,
        int? sourcePaymentId = 31,
        bool usedAsPrepayment = false,
        Rules.FinanceKind kind = Rules.FinanceKind.CashDisbursement,
        bool onBankStatement = false) =>
        new(kind, 77, "KW 12/2022", amount, new DateTime(2022, 2, 8), "KASA", null, sourcePaymentId, KwSettlement,
            onBankStatement, usedAsPrepayment);

    /// <summary>The one settlement entry each side of the KW: the invoice's settlement against the KW's.</summary>
    private static Rules.Link[] OwnSettlement(decimal amount) => new[]
    {
        new Rules.Link(DocumentSettlement, 1, 400, 1, amount, new[] { KwSettlement }),
        new Rules.Link(KwSettlement, 2, 400, 1, amount, new[] { DocumentSettlement }),
    };

    private static Rules.DocumentFacts Deferred(IReadOnlyList<Rules.Link>? links = null, DateTime? due = null, int formId = 3) =>
        PaidAtIssue(
            payments: new[] { new Rules.Payment(32, Rules.Deferred, formId, "Przelew", 1742.20m, due ?? new DateTime(2022, 2, 24), 16, null) },
            links: links ?? Array.Empty<Rules.Link>());

    private static DocumentPaymentTermsRequest Request() => new() { PaymentMethod = "Przelew", DueDate = new DateTime(2022, 2, 24) };

    private static Rules.FormFacts Transfer(bool active = true, bool? deferred = true, bool? sales = true, bool? purchase = true, string? currency = null) =>
        new(3, "Przelew", active, deferred, sales, purchase, currency);

    private static DocumentPaymentDto Saved(
        string kind = "Deferred", int formId = 3, decimal amount = 1742.20m, DateTime? due = null, int days = 16) =>
        new() { Kind = kind, PaymentMethodId = formId, Amount = amount, DueDate = due ?? new DateTime(2022, 2, 24), DueDays = days };

    [Fact]
    public void WhatTheSaveLeftIsComparedWithTheRequest()
    {
        var due = new DateTime(2022, 2, 24);
        List<string> Differences(params DocumentPaymentDto[] payments) =>
            Rules.SavedDifferences(payments, 3, 1742.20m, due, null, null);

        Assert.Empty(Differences(Saved()));
        Assert.Empty(Rules.SavedDifferences(new[] { Saved() }, 3, 1742.20m, null, 16, null));
        Assert.Single(Differences());
        Assert.Single(Differences(Saved(), Saved()));
        Assert.Single(Differences(Saved(kind: "Immediate")));
        Assert.Single(Differences(Saved(formId: 4)));
        Assert.Single(Differences(Saved(amount: 1742.19m)));
        Assert.Single(Differences(Saved(due: due.AddDays(1))));
        Assert.Single(Rules.SavedDifferences(new[] { Saved() }, 3, 1742.20m, null, 14, null));
        Assert.Contains("still holds KW 12/2022 (id 77)",
            Assert.Single(Rules.SavedDifferences(new[] { Saved() }, 3, 1742.20m, due, null, Kw())));
    }

    [Fact]
    public void ASaveThatDiffersFromTheRequestIsNotOk()
    {
        var kept = DocumentPaymentTermsWriter.AfterSave(new DocumentPaymentTermsDto { Changed = true }, "kept", "not kept", NullLogger.Instance);
        Assert.Equal((DocumentPaymentTermsWriter.Status.Ok, "kept"), (kept.Status, kept.Message));
        Assert.Empty(kept.Errors);

        var differs = DocumentPaymentTermsWriter.AfterSave(
            new DocumentPaymentTermsDto { Changed = true, NotKept = { "another payment" } }, "kept", "not kept", NullLogger.Instance);
        Assert.Equal((DocumentPaymentTermsWriter.Status.NotKept, "not kept"), (differs.Status, differs.Message));
        Assert.Equal(new[] { "another payment" }, differs.Errors);
        Assert.True(differs.Result!.Changed);
    }

    [Theory]
    [InlineData(DocumentPaymentTermsWriter.Status.Ok, 200)]
    [InlineData(DocumentPaymentTermsWriter.Status.NotFound, 404)]
    [InlineData(DocumentPaymentTermsWriter.Status.Refused, 400)]
    [InlineData(DocumentPaymentTermsWriter.Status.NotAsExpected, 409)]
    [InlineData(DocumentPaymentTermsWriter.Status.SaveFailed, 500)]
    [InlineData(DocumentPaymentTermsWriter.Status.NotKept, 500)]
    public void EachOutcomeHasItsHttpStatusAndOnlyOkIsASuccess(DocumentPaymentTermsWriter.Status status, int expected)
    {
        var outcome = new DocumentPaymentTermsWriter.Outcome { Status = status, Message = "said", Result = new DocumentPaymentTermsDto() };
        outcome.Errors.Add("why");

        Assert.Equal(expected, DocumentPaymentTermsWriter.HttpStatusOf(status));
        var response = DocumentPaymentTermsWriter.ResponseOf(outcome);
        Assert.Equal(expected == 200, response.Success);
        Assert.Same(outcome.Result, response.Data);
        Assert.Equal("said", response.Message);
        Assert.Equal(new[] { "why" }, response.Errors);
    }

    [Fact]
    public void ARepeatedImmediatePaymentThatLeavesSomethingToSettleIsStillNotKept()
    {
        DocumentPaymentTermsWriter.Outcome Repeat(decimal? remaining) => DocumentPaymentTermsWriter.Replayed(
            new DocumentPaymentTermsDto { RemainingAmount = remaining }, "FZ 1", immediate: true, NullLogger.Instance);

        var settled = Repeat(0m);
        Assert.Equal(DocumentPaymentTermsWriter.Status.Ok, settled.Status);
        Assert.Empty(settled.Result!.NotKept);

        foreach (var (remaining, text) in new[] { ((decimal?)12.5m, "12.50"), (null, "(nieznane)") })
        {
            var unsettled = Repeat(remaining);
            Assert.Equal(DocumentPaymentTermsWriter.Status.NotKept, unsettled.Status);
            Assert.Contains(text, Assert.Single(unsettled.Errors));
            Assert.Equal(unsettled.Errors, unsettled.Result!.NotKept);
            Assert.False(unsettled.Result.Changed);
        }
    }

    [Fact]
    public void ADryRunOfAnUnsettledImmediatePaymentWarnsInsteadOfFailing()
    {
        var checkedOnly = DocumentPaymentTermsWriter.Replayed(
            new DocumentPaymentTermsDto { DryRun = true, RemainingAmount = 12.5m }, "FZ 1", immediate: true, NullLogger.Instance);

        Assert.Equal(DocumentPaymentTermsWriter.Status.Ok, checkedOnly.Status);
        Assert.Contains("12.50", Assert.Single(checkedOnly.Result!.Warnings));
        Assert.Empty(checkedOnly.Result.NotKept);
        Assert.Empty(checkedOnly.Errors);
    }

    /// <summary>A KW Nexo kept after the first save is not tied to the document any more, so 200 must not read as "it is gone".</summary>
    [Fact]
    public void ARepeatedDeferredPaymentSaysWhatItDoesNotConfirm()
    {
        var repeated = DocumentPaymentTermsWriter.Replayed(
            new DocumentPaymentTermsDto { RemainingAmount = 1742.20m }, "FZ 1", immediate: false, NullLogger.Instance);

        Assert.Equal(DocumentPaymentTermsWriter.Status.Ok, repeated.Status);
        Assert.Empty(repeated.Result!.NotKept);
        Assert.Contains("removedFinanceDocument", Assert.Single(repeated.Result.Warnings));
    }

    [Fact]
    public void AFormAndADueDatePassTheRequestChecks()
    {
        Assert.Empty(Rules.CheckRequest(Request()));
        Assert.Empty(Rules.CheckRequest(new DocumentPaymentTermsRequest { PaymentMethodId = 3, DueDays = 14 }));
    }

    [Fact]
    public void TheFormAndTheDueDateAreEachNamedOnce()
    {
        var errors = Rules.CheckRequest(new DocumentPaymentTermsRequest
        {
            PaymentMethodId = 3, PaymentMethod = "Przelew", DueDate = new DateTime(2022, 2, 24), DueDays = 14,
        });

        Assert.Contains("paymentMethodId, paymentMethod: send one of them.", errors);
        Assert.Contains("dueDate, dueDays: send one of them.", errors);
        Assert.Equal(2, Rules.CheckRequest(new DocumentPaymentTermsRequest()).Count);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(Rules.MaxDueDays + 1)]
    public void DueDaysOutOfRangeAreRefused(int days)
    {
        var errors = Rules.CheckRequest(new DocumentPaymentTermsRequest { PaymentMethodId = 3, DueDays = days });

        Assert.Equal(new[] { $"dueDays: must be between 0 and {Rules.MaxDueDays}." }, errors);
    }

    [Fact]
    public void AnEmptyFormNameIsRefused()
    {
        var errors = Rules.CheckRequest(new DocumentPaymentTermsRequest { PaymentMethod = " ", DueDays = 14 });

        Assert.Equal(new[] { "paymentMethod: must not be empty." }, errors);
    }

    [Fact]
    public void FieldsTheEndpointDoesNotApplyAreRefusedNotIgnored()
    {
        var request = JsonSerializer.Deserialize<DocumentPaymentTermsRequest>(
            "{\"paymentMethod\":\"Przelew\",\"dueDays\":14,\"amount\":100,\"installments\":2,\"expected\":{\"kind\":\"Immediate\",\"currency\":\"EUR\"}}",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        var errors = Rules.CheckRequest(request);

        Assert.Equal(
            new[] { "amount: not applied by this endpoint.", "installments: not applied by this endpoint.", "expected.currency: not applied by this endpoint." },
            errors);
    }

    [Fact]
    public void TheExpectedBlockIsChecked()
    {
        var request = Request();
        request.Expected = new ExpectedDocumentPayment();
        Assert.Contains("expected: name at least one of kind, paymentMethodId, paymentMethod, amount (or leave it out).", Rules.CheckRequest(request));

        request.Expected = new ExpectedDocumentPayment { Kind = "Cash", PaymentMethodId = 1, PaymentMethod = "Gotówka", Amount = 1.005m };
        var errors = Rules.CheckRequest(request);

        Assert.Contains("expected.kind: 'Cash' is not one of Prepayment, Immediate, Deferred.", errors);
        Assert.Contains("expected.paymentMethodId, expected.paymentMethod: send one of them.", errors);
        Assert.Contains("expected.amount: at most 2 decimal places.", errors);
    }

    [Fact]
    public void TheExpectedPaymentMatches()
    {
        var expected = new ExpectedDocumentPayment { Kind = "immediate", PaymentMethod = "gotówka", Amount = 1742.20m };

        Assert.Empty(Rules.CheckExpected(expected, PaidAtIssue()));
    }

    [Fact]
    public void AnotherPaymentThanExpectedIsReported()
    {
        var expected = new ExpectedDocumentPayment { Kind = "Immediate", PaymentMethodId = 2, Amount = 1700m };

        var differences = Rules.CheckExpected(expected, Deferred());

        Assert.Equal(
            new[]
            {
                "expected.kind: the payment is Deferred, expected Immediate.",
                "expected.paymentMethodId: the payment form is Przelew (3), expected 2.",
                "expected.amount: the payment is 1742.20, expected 1700.00.",
            },
            differences);
    }

    [Fact]
    public void ADocumentWithSeveralPaymentsNeverMatchesTheExpectedOne()
    {
        var two = PaidAtIssue(payments: new[]
        {
            new Rules.Payment(31, Rules.Immediate, 1, "Gotówka", 742.20m, null, null, Kw(742.20m)),
            new Rules.Payment(32, Rules.Deferred, 3, "Przelew", 1000m, new DateTime(2022, 2, 24), 16, null),
        });

        var differences = Rules.CheckExpected(new ExpectedDocumentPayment { Kind = "Immediate" }, two);

        Assert.Equal(new[] { "expected: documentId 12 (FZ 2022/02/8) has 2 payments, not one." }, differences);
    }

    [Fact]
    public void ADocumentPaidAtIssueByItsOwnKwIsChanged()
    {
        Assert.Empty(Rules.CheckDocument(PaidAtIssue(), NoBranches));
        Assert.Empty(Rules.CheckDocument(PaidAtIssue(symbol: "FS", finance: Kw(kind: Rules.FinanceKind.CashReceipt)), NoBranches));
    }

    [Fact]
    public void ADocumentPaidAtIssueByItsOwnBankOperationOrSettlementRecordIsChanged()
    {
        var bank = Kw(kind: Rules.FinanceKind.BankReceipt);
        var record = new Rules.FinanceDocument(
            Rules.FinanceKind.SettlementOnly, KwSettlement, null, 1742.20m, null, null, null, null, KwSettlement, false, false);

        Assert.Empty(Rules.CheckDocument(PaidAtIssue(symbol: "FS", finance: bank), NoBranches));
        Assert.Empty(Rules.CheckDocument(PaidAtIssue(symbol: "KFS", finance: record), NoBranches));
    }

    [Fact]
    public void AnUnsettledDeferredPaymentIsChanged()
    {
        Assert.Empty(Rules.CheckDocument(Deferred(), NoBranches));
    }

    [Theory]
    [InlineData("PA")]
    [InlineData("PAi")]
    public void ReceiptsAreRefused(string symbol)
    {
        var errors = Rules.CheckDocument(PaidAtIssue(symbol: symbol), NoBranches);

        Assert.Equal(new[] { $"documentId 12 ({symbol} 2022/02/8): receipts are not changed by this endpoint (a receipt is paid at the till)." }, errors);
    }

    [Fact]
    public void OtherDocumentsAreRefused()
    {
        var errors = Rules.CheckDocument(PaidAtIssue(symbol: "WZ"), NoBranches);

        Assert.Equal(new[] { "documentId 12 (WZ 2022/02/8): only FS, KFS, FZ, KFZ are changed by this endpoint." }, errors);
    }

    [Fact]
    public void ACancelledFiscalOrForeignCurrencyDocumentIsRefused()
    {
        var errors = Rules.CheckDocument(PaidAtIssue(canceled: true, fromFiscalDevice: true, currency: "EUR"), NoBranches);

        Assert.Contains("documentId 12 (FZ 2022/02/8): it is cancelled.", errors);
        Assert.Contains("documentId 12 (FZ 2022/02/8): it comes from a fiscal device.", errors);
        Assert.Contains("documentId 12 (FZ 2022/02/8): it is in EUR; only PLN documents are changed.", errors);
    }

    [Fact]
    public void ADocumentInABranchTheKeyWasNotGrantedIsAnsweredAsAMissingOne()
    {
        var granted = new[] { "IT" };

        Assert.False(Rules.Accessible(PaidAtIssue(), granted));
        Assert.False(Rules.Accessible(PaidAtIssue(branch: null), granted));
        Assert.True(Rules.Accessible(PaidAtIssue(), new[] { "DMs", "IT" }));
        Assert.True(Rules.Accessible(PaidAtIssue(branch: null), NoBranches));
        Assert.Equal(
            new[] { "documentId 12: not found, or not in a branch this API key was granted." },
            Rules.CheckDocument(PaidAtIssue(), granted));
    }

    [Fact]
    public void ADocumentOutsideTheKeysBranchesRevealsNothingOnPaymentTerms()
    {
        // Cancelled, fiscal, in EUR, a sales invoice sent to KSeF, settled by a compensation: none of it is said.
        var links = new[] { new Rules.Link(DocumentSettlement, 1, 402, Rules.Compensation, 1742.20m, new[] { 991 }) };
        var errors = Rules.CheckDocument(
            PaidAtIssue(symbol: "FS", canceled: true, fromFiscalDevice: true, currency: "EUR",
                ksefNumber: "5260001246-20260210-ABC", ksefStatus: "PrzyjetoWKsef", links: links),
            new[] { "IT" });

        Assert.Equal(new[] { "documentId 12: not found, or not in a branch this API key was granted." }, errors);
        Assert.DoesNotContain(errors, e => e.Contains("2022/02/8") || e.Contains("DMs") || e.Contains("KSeF"));
    }

    [Fact]
    public void ASalesInvoiceSentToKsefIsRefused()
    {
        var numbered = Rules.CheckDocument(PaidAtIssue(symbol: "FS", finance: Kw(kind: Rules.FinanceKind.CashReceipt), ksefNumber: "5260001246-20260210-ABC"), NoBranches);
        var sent = Rules.CheckDocument(PaidAtIssue(symbol: "FS", finance: Kw(kind: Rules.FinanceKind.CashReceipt), ksefStatus: "PrzyjetoWKsef"), NoBranches);

        Assert.Equal(new[] { "documentId 12 (FS 2022/02/8): it has KSeF number 5260001246-20260210-ABC; an invoice sent to KSeF keeps its payment terms." }, numbered);
        Assert.Equal(new[] { "documentId 12 (FS 2022/02/8): its KSeF status is PrzyjetoWKsef; an invoice sent to KSeF keeps its payment terms." }, sent);
    }

    [Theory]
    [InlineData("FS")]
    [InlineData("KFS")]
    public void ASalesDocumentWithAGeneratedEInvoiceIsRefused(string symbol)
    {
        List<string> Check(string? status) => Rules.CheckDocument(
            PaidAtIssue(symbol: symbol, finance: Kw(kind: Rules.FinanceKind.CashReceipt), ksefStatus: status), NoBranches);

        Assert.All(new[] { "DoWyslania", "BladWysylki", "NiezgodneZeSchematem", "Nieokreslony" }, status =>
            Assert.Contains($"its KSeF status is {status}; an e-invoice was generated", Assert.Single(Check(status))));
        Assert.Contains("its KSeF status could not be read", Assert.Single(Check(null)));
        Assert.All(Rules.PassingKsefStatuses, status => Assert.Empty(Check(status)));
    }

    /// <summary>The status may be older than the e-invoice: the e-invoices counted in SQL refuse on their own.</summary>
    [Theory]
    [InlineData("FS")]
    [InlineData("KFS")]
    public void AnEInvoiceRefusesWhateverTheStatusSays(string symbol)
    {
        Assert.All(Rules.PassingKsefStatuses, status =>
        {
            var held = PaidAtIssue(symbol, ksefStatus: status) with { ElectronicDocuments = 1 };
            Assert.Contains("Nexo holds 1 e-invoice(s) for it", Rules.KsefRefusal(held));
            Assert.Contains(Rules.CheckDocument(held, NoBranches), error => error == Rules.KsefRefusal(held));
            Assert.Contains("ma w nexo e-Fakturę (1)", DocumentImmediatePaymentRules.KsefRefusal(held));
            Assert.Null(Rules.KsefRefusal(held with { ElectronicDocuments = 0 }));
        });

        // What Nexo's copy says once the document is open counts as well, and so does a copy that says nothing.
        var before = PaidAtIssue(symbol, ksefStatus: "DoWyslaniaNieWygenerowano");
        Assert.Contains("an e-invoice was generated", Rules.KsefRefusal(before with { KsefStatus = "DoWyslania" }));
        Assert.Contains("could not be read", Rules.KsefRefusal(before with { KsefStatus = null }));
    }

    [Fact]
    public void APurchaseInvoiceMayHoldTheEInvoiceItWasReceivedAs()
    {
        var received = PaidAtIssue("FZ") with { ElectronicDocuments = 1 };

        Assert.Null(Rules.KsefRefusal(received));
        Assert.Null(DocumentImmediatePaymentRules.KsefRefusal(received));
    }

    [Fact]
    public void APurchaseInvoiceReceivedFromKsefIsNotRefusedForItsNumber()
    {
        Assert.Empty(Rules.CheckDocument(PaidAtIssue(ksefNumber: "1234567890-20260210-DEF", ksefStatus: "NieDotyczy"), NoBranches));
    }

    [Fact]
    public void SeveralPaymentsOrInstalmentsAreRefused()
    {
        var two = PaidAtIssue(installments: 2, payments: new[]
        {
            new Rules.Payment(31, Rules.Immediate, 1, "Gotówka", 742.20m, null, null, Kw(742.20m)),
            new Rules.Payment(32, Rules.Deferred, 3, "Przelew", 1000m, new DateTime(2022, 2, 24), 16, null),
        });

        var errors = Rules.CheckDocument(two, NoBranches);

        Assert.Equal(
            new[]
            {
                "documentId 12 (FZ 2022/02/8): its settlement has 2 instalments; only a single payment is changed.",
                "documentId 12 (FZ 2022/02/8): it has 2 payments; only a document with a single payment is changed.",
            },
            errors);
    }

    [Fact]
    public void APaymentOfLessThanTheAmountToPayIsRefused()
    {
        var partial = PaidAtIssue(payments: new[] { new Rules.Payment(31, Rules.Immediate, 1, "Gotówka", 1000m, null, null, Kw(1000m)) });

        var errors = Rules.CheckDocument(partial, NoBranches);

        Assert.Equal(new[] { "documentId 12 (FZ 2022/02/8): its payment is 1000.00, the amount to pay 1742.20; only a payment of the full amount is changed." }, errors);
    }

    [Fact]
    public void ADocumentPaidByABankOperationIsRefused()
    {
        // The KW settles part of it, a BW (settlement 990) the rest.
        var links = new[]
        {
            new Rules.Link(DocumentSettlement, 1, 400, 1, 1000m, new[] { KwSettlement }),
            new Rules.Link(DocumentSettlement, 3, 401, 1, 742.20m, new[] { 990 }),
            new Rules.Link(KwSettlement, 2, 400, 1, 1000m, new[] { DocumentSettlement }),
        };

        var errors = Rules.CheckDocument(PaidAtIssue(links: links), NoBranches);

        Assert.Equal(new[] { "documentId 12 (FZ 2022/02/8): it is settled by settlement entry 401 with settlement 990, not by its immediate payment; change it in Nexo." }, errors);
    }

    [Fact]
    public void ACompensatedDocumentIsRefused()
    {
        var links = new[] { new Rules.Link(DocumentSettlement, 1, 402, Rules.Compensation, 1742.20m, new[] { 991 }) };

        var errors = Rules.CheckDocument(PaidAtIssue(links: links), NoBranches);

        Assert.Contains("documentId 12 (FZ 2022/02/8): it is settled by compensation 402 with settlement 991, not by its immediate payment; change it in Nexo.", errors);
    }

    [Fact]
    public void AKwThatAlsoSettlesAnotherDocumentIsNotRemoved()
    {
        var links = OwnSettlement(1742.20m).Append(new Rules.Link(KwSettlement, 4, 403, 1, 100m, new[] { 905 })).ToArray();

        var errors = Rules.CheckDocument(PaidAtIssue(links: links), NoBranches);

        Assert.Equal(new[] { "documentId 12 (FZ 2022/02/8): KW 12/2022 (id 77) also settles settlement 905 (settlement entry 403); it is not removed by the bridge." }, errors);
    }

    [Fact]
    public void AKwUsedAsAPrepaymentIsNotRemoved()
    {
        var errors = Rules.CheckDocument(PaidAtIssue(finance: Kw(usedAsPrepayment: true)), NoBranches);

        Assert.Equal(new[] { "documentId 12 (FZ 2022/02/8): KW 12/2022 (id 77) is used as a prepayment of another document; Nexo does not allow changing it." }, errors);
    }

    [Fact]
    public void ABankOperationOnAStatementIsNotRemoved()
    {
        var bank = Kw(kind: Rules.FinanceKind.BankDisbursement, onBankStatement: true);

        var errors = Rules.CheckDocument(PaidAtIssue(finance: bank), NoBranches);

        Assert.Equal(new[] { "documentId 12 (FZ 2022/02/8): bank operation 77 is on a bank statement; it is not removed by the bridge." }, errors);
    }

    [Fact]
    public void AFinanceDocumentOfAnotherPaymentOrAmountIsNotRemoved()
    {
        var errors = Rules.CheckDocument(PaidAtIssue(finance: Kw(amount: 2000m, sourcePaymentId: 99)), NoBranches);

        Assert.Equal(
            new[]
            {
                "documentId 12 (FZ 2022/02/8): KW 12/2022 (id 77) belongs to another payment (99); it is not removed by the bridge.",
                "documentId 12 (FZ 2022/02/8): KW 12/2022 (id 77) is for 2000.00, the payment 1742.20; it is not removed by the bridge.",
            },
            errors);
    }

    [Fact]
    public void AnImmediatePaymentWithoutAFinanceDocumentIsRefused()
    {
        var bare = PaidAtIssue(payments: new[] { new Rules.Payment(31, Rules.Immediate, 1, "Gotówka", 1742.20m, null, null, null) });

        var errors = Rules.CheckDocument(bare, NoBranches);

        Assert.Contains("documentId 12 (FZ 2022/02/8): Nexo holds neither a KP/KW, a bank operation nor a settlement record for its immediate payment; it is not changed by the bridge.", errors);
    }

    [Fact]
    public void AFinanceDocumentOfAnotherKindIsNotRemoved()
    {
        var errors = Rules.CheckDocument(PaidAtIssue(finance: Kw(kind: Rules.FinanceKind.Other)), NoBranches);

        Assert.Equal(new[] { "documentId 12 (FZ 2022/02/8): finance document 77 is neither a cash nor a bank operation; it is not removed by the bridge." }, errors);
    }

    [Fact]
    public void ASettledDeferredPaymentOrAPrepaymentIsRefused()
    {
        var paid = Deferred(new[] { new Rules.Link(DocumentSettlement, 1, 404, 1, 1742.20m, new[] { 990 }) });
        var prepaid = PaidAtIssue(payments: new[] { new Rules.Payment(31, Rules.Prepayment, 1, "Gotówka", 1742.20m, null, null, null) });

        Assert.Equal(
            new[] { "documentId 12 (FZ 2022/02/8): it is already settled by settlement entry 404 with settlement 990; change it in Nexo." },
            Rules.CheckDocument(paid, NoBranches));
        Assert.Equal(
            new[] { "documentId 12 (FZ 2022/02/8): its payment is Prepayment; only an immediate or a deferred payment is changed." },
            Rules.CheckDocument(prepaid, NoBranches));
    }

    [Fact]
    public void TheRequestedDeferredPaymentIsAlreadyApplied()
    {
        var due = new DateTime(2022, 2, 24);

        Assert.True(Rules.IsAlreadyApplied(Deferred(), 3, due, null));
        Assert.True(Rules.IsAlreadyApplied(Deferred(), 3, null, 16));
        Assert.False(Rules.IsAlreadyApplied(Deferred(), 4, due, null));
        Assert.False(Rules.IsAlreadyApplied(Deferred(), 3, due.AddDays(1), null));
        Assert.False(Rules.IsAlreadyApplied(Deferred(new[] { new Rules.Link(DocumentSettlement, 1, 404, 1, 1m, new[] { 990 }) }), 3, due, null));
        Assert.False(Rules.IsAlreadyApplied(PaidAtIssue(), 1, null, null));
    }

    [Fact]
    public void TheFormMustBeAnActiveDeferredFormOfTheDocumentsSideAndCurrency()
    {
        var sales = PaidAtIssue(symbol: "FS", finance: Kw(kind: Rules.FinanceKind.CashReceipt));

        Assert.Empty(Rules.CheckForm(Transfer(), PaidAtIssue()));
        Assert.Equal(
            new[]
            {
                "paymentMethod: payment form Przelew (3) is inactive.",
                "paymentMethod: payment form Przelew (3) is not a deferred payment type in Nexo (TypPlatnosci.Odroczony); choose e.g. Przelew.",
                "paymentMethod: payment form Przelew (3) is not for sales documents.",
                "paymentMethod: payment form Przelew (3) is in EUR, the document in PLN.",
            },
            Rules.CheckForm(Transfer(active: false, deferred: false, sales: false, currency: "EUR"), sales));
        Assert.Equal(
            new[] { "paymentMethod: payment form Przelew (3) is not for purchase documents." },
            Rules.CheckForm(Transfer(purchase: false), PaidAtIssue()));
    }
}
