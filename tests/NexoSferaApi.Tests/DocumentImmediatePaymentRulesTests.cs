using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.DocumentImmediatePaymentRules;
using Terms = NexoSferaApi.Helpers.DocumentPaymentTermsRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// An unpaid deferred payment of a saved FS or FZ becomes one immediate payment on a stated date; anything else is refused
/// in Polish before Nexo is asked to save.
/// </summary>
public sealed class DocumentImmediatePaymentRulesTests
{
    private const int Settlement = 900;
    private static readonly DateTime PaidOn = new(2023, 6, 11);
    private static readonly DateTime Today = new(2026, 12, 22);

    private static Terms.DocumentFacts Document(
        string symbol = "FZ",
        decimal amount = 250m,
        IReadOnlyList<Terms.Payment>? payments = null,
        IReadOnlyList<Terms.Link>? links = null,
        string? ksefNumber = null,
        string? ksefStatus = "NieDotyczy",
        string currency = "PLN",
        bool canceled = false,
        int installments = 1,
        int? settlementId = Settlement) =>
        new(12, symbol, $"{symbol} 2023/05/11", canceled, false, currency, "DMs", ksefNumber, ksefStatus, amount, settlementId,
            installments, payments ?? new[] { new Terms.Payment(32, Terms.Deferred, 2, "Przelew", amount, new DateTime(2023, 6, 1), 14, null) },
            links ?? Array.Empty<Terms.Link>());

    private static Terms.DocumentFacts PaidInCash(DateTime? date = null, decimal amount = 250m, decimal? kw = null) => Document(
        amount: amount,
        payments: new[]
        {
            new Terms.Payment(33, Terms.Immediate, 1, "Gotówka", amount, null, null, new Terms.FinanceDocument(
                Terms.FinanceKind.CashDisbursement, 77, "KW KG/2023/06/1", kw ?? amount, date ?? PaidOn, "KG", null, 33, 950, false, false)),
        },
        links: new[] { new Terms.Link(Settlement, 1, 400, 1, amount, new[] { 950 }) });

    private static Terms.FormFacts Cash(
        bool active = true, bool? deferred = false, bool? sales = true, bool? purchase = true, string? currency = null, bool cash = true) =>
        new(1, "Gotówka", active, deferred, sales, purchase, currency, cash);

    private static Rules.State State(
        string? register = "KG",
        DateTime? report = null,
        DateTime? session = null,
        byte? booking = null,
        byte? sent = null,
        int corrections = 0,
        DateTime? subiektLock = null,
        DateTime? accountingLock = null,
        bool lockUnreadable = false,
        DateTime? lockDate = null,
        DateTime? issued = null) =>
        new(register, report, session, booking, sent, corrections, subiektLock, accountingLock, lockUnreadable, lockDate, issued ?? new DateTime(2023, 5, 11));

    private static List<string> Check(
        Terms.DocumentFacts? document = null, Terms.FormFacts? form = null, Rules.State? state = null, DateTime? date = null) =>
        Rules.Check(document ?? Document(), form ?? Cash(), state ?? State(), date ?? PaidOn, Today);

    [Theory]
    [InlineData("FS")]
    [InlineData("FZ")]
    public void AnUnpaidDeferredInvoiceMayBePaidInCashOnAPastDate(string symbol)
    {
        Assert.Empty(Check(Document(symbol)));
    }

    [Fact]
    public void ThePaymentDateReplacesTheDueDateInTheRequest()
    {
        Assert.Empty(Terms.CheckRequest(new DocumentPaymentTermsRequest { PaymentMethodId = 1, PaymentDate = PaidOn }));

        var both = Terms.CheckRequest(new DocumentPaymentTermsRequest { PaymentMethodId = 1, PaymentDate = PaidOn, DueDays = 7 });
        Assert.Contains("nie oba", Assert.Single(both));

        var year = Terms.CheckRequest(new DocumentPaymentTermsRequest { PaymentMethodId = 1, PaymentDate = new DateTime(1023, 6, 11) });
        Assert.StartsWith("paymentDate:", Assert.Single(year));
    }

    [Fact]
    public void ThePaymentDateIsAKnownFieldOfTheBody()
    {
        var request = JsonSerializer.Deserialize<DocumentPaymentTermsRequest>(
            "{\"paymentMethodId\":1,\"paymentDate\":\"2023-06-11\",\"dryRun\":true}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal(PaidOn, request.PaymentDate);
        Assert.Empty(Terms.CheckRequest(request));
    }

    [Fact]
    public void AReplayChangesNothingOnlyForTheSameFormAmountAndDate()
    {
        Assert.True(Rules.IsAlreadyApplied(PaidInCash(), 1, PaidOn));
        Assert.False(Rules.IsAlreadyApplied(PaidInCash(), 100001, PaidOn));
        Assert.False(Rules.IsAlreadyApplied(PaidInCash(), 1, PaidOn.AddDays(1)));
        Assert.False(Rules.IsAlreadyApplied(PaidInCash(kw: 100m), 1, PaidOn));
        Assert.False(Rules.IsAlreadyApplied(Document(), 1, PaidOn));
    }

    [Fact]
    public void AnotherImmediatePaymentIsNamedAndRefused()
    {
        var error = Assert.Single(Check(PaidInCash(new DateTime(2023, 5, 11))));

        Assert.Contains("KW KG/2023/06/1", error);
        Assert.Contains("z 2023-05-11", error);
        Assert.Contains("Najpierw zmień ją na odroczoną", error);
    }

    [Fact]
    public void APartlySettledInvoiceIsRefusedWithWhatIsLeft()
    {
        var error = Assert.Single(Check(Document("FS", 2700m, links: new[] { new Terms.Link(Settlement, 1, 400, 1, 1058.68m, new[] { 951 }) })));

        Assert.Contains("częściowo rozliczony (1058.68 z 2700.00, rozrachunek 951)", error);
        Assert.Contains("zostało 1641.32", error);
    }

    [Fact]
    public void AnInvoiceSettledByABankTransferIsRefused()
    {
        var error = Assert.Single(Check(Document(links: new[] { new Terms.Link(Settlement, 1, 400, 1, 250m, new[] { 951 }) })));

        Assert.Contains("już rozliczony czymś innym (250.00, rozrachunek 951)", error);
    }

    [Theory]
    [InlineData("KFS", "to korekta")]
    [InlineData("KFZ", "to korekta")]
    [InlineData("PA", "tylko na FS i FZ")]
    public void OtherDocumentsAreRefused(string symbol, string text)
    {
        Assert.Contains(text, Assert.Single(Check(Document(symbol))));
    }

    [Fact]
    public void ACorrectedInvoiceIsRefused()
    {
        Assert.Contains("ma korekty (1)", Assert.Single(Check(state: State(corrections: 1))));
    }

    [Theory]
    [InlineData((byte)3)]
    [InlineData((byte)4)]
    [InlineData((byte)5)]
    public void ABookedInvoiceIsRefused(byte status)
    {
        Assert.Contains("jest w księgowości", Assert.Single(Check(state: State(booking: status))));
        Assert.Empty(Check(state: State(booking: 2)));
    }

    [Fact]
    public void AnInvoiceSentToTheAccountingOfficeIsRefused()
    {
        Assert.Contains("wysłany do biura rachunkowego", Assert.Single(Check(state: State(sent: DocumentDatesRules.SentToOffice))));
    }

    [Fact]
    public void ALockedPeriodRefusesTheDocumentAndThePaymentDate()
    {
        var both = Check(state: State(subiektLock: new DateTime(2023, 12, 31), lockDate: new DateTime(2023, 5, 11)));
        Assert.Equal(2, both.Count);
        Assert.All(both, error => Assert.Contains("zablokowanym do 2023-12-31", error));

        // The invoice is after the lock, the payment on its last day; either lock counts.
        var date = Assert.Single(Check(state: State(accountingLock: PaidOn, subiektLock: new DateTime(2022, 1, 1), lockDate: PaidOn.AddDays(1))));
        Assert.StartsWith("paymentDate:", date);
        Assert.Empty(Check(state: State(subiektLock: new DateTime(2023, 1, 31), lockDate: new DateTime(2023, 5, 11))));
    }

    [Fact]
    public void AnUnknownLockRefuses()
    {
        Assert.Contains("nie udało się odczytać blokady", Assert.Single(Check(state: State(lockUnreadable: true))));
        Assert.Single(Check(state: State(subiektLock: new DateTime(2020, 12, 31))));
    }

    [Fact]
    public void ACashReportOrAnOpenSessionRefusesOnlyCash()
    {
        Assert.Contains("raport kasowy do 2023-06-11", Assert.Single(Check(state: State(report: PaidOn))));
        Assert.Empty(Check(state: State(report: PaidOn.AddDays(-1))));
        Assert.Contains("sesja kasowa od 2023-06-12", Assert.Single(Check(state: State(session: PaidOn.AddDays(1).AddHours(8)))));
        Assert.Empty(Check(state: State(session: PaidOn.AddHours(8))));
        Assert.Empty(Check(form: Cash(cash: false), state: State(report: PaidOn, session: PaidOn.AddDays(1))));
    }

    [Fact]
    public void AFutureDateAndAMissingRegisterAreRefused()
    {
        Assert.Contains("w przyszłości", Assert.Single(Check(date: Today.AddDays(1))));
        Assert.Empty(Check(date: Today));
        Assert.Contains("nie mają stanowiska kasowego", Assert.Single(Check(state: State(register: null))));
    }

    [Fact]
    public void APaymentDateBeforeTheInvoiceIsRefused()
    {
        Assert.Contains("jest przed datą wystawienia dokumentu (2023-06-12)", Assert.Single(Check(state: State(issued: PaidOn.AddDays(1)))));
        Assert.Empty(Check(state: State(issued: PaidOn.AddHours(15))));
    }

    [Fact]
    public void TheFormMustBeImmediateActiveAndForTheDocument()
    {
        Assert.Contains("nie jest natychmiastowa", Assert.Single(Check(form: Cash(deferred: true))));
        Assert.Contains("nie jest natychmiastowa", Assert.Single(Check(form: Cash(deferred: null))));
        Assert.Contains("nieaktywna", Assert.Single(Check(form: Cash(active: false))));
        Assert.Contains("nie jest dla zakupu", Assert.Single(Check(form: Cash(purchase: false))));
        Assert.Contains("nie jest dla sprzedaży", Assert.Single(Check(Document("FS"), Cash(sales: false))));
        Assert.Contains("w walucie EUR", Assert.Single(Check(form: Cash(currency: "EUR"))));
    }

    [Fact]
    public void ASalesInvoiceInKsefIsRefusedAPurchaseInvoiceIsNot()
    {
        Assert.Contains("jest w KSeF", Assert.Single(Check(Document("FS", ksefNumber: "5252344078-20260212-AB"))));
        Assert.Contains("jest w KSeF", Assert.Single(Check(Document("FS", ksefStatus: "Wyslano"))));
        Assert.Empty(Check(Document("FZ", ksefNumber: "5252344078-20260212-AB", ksefStatus: "PrzyjetoWKsef")));
    }

    [Theory]
    [InlineData("DoWyslania")]
    [InlineData("BladWysylki")]
    [InlineData("NiezgodneZeSchematem")]
    [InlineData("Nieokreslony")]
    public void AGeneratedEInvoiceKeepsThePaymentOfASalesInvoice(string status)
    {
        Assert.Contains($"wygenerowaną e-Fakturę (status KSeF: {status})", Assert.Single(Check(Document("FS", ksefStatus: status))));
        Assert.Empty(Check(Document("FZ", ksefStatus: status)));
    }

    [Fact]
    public void AnUnreadableKsefStatusRefusesASalesInvoiceOnly()
    {
        Assert.Contains("nie udało się odczytać statusu KSeF", Assert.Single(Check(Document("FS", ksefStatus: null))));
        Assert.Empty(Check(Document("FZ", ksefStatus: null)));
    }

    [Fact]
    public void ASalesInvoiceWithoutAnEInvoiceMayChange() =>
        Assert.All(Terms.PassingKsefStatuses, status => Assert.Empty(Check(Document("FS", ksefStatus: status))));

    [Fact]
    public void OtherStatesOfTheDocumentAreRefused()
    {
        Assert.Contains("unieważniony", Assert.Single(Check(Document(canceled: true))));
        Assert.Contains("2 raty", Assert.Single(Check(Document(installments: 2))));
        Assert.Contains("nie ma rozrachunku", Assert.Single(Check(Document(settlementId: null))));
        Assert.Contains("nie ma czego płacić", Assert.Single(Check(Document(amount: 0m))));
        Assert.Contains("0 płatności", Assert.Single(Check(Document(payments: Array.Empty<Terms.Payment>()))));
        Assert.Contains("w walucie EUR", Assert.Single(Check(Document(currency: "EUR"))));
    }

    [Theory]
    [InlineData(Terms.FinanceKind.BankReceipt, "(BP)")]
    [InlineData(Terms.FinanceKind.BankDisbursement, "(BW)")]
    public void AFormThatPostsToTheBankAccountIsPointedOut(Terms.FinanceKind kind, string text)
    {
        var warning = Assert.Single(Rules.Warnings(
            new Terms.FinanceDocument(kind, 0, null, 250m, PaidOn, null, "mBank", null, null, false, false)));

        Assert.Contains(text, warning);
        Assert.Contains("mBank", warning);
    }

    [Fact]
    public void CashNeedsNoWarning()
    {
        Assert.Empty(Rules.Warnings(PaidInCash().Payments[0].Finance));
        Assert.Empty(Rules.Warnings(null));
    }

    [Fact]
    public void WhatTheSaveLeftIsComparedWithTheRequest()
    {
        Assert.Empty(Rules.SavedDifferences(Document(), PaidInCash(), 1, PaidOn, 0m));
        Assert.Equal(3, Rules.SavedDifferences(Document(), PaidInCash(amount: 249m), 100001, PaidOn, 1m).Count);
        Assert.Single(Rules.SavedDifferences(Document(), PaidInCash(), 1, PaidOn, null));
    }
}
