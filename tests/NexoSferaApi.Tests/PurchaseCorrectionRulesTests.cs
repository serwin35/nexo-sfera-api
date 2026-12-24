using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.PurchaseCorrectionRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// The typed purchase corrections (KFZ of an FZ, KPZ of a PZ no FZ realizes): what is refused before Nexo, the line plan,
/// and the read-back of what Nexo calculated. None of these reaches the SDK.
/// </summary>
public sealed class PurchaseCorrectionRulesTests
{
    private static readonly DateTime Today = new(2026, 12, 9);

    private static readonly Rules.OriginalLine Boots =
        new(501, 10m, 100.00m, false, 7001, "BOOTS_43", "par", "23", "MG", true);

    private static readonly Rules.OriginalLine Gloves =
        new(502, 4m, 25.50m, false, 7002, "GLOVES_L", "par", "23", "MG", true);

    private static readonly Rules.OriginalLine Discounted =
        new(503, 2m, 90.00m, true, 7003, "HELMET", "szt", "23", "MG", true);

    private static PurchaseCorrectionRequest Invoice(params PurchaseCorrectionItemRequest[] items) => new()
    {
        OriginalDocumentId = 113535,
        ExpectedNumber = "FZ 2026/11/12",
        ExternalNumber = "KOR/12/2026",
        OutsideKsefReason = "a foreign supplier",
        IssueDate = new DateTime(2026, 12, 2),
        ReceiptDate = new DateTime(2026, 12, 3),
        ExpectedGrossChange = -246.00m,
        Items = items.ToList(),
    };

    private static PurchaseCorrectionRequest Receipt(params PurchaseCorrectionItemRequest[] items) => new()
    {
        OriginalDocumentId = 2201,
        ExpectedNumber = "PZ MG/2026/12/4",
        IssueDate = new DateTime(2026, 12, 5),
        ExpectedNetChange = -200.00m,
        Items = items.ToList(),
    };

    private static PurchaseCorrectionItemRequest Line(int position, decimal? change, decimal? price = null, string? symbol = null) => new()
    {
        OriginalPositionId = position,
        QuantityCorrection = change,
        PriceNetCorrection = price,
        ProductSymbol = symbol,
    };

    private static PurchaseCorrectionItemRequest Swap(int replaces, int productId, decimal quantity, decimal? price) => new()
    {
        ReplacesPositionId = replaces,
        ProductId = productId,
        QuantityCorrection = quantity,
        PriceNetCorrection = price,
    };

    private static Dictionary<string, JsonElement> Fields(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static Rules.DocumentFacts Fz(
        string symbol = "FZ",
        byte? booking = null,
        bool canceled = false,
        string currency = "PLN",
        Rules.LinkedDocument[]? corrections = null,
        Rules.LinkedDocument[]? invoices = null,
        string? ksef = null) =>
        new(113535, symbol, "FZ 2026/11/12", new DateTime(2026, 11, 20), new DateTime(2026, 11, 21), new DateTime(2026, 11, 21),
            canceled, currency, "MG", ksef, booking, false, 42,
            corrections ?? Array.Empty<Rules.LinkedDocument>(), invoices ?? Array.Empty<Rules.LinkedDocument>());

    // --- the request ---

    [Fact]
    public void AValidKfzRequestPasses()
    {
        Assert.Empty(Rules.CheckRequest(Invoice(Line(501, -2m)), Rules.Kind.InvoiceCorrection, Today));
    }

    [Fact]
    public void AKfzNeedsTheSuppliersNumberAndDates()
    {
        var request = Invoice(Line(501, -2m));
        request.ExternalNumber = null;
        request.IssueDate = null;
        request.ReceiptDate = null;

        var errors = Rules.CheckRequest(request, Rules.Kind.InvoiceCorrection, Today);

        Assert.Contains(errors, e => e.StartsWith("externalNumber: required", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("issueDate: required", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("receiptDate: required", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateOnlyStillNeedsTheSuppliersNumber()
    {
        var request = Invoice(Line(501, -2m));
        request.ValidateOnly = true;
        request.ExternalNumber = " ";
        request.ExpectedNumber = null;
        request.ExpectedGrossChange = null;

        var errors = Rules.CheckRequest(request, Rules.Kind.InvoiceCorrection, Today);

        Assert.Equal(new[] { "externalNumber: required (the supplier's correcting invoice number); a KFZ is a VAT document." }, errors);
    }

    [Fact]
    public void ASaveNeedsTheCurrentNumberAndTheExpectedChange()
    {
        var request = Invoice(Line(501, -2m));
        request.ExpectedNumber = null;
        request.ExpectedGrossChange = null;

        var errors = Rules.CheckRequest(request, Rules.Kind.InvoiceCorrection, Today);

        Assert.Contains(errors, e => e.StartsWith("expectedNumber: required to save", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("expectedGrossChange: required to save", StringComparison.Ordinal));
    }

    [Fact]
    public void TheReceiptDateIsNotBeforeTheIssueDateNorAfterToday()
    {
        var early = Invoice(Line(501, -2m));
        early.ReceiptDate = new DateTime(2026, 12, 1);
        var future = Invoice(Line(501, -2m));
        future.ReceiptDate = new DateTime(2026, 12, 10);
        future.WarehouseDate = new DateTime(2026, 12, 10, 8, 0, 0);

        Assert.Contains("receiptDate: 2026-12-01 is before issueDate 2026-12-02; an invoice is received on or after its date.",
            Rules.CheckRequest(early, Rules.Kind.InvoiceCorrection, Today));
        var errors = Rules.CheckRequest(future, Rules.Kind.InvoiceCorrection, Today);
        Assert.Contains("receiptDate: 2026-12-10 is after today (2026-12-09).", errors);
        Assert.Contains("warehouseDate: 2026-12-10 is after today (2026-12-09).", errors);
    }

    [Fact]
    public void AKfzStatesWhetherTheCorrectionIsInKsef()
    {
        var neither = Invoice(Line(501, -2m));
        neither.OutsideKsefReason = null;
        var both = Invoice(Line(501, -2m));
        both.KsefNumber = "5260250274-20261202-0A1B2C3D4E5F-AB";
        var blank = Invoice(Line(501, -2m));
        blank.OutsideKsefReason = "  ";
        var tooLong = Invoice(Line(501, -2m));
        tooLong.OutsideKsefReason = new string('x', Rules.MaxOutsideKsefReasonLength + 1);
        var inKsef = Invoice(Line(501, -2m));
        inKsef.OutsideKsefReason = null;
        inKsef.KsefNumber = "5260250274-20261202-0A1B2C3D4E5F-AB";

        var required = Assert.Single(Rules.CheckRequest(neither, Rules.Kind.InvoiceCorrection, Today));
        Assert.StartsWith("ksefNumber or outsideKsefReason: required on a KFZ.", required);
        Assert.Contains("a foreign supplier; a correction issued before the supplier's KSeF obligation date (historical " +
                        "documents); a supplier exempt until 2027-01-01; a total KSeF failure. The accountant confirms the list",
            required);
        Assert.DoesNotContain("pre-KSeF invoice", required);
        Assert.StartsWith("ksefNumber, outsideKsefReason: one of them",
            Assert.Single(Rules.CheckRequest(both, Rules.Kind.InvoiceCorrection, Today)));
        Assert.StartsWith("outsideKsefReason: must not be empty",
            Assert.Single(Rules.CheckRequest(blank, Rules.Kind.InvoiceCorrection, Today)));
        Assert.Equal($"outsideKsefReason: at most {Rules.MaxOutsideKsefReasonLength} characters.",
            Assert.Single(Rules.CheckRequest(tooLong, Rules.Kind.InvoiceCorrection, Today)));

        // The request itself is valid; the writer refuses it with where Nexo holds the correction.
        Assert.Empty(Rules.CheckRequest(inKsef, Rules.Kind.InvoiceCorrection, Today));
    }

    [Fact]
    public void AKfzInKsefIsRefusedWithWhereNexoHoldsIt()
    {
        const string ksef = "5260250274-20261202-0A1B2C3D4E5F-AB";
        var inNexo = new[] { new Rules.LinkedDocument(9, "KFZ", "KFZ 2026/12/1"), new Rules.LinkedDocument(10, "KFZ", "KFZ 2026/12/2", Visible: false) };
        var inBuffer = new[]
        {
            new Rules.KsefBufferEntry(301, ksef, "KOR/12/2026", 2, null, true),
            new Rules.KsefBufferEntry(302, ksef, "KOR/12/2026", 3, 9, false),
        };

        var found = Rules.KsefRefusal(ksef, inNexo, inBuffer);

        Assert.StartsWith($"ksefNumber: the supplier's correction {ksef} is in KSeF, and the bridge does not enter it by hand", found);
        Assert.Contains("Nexo already holds a document with this KSeF number: KFZ 2026/12/1 (9), one in a branch this API key cannot access", found);
        Assert.Contains("it is in Nexo's KSeF buffer: e-invoice 301 (to process in Subiekt), one in a branch this API key cannot access", found);
        Assert.DoesNotContain("KFZ 2026/12/2", found);
        Assert.DoesNotContain("302", found);
        Assert.Contains("POST /api/ksef/inbox/{id}/import", found);

        Assert.Contains("It is not in Nexo yet: receive it from KSeF first",
            Rules.KsefRefusal(ksef, Array.Empty<Rules.LinkedDocument>(), Array.Empty<Rules.KsefBufferEntry>()));
        Assert.Contains("where it is in Nexo could not be fully read", Rules.KsefRefusal(ksef, null, null));
    }

    [Fact]
    public void ACorrectionSaidToBeOutsideKsefIsRefusedWhenTheBufferHoldsIt()
    {
        var visible = new Rules.KsefBufferEntry(301, "5260250274-20261202-0A1B2C3D4E5F-AB", "kor / 12/2026", 2, null, true);
        var hidden = new Rules.KsefBufferEntry(302, "5260250274-20261202-0A1B2C3D4E5F-AC", "KOR/12/2026", 2, null, false);
        var other = new Rules.KsefBufferEntry(303, "5260250274-20261202-0A1B2C3D4E5F-AD", "KOR/11/2026", 2, null, true);

        Assert.Null(Rules.KsefBufferDuplicate(new[] { other }, "KOR/12/2026"));
        Assert.Null(Rules.KsefBufferDuplicate(Array.Empty<Rules.KsefBufferEntry>(), "KOR/12/2026"));
        Assert.Contains("is in Nexo's KSeF buffer (e-invoice 301, KSeF 5260250274-20261202-0A1B2C3D4E5F-AB)",
            Rules.KsefBufferDuplicate(new[] { visible, other }, "KOR/12/2026"));
        var redacted = Rules.KsefBufferDuplicate(new[] { hidden }, "KOR/12/2026");
        Assert.Contains("in a branch this API key cannot access", redacted);
        Assert.DoesNotContain("302", redacted);
    }

    [Fact]
    public void AnUnreadableKsefBufferRefuses()
    {
        Assert.Equal("outsideKsefReason: Nexo's KSeF buffer could not be read, so whether the supplier's correction is in " +
                     "KSeF cannot be checked; nothing was opened.",
            Rules.KsefBufferDuplicate(null, "KOR/12/2026"));
    }

    [Theory]
    [InlineData("5260250274", "2026-04-01", null, true)]
    [InlineData("PL 526-025-02-74", null, "2026-12-02", true)]
    [InlineData("5260250274", "2026-03-31", "2026-04-01", true)]
    [InlineData("5260250274", "2026-03-31", "2026-03-31", false)]
    [InlineData("DE123456789", "2026-12-02", "2026-12-02", false)]
    [InlineData(null, "2026-12-02", "2026-12-02", false)]
    [InlineData("", "2026-12-02", null, false)]
    public void APolishSupplierOutsideKsefAfterAprilIsAWarning(string? nip, string? issue, string? receipt, bool warns)
    {
        DateTime? Day(string? text) => text == null ? null : DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var warning = Rules.KsefDateWarning(nip, Day(issue), Day(receipt));

        if (warns)
        {
            Assert.StartsWith("The supplier has a Polish NIP and the correction is dated on or after 2026-04-01", warning);
            Assert.Contains("unless the supplier is exempt until 2027-01-01 or KSeF failed", warning);
        }
        else
        {
            Assert.Null(warning);
        }
    }

    [Theory]
    [InlineData("5260250274", true)]
    [InlineData("PL5260250274", true)]
    [InlineData("pl 526 025 02 74", true)]
    [InlineData("526-025-02-74", true)]
    [InlineData("DE123456789", false)]
    [InlineData("526025027", false)]
    [InlineData("CZ5260250274", false)]
    [InlineData(null, false)]
    [InlineData("5260250275", false)]
    [InlineData("1234567890", false)]
    public void APolishNipIsTenDigitsOptionallyPrefixedPlWithItsCheckDigit(string? nip, bool polish)
    {
        // Ten digits alone is not enough: a foreign tax number can have ten digits too. Mod 11, weights 6,5,7,2,3,4,5,6,7.
        Assert.Equal(polish, Rules.IsPolishNip(nip));
    }

    [Theory]
    [InlineData("5260250274", true, true)]
    [InlineData("5260250274", false, false)]
    [InlineData("1234567890", true, true)]
    [InlineData("1234567890", false, false)]
    [InlineData("DE123456789", true, false)]
    [InlineData(null, true, false)]
    public void TheRegistrationCountryDecidesWhenNexoHoldsIt(string? nip, bool registeredInPoland, bool polish)
    {
        // Podmiot.PanstwoRejestracji: Poland → a domestic supplier even with a mistyped check digit (a warning is cheap);
        // another country → not domestic whatever its digits. Unknown → the check digit decides (above).
        Assert.Equal(polish, Rules.IsPolishNip(nip, registeredInPoland));
        Assert.Equal(polish, Rules.KsefDateWarning(nip, new DateTime(2026, 12, 2), null, registeredInPoland) != null);
    }

    [Theory]
    [InlineData("PL", "Polska", true)]
    [InlineData(" pl ", null, true)]
    [InlineData(null, "Polska", true)]
    [InlineData("DE", "Niemcy", false)]
    [InlineData(null, "Ukraina", false)]
    [InlineData(null, null, null)]
    [InlineData("", " ", null)]
    public void PolandIsKnownByItsEuCodeOrName(string? euCode, string? name, bool? poland)
    {
        // Panstwo.KodPanstwaUE (ISO 3166, null outside the EU) or Panstwo.Nazwa; no country → unknown.
        Assert.Equal(poland, Rules.RegisteredInPoland(euCode, name));
    }

    [Fact]
    public void AKpzRefusesTheInvoiceFields()
    {
        var request = Receipt(Line(501, -2m));
        request.ExternalNumber = "KOR/1";
        request.ReceiptDate = new DateTime(2026, 12, 5);
        request.WarehouseDate = new DateTime(2026, 12, 5);
        request.ExpectedGrossChange = -10m;
        request.KsefNumber = "5260250274-20261202-0A1B2C3D4E5F-AB";
        request.OutsideKsefReason = "foreign supplier";

        var errors = Rules.CheckRequest(request, Rules.Kind.ReceiptCorrection, Today);

        Assert.Equal(6, errors.Count);
        Assert.All(errors, e => Assert.Contains("a KFZ field", e));
    }

    [Fact]
    public void AKfzRefusesTheReceiptField()
    {
        var request = Invoice(Line(501, -2m));
        request.ExpectedNetChange = -200m;

        Assert.Contains("expectedNetChange: a KPZ field; a KFZ states expectedGrossChange.",
            Rules.CheckRequest(request, Rules.Kind.InvoiceCorrection, Today));
    }

    [Fact]
    public void AValidKpzRequestPassesAndNeedsItsNetChangeToSave()
    {
        Assert.Empty(Rules.CheckRequest(Receipt(Line(501, -2m)), Rules.Kind.ReceiptCorrection, Today));

        var request = Receipt(Line(501, -2m));
        request.ExpectedNetChange = null;
        Assert.Contains(Rules.CheckRequest(request, Rules.Kind.ReceiptCorrection, Today),
            e => e.StartsWith("expectedNetChange: required to save", StringComparison.Ordinal));
    }

    [Fact]
    public void TheOldRequestShapeIsRefusedByNameWithTheReason()
    {
        var request = Invoice(Line(501, -2m));
        request.UnknownFields = Fields("{\"customerId\":5,\"correctionReason\":\"zwrot\",\"dryRun\":true,\"vatPeriod\":\"2026-12\"}");
        request.Items![0].UnknownFields = Fields("{\"unit\":\"szt\"}");

        var errors = Rules.CheckRequest(request, Rules.Kind.InvoiceCorrection, Today);

        Assert.Contains(errors, e => e.StartsWith("customerId: not applied: a correction without a corrected document is not supported", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("correctionReason: not applied: Nexo keeps no reason on a purchase correction's header", StringComparison.Ordinal));
        Assert.Contains("dryRun: not applied: replaced by validateOnly.", errors);
        Assert.Contains(errors, e => e.StartsWith("vatPeriod: not applied by this endpoint (fields: originalDocumentId,", StringComparison.Ordinal));
        Assert.Contains("items[0].unit: not applied: a line keeps the unit of the corrected position.", errors);
    }

    [Fact]
    public void ALineNamesOneKindOfPosition()
    {
        var both = new PurchaseCorrectionItemRequest { OriginalPositionId = 501, ReplacesPositionId = 502, QuantityCorrection = 1m };
        var neither = new PurchaseCorrectionItemRequest { QuantityCorrection = 1m };

        var errors = Rules.CheckRequest(Invoice(both, neither), Rules.Kind.InvoiceCorrection, Today);

        Assert.Equal(2, errors.Count(e => e.Contains("name originalPositionId (a corrected position) or replacesPositionId")));
    }

    [Fact]
    public void ALineMustCorrectSomethingAndOnce()
    {
        var errors = Rules.CheckRequest(Invoice(Line(501, 0m), Line(502, -1m), Line(502, -1m)), Rules.Kind.InvoiceCorrection, Today);

        Assert.Contains("items[0]: send quantityCorrection (not 0) or priceNetCorrection; nothing to correct.", errors);
        Assert.Contains("items[2].originalPositionId: position 502 is named more than once.", errors);
    }

    [Fact]
    public void ANewLineNeedsItsProductQuantityPriceAndTheReplacedPositionInTheRequest()
    {
        var noPrice = Swap(501, 7009, 1m, null);
        var noQuantity = Swap(501, 7010, 0m, 10m);
        var orphan = Swap(502, 7011, 1m, 10m);

        var errors = Rules.CheckRequest(Invoice(Line(501, -10m), noPrice, noQuantity, orphan), Rules.Kind.InvoiceCorrection, Today);

        Assert.Contains("items[1].priceNetCorrection: required on a new line (its net unit price).", errors);
        Assert.Contains("items[2].quantityCorrection: a new line's quantity, greater than 0.", errors);
        Assert.Contains(errors, e => e.StartsWith("items[3].replacesPositionId: position 502 must be corrected to 0 in the same request", StringComparison.Ordinal));
    }

    [Fact]
    public void OneNewLinePerProduct()
    {
        var errors = Rules.CheckRequest(Invoice(Line(501, -10m), Swap(501, 7009, 5m, 10m), Swap(501, 7009, 5m, 10m)),
            Rules.Kind.InvoiceCorrection, Today);

        Assert.Contains("items[2]: product 7009 has a new line already; one new line per product.", errors);
    }

    // --- the plan ---

    [Fact]
    public void APlanTakesTheQuantityChangeAndThePriceAfter()
    {
        var (plan, errors) = Rules.Plan(new[] { Boots, Gloves }, new[] { Line(501, -2m), Line(502, null, 24.00m) }, false);

        Assert.Empty(errors);
        Assert.Equal(new[] { new Rules.PlannedLine(501, 8m, null), new Rules.PlannedLine(502, 4m, 24.00m) }, plan.Lines);
        Assert.Empty(plan.NewLines);
    }

    [Fact]
    public void APlanRefusesWhatDoesNotFitTheDocument()
    {
        var (plan, errors) = Rules.Plan(
            new[] { Boots, Gloves, Discounted },
            new[] { Line(999, -1m), Line(501, -11m), Line(502, -1m, symbol: "BOOTS_43"), Line(503, null, 80m) },
            false);

        Assert.Empty(plan.Lines);
        Assert.Contains("items[0].originalPositionId: 999 is not a position of the corrected document.", errors);
        Assert.Contains("items[1].quantityCorrection: position 501 holds 10; -11 would take it below 0.", errors);
        Assert.Contains("items[2].productSymbol: position 502 holds GLOVES_L, not BOOTS_43.", errors);
        Assert.Contains(errors, e => e.StartsWith("items[3].priceNetCorrection: position 503 has a discount", StringComparison.Ordinal));
    }

    [Fact]
    public void APriceIsNotChangedOnADocumentCalculatedFromGross()
    {
        var (_, errors) = Rules.Plan(new[] { Boots }, new[] { Line(501, null, 90m) }, true);

        Assert.Contains(errors, e => e.StartsWith("items[0].priceNetCorrection: the corrected document is calculated from gross", StringComparison.Ordinal));
    }

    [Fact]
    public void TheSamePriceIsNoCorrection()
    {
        var (plan, errors) = Rules.Plan(new[] { Boots }, new[] { Line(501, null, 100m) }, false);

        Assert.Empty(plan.Lines);
        Assert.Equal(new[] { "items[0]: position 501 would stay as it is; nothing to correct." }, errors);
    }

    [Fact]
    public void ASwapTakesTheReplacedPositionToZero()
    {
        var (plan, errors) = Rules.Plan(new[] { Boots }, new[] { Line(501, -10m), Swap(501, 7009, 10m, 100m) }, false);

        Assert.Empty(errors);
        Assert.Equal(new Rules.PlannedLine(501, 0m, null), Assert.Single(plan.Lines));
        Assert.Equal(new Rules.NewLine(501, 7009, null, 10m, 100m), Assert.Single(plan.NewLines));
    }

    [Fact]
    public void ASwapIsRefusedWhenTheReplacedPositionStaysOrTheProductIsTheSame()
    {
        var (_, partial) = Rules.Plan(new[] { Boots }, new[] { Line(501, -4m), Swap(501, 7009, 4m, 100m) }, false);
        var (_, same) = Rules.Plan(new[] { Boots }, new[] { Line(501, -10m), Swap(501, 7001, 10m, 100m) }, false);

        Assert.Contains("items[1].replacesPositionId: position 501 goes to 6, not 0; a swap takes the replaced position out whole.", partial);
        Assert.Contains("items[1]: the new line has the product of position 501; correct that position's quantity instead.", same);
    }

    [Fact]
    public void ANewProductKeepsTheUnitAndTheStockKind()
    {
        var line = new Rules.NewLine(501, 7009, null, 10m, 100m);

        Assert.Empty(Rules.CheckNewProduct(line, new Rules.ProductFacts(7009, "BOOTS_44", "par", true, false), Boots));
        Assert.Contains("not found", Assert.Single(Rules.CheckNewProduct(line, null, Boots)));
        var errors = Rules.CheckNewProduct(line, new Rules.ProductFacts(7009, "SERVICE", "usł", false, true), Boots);
        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, e => e.Contains("is in the recycle bin"));
        Assert.Contains(errors, e => e.Contains("a swap keeps the unit"));
        Assert.Contains(errors, e => e.Contains("a swap keeps the kind"));
    }

    // --- the corrected document ---

    [Fact]
    public void AnOpenFzPasses()
    {
        Assert.Empty(Rules.CheckDocument(Rules.Kind.InvoiceCorrection, Fz(booking: 2)));
    }

    [Fact]
    public void AnotherTypeIsRefusedAlone()
    {
        var errors = Rules.CheckDocument(Rules.Kind.InvoiceCorrection, Fz(symbol: "KFZ", canceled: true));

        Assert.Equal(new[] { "originalDocumentId: FZ 2026/11/12 (113535) is KFZ; this endpoint corrects FZ." }, errors);
    }

    [Theory]
    [InlineData((byte)3, "W przygotowaniu")]
    [InlineData((byte)4, "Zatwierdzony")]
    [InlineData((byte)5, "Zaksięgowany")]
    public void ABookedFzIsRefused(byte status, string name)
    {
        var error = Assert.Single(Rules.CheckDocument(Rules.Kind.InvoiceCorrection, Fz(booking: status)));

        Assert.Contains($"accounting status is {name} (DokumentDoKsiegowania.StatusKsiegowy {status})", error);
    }

    [Fact]
    public void ACancelledForeignOrCorrectedFzIsRefused()
    {
        var errors = Rules.CheckDocument(Rules.Kind.InvoiceCorrection,
            Fz(canceled: true, currency: "EUR", corrections: new[] { new Rules.LinkedDocument(9, "KFZ", "KFZ 2026/12/1") }));

        Assert.Equal(3, errors.Count);
        Assert.Contains("originalDocumentId: FZ 2026/11/12 (113535) is cancelled.", errors);
        Assert.Contains(errors, e => e.Contains("is in EUR"));
        Assert.Contains(errors, e => e.Contains("already has a correction (KFZ 2026/12/1 (9))"));
    }

    [Fact]
    public void AnInvoicedPzIsRefusedWithNexosReason()
    {
        var pz = Fz(symbol: "PZ", invoices: new[] { new Rules.LinkedDocument(113535, "FZ", "FZ 2026/11/12") });

        var error = Assert.Single(Rules.CheckDocument(Rules.Kind.ReceiptCorrection, pz));

        Assert.Contains("is linked with a purchase invoice or its correction (FZ 2026/11/12 (113535))", error);
        Assert.Contains("Nie można edytować dokumentu magazynowego powiązanego z dokumentem handlowym", error);
        Assert.Contains(Rules.InvoiceEndpoint, error);
    }

    [Fact]
    public void LinkedDocumentsInOtherBranchesAreNotNamed()
    {
        var pz = Fz(symbol: "PZ", invoices: new[]
        {
            new Rules.LinkedDocument(113535, "FZ", "FZ 2026/11/12"),
            new Rules.LinkedDocument(113536, "FZ", "FZ 2026/11/13", Visible: false),
            new Rules.LinkedDocument(113537, "KFZ", "KFZ 2026/11/1", Visible: false),
        });

        var error = Assert.Single(Rules.CheckDocument(Rules.Kind.ReceiptCorrection, pz));

        Assert.Contains("(FZ 2026/11/12 (113535), 2 in branches this API key cannot access)", error);
        Assert.DoesNotContain("113536", error);
        Assert.DoesNotContain("KFZ 2026/11/1", error);
    }

    [Fact]
    public void AnFzWhoseReceiptHasAKpzIsRefused()
    {
        var error = Assert.Single(Rules.CheckDocument(Rules.Kind.InvoiceCorrection,
            Fz(invoices: new[] { new Rules.LinkedDocument(77, "KPZ", "KPZ MG/2026/11/1") })));

        Assert.Contains("a receipt of FZ 2026/11/12 (113535) has a KPZ (KPZ MG/2026/11/1 (77))", error);
    }

    [Fact]
    public void UnreadableLinksRefuse()
    {
        var pz = Fz(symbol: "PZ") with { Invoices = null };

        Assert.Contains("could not be read", Assert.Single(Rules.CheckDocument(Rules.Kind.ReceiptCorrection, pz)));
    }

    [Fact]
    public void TheExpectedNumberIgnoresSpacesAndCase()
    {
        var request = Invoice(Line(501, -1m));
        request.ExpectedNumber = "fz 2026/11/12";
        Assert.Null(Rules.CheckExpected(request, Fz()));

        request.ExpectedNumber = "FZ 2026/11/13";
        Assert.StartsWith("expectedNumber: FZ 2026/11/12 (113535) has number FZ 2026/11/12, the request expects FZ 2026/11/13",
            Rules.CheckExpected(request, Fz()));
    }

    // --- dates and the period lock ---

    [Fact]
    public void TheCorrectionIsNotDatedBeforeTheCorrectedDocument()
    {
        var request = Invoice(Line(501, -1m));
        request.IssueDate = new DateTime(2026, 11, 19);
        request.WarehouseDate = new DateTime(2026, 11, 20);

        var errors = Rules.CheckDates(Rules.Kind.InvoiceCorrection, request, Fz());

        Assert.Contains("issueDate: 2026-11-19 is before FZ 2026/11/12 (113535)'s date 2026-11-20.", errors);
        Assert.Contains("warehouseDate: 2026-11-20 is before FZ 2026/11/12 (113535)'s warehouse date 2026-11-21.", errors);
    }

    [Fact]
    public void TheWarehouseDayDefaultsToTheReceiptDate()
    {
        Assert.Equal(new DateTime(2026, 12, 3), Rules.WarehouseDay(Invoice(Line(501, -1m))));
        Assert.Equal(new DateTime(2026, 12, 5), Rules.WarehouseDay(Receipt(Line(501, -1m))));
    }

    [Fact]
    public void ACorrectedDocumentInALockedPeriodIsRefused()
    {
        var locked = new PeriodLock.State(new DateTime(2026, 11, 30), null, false, DocumentDatesRules.EntryField, false);

        var error = Assert.Single(Rules.CheckLock("FZ", locked, new DateTime(2026, 11, 20), new DateTime(2026, 11, 21), corrected: true));

        Assert.Equal("FZ: its receipt date 2026-11-21 is in a locked period (Nexo's period lock is 2026-11-30); the bridge does " +
                     "not correct documents of a closed period. Enter the correction in Nexo with the accountant.", error);
    }

    [Fact]
    public void TheLockFollowsTheConfiguredDateOnly()
    {
        var byIssue = new PeriodLock.State(new DateTime(2026, 11, 30), null, false, DocumentDatesRules.IssueField, false);

        Assert.Empty(Rules.CheckLock("KFZ", byIssue, new DateTime(2026, 12, 2), new DateTime(2026, 11, 29), corrected: false));
        Assert.Contains("the issue date 2026-11-30 is in a locked period",
            Assert.Single(Rules.CheckLock("KFZ", byIssue, new DateTime(2026, 11, 30), new DateTime(2026, 12, 2), corrected: false)));
    }

    /// <summary>Receipt lines ask for the accounting lock too; a correction keeps following Subiekt's lock only.</summary>
    [Fact]
    public void TheAccountingLockRefusesOnlyWhereItIsAskedFor()
    {
        var entry = new DateTime(2026, 11, 21);
        List<string> Check(DateTime? subiekt, DateTime? accounting, bool asked) => Rules.CheckLock(
            "PZ", new PeriodLock.State(subiekt, accounting, false, DocumentDatesRules.EntryField, false), entry, entry, corrected: true, accounting: asked);

        Assert.Contains("its receipt date 2026-11-21 is in a locked period (Nexo's accounting lock is 2026-11-30)",
            Assert.Single(Check(null, new DateTime(2026, 11, 30), asked: true)));
        Assert.Contains("accounting lock is 2026-11-30", Assert.Single(Check(new DateTime(2026, 10, 31), new DateTime(2026, 11, 30), asked: true)));
        Assert.Contains("period lock is 2026-11-30", Assert.Single(Check(new DateTime(2026, 11, 30), new DateTime(2026, 10, 31), asked: true)));
        Assert.Empty(Check(new DateTime(2026, 10, 31), new DateTime(2026, 11, 20), asked: true));
        Assert.Empty(Check(null, null, asked: true));
        Assert.Empty(Check(null, new DateTime(2026, 11, 30), asked: false));
    }

    [Fact]
    public void ReceiptLinesAskForTheAccountingLock()
    {
        var day = new DateTime(2026, 11, 21);
        List<string> Check(DateTime? subiekt, DateTime? accounting) => ReceiptLinesWriter.CheckLock(
            "PZ", new PeriodLock.State(subiekt, accounting, false, DocumentDatesRules.EntryField, false), day.AddDays(20), day);

        Assert.Contains("its receipt date 2026-11-21 is in a locked period (Nexo's accounting lock is 2026-11-30)",
            Assert.Single(Check(null, new DateTime(2026, 11, 30))));
        Assert.Contains("period lock is 2026-11-30", Assert.Single(Check(new DateTime(2026, 11, 30), null)));
        Assert.Empty(Check(new DateTime(2026, 11, 20), new DateTime(2026, 11, 20)));
    }

    [Fact]
    public void TheTraceShowsThePaymentTheSaveWouldSettle()
    {
        Assert.Equal("payment: 1 payment(s) [Przelew (2) -123.00 due 2027-01-06], amount to pay -123.00",
            Rules.PaymentTrace(new[] { new Rules.HeldPayment("Przelew", 2, -123m, new DateTime(2027, 1, 6)) }, -123m));
        Assert.Equal("payment: 0 payment(s) [], amount to pay 0.00", Rules.PaymentTrace(Array.Empty<Rules.HeldPayment>(), 0m));
        Assert.Contains("? (no form) 1.50 due (no date)", Rules.PaymentTrace(new[] { new Rules.HeldPayment(null, null, 1.5m, null) }, 1.5m));
    }

    [Fact]
    public void AWarehouseDateOnOrBeforeTheLockIsRefused()
    {
        var locked = new PeriodLock.State(new DateTime(2026, 11, 30), null, false, DocumentDatesRules.EntryField, false);

        Assert.Null(Rules.CheckWarehouseLock(locked, new DateTime(2026, 12, 1)));
        Assert.StartsWith("warehouseDate: 2026-11-30 is on or before Nexo's period lock 2026-11-30",
            Rules.CheckWarehouseLock(locked, new DateTime(2026, 11, 30)));
        Assert.NotNull(Rules.CheckWarehouseLock(locked, new DateTime(2026, 11, 2)));
        Assert.Null(Rules.CheckWarehouseLock(new PeriodLock.State(null, null, false, null, false), new DateTime(2026, 11, 2)));
        Assert.Null(Rules.CheckWarehouseLock(new PeriodLock.State(null, null, true, null, false), new DateTime(2026, 11, 2)));
    }

    [Fact]
    public void AnUnreadableLockRefusesAndAnUnreadableSettingChecksBothDates()
    {
        Assert.Contains("could not be read",
            Assert.Single(Rules.CheckLock("KFZ", new PeriodLock.State(null, null, true, null, false), Today, Today, false)));

        var unknownField = new PeriodLock.State(new DateTime(2026, 11, 30), null, false, null, true);
        Assert.Empty(Rules.CheckLock("KFZ", unknownField, new DateTime(2026, 12, 2), new DateTime(2026, 12, 3), false));
        var error = Assert.Single(Rules.CheckLock("KFZ", unknownField, new DateTime(2026, 11, 28), new DateTime(2026, 12, 3), false));
        Assert.Contains("the issue date 2026-11-28 is in a locked period", error);
        Assert.Contains("could not be read, so both dates are checked", error);
        Assert.Empty(Rules.CheckLock("KFZ", new PeriodLock.State(null, null, false, null, true), Today, Today, false));
    }

    // --- read-back ---

    private static Rules.HeldLine Held(Rules.OriginalLine line, decimal after, decimal? price = null) =>
        new(line.Id, line.ProductId, line.ProductSymbol, line.Quantity, after, line.PriceNet, price ?? line.PriceNet, line.Unit, line.VatRate, line.Warehouse);

    [Fact]
    public void TheReadBackAcceptsWhatWasPlanned()
    {
        var (plan, _) = Rules.Plan(new[] { Boots, Gloves }, new[] { Line(501, -2m), Line(502, null, 24m) }, false);

        Assert.Empty(Rules.LineErrors(plan, new[] { Held(Boots, 8m), Held(Gloves, 4m, 24m) }, new[] { Boots, Gloves }));
    }

    [Fact]
    public void TheReadBackRefusesWhatNexoDidNotKeep()
    {
        var (plan, _) = Rules.Plan(new[] { Boots, Gloves, Discounted }, new[] { Line(501, -2m), Line(502, null, 24m) }, false);

        var errors = Rules.LineErrors(plan, new[] { Held(Boots, 9m), Held(Discounted, 1m) }, new[] { Boots, Gloves, Discounted });

        Assert.Contains("position 501: Nexo holds quantity 9, the request 8.", errors);
        Assert.Contains("position 502: Nexo holds no correction line for it.", errors);
        Assert.Contains(errors, e => e.StartsWith("position 503: not in the request, but Nexo changed it (2 → 1", StringComparison.Ordinal));
    }

    [Fact]
    public void TheReadBackChecksANewLineAgainstTheReplacedPosition()
    {
        var (plan, _) = Rules.Plan(new[] { Boots }, new[] { Line(501, -10m), Swap(501, 7009, 10m, 100m) }, false);
        var added = new Rules.HeldLine(null, 7009, "BOOTS_44", 0m, 10m, 0m, 100m, "par", "8", "MG");
        var extra = new Rules.HeldLine(null, 7050, "SOCKS", 0m, 1m, 0m, 5m, "par", "23", "MG");

        var errors = Rules.LineErrors(plan, new[] { Held(Boots, 0m), added, extra }, new[] { Boots });

        Assert.Equal(2, errors.Count);
        Assert.Contains("new line for position 501: Nexo gave it VAT rate 8, the replaced position has 23; the bridge does not set it.", errors);
        Assert.Contains("Nexo added a line the request did not ask for (product SOCKS, quantity 1).", errors);
    }

    [Fact]
    public void TheReadBackRefusesAMissingNewLine()
    {
        var (plan, _) = Rules.Plan(new[] { Boots }, new[] { Line(501, -10m), Swap(501, 7009, 10m, 100m) }, false);

        Assert.Equal(new[] { "new line for position 501: Nexo holds no line of product 7009." },
            Rules.LineErrors(plan, new[] { Held(Boots, 0m) }, new[] { Boots }));
    }

    // --- stock, amounts, duplicates, warnings ---

    [Fact]
    public void GoodsTakenOutMustBeFreeOnTheDayAndAfter()
    {
        var day = new DateTime(2026, 12, 3);
        Assert.Empty(Rules.CheckStock(new[] { new Rules.StockNeed(7001, "BOOTS_43", "MG", 2m, 5m, 2m) }, day));

        var error = Assert.Single(Rules.CheckStock(new[] { new Rules.StockNeed(7001, "BOOTS_43", "MG", 2m, 5m, 1m) }, day));
        Assert.Contains("takes 2 of BOOTS_43 out of MG on 2026-12-03, but only 1 is free (on the day 5, any day 1)", error);
    }

    [Fact]
    public void GoodsTakenOutMustBeLeftOfTheirOwnDelivery()
    {
        var day = new DateTime(2026, 12, 3);
        var enough = new Rules.DeliveryStock(88, 5m, 4m, 6m, 4m);
        var issued = new Rules.DeliveryStock(88, 5m, 1m, 6m, 1m);
        var unread = new Rules.DeliveryStock(88, null, null, null, null);
        Rules.DeliveryNeed Need(params Rules.DeliveryStock[] deliveries) => new(501, "BOOTS_43", "MG", 2m, deliveries);

        Assert.Empty(Rules.CheckDeliveries(new[] { Need(enough) }, day));
        Assert.Contains("takes 2 out of delivery 88 in MG on 2026-12-03, but only 1 of it is left to take (free on the day 5, any day 1, left on the day 6, left 1)",
            Assert.Single(Rules.CheckDeliveries(new[] { Need(issued) }, day)));
        Assert.Contains("was not found", Assert.Single(Rules.CheckDeliveries(new[] { Need() }, day)));
        Assert.Contains("came in 2 deliveries (88, 89)", Assert.Single(Rules.CheckDeliveries(new[] { Need(enough, enough with { DeliveryId = 89 }) }, day)));
        Assert.Contains("could not be read in full", Assert.Single(Rules.CheckDeliveries(new[] { Need(unread) }, day)));
        Assert.Equal(1m, (enough with { Left = 1m }).Lowest);
    }

    [Fact]
    public void ADeliveryThatCouldNotBeReadRefusesInsteadOfBeingDropped()
    {
        // Reading a linked line's Przyjecie threw: the delivery it names is unknown, so one delivery found is not proof
        // that the goods came from it alone.
        var day = new DateTime(2026, 12, 3);
        var enough = new Rules.DeliveryStock(88, 5m, 4m, 6m, 4m);

        Assert.Empty(Rules.CheckDeliveries(new[] { new Rules.DeliveryNeed(501, "BOOTS_43", "MG", 2m, new[] { enough }, 0) }, day));
        Assert.Equal(new[]
        {
            "stock: position 501 (BOOTS_43): the delivery of 1 line linked with it (PozycjaDokumentu.Przyjecie) could not be read, so " +
            "the bridge cannot tell which delivery the 2 taken out leave; nothing was saved. Correct it in Nexo.",
        }, Rules.CheckDeliveries(new[] { new Rules.DeliveryNeed(501, "BOOTS_43", "MG", 2m, new[] { enough }, 1) }, day));
        Assert.Single(Rules.CheckDeliveries(new[] { new Rules.DeliveryNeed(501, "BOOTS_43", "MG", 2m, Array.Empty<Rules.DeliveryStock>(), 2) }, day));
    }

    [Fact]
    public void LinesSharingADeliveryMustFitTogether()
    {
        var day = new DateTime(2026, 12, 3);
        Rules.DeliveryNeed Need(int position, decimal taken, int delivery = 88) =>
            new(position, "BOOTS_43", "MG", taken, new[] { new Rules.DeliveryStock(delivery, 5m, 4m, 6m, 4m) });

        Assert.Empty(Rules.CheckDeliveries(new[] { Need(501, 2m), Need(502, 2m) }, day));
        Assert.Empty(Rules.CheckDeliveries(new[] { Need(501, 3m), Need(502, 3m, 89) }, day));
        var error = Assert.Single(Rules.CheckDeliveries(new[] { Need(501, 3m), Need(502, 2m) }, day));
        Assert.StartsWith("stock: positions 501, 502 together take 5 out of delivery 88 on ", error);
        Assert.Contains("only 4 of it is left to take", error);
    }

    [Fact]
    public void EveryDeliveryFigureMustBeRead()
    {
        var day = new DateTime(2026, 12, 3);
        var enough = new Rules.DeliveryStock(88, 5m, 4m, 6m, 4m);
        Rules.DeliveryNeed Need(Rules.DeliveryStock delivery) => new(501, "BOOTS_43", "MG", 2m, new[] { delivery });

        foreach (var partial in new[]
                 {
                     enough with { FreeOnDay = null },
                     enough with { FreeAnyDay = null },
                     enough with { LeftOnDay = null },
                     enough with { Left = null },
                 })
        {
            Assert.Null(partial.Lowest);
            var error = Assert.Single(Rules.CheckDeliveries(new[] { Need(partial) }, day));
            Assert.Contains("what is left of delivery 88 could not be read in full", error);
            Assert.Contains("not read", error);
            Assert.EndsWith("nothing was saved.", error);
        }
    }

    [Fact]
    public void AnFzLinesDeliveryIsFoundBothWays()
    {
        Rules.RealizationLink Pz(int? delivery) => new(true, delivery);
        Rules.RealizationLink Other(int? delivery) => new(false, delivery);
        var none = Array.Empty<Rules.RealizationLink>();

        // A PZ line: its own delivery.
        Assert.Equal(new[] { 88 }, Rules.DeliveryIds(88, none, none));
        // An FZ line made from a PZ line (FZ from PZ).
        Assert.Equal(new[] { 88 }, Rules.DeliveryIds(null, new[] { Pz(88) }, none));
        // An FZ entered first, its PZ issued from it: the PZ line realizes the FZ line.
        Assert.Equal(new[] { 88 }, Rules.DeliveryIds(null, none, new[] { Pz(88) }));
        // Lines of other documents realizing the FZ line (e.g. its KFZ) do not count.
        Assert.Empty(Rules.DeliveryIds(null, none, new[] { Other(91) }));
        // Repeats count once; two PZ lines give two deliveries (refused by CheckDeliveries).
        Assert.Equal(new[] { 88 }, Rules.DeliveryIds(null, new[] { Pz(88) }, new[] { Pz(88) }));
        Assert.Equal(new[] { 88, 89 }, Rules.DeliveryIds(null, new[] { Pz(88) }, new[] { Pz(89), Pz(null) }));
    }

    [Fact]
    public void TheVatTableMustAgreeWithTheLinesToTheRounding()
    {
        Assert.Null(Rules.CheckDocumentChange("gross", -246.00m, -246.05m, 1, 1));
        Assert.Null(Rules.CheckDocumentChange("gross", -246.00m, -245.95m, 4, 1));
        Assert.StartsWith("Nexo's VAT table puts the gross change at -246.06, its lines at -246.00: more than 0.05 apart (4 changed line(s), 1 VAT rate(s))",
            Rules.CheckDocumentChange("gross", -246.00m, -246.06m, 4, 1));

        // A grosz per changed line and per VAT rate above five.
        Assert.Null(Rules.CheckDocumentChange("gross", -246.00m, -246.13m, 12, 1));
        Assert.StartsWith("Nexo's VAT table puts the gross change at -246.14, its lines at -246.00: more than 0.13 apart (12 changed line(s), 1 VAT rate(s))",
            Rules.CheckDocumentChange("gross", -246.00m, -246.14m, 12, 1));
    }

    [Fact]
    public void EachVatRateMayRoundByAGroszToo()
    {
        // The VAT table rounds once per rate: 5 lines in 2 rates may be 7 grosze off, not 5.
        Assert.Null(Rules.CheckDocumentChange("net", -100.00m, -100.07m, 5, 2));
        Assert.StartsWith("Nexo's VAT table puts the net change at -100.08, its lines at -100.00: more than 0.07 apart (5 changed line(s), 2 VAT rate(s))",
            Rules.CheckDocumentChange("net", -100.00m, -100.08m, 5, 2));
        // The floor stays 0.05 (MaxRounding) for a small correction.
        Assert.Null(Rules.CheckDocumentChange("net", -100.00m, -100.05m, 1, 1));
        Assert.NotNull(Rules.CheckDocumentChange("net", -100.00m, -100.06m, 1, 1));
    }

    [Fact]
    public void TheToleranceIsGroszRoundingOnly()
    {
        var request = Invoice(Line(501, -2m));
        request.Tolerance = Rules.MaxTolerance;
        Assert.Empty(Rules.CheckRequest(request, Rules.Kind.InvoiceCorrection, Today));

        request.Tolerance = 0.06m;
        Assert.Equal("tolerance: between 0.00 and 0.05.", Assert.Single(Rules.CheckRequest(request, Rules.Kind.InvoiceCorrection, Today)));
    }

    [Fact]
    public void TheChangeMustMatchWithinTheTolerance()
    {
        var (none, noRefusal) = Rules.CheckChange("expectedGrossChange", "gross", null, null, -246m);
        Assert.Null(none);
        Assert.Null(noRefusal);
        var (withinTolerance, accepted) = Rules.CheckChange("expectedGrossChange", "gross", -246.00m, 0.01m, -245.99m);
        Assert.Equal(0.01m, withinTolerance);
        Assert.Null(accepted);

        var (difference, refusal) = Rules.CheckChange("expectedGrossChange", "gross", -246.00m, null, -245.99m);
        Assert.Equal(0.01m, difference);
        Assert.StartsWith("expectedGrossChange: Nexo's correction comes to -245.99 gross, expected -246.00", refusal);
    }

    [Fact]
    public void ADuplicateSupplierCorrectionIsNamedOnlyWhenVisible()
    {
        var visible = new Rules.SupplierCorrection(9, "KFZ 2026/12/1", "kor/12/2026", false, true);
        var hidden = new Rules.SupplierCorrection(10, "KFZ 2026/12/2", "KOR / 12 / 2026", false, false);
        var cancelled = new Rules.SupplierCorrection(11, "KFZ 2026/12/3", "KOR/12/2026", true, true);

        Assert.Null(Rules.DuplicateCorrection(new[] { cancelled }, "KOR/12/2026"));
        Assert.Contains("already in Nexo as KFZ 2026/12/1 (9)", Rules.DuplicateCorrection(new[] { visible, hidden }, "KOR/12/2026"));
        var refusal = Rules.DuplicateCorrection(new[] { hidden }, "KOR/12/2026");
        Assert.Contains("exists in a branch this API key cannot access", refusal);
        Assert.DoesNotContain("KFZ 2026/12/2", refusal);
    }

    [Fact]
    public void AKsefInvoiceWarnsOfADuplicateImport()
    {
        var warnings = Rules.Warnings(Rules.Kind.InvoiceCorrection, Fz(ksef: "1234567890-20261120-ABC"), -246m, -246m, "foreign supplier");

        var warning = Assert.Single(warnings);
        Assert.Contains("came from KSeF (1234567890-20261120-ABC)", warning);
        Assert.Contains("is not in KSeF (foreign supplier)", warning);
    }

    [Fact]
    public void TheWriterNeverReservesANumber()
    {
        // The number before the save is predicted (PodajPrzewidywanyNumer); nothing may reserve one (comments aside).
        var path = System.IO.Path.Combine(SourceRoot(), "Helpers", "PurchaseCorrectionWriter.cs");
        var code = string.Join("\n", File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        foreach (var forbidden in new[] { "Zarezerwuj", "ZatwierdzRezerwacje", "ZwolnijNumer", "SaveChanges", "PodajPodgladNumeru", "dynamic" })
        {
            Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"PurchaseCorrectionWriter.cs mentions {forbidden}");
        }

        Assert.Contains("PodajPrzewidywanyNumer", code);
    }

    private static string SourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(current.FullName, "src", "NexoSferaApi.csproj")))
            {
                return System.IO.Path.Combine(current.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
