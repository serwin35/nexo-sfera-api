using System.Text.Json;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.PurchaseInvoiceFromReceiptsRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// A purchase invoice (FZ) is filled from saved PZ only when they are one supplier's, unrealized, in PLN, and the filled
/// invoice realizes exactly their lines with the requested header, payment and total; anything else is refused before Nexo
/// is asked to save.
/// </summary>
public sealed class PurchaseInvoiceFromReceiptsRulesTests
{
    private static readonly string[] NoBranches = Array.Empty<string>();

    /// <summary>PZ MG/2023/12/146 of BEHAPEX II, F/000252/12/23, 2140.20 gross, two lines.</summary>
    private static Rules.ReceiptFacts Receipt(
        int id = 146,
        string symbol = "PZ",
        int? supplierId = 501,
        int? warehouseId = 1,
        string? branch = "DMs",
        string? currency = "PLN",
        IReadOnlyList<Rules.ReceiptPosition>? positions = null,
        IReadOnlyList<Rules.LinkedDocument>? realizedBy = null,
        IReadOnlyList<Rules.LinkedDocument>? related = null) =>
        new(id, symbol, $"{symbol} MG/2023/12/{id}", new DateTime(2023, 12, 29), "F/000252/12/23", supplierId, "[BAX] BEHAPEX II",
            warehouseId, "MG", branch, currency, 1740.00m, 2140.20m,
            positions ?? new[] { new Rules.ReceiptPosition(id * 10 + 1, 7001, 10m), new Rules.ReceiptPosition(id * 10 + 2, 7002, 2m) },
            realizedBy ?? Array.Empty<Rules.LinkedDocument>(),
            related ?? Array.Empty<Rules.LinkedDocument>());

    private static PurchaseInvoiceFromReceiptsRequest Request(Action<PurchaseInvoiceFromReceiptsRequest>? change = null)
    {
        var request = new PurchaseInvoiceFromReceiptsRequest
        {
            ReceiptIds = new List<int> { 146 },
            IssueDate = new DateTime(2023, 12, 28),
            PaymentMethod = "Przelew",
            DueDate = new DateTime(2024, 1, 11),
        };
        change?.Invoke(request);
        return request;
    }

    [Fact]
    public void TheMigratorsRequestPasses()
    {
        var request = Request(r =>
        {
            r.ExternalNumber = "F/000252/12/23";
            r.EntryDate = new DateTime(2023, 12, 29);
            r.ExpectedTotalGross = 2140.20m;
            r.AdditionalItems = new List<PurchaseInvoiceAdditionalItem>
            {
                new() { ProductSymbol = "TRANSPORT", Quantity = 1, PriceNet = 25m, VatRate = "23" },
            };
        });

        Assert.Empty(Rules.CheckRequest(request));
    }

    [Fact]
    public void AnEmptyRequestNamesEveryMissingField()
    {
        var errors = Rules.CheckRequest(new PurchaseInvoiceFromReceiptsRequest());

        Assert.Contains("receiptIds: name at least one PZ.", errors);
        Assert.Contains("issueDate: required (the supplier's invoice date).", errors);
        Assert.Contains("paymentMethodId, paymentMethod: send one of them (a deferred purchase form, e.g. Przelew).", errors);
        Assert.Contains("dueDate, dueDays: send one of them.", errors);
    }

    [Fact]
    public void RepeatedAndForeignIdsAreRefused()
    {
        var errors = Rules.CheckRequest(Request(r =>
        {
            r.ReceiptIds = new List<int> { 146, 146, 0 };
            r.MainReceiptId = 9;
        }));

        Assert.Contains("receiptIds: every id must be greater than 0.", errors);
        Assert.Contains("receiptIds: 146 named more than once.", errors);
        Assert.Contains("mainReceiptId: 9 is not one of receiptIds.", errors);
    }

    [Fact]
    public void FieldsTheEndpointDoesNotApplyAreRefused()
    {
        var request = Request(r =>
        {
            r.UnknownFields = new Dictionary<string, JsonElement>
            {
                ["documentNumber"] = JsonDocument.Parse("12").RootElement,
                ["branchSymbol"] = JsonDocument.Parse("\"IT\"").RootElement,
            };
            r.AdditionalItems = new List<PurchaseInvoiceAdditionalItem>
            {
                new()
                {
                    ProductId = 5, Quantity = 1, PriceNet = 1m, VatRate = "23",
                    UnknownFields = new Dictionary<string, JsonElement> { ["priceGross"] = JsonDocument.Parse("1.23").RootElement },
                },
            };
        });

        var errors = Rules.CheckRequest(request);

        Assert.Contains("branchSymbol: not applied by this endpoint.", errors);
        Assert.Contains("documentNumber: not applied by this endpoint.", errors);
        Assert.Contains("additionalItems[0].priceGross: not applied by this endpoint.", errors);
    }

    [Fact]
    public void AnAdditionalItemNeedsOneProductAPositiveQuantityAPriceAndARate()
    {
        var errors = Rules.CheckRequest(Request(r => r.AdditionalItems = new List<PurchaseInvoiceAdditionalItem>
        {
            new() { ProductId = 5, ProductSymbol = "X", Quantity = 0, PriceNet = 1.234m },
        }));

        Assert.Contains("additionalItems[0].productId, additionalItems[0].productSymbol: send one of them.", errors);
        Assert.Contains("additionalItems[0].quantity: must be greater than 0.", errors);
        Assert.Contains("additionalItems[0].priceNet: at most 2 decimal places.", errors);
        Assert.Contains("additionalItems[0].vatRate: required (\"23\", \"8\", \"5\", \"0\", \"zw\", \"np\").", errors);
    }

    [Fact]
    public void AToleranceNeedsAnExpectedTotalAndAMaximum()
    {
        Assert.Contains("totalGrossTolerance: applies only with expectedTotalGross.",
            Rules.CheckRequest(Request(r => r.TotalGrossTolerance = 0.01m)));
        Assert.Contains("totalGrossTolerance: must be between 0.00 and 10.00.",
            Rules.CheckRequest(Request(r => { r.ExpectedTotalGross = 100m; r.TotalGrossTolerance = 11m; })));
    }

    [Fact]
    public void AnExternalNumberLongerThanNexoKeepsIsRefused()
    {
        Assert.Contains("externalNumber: at most 64 characters (Dokument.NumerZewnetrzny).",
            Rules.CheckRequest(Request(r => r.ExternalNumber = new string('F', 65))));
    }

    [Fact]
    public void AMissingReceiptAndOneOutsideTheKeysBranchesGetTheSameAnswer()
    {
        var (missing, _) = Rules.CheckReceipts(new[] { 146, 147 }, new[] { Receipt() }, NoBranches);
        var (outside, errors) = Rules.CheckReceipts(new[] { 146 }, new[] { Receipt(branch: "IT") }, new[] { "DMs" });

        Assert.Equal("receiptIds 147: not found, or not in a branch this API key was granted.", missing);
        Assert.Equal("receiptIds 146: not found, or not in a branch this API key was granted.", outside);
        Assert.Empty(errors);
    }

    [Fact]
    public void ARealizedReceiptIsRefusedNamingItsInvoice()
    {
        var invoice = new Rules.LinkedDocument(9001, "FZ", "FZ 2024/12/122");
        var (_, errors) = Rules.CheckReceipts(new[] { 146 },
            new[] { Receipt(realizedBy: new[] { invoice }, related: new[] { invoice }) }, NoBranches);

        Assert.Equal(new[] { "receiptIds: PZ MG/2023/12/146 (id 146) is already realized by FZ 2024/12/122 (id 9001)." }, errors);
    }

    [Fact]
    public void AReceiptLinkedToAnInvoiceIsRefusedEvenWithoutRealization()
    {
        var (_, errors) = Rules.CheckReceipts(new[] { 146 },
            new[] { Receipt(related: new[] { new Rules.LinkedDocument(9002, "FZ", "FZ 2023/04/1"), new Rules.LinkedDocument(9003, "WZ", "WZ 1") }) },
            NoBranches);

        var error = Assert.Single(errors);
        Assert.Contains("is already linked to FZ 2023/04/1 (id 9002)", error);
    }

    [Fact]
    public void ReceiptsOfTwoSuppliersWarehousesOrBranchesAreRefused()
    {
        var (_, errors) = Rules.CheckReceipts(new[] { 146, 147 },
            new[] { Receipt(), Receipt(id: 147, supplierId: 502, warehouseId: 2, branch: "IT") }, NoBranches);

        Assert.Contains(errors, e => e.StartsWith("receiptIds: the receipts have different suppliers", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("receiptIds: the receipts have different warehouses", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("receiptIds: the receipts have different branches", StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyPlnReceiptsWithLinesAndASupplierPass()
    {
        var (_, errors) = Rules.CheckReceipts(new[] { 146, 147, 148 },
            new[]
            {
                Receipt(currency: "EUR"),
                Receipt(id: 147, positions: Array.Empty<Rules.ReceiptPosition>()),
                Receipt(id: 148, symbol: "WZ"),
            },
            NoBranches);

        Assert.Contains("receiptIds: PZ MG/2023/12/146 (id 146) is in EUR; only PLN receipts are handled (no exchange rates are checked).", errors);
        Assert.Contains("receiptIds: PZ MG/2023/12/147 (id 147) has no lines.", errors);
        Assert.Contains("receiptIds: WZ MG/2023/12/148 (id 148) is not an external receipt (PZ).", errors);
    }

    [Fact]
    public void TwoReceiptsOfOneSupplierPass()
    {
        var (notAccessible, errors) = Rules.CheckReceipts(new[] { 146, 147 }, new[] { Receipt(), Receipt(id: 147) }, new[] { "DMs", "IT" });

        Assert.Null(notAccessible);
        Assert.Empty(errors);
    }

    [Fact]
    public void TheFormMustBeAnActiveDeferredPurchaseFormInPln()
    {
        var cash = new Rules.PurchaseForm(1, "Gotówka", true, false, true, null);
        var salesOnly = new Rules.PurchaseForm(4, "Przelew sprzedaż", false, true, false, "EUR");
        var transfer = new Rules.PurchaseForm(2, "Przelew", true, true, true, null);

        Assert.Contains("paymentMethod: payment form 1 (Gotówka) is not a deferred payment type in Nexo (TypPlatnosci.Odroczony); choose e.g. Przelew.",
            Rules.CheckForm(cash));
        var errors = Rules.CheckForm(salesOnly);
        Assert.Contains("paymentMethod: payment form 4 (Przelew sprzedaż) is inactive in Nexo.", errors);
        Assert.Contains("paymentMethod: payment form 4 (Przelew sprzedaż) is not for purchase documents in Nexo (TypPlatnosci.Zakupu).", errors);
        Assert.Contains("paymentMethod: payment form 4 (Przelew sprzedaż) is in EUR, the invoice in PLN.", errors);
        Assert.Empty(Rules.CheckForm(transfer));
    }

    [Fact]
    public void AFormIsFoundByIdOrByItsOnlyActiveName()
    {
        var forms = new[]
        {
            new Rules.PurchaseForm(2, "Przelew", true, true, true, null),
            new Rules.PurchaseForm(7, "Przelew", false, true, true, null),
            new Rules.PurchaseForm(8, "Przelew 30", true, true, true, null),
            new Rules.PurchaseForm(9, "Przelew 30", true, true, true, null),
        };

        Assert.Equal(2, Rules.ResolveForm(forms, null, " przelew ").Form?.Id);
        Assert.Equal(7, Rules.ResolveForm(forms, 7, null).Form?.Id);
        Assert.Equal("paymentMethod: 2 payment forms are named \"Przelew 30\" (ids 8, 9); send paymentMethodId.",
            Rules.ResolveForm(forms, null, "Przelew 30").Refusal);
        Assert.Equal("paymentMethodId: no payment form 3 in Nexo (GET /api/dictionary/payment-methods).",
            Rules.ResolveForm(forms, 3, null).Refusal);
    }

    [Fact]
    public void AnAdditionalItemMustBeANonStockProductWithAKnownRate()
    {
        var item = new PurchaseInvoiceAdditionalItem { ProductSymbol = "KURTKA", Quantity = 1, PriceNet = 10m, VatRate = "7" };

        var errors = Rules.CheckAdditionalItem(0, item, new Rules.ProductFacts(77, "KURTKA", "Kurtka", true), rateFound: false);

        Assert.Contains("additionalItems[0]: KURTKA (77) keeps stock; stock comes on the invoice only through a PZ. Only services and other non-stock products are added here.", errors);
        Assert.Contains("additionalItems[0].vatRate: VAT rate \"7\" not found in Nexo.", errors);
        Assert.Equal(new[] { "additionalItems[0].productSymbol: no product \"KURTKA\" in Nexo." },
            Rules.CheckAdditionalItem(0, item, null, rateFound: true));
        Assert.Empty(Rules.CheckAdditionalItem(0, item, new Rules.ProductFacts(78, "TRANSPORT", "Transport", false), rateFound: true));
    }

    [Fact]
    public void LinesRealizingEveryReceiptLineOnceAndAnAdditionalLinePass()
    {
        var receipts = new[] { Receipt(), Receipt(id: 147) };
        var lines = new[]
        {
            Line(1, 7001, 10m, 1461), Line(2, 7002, 2m, 1462), Line(3, 7001, 10m, 1471), Line(4, 7002, 2m, 1472),
            new Rules.LineFacts(5, 9000, "TRANSPORT", 1m, Array.Empty<int>(), true),
        };

        var (matchedBy, errors) = Rules.CheckRealization(receipts, lines, additionalRequested: 1);

        Assert.Equal(Rules.MatchedByLinks, matchedBy);
        Assert.Empty(errors);
    }

    [Fact]
    public void AMissingTwiceRealizedOrForeignLineIsRefused()
    {
        var lines = new[] { Line(1, 7001, 10m, 1461), Line(2, 7001, 10m, 1461), Line(3, 7003, 1m, 9999) };

        var (_, errors) = Rules.CheckRealization(new[] { Receipt() }, lines, additionalRequested: 0);

        Assert.Contains("lines: line 3 (P7003) realizes line 9999 of a document that was not requested.", errors);
        Assert.Contains("lines: line 1461 of PZ MG/2023/12/146 (id 146) is on invoice lines 1, 2.", errors);
        Assert.Contains("lines: line 1462 of PZ MG/2023/12/146 (id 146) is not on the invoice.", errors);
    }

    [Fact]
    public void WithoutLinksInMemoryTheLinesAreMatchedByProductAndQuantity()
    {
        var match = new[] { Line(1, 7002, 2m), Line(2, 7001, 10m) };
        var differ = new[] { Line(1, 7001, 10m), Line(2, 7002, 3m) };

        var (matchedBy, errors) = Rules.CheckRealization(new[] { Receipt() }, match, additionalRequested: 0);
        var (_, differErrors) = Rules.CheckRealization(new[] { Receipt() }, differ, additionalRequested: 0);

        Assert.Equal(Rules.MatchedByProductAndQuantity, matchedBy);
        Assert.Empty(errors);
        Assert.Equal(new[] { "lines: the invoice has 2 line(s) from the receipts, which do not match their 2 line(s) by product and quantity." }, differErrors);
    }

    [Fact]
    public void AnAdditionalLineCountOtherThanRequestedIsRefused()
    {
        var (_, errors) = Rules.CheckRealization(new[] { Receipt() }, new[] { Line(1, 7001, 10m, 1461), Line(2, 7002, 2m, 1462) }, additionalRequested: 1);

        Assert.Equal(new[] { "lines: 0 additional line(s) on the invoice, 1 requested." }, errors);
    }

    [Fact]
    public void TheHeaderMustCarryTheReceiptsBranchSupplierAndTheRequestedFields()
    {
        var request = Request(r =>
        {
            r.ExternalNumber = "F/000252/12/23";
            r.TradeTransactionSymbol = "WNT";
            r.SaleDate = new DateTime(2023, 12, 27);
        });
        var header = new Rules.HeaderFacts("IT", 502, "PLN", "KRAJ", "F/252", new DateTime(2023, 12, 29),
            new DateTime(2023, 12, 30), new DateTime(2023, 12, 29));

        var errors = Rules.CheckHeader(header, request, Receipt());

        Assert.Contains("branch: Nexo put the invoice in branch IT, its receipts are in branch DMs.", errors);
        Assert.Contains("supplier: the invoice is for supplier 502, its receipts for 501.", errors);
        Assert.Contains("tradeTransactionSymbol: Nexo holds KRAJ, the request WNT.", errors);
        Assert.Contains("externalNumber: Nexo holds \"F/252\", the request \"F/000252/12/23\".", errors);
        Assert.Contains("issueDate: Nexo holds 2023-12-29, the request 2023-12-28.", errors);
        Assert.Contains("entryDate: Nexo holds 2023-12-30, the request 2023-12-28.", errors);
        Assert.Contains("saleDate: Nexo holds 2023-12-29, the request 2023-12-27.", errors);
    }

    [Fact]
    public void AMatchingHeaderPasses()
    {
        var header = new Rules.HeaderFacts("DMs", 501, "PLN", "KRAJ", null, new DateTime(2023, 12, 28),
            new DateTime(2023, 12, 28), new DateTime(2023, 12, 29));

        Assert.Empty(Rules.CheckHeader(header, Request(), Receipt()));
    }

    [Fact]
    public void TheTotalMustBeWithinTheTolerance()
    {
        Assert.Equal(((decimal?)null, (string?)null), Rules.CheckTotal(null, null, 966.41m));
        Assert.Equal(((decimal?)0m, (string?)null), Rules.CheckTotal(966.41m, null, 966.41m));
        Assert.Equal(((decimal?)-0.01m, (string?)null), Rules.CheckTotal(966.41m, 0.01m, 966.40m));

        var (difference, refusal) = Rules.CheckTotal(1010.69m, null, 966.41m);

        Assert.Equal(-44.28m, difference);
        Assert.StartsWith("expectedTotalGross: Nexo's invoice comes to 966.41 gross, expected 1010.69 (difference -44.28, tolerance 0.00); nothing was saved.", refusal);
    }

    [Fact]
    public void LinesFromTheReceiptsAreComparedWithTheReceiptTotals()
    {
        Assert.Empty(Rules.TotalWarnings(1740m, 2140.20m, 1740m, 2140.20m));
        var warnings = Rules.TotalWarnings(1740m, 2140.20m, 1740m, 2140.19m);

        Assert.Equal(new[]
        {
            "The lines from the receipts come to 2140.19 gross, the receipts to 2140.20 gross (VAT counted on the invoice's totals, not line by line).",
        }, warnings);
    }

    [Fact]
    public void TheSavedRealizationIsComparedWithTheRequest()
    {
        Assert.Empty(Rules.CheckSavedRealization(new[] { 146, 147 }, new[] { 147, 146 }));
        Assert.Equal(new[]
        {
            "Saved, but Nexo does not show the invoice realizing receipt(s) 147; check it in Subiekt.",
            "Saved, but Nexo shows the invoice realizing document(s) 150 that were not requested; check it in Subiekt.",
        }, Rules.CheckSavedRealization(new[] { 146, 147 }, new[] { 146, 150 }));
    }

    [Fact]
    public void ThePaymentIsCheckedAsASalesPaymentIs()
    {
        var form = Rules.PaymentForm(new Rules.PurchaseForm(2, "Przelew", true, true, true, null));
        var request = Rules.PaymentRequest(Request());
        var deferred = new NexoSferaApi.Helpers.RequestedPaymentRules.Added(2, NexoSferaApi.Helpers.RequestedPaymentRules.Deferred,
            2140.20m, new DateTime(2024, 1, 11), 14);

        Assert.Empty(NexoSferaApi.Helpers.RequestedPaymentRules.CheckBeforeSave(new[] { deferred }, form, request, 2140.20m));
        Assert.Contains("dueDate: Nexo holds 2024-01-12, the request 2024-01-11.",
            NexoSferaApi.Helpers.RequestedPaymentRules.CheckBeforeSave(new[] { deferred with { DueDate = new DateTime(2024, 1, 12) } }, form, request, 2140.20m));
    }

    private static Rules.LineFacts Line(int number, int productId, decimal quantity, params int[] realized) =>
        new(number, productId, $"P{productId}", quantity, realized, false);
}
