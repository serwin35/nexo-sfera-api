using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.KsefInboxLinkRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// A received e-invoice is linked by hand to the FZ or KFZ that already holds it only when both are what they claim:
/// the same seller NIP, invoice number, gross (to 0.01) and currency, nothing else linked on either side, a status Nexo
/// links, and a correction only to a correction. The case: e-invoice R782586 from Strauss Polska (buffer id 101054,
/// NIP 5252792026) and FZ 2026/12/73 (id 122540) made from PZ MG/2026/11/115.
/// </summary>
public sealed class KsefInboxLinkRulesTests
{
    private const int EInvoiceId = 101054;
    private const int DocumentId = 122540;
    private const string KsefNumber = "5252792026-20261215-0100A0B1C2D3-4F";

    private static Rules.EInvoiceFacts EInvoice(
        byte kind = Rules.Received,
        byte status = Rules.ToProcessInSubiekt,
        int? linkedDocumentId = null,
        IReadOnlyList<int>? manuallyLinked = null,
        byte? service = Rules.ProductionService,
        bool? isCorrection = false,
        byte? invoiceKind = 0,
        string? number = "R782586",
        string? ksefNumber = KsefNumber,
        string? sellerNip = "5252792026",
        decimal? gross = 5867.47m,
        string? currency = "PLN",
        string? branch = "DMs",
        bool hasXml = true) =>
        new(EInvoiceId, kind, status, linkedDocumentId, manuallyLinked ?? Array.Empty<int>(), service, isCorrection, invoiceKind,
            number, ksefNumber, sellerNip, gross, currency, branch, hasXml);

    private static Rules.DocumentFacts Document(
        string? symbol = "FZ",
        string? number = "FZ 2026/12/73",
        bool isInvoice = true,
        bool isCorrection = false,
        bool canceled = false,
        string? supplierNip = "PL 525-279-20-26",
        string? externalNumber = "R782586",
        decimal? gross = 5867.47m,
        string? currency = "PLN",
        int? manualEInvoiceId = null,
        IReadOnlyList<int>? madeWith = null,
        bool association = false,
        int? associatedEInvoiceId = null,
        string? typedKsefNumber = null,
        byte? booking = null,
        byte? sent = null) =>
        new(DocumentId, symbol, number, "DMs", isInvoice, isCorrection, canceled, supplierNip, externalNumber, gross, currency,
            manualEInvoiceId, madeWith ?? Array.Empty<int>(), association, associatedEInvoiceId, typedKsefNumber, booking, sent);

    private static Rules.DocumentFacts Correction(decimal? grossChange = -120.00m) =>
        Document(symbol: "KFZ", number: "KFZ 2026/12/5", isInvoice: false, isCorrection: true, externalNumber: "KOR/R782586",
            gross: grossChange);

    private static Rules.EInvoiceFacts CorrectionEInvoice(decimal? gross = -120.00m) =>
        EInvoice(isCorrection: true, invoiceKind: 1, number: "KOR/R782586", gross: gross);

    private static KsefInboxLinkRequest Request(
        int? documentId = DocumentId,
        string? expectedDocumentNumber = "FZ 2026/12/73",
        string? expectedKsefNumber = KsefNumber,
        bool? apply = true,
        bool validateOnly = false) =>
        new()
        {
            DocumentId = documentId,
            ExpectedDocumentNumber = expectedDocumentNumber,
            ExpectedKsefNumber = expectedKsefNumber,
            Apply = apply,
            ValidateOnly = validateOnly,
        };

    // ---- The request ----

    [Fact]
    public void AnApplyWithWhatItExpectsPasses()
    {
        Assert.Empty(Rules.CheckRequest(Request()));
    }

    [Fact]
    public void ADryRunNeedsOnlyTheDocument()
    {
        Assert.Empty(Rules.CheckRequest(Request(expectedDocumentNumber: null, expectedKsefNumber: null, apply: null)));
        Assert.Empty(Rules.CheckRequest(Request(expectedDocumentNumber: null, expectedKsefNumber: null, apply: false, validateOnly: true)));
    }

    [Fact]
    public void AnApplyWithoutWhatItExpectsIsRefused()
    {
        var errors = Rules.CheckRequest(Request(expectedDocumentNumber: null, expectedKsefNumber: null));

        Assert.Contains(errors, e => e.StartsWith("expectedDocumentNumber: required with apply", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("expectedKsefNumber: required with apply", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryRequestProblemIsListedAtOnce()
    {
        var request = Request(documentId: null, expectedDocumentNumber: " ", expectedKsefNumber: new string('5', 65), validateOnly: true);
        request.UnknownFields = new Dictionary<string, JsonElement> { ["force"] = JsonDocument.Parse("true").RootElement };

        var errors = Rules.CheckRequest(request);

        Assert.Equal(5, errors.Count);
        Assert.Contains(errors, e => e.StartsWith("force: not applied by this endpoint (fields: documentId, expectedDocumentNumber", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("documentId: required", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("apply and validateOnly: choose one", StringComparison.Ordinal));
        Assert.Contains("expectedDocumentNumber: must not be blank.", errors);
        Assert.Contains("expectedKsefNumber: at most 64 characters.", errors);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ADocumentIdMustBePositive(int documentId)
    {
        Assert.Contains("documentId: must be a positive document id.", Rules.CheckRequest(Request(documentId: documentId)));
    }

    [Theory]
    [InlineData(null, false, Rules.Mode.DryRun)]
    [InlineData(false, false, Rules.Mode.DryRun)]
    [InlineData(false, true, Rules.Mode.ValidateOnly)]
    [InlineData(null, true, Rules.Mode.ValidateOnly)]
    [InlineData(true, false, Rules.Mode.Apply)]
    public void OnlyApplySaves(bool? apply, bool validateOnly, Rules.Mode expected)
    {
        Assert.Equal(expected, Rules.ModeOf(Request(apply: apply, validateOnly: validateOnly)));
    }

    // ---- 409: what the caller expects ----

    [Fact]
    public void TheExpectedNumbersMatchIgnoringCaseSpacesAndDashForms()
    {
        var request = Request(expectedDocumentNumber: "fz 2026/12/73 ", expectedKsefNumber: " 5252792026\u201320261215\u20130100a0b1c2d3\u20134f");

        Assert.Empty(Rules.Conflicts(request, EInvoice(), Document()));
    }

    [Fact]
    public void AnotherDocumentNumberOrKsefNumberIsAConflict()
    {
        var conflicts = Rules.Conflicts(Request(expectedDocumentNumber: "FZ 2026/12/74", expectedKsefNumber: "5252792026-20261215-0100A0B1C2D3-40"),
            EInvoice(), Document());

        Assert.Equal(2, conflicts.Count);
        Assert.Equal("expectedDocumentNumber: the document is FZ 2026/12/73, not FZ 2026/12/74.", conflicts[0]);
        Assert.StartsWith("expectedKsefNumber: e-invoice 101054 has KSeF number " + KsefNumber, conflicts[1]);
    }

    [Fact]
    public void ADryRunWithoutExpectationsHasNoConflict()
    {
        Assert.Empty(Rules.Conflicts(Request(expectedDocumentNumber: null, expectedKsefNumber: null, apply: null), EInvoice(), Document()));
    }

    // ---- Already linked ----

    [Fact]
    public void TheDocumentNamingTheEInvoiceByHandIsAlreadyLinked()
    {
        Assert.True(Rules.IsAlreadyLinked(EInvoice(status: Rules.ProcessedManually, manuallyLinked: new[] { DocumentId }),
            Document(manualEInvoiceId: EInvoiceId)));
    }

    [Fact]
    public void TheDocumentMadeFromTheEInvoiceIsAlreadyLinked()
    {
        Assert.True(Rules.IsAlreadyLinked(EInvoice(status: Rules.Processed, linkedDocumentId: DocumentId), Document(madeWith: new[] { EInvoiceId })));
    }

    [Fact]
    public void AnUnlinkedPairIsNotAlreadyLinked()
    {
        Assert.False(Rules.IsAlreadyLinked(EInvoice(), Document()));
    }

    // ---- Refusals ----

    [Fact]
    public void TheStraussInvoiceAndItsFzPassEveryCheck()
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(), Document()));
        Assert.Empty(Rules.Warnings(EInvoice(), Document()));
    }

    [Fact]
    public void ACorrectionEInvoiceAndItsKfzPass()
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, CorrectionEInvoice(), Correction()));
    }

    [Fact]
    public void AnEInvoiceOutsideTheBufferIsOneMessageAndTheDocumentIsStillChecked()
    {
        var errors = Rules.Refusals(EInvoiceId, null, Document(canceled: true));

        Assert.Equal(new[]
        {
            "e-invoice 101054: not in the KSeF buffer, or not in a branch this API key was granted.",
            "FZ FZ 2026/12/73 (id 122540): cancelled.",
        }, errors);
    }

    [Theory]
    [InlineData(Rules.ToProcessInAccounting, "to be processed in accounting")]
    [InlineData(Rules.Undefined, "its status is Undefined")]
    [InlineData(Rules.Rejected, "its status is Rejected")]
    public void AStatusNexoDoesNotLinkIsRefused(byte status, string expected)
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(status: status), Document()));

        Assert.Contains(expected, error);
    }

    [Theory]
    [InlineData(Rules.ToProcessInSubiekt)]
    [InlineData(Rules.ProcessedManually)]
    [InlineData(Rules.Processed)]
    public void AStatusNexoLinksPasses(byte status)
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(status: status), Document()));
    }

    [Fact]
    public void AnEInvoiceProcessedIntoAnotherDocumentIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(status: Rules.Processed, linkedDocumentId: 99), Document()));

        Assert.Contains("already processed into document 99", error);
    }

    [Fact]
    public void AnEInvoiceLinkedToAnotherDocumentIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(linkedDocumentId: 99), Document()));

        Assert.Contains("already linked to document 99 (DokumentPowiazanyId)", error);
    }

    [Fact]
    public void AnEInvoiceLinkedByHandElsewhereIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(status: Rules.ProcessedManually, manuallyLinked: new[] { 77, 55 }), Document()));

        Assert.Contains("already linked by hand to document 55, 77", error);
    }

    [Fact]
    public void AnEInvoiceThisCompanyIssuedIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(kind: 0), Document()));

        Assert.Contains("not received from KSeF", error);
    }

    [Fact]
    public void AnEInvoiceWithoutXmlIsRefused()
    {
        Assert.Contains("e-invoice 101054: holds no XML, so Nexo cannot read it.", Rules.Refusals(EInvoiceId, EInvoice(hasXml: false), Document()));
    }

    [Theory]
    [InlineData((byte)0, "Test")]
    [InlineData((byte)1, "Demo")]
    [InlineData((byte)3, "DemoNexo")]
    public void AnEInvoiceFromOutsideProductionKsefIsRefused(byte service, string name)
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(service: service), Document()));

        Assert.Contains($"comes from the KSeF {name} environment, not production", error);
    }

    [Fact]
    public void AnEInvoiceWithoutAServiceIsNotRefusedForIt()
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(service: null), Document()));
    }

    [Fact]
    public void ACorrectionToAnFzIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(isCorrection: true, invoiceKind: 1), Document()));

        Assert.Contains("a correction (KOR) is linked to a KFZ, not to an FZ", error);
    }

    [Fact]
    public void AnInvoiceToAKfzIsRefused()
    {
        var errors = Rules.Refusals(EInvoiceId, EInvoice(number: "KOR/R782586", gross: -120.00m), Correction());

        var error = Assert.Single(errors);
        Assert.Contains("not a correction (VAT); it is linked to an FZ, not to a KFZ", error);
    }

    [Fact]
    public void AnUnknownKindIsRefused()
    {
        Assert.Contains(Rules.Refusals(EInvoiceId, EInvoice(isCorrection: null, invoiceKind: null), Document()),
            e => e.Contains("its kind (RodzajFaktury) cannot be read", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("PZ")]
    [InlineData("FS")]
    public void ADocumentThatIsNotAnFzOrKfzIsRefused(string symbol)
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(symbol: symbol, isInvoice: false)));

        Assert.Contains("not a purchase invoice (FZ) or its correction (KFZ)", error);
    }

    [Fact]
    public void ACancelledDocumentIsRefused()
    {
        Assert.Equal(new[] { "FZ FZ 2026/12/73 (id 122540): cancelled." }, Rules.Refusals(EInvoiceId, EInvoice(), Document(canceled: true)));
    }

    [Fact]
    public void ADocumentWithAnotherEInvoiceIsRefused()
    {
        var byHand = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(manualEInvoiceId: 101000)));
        var madeWith = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(madeWith: new[] { 101000 })));
        var associated = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(association: true, associatedEInvoiceId: 101000)));
        var deleted = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(association: true)));

        Assert.Contains("already linked by hand to e-invoice 101000", byHand);
        Assert.Contains("made from e-invoice 101000", madeWith);
        Assert.Contains("associated with e-invoice 101000", associated);
        Assert.Contains("associated with a deleted e-invoice", deleted);
    }

    [Fact]
    public void ATypedKsefNumberMustBeTheEInvoices()
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(), Document(typedKsefNumber: KsefNumber.ToLowerInvariant())));

        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(typedKsefNumber: "5252792026-20261201-0100A0B1C2D3-11")));
        Assert.Contains("typed by hand", error);
    }

    [Theory]
    [InlineData("5252792026")]
    [InlineData("PL5252792026")]
    [InlineData("525-279-20-26")]
    [InlineData(" pl 525 279 20 26 ")]
    public void TheNipMatchesWhateverItsForm(string supplierNip)
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(), Document(supplierNip: supplierNip)));
    }

    [Fact]
    public void AnotherNipIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(supplierNip: "1132853869")));

        Assert.Contains("the seller's NIP is 5252792026, the supplier's on FZ FZ 2026/12/73 (id 122540) is 1132853869", error);
    }

    [Fact]
    public void AMissingNipIsRefusedOnEitherSide()
    {
        Assert.Contains("e-invoice 101054: has no seller NIP (NIPSprzedawcy).", Rules.Refusals(EInvoiceId, EInvoice(sellerNip: " "), Document()));
        Assert.Contains("FZ FZ 2026/12/73 (id 122540): its supplier has no NIP.", Rules.Refusals(EInvoiceId, EInvoice(), Document(supplierNip: null)));
    }

    [Theory]
    [InlineData("r782586")]
    [InlineData(" R 782 586 ")]
    public void TheInvoiceNumberMatchesIgnoringCaseAndSpaces(string externalNumber)
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(), Document(externalNumber: externalNumber)));
    }

    [Fact]
    public void AnotherInvoiceNumberIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(externalNumber: "R782587")));

        Assert.Contains("its number is R782586", error);
        Assert.Contains("supplier invoice number R782587", error);
    }

    [Fact]
    public void AMissingInvoiceNumberIsRefused()
    {
        Assert.Contains("FZ FZ 2026/12/73 (id 122540): has no supplier invoice number (NumerZewnetrzny).",
            Rules.Refusals(EInvoiceId, EInvoice(), Document(externalNumber: null)));
    }

    [Theory]
    [InlineData("5867.46")]
    [InlineData("5867.48")]
    public void AGrossWithinAGroszMatchesWithAWarning(string gross)
    {
        var document = Document(gross: decimal.Parse(gross, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(), document));
        Assert.Contains(Rules.Warnings(EInvoice(), document), w => w.StartsWith("The gross differs by 0.01", StringComparison.Ordinal));
    }

    [Fact]
    public void AGrossMoreThanAGroszApartIsRefused()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(), Document(gross: 5867.45m)));

        Assert.Contains("its gross is 5867.47", error);
        Assert.Contains("difference 0.02, more than 0.01", error);
    }

    [Fact]
    public void AKfzIsComparedByItsGrossChange()
    {
        var error = Assert.Single(Rules.Refusals(EInvoiceId, CorrectionEInvoice(-120.00m), Correction(-100.00m)));
        Assert.Contains("changes the gross by -100.00", error);

        Assert.Contains("KFZ KFZ 2026/12/5 (id 122540): its gross change cannot be read (no VAT table).",
            Rules.Refusals(EInvoiceId, CorrectionEInvoice(), Correction(null)));
    }

    [Fact]
    public void AnUnreadableGrossIsRefused()
    {
        Assert.Contains("e-invoice 101054: its gross total cannot be read.", Rules.Refusals(EInvoiceId, EInvoice(gross: null), Document()));
    }

    [Fact]
    public void AnotherCurrencyIsRefused()
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(currency: " pln"), Document()));

        var error = Assert.Single(Rules.Refusals(EInvoiceId, EInvoice(currency: "EUR"), Document()));
        Assert.Contains("in EUR", error);
        Assert.Contains("in PLN", error);
    }

    [Fact]
    public void AnUnreadableCurrencyIsRefused()
    {
        Assert.Contains("e-invoice 101054: its currency cannot be read.", Rules.Refusals(EInvoiceId, EInvoice(currency: null), Document()));
        Assert.Contains("FZ FZ 2026/12/73 (id 122540): its currency cannot be read.", Rules.Refusals(EInvoiceId, EInvoice(), Document(currency: "")));
    }

    [Fact]
    public void EveryReasonIsGivenAtOnce()
    {
        var errors = Rules.Refusals(EInvoiceId,
            EInvoice(status: Rules.Rejected, service: 0, isCorrection: true, invoiceKind: 1, sellerNip: "1132853869", number: "X/1",
                gross: 1m, currency: "EUR"),
            Document(canceled: true, manualEInvoiceId: 101000));

        Assert.Equal(9, errors.Count);
    }

    // ---- Warnings ----

    [Fact]
    public void ABookedOrSentDocumentIsAWarningNotARefusal()
    {
        Assert.Empty(Rules.Refusals(EInvoiceId, EInvoice(), Document(booking: 4)));
        Assert.Contains(Rules.Warnings(EInvoice(), Document(booking: 4)), w => w.Contains("is booked or being booked", StringComparison.Ordinal));
        Assert.Contains(Rules.Warnings(EInvoice(), Document(booking: 1, sent: 2)), w => w.Contains("sent to the accounting office", StringComparison.Ordinal));
    }

    // ---- The read-back ----

    private static Rules.ReadBack Kept(byte? status = Rules.ProcessedManually, int? manual = EInvoiceId, string? number = "FZ 2026/12/73",
        decimal? gross = 5867.47m, byte? invoiceForm = Rules.KsefInvoiceForm) => new(status, manual, number, gross, invoiceForm);

    [Fact]
    public void TheLinkAsNexoPlansItIsKept()
    {
        Assert.Empty(Rules.NotKept(EInvoice(), Document(), Kept()));
    }

    [Fact]
    public void OnlyToProcessInSubiektBecomesProcessedManually()
    {
        Assert.Equal(Rules.ProcessedManually, Rules.ExpectedStatusAfter(Rules.ToProcessInSubiekt));
        Assert.Equal(Rules.Processed, Rules.ExpectedStatusAfter(Rules.Processed));
        Assert.Equal(Rules.ProcessedManually, Rules.ExpectedStatusAfter(Rules.ProcessedManually));
        Assert.Empty(Rules.NotKept(EInvoice(status: Rules.Processed), Document(), Kept(status: Rules.Processed)));
    }

    [Fact]
    public void EverythingNotAsPlannedIsReported()
    {
        var errors = Rules.NotKept(EInvoice(), Document(), Kept(status: Rules.ToProcessInSubiekt, manual: null, number: "FZ 2026/12/74",
            gross: 5867.00m, invoiceForm: 0));

        Assert.Equal(5, errors.Count);
        Assert.Contains("names e-invoice (none) by hand", errors[0]);
        Assert.Equal("e-invoice 101054 has StatusPrzetworzenia ToProcessInSubiekt, not ProcessedManually.", errors[1]);
    }

    // ---- Normalisation ----

    [Theory]
    [InlineData("5252792026-20261215-0100A0B1C2D3-4F", "5252792026-20261215-0100A0B1C2D3-4F")]
    [InlineData(" 5252792026\u201320261215\u20140100a0b1c2d3\u22124f ", "5252792026-20261215-0100A0B1C2D3-4F")]
    [InlineData(null, "")]
    public void KsefNumbersCompareByOneKey(string? number, string expected)
    {
        Assert.Equal(expected, Rules.NormalizeKsefNumber(number));
    }

    // ---- The kill switch (Ksef:InboxLinkEnabled) ----

    [Fact]
    public void TheEndpointIsBehindTheFlagAndStatesSaved()
    {
        var method = typeof(NexoSferaApi.Controllers.KsefController).GetMethod(nameof(NexoSferaApi.Controllers.KsefController.LinkFromInbox))!;

        var flag = Assert.Single(method.GetCustomAttributes(typeof(NexoSferaApi.Filters.ConfigurationFlagAttribute), true)
            .Cast<NexoSferaApi.Filters.ConfigurationFlagAttribute>());
        Assert.Equal("Ksef:InboxLinkEnabled", flag.ConfigurationKey);
        Assert.Equal(Rules.EnabledKey, flag.ConfigurationKey);
        Assert.Single(method.GetCustomAttributes(typeof(NexoSferaApi.Filters.StatesSavedAttribute), true));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    [InlineData("True", true)]
    public void TheFlagIsOffUnlessSetTrue(string? value, bool enabled)
    {
        var settings = new Dictionary<string, string?>();
        if (value != null) settings[Rules.EnabledKey] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        Assert.Equal(enabled, Rules.Enabled(configuration));
    }

    [Fact]
    public void TheTemplateShipsTheFlagOff()
    {
        var template = Path.Combine(SourceRoot(), "appsettings.template.json");
        using var json = JsonDocument.Parse(File.ReadAllText(template));

        Assert.False(json.RootElement.GetProperty("Ksef").GetProperty("InboxLinkEnabled").GetBoolean());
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
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj")))
            {
                return Path.Combine(current.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
