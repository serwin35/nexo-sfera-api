using System.Text.Json;
using InsERT.Moria.Dokumenty.Logistyka;
using NexoSferaApi.Models.Requests;
using Xunit;
using Payment = NexoSferaApi.Helpers.RequestedPaymentRules;
using Rules = NexoSferaApi.Helpers.PurchaseInvoiceFromReceiptsRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// A purchase invoice (FZ) is filled from saved PZ only when they are one supplier's, open to invoicing, uncorrected,
/// unlinked, in PLN, and the filled invoice realizes exactly their lines with the requested header, payment and amounts;
/// anything else is refused before Nexo is asked to save.
/// </summary>
public sealed class PurchaseInvoiceFromReceiptsRulesTests
{
    private static readonly string[] NoBranches = Array.Empty<string>();
    private static readonly DateTime Today = new(2026, 12, 9);

    /// <summary>PZ MG/2023/12/146 of BEHAPEX II, F/000252/12/23, 2140.20 gross, two lines, open to invoicing.</summary>
    private static Rules.ReceiptFacts Receipt(
        int id = 146,
        string symbol = "PZ",
        int? supplierId = 501,
        int? warehouseId = 1,
        string? branch = "DMs",
        string? currency = "PLN",
        IReadOnlyList<Rules.ReceiptPosition>? positions = null,
        IReadOnlyList<Rules.LinkedDocument>? realizedBy = null,
        IReadOnlyList<Rules.LinkedDocument>? related = null,
        Rules.LinkedDocument? linked = null,
        IReadOnlyList<Rules.LinkedDocument>? associated = null,
        IReadOnlyList<Rules.LinkedDocument>? corrections = null,
        bool invoiceable = true) =>
        new(id, symbol, $"{symbol} MG/2023/12/{id}", new DateTime(2023, 12, 29), "F/000252/12/23", supplierId, "[BAX] BEHAPEX II",
            warehouseId, "MG", branch, currency, 1740.00m, 2140.20m,
            positions ?? new[] { new Rules.ReceiptPosition(id * 10 + 1, 7001, 10m, 10m), new Rules.ReceiptPosition(id * 10 + 2, 7002, 2m, 2m) },
            realizedBy ?? Array.Empty<Rules.LinkedDocument>(),
            related ?? Array.Empty<Rules.LinkedDocument>(),
            linked,
            associated ?? Array.Empty<Rules.LinkedDocument>(),
            corrections ?? Array.Empty<Rules.LinkedDocument>(),
            invoiceable ? new DateTime(2024, 1, 28) : null);

    /// <summary>A request that may be saved: invoice number and expected gross included.</summary>
    private static PurchaseInvoiceFromReceiptsRequest Request(Action<PurchaseInvoiceFromReceiptsRequest>? change = null)
    {
        var request = new PurchaseInvoiceFromReceiptsRequest
        {
            ReceiptIds = new List<int> { 146 },
            IssueDate = new DateTime(2023, 12, 28),
            ExternalNumber = "F/000252/12/23",
            PaymentMethod = "Przelew",
            DueDate = new DateTime(2024, 1, 11),
            ExpectedTotalGross = 2140.20m,
        };
        change?.Invoke(request);
        return request;
    }

    private static List<string> Check(PurchaseInvoiceFromReceiptsRequest request) => Rules.CheckRequest(request, Today);

    [Fact]
    public void TheMigratorsRequestPasses()
    {
        var request = Request(r =>
        {
            r.EntryDate = new DateTime(2023, 12, 29);
            r.ExpectedAmountToPay = 2140.20m;
            r.Tolerance = 0.01m;
            r.AdditionalItems = new List<PurchaseInvoiceAdditionalItem>
            {
                new() { ProductSymbol = "TRANSPORT", Quantity = 1, PriceNet = 25m, VatRate = "23" },
            };
        });

        Assert.Empty(Check(request));
    }

    [Fact]
    public void AnEmptyRequestNamesEveryMissingField()
    {
        var errors = Check(new PurchaseInvoiceFromReceiptsRequest());

        Assert.Contains("receiptIds: name at least one PZ.", errors);
        Assert.Contains("issueDate: required (the supplier's invoice date).", errors);
        Assert.Contains("paymentMethodId, paymentMethod: send one of them (a deferred purchase form, e.g. Przelew).", errors);
        Assert.Contains("dueDate, dueDays: send one of them.", errors);
        Assert.Contains("externalNumber: required to save (the supplier's invoice number; a second FZ with it is refused).", errors);
        Assert.Contains(errors, e => e.StartsWith("expectedTotalGross, expectedAmountToPay: send at least one to save", StringComparison.Ordinal));
    }

    [Fact]
    public void AValidateOnlyRequestMayLeaveOutTheInvoiceNumberAndTheAmounts()
    {
        var errors = Check(Request(r =>
        {
            r.ValidateOnly = true;
            r.ExternalNumber = null;
            r.ExpectedTotalGross = null;
        }));

        Assert.Empty(errors);
    }

    [Fact]
    public void DatesAfterTodayAndAnEntryBeforeTheIssueAreRefused()
    {
        var errors = Check(Request(r =>
        {
            r.IssueDate = new DateTime(2026, 12, 10);
            r.EntryDate = new DateTime(2026, 12, 1);
            r.SaleDate = new DateTime(2026, 12, 11);
        }));

        Assert.Contains("issueDate: 2026-12-10 is after today (2026-12-09).", errors);
        Assert.Contains("entryDate: 2026-12-01 is before the issue date 2026-12-10; an invoice is entered on or after its date.", errors);
        Assert.Contains("saleDate: 2026-12-11 is after today (2026-12-09).", errors);
        Assert.Empty(Check(Request(r => r.IssueDate = Today)));
    }

    [Fact]
    public void RepeatedAndForeignIdsAreRefused()
    {
        var errors = Check(Request(r =>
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
                ["totalGrossTolerance"] = JsonDocument.Parse("0.01").RootElement,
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

        var errors = Check(request);

        Assert.Contains("branchSymbol: not applied by this endpoint.", errors);
        Assert.Contains("documentNumber: not applied by this endpoint.", errors);
        Assert.Contains("totalGrossTolerance: not applied by this endpoint.", errors);
        Assert.Contains("additionalItems[0].priceGross: not applied by this endpoint.", errors);
    }

    [Fact]
    public void AnAdditionalItemNeedsOneProductAPositiveQuantityAPriceAndARate()
    {
        var errors = Check(Request(r => r.AdditionalItems = new List<PurchaseInvoiceAdditionalItem>
        {
            new() { ProductId = 5, ProductSymbol = "X", Quantity = 0, PriceNet = 1.234m },
        }));

        Assert.Contains("additionalItems[0].productId, additionalItems[0].productSymbol: send one of them.", errors);
        Assert.Contains("additionalItems[0].quantity: must be greater than 0.", errors);
        Assert.Contains("additionalItems[0].priceNet: at most 2 decimal places.", errors);
        Assert.Contains("additionalItems[0].vatRate: required (\"23\", \"8\", \"5\", \"0\", \"zw\", \"np\").", errors);
    }

    [Fact]
    public void AToleranceNeedsAnExpectedAmountAndAMaximum()
    {
        Assert.Contains("tolerance: applies only with expectedTotalGross or expectedAmountToPay.",
            Check(Request(r => { r.ValidateOnly = true; r.ExpectedTotalGross = null; r.Tolerance = 0.01m; })));
        Assert.Contains("tolerance: must be between 0.00 and 10.00.", Check(Request(r => r.Tolerance = 11m)));
        Assert.Empty(Check(Request(r => { r.ExpectedTotalGross = null; r.ExpectedAmountToPay = 1740m; r.Tolerance = 0.02m; })));
    }

    [Fact]
    public void AnExternalNumberLongerThanNexoKeepsIsRefused()
    {
        Assert.Contains("externalNumber: at most 64 characters (Dokument.NumerZewnetrzny).",
            Check(Request(r => r.ExternalNumber = new string('F', 65))));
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
    public void AReceiptLinkedOrAssociatedToAnInvoiceIsRefusedEvenWithoutRealization()
    {
        var (_, related) = Rules.CheckReceipts(new[] { 146 },
            new[] { Receipt(related: new[] { new Rules.LinkedDocument(9002, "FZ", "FZ 2023/04/1"), new Rules.LinkedDocument(9003, "WZ", "WZ 1") }) },
            NoBranches);
        var (_, associated) = Rules.CheckReceipts(new[] { 146 },
            new[] { Receipt(associated: new[] { new Rules.LinkedDocument(9004, "FZ", "FZ 2023/05/2"), new Rules.LinkedDocument(9005, "PW", "PW 3") }) },
            NoBranches);

        Assert.Contains("is already linked to FZ 2023/04/1 (id 9002)", Assert.Single(related));
        Assert.Contains("is already linked to FZ 2023/05/2 (id 9004)", Assert.Single(associated));
    }

    [Fact]
    public void AReceiptWithALinkedDocumentACorrectionOrNoInvoicingDeadlineIsRefused()
    {
        var (_, errors) = Rules.CheckReceipts(new[] { 146, 147, 148 },
            new[]
            {
                Receipt(linked: new Rules.LinkedDocument(9006, "FZ", "FZ 2023/12/9")),
                Receipt(id: 147, corrections: new[] { new Rules.LinkedDocument(9007, "KPZ", "KPZ MG/2024/01/1") }),
                Receipt(id: 148, invoiceable: false),
            },
            NoBranches);

        Assert.Contains("receiptIds: PZ MG/2023/12/146 (id 146) is already linked to another document (FZ 2023/12/9 (id 9006), " +
                        "DokumentPowiazany); refused as a precaution, so it is not invoiced twice.", errors);
        Assert.Contains("receiptIds: PZ MG/2023/12/147 (id 147) is corrected by KPZ MG/2024/01/1 (id 9007); corrected PZ are not supported yet " +
                        "(Nexo would realize the correction's lines, not the PZ's).", errors);
        Assert.Contains("receiptIds: PZ MG/2023/12/148 (id 148) has no invoicing deadline (DokumentPZ.TerminFakturowania), so Nexo refuses " +
                        "to invoice it (DokumentNiePodlegaFakturowaniu); this endpoint does not set it.", errors);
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
    public void TheRealizedLineIsTakenFromTheRecordNeverTheRecordsOwnId()
    {
        // RealizacjaPozycji: the navigation when loaded, else the key; the record's own id never enters (it is not passed).
        var ids = Rules.RealizedLineIds(new[]
        {
            new Rules.RealizationRef(1461, 0),
            new Rules.RealizationRef(null, 1462),
            new Rules.RealizationRef(1461, 1461),
            new Rules.RealizationRef(null, 0),
        });

        Assert.Equal(new[] { 1461, 1462 }, ids);
    }

    [Fact]
    public void LinesRealizingEveryReceiptLineOnceAndAnAdditionalLinePass()
    {
        var receipts = new[] { Receipt(), Receipt(id: 147) };
        var lines = new[]
        {
            Line(1, 7001, 10m, 1461), Line(2, 7002, 2m, 1462), Line(3, 7001, 10m, 1471), Line(4, 7002, 2m, 1472),
            new Rules.LineFacts(5, 9000, "TRANSPORT", 1m, Array.Empty<Rules.RealizedLine>(), true),
        };

        Assert.Empty(Rules.CheckRealization(receipts, lines, additionalRequested: 1));
    }

    [Fact]
    public void AMissingTwiceRealizedOrForeignLineIsRefused()
    {
        var lines = new[] { Line(1, 7001, 10m, 1461), Line(2, 7001, 10m, 1461), Line(3, 7003, 1m, 9999) };

        var errors = Rules.CheckRealization(new[] { Receipt() }, lines, additionalRequested: 0);

        Assert.Contains("lines: line 3 (P7003) realizes line 9999 of a document that was not requested.", errors);
        Assert.Contains("lines: line 1461 of PZ MG/2023/12/146 (id 146) is on invoice lines 1, 2.", errors);
        Assert.Contains("lines: line 1462 of PZ MG/2023/12/146 (id 146) is not on the invoice.", errors);
    }

    [Fact]
    public void LinesWithoutRealizationRecordsAreRefusedNeverMatchedOtherwise()
    {
        // Same products and quantities as the PZ, but no links: an FZ saved like this would escape the realized-PZ guard.
        var errors = Rules.CheckRealization(new[] { Receipt() }, new[] { Line(1, 7002, 2m), Line(2, 7001, 10m) }, additionalRequested: 0);

        Assert.Contains("lines: line 1 (P7002) realizes no receipt line.", errors);
        Assert.Contains("lines: line 2 (P7001) realizes no receipt line.", errors);
        Assert.Contains("lines: line 1461 of PZ MG/2023/12/146 (id 146) is not on the invoice.", errors);
    }

    [Fact]
    public void ALineWithoutLinksAmongLinkedLinesIsRefused()
    {
        var errors = Rules.CheckRealization(new[] { Receipt() },
            new[] { Line(1, 7001, 10m, 1461), Line(2, 7002, 2m, 1462), Line(3, 7003, 1m) }, additionalRequested: 0);

        Assert.Equal(new[] { "lines: line 3 (P7003) realizes no receipt line." }, errors);
    }

    [Fact]
    public void AnAdditionalLineThatRealizesSomethingIsRefused()
    {
        var errors = Rules.CheckRealization(new[] { Receipt() },
            new[] { Line(1, 7001, 10m, 1461), new Rules.LineFacts(2, 9000, "TRANSPORT", 1m, new[] { new Rules.RealizedLine(1462, 2m) }, true) },
            additionalRequested: 1);

        Assert.Contains("lines: additional line 2 (TRANSPORT) realizes a receipt line.", errors);
        Assert.Contains("lines: line 1462 of PZ MG/2023/12/146 (id 146) is not on the invoice.", errors);
    }

    [Fact]
    public void APartialRealizationIsRefused()
    {
        var lines = new[]
        {
            new Rules.LineFacts(1, 7001, "P7001", 4m, new[] { new Rules.RealizedLine(1461, 0m) }, false, 4m),
            Line(2, 7002, 2m, 1462),
        };

        Assert.Equal(new[]
        {
            "lines: line 1461 of PZ MG/2023/12/146 (id 146) is invoiced for 4 of 10 in the base unit (invoice line 1); a partial realization is refused.",
        }, Rules.CheckRealization(new[] { Receipt() }, lines, additionalRequested: 0));
    }

    [Fact]
    public void RealizationRecordsWithoutAQuantityBeforeTheSaveDoNotRefuseAFullyCoveredLine()
    {
        // Production 9.12, PZ MG/2023/01/2 (id 100557), one line of 1: Nexo's PZ→FZ records carry no quantity before Zapisz()
        // (StrategiaRealizacjiPrzyjeciaDoDZ never sets RealizacjaPozycji.Ilosc). The invoice line's own quantity covers it.
        var receipt = Receipt(id: 100557, positions: new[] { new Rules.ReceiptPosition(102783, 7001, 1m, 1m) });
        var lines = new[] { new Rules.LineFacts(1, 7001, "P7001", 1m, new[] { new Rules.RealizedLine(102783, 0m) }, false, 1m) };

        Assert.Empty(Rules.CheckRealization(new[] { receipt }, lines, additionalRequested: 0));
    }

    [Fact]
    public void ARecordClaimingTheWholeQuantityDoesNotHideAPartialLine()
    {
        // Coverage comes from the invoice line, never from what a record says.
        var lines = new[]
        {
            new Rules.LineFacts(1, 7001, "P7001", 4m, new[] { new Rules.RealizedLine(1461, 10m) }, false, 4m),
            Line(2, 7002, 2m, 1462),
        };

        Assert.Equal(new[]
        {
            "lines: line 1461 of PZ MG/2023/12/146 (id 146) is invoiced for 4 of 10 in the base unit (invoice line 1); a partial realization is refused.",
        }, Rules.CheckRealization(new[] { Receipt() }, lines, additionalRequested: 0));
    }

    [Fact]
    public void AnInvoiceLineForMoreThanThePzLineIsRefused()
    {
        var lines = new[] { Line(1, 7001, 12m, 1461), Line(2, 7002, 2m, 1462) };

        Assert.Equal(new[]
        {
            "lines: line 1461 of PZ MG/2023/12/146 (id 146) is invoiced for 12 of 10 in the base unit (invoice line 1); an invoice for more than the PZ is refused.",
        }, Rules.CheckRealization(new[] { Receipt() }, lines, additionalRequested: 0));
    }

    [Fact]
    public void ARealizationInTheBaseUnitCoversTheLine()
    {
        // 1 carton of 12 on the PZ: the invoice line in cartons (1, base 12) or in pieces (12, base 12) covers it.
        var receipt = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 1m, 12m) });

        Assert.Empty(Rules.CheckRealization(new[] { receipt },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 1m, new[] { new Rules.RealizedLine(1461, 0m) }, false, 12m) }, additionalRequested: 0));
        Assert.Empty(Rules.CheckRealization(new[] { receipt },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 12m, new[] { new Rules.RealizedLine(1461, 0m) }, false, 12m) }, additionalRequested: 0));
    }

    [Fact]
    public void APartialRealizationInTheBaseUnitIsRefusedEvenWhenTheLineUnitQuantityMatches()
    {
        // 1 carton of 12 on the PZ; the invoice line says 1, but in a unit of 6 pieces.
        var receipt = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 1m, 12m) });
        var lines = new[] { new Rules.LineFacts(1, 7001, "P7001", 1m, new[] { new Rules.RealizedLine(1461, 0m) }, false, 6m) };

        Assert.Equal(new[]
        {
            "lines: line 1461 of PZ MG/2023/12/146 (id 146) is invoiced for 6 of 12 in the base unit (invoice line 1); a partial realization is refused.",
        }, Rules.CheckRealization(new[] { receipt }, lines, additionalRequested: 0));
    }

    [Fact]
    public void ManyReceiptsAreCoveredLineByLineAndAPartialOneIsNamed()
    {
        var receipts = new[] { Receipt(), Receipt(id: 147) };
        var full = new[] { Line(1, 7001, 10m, 1461), Line(2, 7002, 2m, 1462), Line(3, 7001, 10m, 1471), Line(4, 7002, 2m, 1472) };
        var partial = new[] { Line(1, 7001, 10m, 1461), Line(2, 7002, 2m, 1462), Line(3, 7001, 10m, 1471), Line(4, 7002, 1.5m, 1472) };

        Assert.Empty(Rules.CheckRealization(receipts, full, additionalRequested: 0));
        Assert.Equal(new[]
        {
            "lines: line 1472 of PZ MG/2023/12/147 (id 147) is invoiced for 1.5 of 2 in the base unit (invoice line 4); a partial realization is refused.",
        }, Rules.CheckRealization(receipts, partial, additionalRequested: 0));
    }

    [Fact]
    public void AConsolidatedLineCoversTheSumOfItsPzLines()
    {
        // Two PZ lines of one product on one invoice line: their base quantities add up.
        var receipt = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 10m, 10m), new Rules.ReceiptPosition(1462, 7001, 2m, 2m) });
        var records = new[] { new Rules.RealizedLine(1461, 0m), new Rules.RealizedLine(1462, 0m) };

        Assert.Empty(Rules.CheckRealization(new[] { receipt },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 12m, records, false, 12m) }, additionalRequested: 0));
        Assert.Equal(new[]
        {
            "lines: lines 1461, 1462 of PZ MG/2023/12/146 (id 146) are invoiced for 11 of 12 in the base unit (invoice line 1); a partial realization is refused.",
        }, Rules.CheckRealization(new[] { receipt }, new[] { new Rules.LineFacts(1, 7001, "P7001", 11m, records, false, 11m) }, additionalRequested: 0));
    }

    [Fact]
    public void AnUnknownBaseQuantityRefusesBecauseCoverageCannotBeShown()
    {
        var known = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 10m, 10m) });
        var unknown = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 10m) });

        Assert.Equal(new[]
        {
            "lines: line 1461 of PZ MG/2023/12/146 (id 146): the base-unit quantity of invoice line 1 (P7001) is unknown, so its full realization cannot be shown.",
        }, Rules.CheckRealization(new[] { known },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 10m, new[] { new Rules.RealizedLine(1461, 0m) }, false) }, additionalRequested: 0));
        Assert.Equal(new[]
        {
            "lines: line 1461 of PZ MG/2023/12/146 (id 146): the base-unit quantity of the receipt line is unknown, so its full realization cannot be shown.",
        }, Rules.CheckRealization(new[] { unknown }, new[] { Line(1, 7001, 10m, 1461) }, additionalRequested: 0));
    }

    [Fact]
    public void QuantitiesAreComparedToTheSixDecimalsNexoStores()
    {
        var receipt = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 1m, 0.333333m) });
        var records = new[] { new Rules.RealizedLine(1461, 0m) };

        Assert.Empty(Rules.CheckRealization(new[] { receipt },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 1m, records, false, 1m / 3m) }, additionalRequested: 0));
        Assert.Single(Rules.CheckRealization(new[] { receipt },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 1m, records, false, 0.333331m) }, additionalRequested: 0));
    }

    [Fact]
    public void QuantitiesAreTheSameOnlyWhenTheyRoundToTheSameStoredValue()
    {
        // Nexo stores Ilosc and IloscWJednostceBazowej as decimal(…, 6): a quantity is what it rounds to there.
        var receipt = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 1m, 0.333333m) });
        var records = new[] { new Rules.RealizedLine(1461, 0m) };
        List<string> Check(decimal invoiced) => Rules.CheckRealization(new[] { receipt },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 1m, records, false, invoiced) }, additionalRequested: 0);

        Assert.Empty(Check(0.333333m));
        Assert.Empty(Check(0.3333334m));
        Assert.Empty(Check(0.3333325m));

        // Stored as 0.333334 or 0.333332: another quantity, though less than a millionth away in memory.
        Assert.Single(Check(0.3333335m));
        Assert.Single(Check(0.3333324m));

        // Two stored values a millionth apart are two quantities.
        Assert.Single(Check(0.333334m));
        Assert.Single(Check(0.333332m));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void APzLineWithoutAPositiveBaseQuantityIsUnknownAndRefuses(int baseQuantity)
    {
        // Ilosc 10 with IloscWJednostceBazowej 0 (or less) is a conversion Nexo did not finish: never a match for a 0 line.
        var receipt = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 10m, baseQuantity) });
        var records = new[] { new Rules.RealizedLine(1461, 0m) };
        var line = new Rules.LineFacts(1, 7001, "P7001", 10m, records, false, baseQuantity);

        Assert.Equal(new[]
        {
            "lines: line 1461 of PZ MG/2023/12/146 (id 146): the base-unit quantity of the receipt line is unknown, so its full realization cannot be shown.",
        }, Rules.CheckRealization(new[] { receipt }, new[] { line }, additionalRequested: 0));
        Assert.Equal(new[]
        {
            "Saved FZ 2023/12/9 (id 900), but line 1461 of PZ MG/2023/12/146 (id 146): the base-unit quantity of the receipt line is unknown, so its full realization cannot be shown.",
        }, Rules.NotKeptRealization("Saved FZ 2023/12/9 (id 900)", new[] { receipt }, new[] { line }));
    }

    [Fact]
    public void APzLineOfQuantityZeroKeepsItsZeroBaseQuantity()
    {
        var receipt = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 0m, 0m) });

        Assert.Empty(Rules.CheckRealization(new[] { receipt },
            new[] { new Rules.LineFacts(1, 7001, "P7001", 0m, new[] { new Rules.RealizedLine(1461, 0m) }, false, 0m) }, additionalRequested: 0));
    }

    [Fact]
    public void AfterTheSaveRecordsHoldingTheLineUnitQuantityAreNotKept()
    {
        // RealizacjaPozycji.Ilosc is in the base unit: 2 boxes of 12 are 24, so a record holding 2 does not cover the line.
        const string saved = "Saved FZ 2023/12/9 (id 900)";
        var boxes = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 2m, 24m) });
        Rules.LineFacts Holding(decimal held) => new(1, 7001, "P7001", 2m, new[] { new Rules.RealizedLine(1461, held) }, false, 24m);

        Assert.Equal(new[]
        {
            "Saved FZ 2023/12/9 (id 900), but the realization records of line 1461 of PZ MG/2023/12/146 (id 146) hold 2 of 24 (RealizacjaPozycji.Ilosc).",
        }, Rules.NotKeptRealization(saved, new[] { boxes }, new[] { Holding(2m) }));
        Assert.Empty(Rules.NotKeptRealization(saved, new[] { boxes }, new[] { Holding(24m) }));

        // What production stores on PZ→FZ: records holding 0 (FZ 2023/01/2, id 120677, recordQuantity 0.0, 13.12.2026).
        Assert.Empty(Rules.NotKeptRealization(saved, new[] { boxes }, new[] { Holding(0m) }));

        // A record holding a quantity on a line whose base-unit quantity is unknown is never taken as covering it.
        var unknown = Receipt(positions: new[] { new Rules.ReceiptPosition(1461, 7001, 10m) });
        Assert.Contains("Saved FZ 2023/12/9 (id 900), but the realization records of line 1461 of PZ MG/2023/12/146 (id 146) hold 10 of an unknown base-unit quantity (RealizacjaPozycji.Ilosc).",
            Rules.NotKeptRealization(saved, new[] { unknown }, new[] { new Rules.LineFacts(1, 7001, "P7001", 10m, new[] { new Rules.RealizedLine(1461, 10m) }, false, 10m) }));
    }

    [Fact]
    public void AfterTheSaveRecordsWithoutAQuantityAndFullLinesAreKept()
    {
        // What Nexo is expected to store on a PZ→FZ realization: links, the invoice line's quantity, records holding 0.
        var lines = new[] { Saved(1, 10m, (1461, 0m)), Saved(2, 2m, (1462, 0m)), Saved(3, 1m) };

        Assert.Empty(Rules.NotKeptRealization("Saved FZ 2023/12/9 (id 900)", new[] { Receipt() }, lines));
        Assert.Empty(Rules.NotKeptRealization("Saved FZ 2023/12/9 (id 900)", new[] { Receipt() },
            new[] { Saved(1, 10m, (1461, 10m)), Saved(2, 2m, (1462, 2m)) }));
    }

    [Fact]
    public void AfterTheSaveAPartialOrMissingRealizationIsNotKept()
    {
        const string saved = "Saved FZ 2023/12/9 (id 900)";

        Assert.Equal(new[]
        {
            "Saved FZ 2023/12/9 (id 900), but line 1461 of PZ MG/2023/12/146 (id 146) is invoiced for 4 of 10 in the base unit (invoice line 1): a partial realization.",
        }, Rules.NotKeptRealization(saved, new[] { Receipt() }, new[] { Saved(1, 4m, (1461, 0m)), Saved(2, 2m, (1462, 0m)) }));
        Assert.Equal(new[]
        {
            "Saved FZ 2023/12/9 (id 900), but the realization records of line 1461 of PZ MG/2023/12/146 (id 146) hold 4 of 10 (RealizacjaPozycji.Ilosc).",
        }, Rules.NotKeptRealization(saved, new[] { Receipt() }, new[] { Saved(1, 10m, (1461, 4m)), Saved(2, 2m, (1462, 0m)) }));
        Assert.Equal(new[]
        {
            "Saved FZ 2023/12/9 (id 900), but line 1462 of PZ MG/2023/12/146 (id 146) is not on the invoice.",
        }, Rules.NotKeptRealization(saved, new[] { Receipt() }, new[] { Saved(1, 10m, (1461, 0m)), Saved(2, 2m) }));
    }

    [Fact]
    public void TheSavedRealizationShowsEachPzLineAsNexoStoredIt()
    {
        var rows = Rules.SavedRealization(new[] { Receipt(), Receipt(id: 147) },
            new[] { Saved(1, 10m, (1461, 0m)), Saved(2, 2m, (1462, 0m)), Saved(3, 10m, (1471, 0m)), Saved(4, 2m, (1472, 0m)), Saved(5, 1m) });

        Assert.Equal(new[] { (146, 1461), (146, 1462), (147, 1471), (147, 1472) }, rows.Select(r => (r.ReceiptId, r.ReceiptLineId)));
        Assert.Equal(new[] { 1 }, rows[0].InvoiceLines);
        Assert.Equal(10m, rows[0].BaseQuantity);
        Assert.Equal(10m, rows[0].InvoicedBaseQuantity);
        Assert.Equal(0m, rows[0].RecordQuantity);
        Assert.Equal(new[] { 4 }, rows[3].InvoiceLines);
        Assert.Equal(
            "Saved FZ 2023/12/9 (id 900), but reading back how it realizes the receipts failed (see the bridge log); check " +
            "GET /api/documents/900 (relatedDocuments) and the PZ in Subiekt before going on.",
            Rules.RealizationReadBackFailed("Saved FZ 2023/12/9 (id 900)", 900));
    }

    [Fact]
    public void RecordsNamingOneLineAddTheirQuantities()
    {
        var realized = Rules.Realizations(new[]
        {
            new Rules.RealizationRef(1461, 0, 6m),
            new Rules.RealizationRef(null, 1461, 4m),
            new Rules.RealizationRef(null, 1462, 2m),
            new Rules.RealizationRef(null, 0, 9m),
        });

        Assert.Equal(new[] { new Rules.RealizedLine(1461, 10m), new Rules.RealizedLine(1462, 2m) }, realized);
    }

    [Fact]
    public void AnAdditionalLineCountOtherThanRequestedIsRefused()
    {
        var errors = Rules.CheckRealization(new[] { Receipt() }, new[] { Line(1, 7001, 10m, 1461), Line(2, 7002, 2m, 1462) }, additionalRequested: 1);

        Assert.Equal(new[] { "lines: 0 additional line(s) on the invoice, 1 requested." }, errors);
    }

    [Fact]
    public void TheHeaderMustCarryTheReceiptsBranchSupplierWarehouseAndTheRequestedFields()
    {
        var request = Request(r =>
        {
            r.TradeTransactionSymbol = "WNT";
            r.SaleDate = new DateTime(2023, 12, 27);
        });
        var header = new Rules.HeaderFacts("IT", 502, 2, "PLN", "KRAJ", "F/252", new DateTime(2023, 12, 29),
            new DateTime(2023, 12, 30), new DateTime(2023, 12, 29));

        var errors = Rules.CheckHeader(header, request, Receipt(), Today);

        Assert.Contains("branch: Nexo put the invoice in branch IT, its receipts are in branch DMs.", errors);
        Assert.Contains("supplier: the invoice is for supplier 502, its receipts for 501.", errors);
        Assert.Contains("warehouse: the invoice is in warehouse 2, its receipts in MG (1).", errors);
        Assert.Contains("tradeTransactionSymbol: Nexo holds KRAJ, the request WNT.", errors);
        Assert.Contains("externalNumber: Nexo holds \"F/252\", the request \"F/000252/12/23\".", errors);
        Assert.Contains("issueDate: Nexo holds 2023-12-29, the request 2023-12-28.", errors);
        Assert.Contains("entryDate: Nexo holds 2023-12-30, the request 2023-12-28.", errors);
        Assert.Contains("saleDate: Nexo holds 2023-12-29, the request 2023-12-27.", errors);
    }

    [Fact]
    public void AMatchingHeaderPasses()
    {
        var header = new Rules.HeaderFacts("DMs", 501, 1, "PLN", "KRAJ", "F/000252/12/23", new DateTime(2023, 12, 28),
            new DateTime(2023, 12, 28), new DateTime(2023, 12, 29));

        Assert.Empty(Rules.CheckHeader(header, Request(), Receipt(), Today));
    }

    [Fact]
    public void AReceiptWithoutABranchLeavesTheInvoicesBranchToNexo()
    {
        var header = new Rules.HeaderFacts("DMs", 501, 1, "PLN", null, "F/000252/12/23", new DateTime(2023, 12, 28),
            new DateTime(2023, 12, 28), new DateTime(2023, 12, 29));

        Assert.Empty(Rules.CheckHeader(header, Request(), Receipt(branch: null), Today));
    }

    [Fact]
    public void ASaleDateNexoFilledAfterTodayIsRefused()
    {
        var header = new Rules.HeaderFacts("DMs", 501, 1, "PLN", null, "F/000252/12/23", new DateTime(2023, 12, 28),
            new DateTime(2023, 12, 28), new DateTime(2026, 12, 10));

        Assert.Equal(new[] { "saleDate: Nexo filled 2026-12-10, after today (2026-12-09); send saleDate." },
            Rules.CheckHeader(header, Request(), Receipt(), Today));
    }

    [Fact]
    public void AnInvoiceNumberTheSupplierAlreadyHasIsRefused()
    {
        var invoices = new[]
        {
            new Rules.SupplierInvoice(9010, "FZ 2024/01/3", "f/000252/12/23 "),
            new Rules.SupplierInvoice(9011, "FZ 2024/01/4", "F/000253/12/23"),
        };

        Assert.Equal("externalNumber: the supplier already has FZ 2024/01/3 (id 9010) with invoice number \"F/000252/12/23\"; nothing was saved.",
            Rules.DuplicateInvoice(invoices, " F/000252/12/23"));
        Assert.Equal("externalNumber: the supplier already has FZ 2024/01/4 (id 9011) with invoice number \"F/000253/12/23\"; nothing was saved.",
            Rules.DuplicateInvoice(invoices, "F/000253/12/23"));
        Assert.Null(Rules.DuplicateInvoice(invoices, "F/000254/12/23"));
        Assert.Null(Rules.DuplicateInvoice(invoices, null));
    }

    [Fact]
    public void AnInvoiceNumberIsComparedWithoutAnyWhitespace()
    {
        var invoices = new[] { new Rules.SupplierInvoice(9012, "FZ 2023/02/5", "FV1/2023") };

        Assert.NotNull(Rules.DuplicateInvoice(invoices, "fv 1/ 2023"));
        Assert.NotNull(Rules.DuplicateInvoice(invoices, "F V1/2023\t"));
        Assert.Null(Rules.DuplicateInvoice(invoices, "FV1/2024"));
    }

    [Fact]
    public void AnFzOfTheSameNipDayAndGrossIsAWarning()
    {
        var day = new DateTime(2023, 12, 28);
        var invoices = new[]
        {
            new Rules.InvoiceOnDate(9020, "FZ 2023/12/40", "PL 547-016-90-58", 2140.20m),
            new Rules.InvoiceOnDate(9021, "FZ 2023/12/41", "5470169058", 99.00m),
            new Rules.InvoiceOnDate(9022, "FZ 2023/12/42", "1234567890", 2140.20m),
        };

        Assert.Equal("An FZ of a supplier with NIP 5470169058 issued 2023-12-28 for 2140.20 gross already exists: FZ 2023/12/40 (id 9020); " +
                     "check it is not the same invoice.", Rules.SameDayAndGross(invoices, "547-016-90-58", day, 2140.20m));
        Assert.Null(Rules.SameDayAndGross(invoices, "5470169058", day, 2140.21m));
        Assert.Null(Rules.SameDayAndGross(invoices, null, day, 2140.20m));
    }

    [Fact]
    public void EachAmountMustBeWithinTheTolerance()
    {
        Assert.Equal(((decimal?)null, (string?)null), Rules.CheckAmount("expectedTotalGross", "gross", null, null, 966.41m));
        Assert.Equal(((decimal?)0m, (string?)null), Rules.CheckAmount("expectedTotalGross", "gross", 966.41m, null, 966.41m));
        Assert.Equal(((decimal?)-0.01m, (string?)null), Rules.CheckAmount("expectedAmountToPay", "to pay", 966.41m, 0.01m, 966.40m));

        var (difference, refusal) = Rules.CheckAmount("expectedTotalGross", "gross", 1010.69m, null, 966.41m);

        Assert.Equal(-44.28m, difference);
        Assert.StartsWith("expectedTotalGross: Nexo's invoice comes to 966.41 gross, expected 1010.69 (difference -44.28, tolerance 0.00); nothing was saved.", refusal);
        Assert.Contains("Corrected PZ (KPZ) are not supported yet.", refusal);
        Assert.DoesNotContain("correction first", refusal);
    }

    [Fact]
    public void LinesFromTheReceiptsAreComparedWithTheReceiptTotals()
    {
        Assert.Empty(Rules.TotalWarnings(1740m, 2140.20m, 1740m, 2140.20m));
        Assert.Equal(new[]
        {
            "The lines from the receipts come to 2140.19 gross, the receipts to 2140.20 gross (VAT counted on the invoice's totals, not line by line).",
        }, Rules.TotalWarnings(1740m, 2140.20m, 1740m, 2140.19m));
        Assert.Equal(new[] { "The lines from the receipts come to 1739.99 net, the receipts to 1740.00 net." },
            Rules.TotalWarnings(1740m, 2140.20m, 1739.99m, 2140.20m));
    }

    [Fact]
    public void ADocumentLinkMissingAfterTheSaveIsNotKept()
    {
        // The FZ↔PZ document link (DokumentyRealizowane) is what the realized-PZ guard reads: without it a retry would
        // invoice the PZ again, so a miss is notKept (500, saved, the id), as a line-level miss is.
        const string saved = "Saved FZ 2023/12/9 (id 900)";
        var pz146 = new Rules.RealizedDocument(146, (int)TypDokumentu.PrzyjecieZewnetrzne, "PZ");
        var pz147 = new Rules.RealizedDocument(147, (int)TypDokumentu.PrzyjecieZewnetrzne, "PZ");

        var match = Rules.CheckSavedRealization(saved, new[] { 146, 147 }, new[] { pz147, pz146 });
        Assert.Empty(match.NotKept);
        Assert.Empty(match.Warnings);

        var miss = Rules.CheckSavedRealization(saved, new[] { 146, 147 },
            new[] { pz146, new Rules.RealizedDocument(150, (int)TypDokumentu.PrzyjecieZewnetrzne, "PZ") });
        Assert.Equal(new[]
        {
            "Saved FZ 2023/12/9 (id 900), but Nexo does not show it realizing receipt(s) 147 (DokumentyRealizowane).",
            "Saved FZ 2023/12/9 (id 900), but Nexo shows it realizing receipt(s) 150 that were not requested (DokumentyRealizowane).",
        }, miss.NotKept);
        Assert.Empty(miss.Warnings);
        Assert.Equal(
            "Saved FZ 2023/12/9 (id 900), but reading back the receipts it realizes (DokumentyRealizowane) failed (see the bridge log); " +
            "check GET /api/documents/900 (relatedDocuments) and the PZ in Subiekt before going on.",
            Rules.DocumentLinksReadBackFailed(saved, 900));
    }

    [Fact]
    public void OnlyAnExtraReceiptOrOneOfUnknownTypeIsNotKept()
    {
        // A ZD behind a PZ may show up in DokumentyRealizowane: that does not make a correct save a 500. A KPZ or a PZ
        // does, and so does a document whose type cannot be read (fail closed).
        const string saved = "Saved FZ 2023/12/9 (id 900)";
        var pz = new Rules.RealizedDocument(146, (int)TypDokumentu.PrzyjecieZewnetrzne, "PZ");

        var order = Rules.CheckSavedRealization(saved, new[] { 146 },
            new[] { pz, new Rules.RealizedDocument(90, (int)TypDokumentu.ZamowienieDoDostawcy, "ZD") });
        Assert.Empty(order.NotKept);
        Assert.Equal(new[]
        {
            "Saved FZ 2023/12/9 (id 900); Nexo also shows it realizing document(s) 90 (ZD) that are not receipts " +
            "(DokumentyRealizowane), e.g. the supplier order behind a PZ; check it in Subiekt.",
        }, order.Warnings);

        var correction = Rules.CheckSavedRealization(saved, new[] { 146 },
            new[] { pz, new Rules.RealizedDocument(151, (int)TypDokumentu.KorektaPrzyjeciaZewnetrznego, "KPZ") });
        Assert.Equal(new[] { "Saved FZ 2023/12/9 (id 900), but Nexo shows it realizing receipt(s) 151 that were not requested (DokumentyRealizowane)." },
            correction.NotKept);

        var unknown = Rules.CheckSavedRealization(saved, new[] { 146 }, new[] { pz, new Rules.RealizedDocument(152, null, null) });
        Assert.Equal(new[] { "Saved FZ 2023/12/9 (id 900), but Nexo shows it realizing document(s) 152 of a type that could not be read (DokumentyRealizowane)." },
            unknown.NotKept);
        Assert.Empty(unknown.Warnings);
    }

    [Fact]
    public void TheWriterAnswersADocumentLinkMissOrItsReadFailureAsNotKept()
    {
        // Source scan (comments aside): the document-level check and its read failure go to notKept, never to warnings.
        var path = Path.Combine(SourceRoot(), "Helpers", "PurchaseInvoiceFromReceipts.cs");
        var code = string.Join("\n", File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.Contains("var documentLinks = Rules.CheckSavedRealization(", code);
        Assert.Contains("notKept.AddRange(documentLinks.NotKept);", code);
        Assert.Contains("result.Warnings.AddRange(documentLinks.Warnings);", code);
        Assert.Contains("notKept.Add(Rules.DocumentLinksReadBackFailed(", code);
        // The line-level read-back has a name of its own: Rules.CheckSavedRealization is the document-level check.
        Assert.Empty(System.Text.RegularExpressions.Regex.Matches(code, @"static\s+[\w<>]+\s+CheckSavedRealization\s*\("));
    }

    [Fact]
    public void ThePaymentIsCheckedAsASalesPaymentIs()
    {
        var form = Rules.PaymentForm(new Rules.PurchaseForm(2, "Przelew", true, true, true, null));
        var request = Rules.PaymentRequest(Request());
        var deferred = new Payment.Added(2, Payment.Deferred, 2140.20m, new DateTime(2024, 1, 11), 14);

        Assert.Empty(Payment.CheckBeforeSave(new[] { deferred }, form, request, 2140.20m));
        Assert.Contains("dueDate: Nexo holds 2024-01-12, the request 2024-01-11.",
            Payment.CheckBeforeSave(new[] { deferred with { DueDate = new DateTime(2024, 1, 12) } }, form, request, 2140.20m));
    }

    [Fact]
    public void TheWriterNeverReservesANumber()
    {
        // The number before the save is predicted (PodajPrzewidywanyNumer); nothing may reserve one (comments aside).
        var path = Path.Combine(SourceRoot(), "Helpers", "PurchaseInvoiceFromReceipts.cs");
        var code = string.Join("\n", File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        foreach (var forbidden in new[] { "Zarezerwuj", "ZatwierdzRezerwacje", "ZwolnijNumer", "SaveChanges", "PodajPodgladNumeru" })
        {
            Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"PurchaseInvoiceFromReceipts.cs mentions {forbidden}");
        }

        Assert.Contains("PodajPrzewidywanyNumer", code);
    }

    /// <summary>
    /// An invoice line from the receipts realizing the given PZ lines, in the base unit (base quantity = quantity), with the
    /// records as Nexo fills them before the save: linked, holding no quantity.
    /// </summary>
    private static Rules.LineFacts Line(int number, int productId, decimal quantity, params int[] realized) =>
        new(number, productId, $"P{productId}", quantity, realized.Select(id => new Rules.RealizedLine(id, 0m)).ToArray(), false, quantity);

    /// <summary>A line read back after the save: base quantity and what its realization records hold.</summary>
    private static Rules.LineFacts Saved(int number, decimal baseQuantity, params (int LineId, decimal Held)[] realized) =>
        new(number, 7000 + number, $"P{7000 + number}", baseQuantity, realized.Select(r => new Rules.RealizedLine(r.LineId, r.Held)).ToArray(),
            realized.Length == 0, baseQuantity);

    private static string SourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj")))
            {
                return Path.Combine(current.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
