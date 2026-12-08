using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.RequestedPaymentRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// The payment a client asks for on <c>POST /api/documents/sales-invoice</c> and <c>/receipt</c>
/// (<see cref="RequestedPaymentRules"/>). Forms as in the ILUO migrator's INSERT: 1 Gotówka (immediate), 2 Przelew
/// (deferred).
/// </summary>
public class RequestedPaymentRulesTests
{
    private static readonly DateTime IssueDate = new(2022, 2, 8);

    private static readonly Rules.Form Cash = new(1, "Gotówka", Active: true, Deferred: false, Sales: true);
    private static readonly Rules.Form Transfer = new(2, "Przelew", Active: true, Deferred: true, Sales: true);

    private static readonly Rules.Form[] Forms =
    {
        Cash,
        Transfer,
        new(4, "Szybka płatność", true, false, true),
        new(7, "Kompensata", true, true, false),
        new(8, "Przelew", false, true, true),
    };

    private static Rules.Request Ask(int? id = null, string? name = null, bool? deferred = null, DateTime? dueDate = null, int? dueDays = null) =>
        new(id, name, deferred, dueDate, dueDays);

    [Fact]
    public void ARequestWithoutAFormNamesNoPaymentAndPasses()
    {
        var request = Ask();

        Assert.False(request.Named);
        Assert.Empty(Rules.CheckRequest(request));
    }

    [Fact]
    public void IsDeferredPaymentFalseWithoutAFormKeepsTheDefault()
    {
        // The old model's default was false: clients that always send it keep Nexo's default payment.
        Assert.Empty(Rules.CheckRequest(Ask(deferred: false)));
    }

    [Fact]
    public void ABlankNameIsNoForm()
    {
        Assert.False(Ask(name: "  ").Named);
        Assert.Empty(Rules.CheckRequest(Ask(id: 2, name: "")));
    }

    [Fact]
    public void TheMigratorShapeOfAnInvoicePasses()
    {
        // iluo-to-insert lib/insert_client.py create_sales_invoice: paymentMethodId and dueDate, no isDeferredPayment.
        var request = Ask(id: 2, dueDate: new DateTime(2022, 2, 24));

        Assert.True(request.Named);
        Assert.Empty(Rules.CheckRequest(request));
        Assert.Equal(Transfer, Rules.Resolve(Forms, request).Form);
        Assert.Null(Rules.CheckForm(Transfer, request, IssueDate));
    }

    [Fact]
    public void TheMigratorShapeOfAReceiptPasses()
    {
        // create_receipt: paymentMethodId only.
        var request = Ask(id: 1);

        Assert.Empty(Rules.CheckRequest(request));
        Assert.Null(Rules.CheckForm(Cash, request, IssueDate));
    }

    [Fact]
    public void BothFormFieldsAreRefused()
    {
        Assert.Contains("paymentMethodId, paymentMethod: send one of them.", Rules.CheckRequest(Ask(id: 2, name: "Przelew")));
    }

    [Fact]
    public void AFormIdMustBePositive()
    {
        Assert.Contains("paymentMethodId: must be greater than 0.", Rules.CheckRequest(Ask(id: 0)));
    }

    [Fact]
    public void BothDueFieldsAreRefused()
    {
        Assert.Contains("dueDate, dueDays: send one of them.",
            Rules.CheckRequest(Ask(id: 2, dueDate: new DateTime(2022, 2, 24), dueDays: 16)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3651)]
    public void DueDaysOutOfRangeAreRefused(int days)
    {
        Assert.Contains("dueDays: must be between 0 and 3650.", Rules.CheckRequest(Ask(id: 2, dueDays: days)));
    }

    [Fact]
    public void ADueDateOutsideTheCenturyIsRefused()
    {
        Assert.Contains("dueDate: 1999-12-31 is outside 2000-2099.", Rules.CheckRequest(Ask(id: 2, dueDate: new DateTime(1999, 12, 31))));
    }

    [Fact]
    public void DueFieldsWithoutAFormAreRefusedNotIgnored()
    {
        var errors = Rules.CheckRequest(Ask(deferred: true, dueDays: 14));

        Assert.Equal(
            "isDeferredPayment, dueDays: send paymentMethodId or paymentMethod with them; without a form Nexo adds its " +
            "default payment, which does not apply them.",
            Assert.Single(errors));
    }

    [Fact]
    public void ADueDateAloneIsRefused()
    {
        Assert.StartsWith("dueDate: send paymentMethodId or paymentMethod with it;",
            Assert.Single(Rules.CheckRequest(Ask(dueDate: new DateTime(2022, 2, 24)))));
    }

    [Fact]
    public void AFormIsFoundById()
    {
        Assert.Equal(Cash, Rules.Resolve(Forms, Ask(id: 1)).Form);
    }

    [Fact]
    public void AnUnknownIdIsRefused()
    {
        var (form, refusal) = Rules.Resolve(Forms, Ask(id: 99));

        Assert.Null(form);
        Assert.Equal("paymentMethodId: no payment form 99 in Nexo (GET /api/dictionary/payment-methods).", refusal);
    }

    [Fact]
    public void ANameMatchesExactlyIgnoringCaseAndSpaces()
    {
        Assert.Equal(Cash, Rules.Resolve(Forms, Ask(name: " gotówka ")).Form);
    }

    [Fact]
    public void ANameIsNeverMatchedByPart()
    {
        // The old lookup took the first form whose name contained the text ("Przelew" in "Przelewy24").
        var (form, refusal) = Rules.Resolve(Forms, Ask(name: "Szybka"));

        Assert.Null(form);
        Assert.Equal("paymentMethod: no payment form named \"Szybka\" in Nexo; send paymentMethodId (GET /api/dictionary/payment-methods).", refusal);
    }

    [Fact]
    public void OfTwoFormsWithOneNameTheOnlyActiveOneIsTaken()
    {
        Assert.Equal(Transfer, Rules.Resolve(Forms, Ask(name: "PRZELEW")).Form);
    }

    [Fact]
    public void TwoActiveFormsWithOneNameAreRefused()
    {
        var forms = new[] { Transfer, Transfer with { Id = 9 } };

        var (form, refusal) = Rules.Resolve(forms, Ask(name: "Przelew"));

        Assert.Null(form);
        Assert.Equal("paymentMethod: 2 payment forms are named \"Przelew\" (ids 2, 9); send paymentMethodId.", refusal);
    }

    [Fact]
    public void AnInactiveFormIsRefused()
    {
        Assert.Equal("payment: payment form 8 (Przelew) is inactive in Nexo.", Rules.CheckForm(Forms[4], Ask(id: 8), IssueDate));
    }

    [Fact]
    public void AFormWithoutATypeIsRefused()
    {
        Assert.Equal("payment: payment form 2 (Przelew) has no payment type in Nexo.",
            Rules.CheckForm(Transfer with { Deferred = null }, Ask(id: 2), IssueDate));
    }

    [Fact]
    public void APurchaseOnlyFormIsRefused()
    {
        Assert.Equal("payment: payment form 7 (Kompensata) is not a sales payment form in Nexo.", Rules.CheckForm(Forms[3], Ask(id: 7), IssueDate));
    }

    [Fact]
    public void IsDeferredPaymentContradictingTheFormIsRefused()
    {
        Assert.StartsWith("isDeferredPayment: true, but payment form 1 (Gotówka) is an immediate form in Nexo (paid at issue);",
            Rules.CheckForm(Cash, Ask(id: 1, deferred: true), IssueDate));
        Assert.StartsWith("isDeferredPayment: false, but payment form 2 (Przelew) is a deferred form in Nexo;",
            Rules.CheckForm(Transfer, Ask(id: 2, deferred: false), IssueDate));
    }

    [Fact]
    public void IsDeferredPaymentAgreeingWithTheFormPasses()
    {
        Assert.Null(Rules.CheckForm(Transfer, Ask(id: 2, deferred: true, dueDays: 14), IssueDate));
        Assert.Null(Rules.CheckForm(Cash, Ask(id: 1, deferred: false), IssueDate));
    }

    [Fact]
    public void AnImmediateFormDueLaterIsRefused()
    {
        // ILUO "gotówka" invoices paid later: the bridge does not make them paid at issue, nor deferred on its own.
        Assert.Equal(
            "dueDate: payment form 1 (Gotówka) is an immediate form, paid at issue (2022-02-08); a due date of 2022-02-24 needs a deferred form.",
            Rules.CheckForm(Cash, Ask(id: 1, dueDate: new DateTime(2022, 2, 24)), IssueDate));
        Assert.Equal(
            "dueDays: payment form 1 (Gotówka) is an immediate form, paid at issue; a term of 7 days needs a deferred form.",
            Rules.CheckForm(Cash, Ask(id: 1, dueDays: 7), IssueDate));
    }

    [Fact]
    public void AnImmediateFormDueOnTheIssueDayPasses()
    {
        Assert.Null(Rules.CheckForm(Cash, Ask(id: 1, dueDate: IssueDate.AddHours(10)), IssueDate));
        Assert.Null(Rules.CheckForm(Cash, Ask(id: 1, dueDate: IssueDate.AddDays(-1)), IssueDate));
        Assert.Null(Rules.CheckForm(Cash, Ask(id: 1, dueDays: 0), IssueDate));
    }

    [Fact]
    public void NotAllowedNamesTheLikelyReason()
    {
        Assert.EndsWith("(CzyMoznaDodacPlatnosc is false). A deferred payment needs a buyer on the document.",
            Rules.NotAllowed(Transfer, hasBuyer: false, buyerAllowsCredit: null));
        Assert.EndsWith("The buyer does not allow merchant credit (ZezwalajNaKredytKupiecki), which a deferred form needs.",
            Rules.NotAllowed(Transfer, hasBuyer: true, buyerAllowsCredit: false));
        Assert.StartsWith("payment: Nexo does not allow payment form 1 (Gotówka) on this document",
            Rules.NotAllowed(Cash, hasBuyer: false, buyerAllowsCredit: null));
    }

    [Fact]
    public void ASplitOrMissingPaymentIsNamed()
    {
        Assert.Equal("payment: payment form 2 (Przelew) splits the payment into 3 instalments in Nexo; dueDate and dueDays apply to one payment.",
            Rules.SplitByForm(Transfer, 3));
        Assert.Equal("payment: Nexo added no payment of payment form 2 (Przelew).", Rules.SplitByForm(Transfer, 0));
    }

    [Fact]
    public void TheRequestedDeferredPaymentPassesBeforeTheSave()
    {
        var payments = new[] { new Rules.Added(2, Rules.Deferred, 1742.20m, new DateTime(2022, 2, 24), 16) };

        Assert.Empty(Rules.CheckBeforeSave(payments, Transfer, Ask(id: 2, dueDate: new DateTime(2022, 2, 24)), 1742.20m));
        Assert.Empty(Rules.CheckBeforeSave(payments, Transfer, Ask(id: 2, dueDays: 16), 1742.20m));
    }

    [Fact]
    public void TheRequestedImmediatePaymentPassesBeforeTheSave()
    {
        var payments = new[] { new Rules.Added(1, Rules.Immediate, 99.99m, null, null) };

        Assert.Empty(Rules.CheckBeforeSave(payments, Cash, Ask(id: 1), 99.99m));
    }

    [Fact]
    public void ADeferredFormWithoutADueDateKeepsNexosInstalments()
    {
        var payments = new[]
        {
            new Rules.Added(2, Rules.Deferred, 500m, new DateTime(2022, 3, 10), 30),
            new Rules.Added(2, Rules.Deferred, 500m, new DateTime(2022, 4, 9), 60),
        };

        Assert.Empty(Rules.CheckBeforeSave(payments, Transfer, Ask(id: 2), 1000m));
    }

    [Fact]
    public void NoPaymentBeforeTheSaveIsRefused()
    {
        Assert.Equal("payment: the document has no payment, expected payment form 2 (Przelew).",
            Assert.Single(Rules.CheckBeforeSave(Array.Empty<Rules.Added>(), Transfer, Ask(id: 2), 10m)));
    }

    [Fact]
    public void ASecondPaymentBeforeTheSaveIsRefused()
    {
        // For example a default one Nexo added from the buyer's card next to the requested one.
        var payments = new[]
        {
            new Rules.Added(1, Rules.Immediate, 100m, null, null),
            new Rules.Added(2, Rules.Deferred, 23m, new DateTime(2022, 2, 15), 7),
        };

        Assert.Equal("payment: the document has 2 payments (immediate form 1: 100.00, deferred form 2: 23.00), expected one of payment form 1 (Gotówka).",
            Assert.Single(Rules.CheckBeforeSave(payments, Cash, Ask(id: 1), 123m)));
    }

    [Fact]
    public void AnotherFormKindAmountOrDueDateBeforeTheSaveIsRefused()
    {
        var request = Ask(id: 2, dueDate: new DateTime(2022, 2, 24));

        Assert.Contains("payment: Nexo holds deferred form 8: 10.00, the request payment form 2 (Przelew).",
            Rules.CheckBeforeSave(new[] { new Rules.Added(8, Rules.Deferred, 10m, new DateTime(2022, 2, 24), 16) }, Transfer, request, 10m));
        Assert.Contains("payment: Nexo made the payment of payment form 2 (Przelew) immediate, expected deferred.",
            Rules.CheckBeforeSave(new[] { new Rules.Added(2, Rules.Immediate, 10m, null, null) }, Transfer, request, 10m));
        Assert.Contains("payment: the payment is 9.99, the amount to pay 10.00.",
            Rules.CheckBeforeSave(new[] { new Rules.Added(2, Rules.Deferred, 9.99m, new DateTime(2022, 2, 24), 16) }, Transfer, request, 10m));
        Assert.Contains("dueDate: Nexo holds 2022-02-15, the request 2022-02-24.",
            Rules.CheckBeforeSave(new[] { new Rules.Added(2, Rules.Deferred, 10m, new DateTime(2022, 2, 15), 7) }, Transfer, request, 10m));
        Assert.Contains("dueDays: Nexo holds 7, the request 14.",
            Rules.CheckBeforeSave(new[] { new Rules.Added(2, Rules.Deferred, 10m, new DateTime(2022, 2, 15), 7) }, Transfer, Ask(id: 2, dueDays: 14), 10m));
    }

    [Fact]
    public void ADueDateBeforeNexosReferenceDateIsRefused()
    {
        var reasons = Rules.CheckBeforeSave(
            new[] { new Rules.Added(2, Rules.Deferred, 10m, new DateTime(2022, 2, 1), -7) }, Transfer, Ask(id: 2, dueDate: new DateTime(2022, 2, 1)), 10m);

        Assert.Equal("dueDate: 2022-02-01 is 7 days before the date Nexo counts the term from (the issue or sale date).", Assert.Single(reasons));
    }

    [Fact]
    public void TheRequestModelsBindTheNewFields()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var invoice = JsonSerializer.Deserialize<CreateDocumentRequest>(
            "{\"type\":1,\"paymentMethodId\":2,\"dueDays\":14,\"items\":[{\"productSymbol\":\"A\",\"quantity\":1}]}", options)!;
        var receipt = JsonSerializer.Deserialize<CreateReceiptRequest>(
            "{\"paymentMethodId\":2,\"isDeferredPayment\":true,\"dueDate\":\"2022-02-24\",\"items\":[]}", options)!;

        Assert.Null(invoice.IsDeferredPayment);
        Assert.Equal(14, invoice.DueDays);
        Assert.True(receipt.IsDeferredPayment);
        Assert.Equal(new DateTime(2022, 2, 24), receipt.DueDate);
    }

    [Fact]
    public void TheSupportedEndpointsAreTheInvoiceAndTheReceipt()
    {
        Assert.Equal(new[] { "sales-invoice", "receipt" }, Rules.SupportedEndpoints);
        Assert.Equal("dueDays is supported only by POST /api/documents/sales-invoice and POST /api/documents/receipt", Rules.DueDaysUnsupported);
    }
}
