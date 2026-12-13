using System.Text.Json;
using System.Text.RegularExpressions;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Party = NexoSferaApi.Helpers.DocumentPartyRules;
using Rules = NexoSferaApi.Helpers.DocumentRemovalRules;
using Writer = NexoSferaApi.Helpers.DocumentRemovalWriter;

namespace NexoSferaApi.Tests;

/// <summary>
/// A saved document is cancelled or deleted only when nothing outside it depends on it (KSeF, an e-invoice, a settlement,
/// a payment, booking, the period lock, JPK_V7, corrections, linked documents, stock taken from its deliveries), and
/// only on its own: no cascade. The cases: PZ 12/12/2026 (id 130001, gross 1230.00) in branch DMs, its FZ, an FS and a WZ.
/// </summary>
public sealed class DocumentRemovalRulesTests
{
    // Document types (TypDokumentu flags) as these tests use them; the rules only intersect them with TypyDokumentow.
    private const int FsType = 1;
    private const int PzType = 2;
    private const int WzType = 4;
    private const int FzType = 8;

    private static readonly string[] NoBranches = Array.Empty<string>();
    private static readonly Rules.Status Open = new(1, "Wprowadzony", FsType | PzType | WzType | FzType, false);
    private static readonly Rules.Status Cancelled = new(9, "Unieważniony", FsType | PzType | WzType | FzType, true);
    private static readonly Rules.Stock NoStockTaken = new(ReceiptLines: 2, IssueLines: 0, Lots: 2, IssuedFromLots: 0, DispositionsOnLots: 0);

    private static Rules.DocumentFacts Doc(
        string symbol = "PZ",
        string? number = "PZ 12/12/2026",
        string? branch = "DMs",
        Rules.Status? status = null,
        bool statusUnreadable = false,
        decimal gross = 1230m,
        string? ksefNumber = null,
        string? ksefStatus = "NieDotyczy",
        int electronic = 0,
        IReadOnlyList<Party.Settlement>? settlements = null,
        IReadOnlyList<Party.Payment>? payments = null,
        int corrections = 0,
        byte? booking = 1,
        byte? sent = 1,
        DateTime? subiektLock = null,
        DateTime? accountingLock = null,
        bool lockUnreadable = false,
        IReadOnlyList<Party.LinkedDocument>? linked = null,
        Rules.Stock? stock = null,
        bool stockUnreadable = false) =>
        new(130001, symbol, number, branch, statusUnreadable ? null : status ?? Open, gross, 3, PzType, ksefNumber, ksefStatus,
            electronic, settlements ?? Array.Empty<Party.Settlement>(), payments ?? Array.Empty<Party.Payment>(), corrections,
            booking, sent,
            new[] { new Party.DatedField("DataWprowadzenia", new DateTime(2026, 12, 12)), new Party.DatedField("DataWydaniaWystawienia", new DateTime(2026, 12, 11)) },
            subiektLock, accountingLock, lockUnreadable, linked ?? Array.Empty<Party.LinkedDocument>(),
            stockUnreadable ? null : stock ?? NoStockTaken);

    private static DocumentRemovalRequest Save(string? number = "PZ 12/12/2026", decimal? gross = 1230m, string? reason = "duplicate entry") =>
        new() { ExpectedNumber = number, ExpectedGrossTotal = gross, Reason = reason };

    // ---- The request ----

    [Theory]
    [InlineData(Rules.Cancel)]
    [InlineData(Rules.Delete)]
    public void ASaveNeedsTheNumberTheGrossTotalAndAReason(string operation)
    {
        var errors = Rules.CheckRequest(new DocumentRemovalRequest(), operation);

        Assert.Equal(3, errors.Count);
        Assert.StartsWith("expectedNumber: required to save", errors[0]);
        Assert.StartsWith("expectedGrossTotal: required to save", errors[1]);
        Assert.StartsWith("reason: required to save", errors[2]);
    }

    [Theory]
    [InlineData(Rules.Cancel)]
    [InlineData(Rules.Delete)]
    public void AValidateOnlyRequestNeedsNothing(string operation) =>
        Assert.Empty(Rules.CheckRequest(new DocumentRemovalRequest { ValidateOnly = true }, operation));

    [Fact]
    public void AFullRequestPasses() => Assert.Empty(Rules.CheckRequest(Save(), Rules.Delete));

    [Fact]
    public void UnknownFieldsAreRefusedNotIgnored()
    {
        var request = Save();
        request.UnknownFields = new Dictionary<string, JsonElement>
        {
            ["cascade"] = JsonDocument.Parse("true").RootElement,
            ["force"] = JsonDocument.Parse("true").RootElement,
        };

        var errors = Rules.CheckRequest(request, Rules.Delete);

        Assert.Equal(2, errors.Count);
        Assert.StartsWith("cascade: not applied by this endpoint (fields: expectedNumber, expectedGrossTotal, reason, validateOnly)", errors[0]);
        Assert.StartsWith("force: not applied by this endpoint", errors[1]);
    }

    [Fact]
    public void DeleteRefusesAStatus()
    {
        var request = Save();
        request.StatusId = 9;

        Assert.Equal(new[] { "statusId: cancel only; DELETE does not set a status." }, Rules.CheckRequest(request, Rules.Delete));
        Assert.Empty(Rules.CheckRequest(request, Rules.Cancel));
    }

    [Fact]
    public void CancelRefusesANonPositiveStatus()
    {
        var request = Save();
        request.StatusId = 0;

        Assert.Equal(new[] { "statusId: must be a document status id (above 0)." }, Rules.CheckRequest(request, Rules.Cancel));
    }

    [Theory]
    [InlineData("ab", "reason: 3–500 characters.")]
    [InlineData("line one\nline two", "reason: one line of text, without control characters (line breaks, tabs).")]
    public void TheReasonIsOneShortLine(string reason, string expected) =>
        Assert.Equal(new[] { expected }, Rules.CheckRequest(Save(reason: reason), Rules.Cancel));

    [Fact]
    public void TheReasonIsAtMost500Characters() =>
        Assert.Equal(new[] { "reason: 3–500 characters." }, Rules.CheckRequest(Save(reason: new string('x', 501)), Rules.Cancel));

    [Fact]
    public void TheGrossTotalIsToTheGrosz() =>
        Assert.Equal(new[] { "expectedGrossTotal: at most two decimal places (the gross total to the grosz)." },
            Rules.CheckRequest(Save(gross: 1230.001m), Rules.Delete));

    [Fact]
    public void TheNumberIsNotBlankNorTooLong()
    {
        Assert.Equal(new[] { "expectedNumber: must not be blank." }, Rules.CheckRequest(Save(number: "  "), Rules.Delete));
        Assert.Equal(new[] { "expectedNumber: at most 64 characters." }, Rules.CheckRequest(Save(number: new string('1', 65)), Rules.Delete));
    }

    [Fact]
    public void AnUnknownOperationIsABug() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Rules.CheckRequest(Save(), "void"));

    // ---- Symbols ----

    [Theory]
    [InlineData(Rules.Cancel, "FS")]
    [InlineData(Rules.Cancel, "FZ")]
    [InlineData(Rules.Cancel, "PZ")]
    [InlineData(Rules.Cancel, "WZ")]
    [InlineData(Rules.Delete, "FZ")]
    [InlineData(Rules.Delete, "PZ")]
    [InlineData(Rules.Delete, "WZ")]
    public void TheseSymbolsAreTaken(string operation, string symbol) =>
        Assert.Null(Rules.CheckSymbol(operation, 1, symbol, null));

    [Fact]
    public void AnIssuedSalesInvoiceIsCancelledNotDeleted()
    {
        var error = Rules.CheckSymbol(Rules.Delete, 120001, "FS", "FS 15/12/2026");

        Assert.Equal("documentId 120001 (FS 15/12/2026): an issued sales invoice is not deleted; its number is a record for VAT " +
                     "and JPK. Cancel it with POST /api/documents/120001/cancel, or correct it.", error);
    }

    [Theory]
    [InlineData("KFS", "corrections (KFS) are not cancelled by this endpoint in this version.")]
    [InlineData("KPZ", "corrections (KPZ) are not cancelled by this endpoint in this version.")]
    [InlineData("PA", "a receipt (PA) is fiscal; it is not cancelled by this endpoint.")]
    [InlineData("RW", "only FS, FZ, PZ, WZ are cancelled by this endpoint in this version.")]
    [InlineData(null, "only FS, FZ, PZ, WZ are cancelled by this endpoint in this version.")]
    public void OtherSymbolsAreRefusedWithTheReason(string? symbol, string expected) =>
        Assert.EndsWith(expected, Rules.CheckSymbol(Rules.Cancel, 7, symbol, null));

    [Fact]
    public void CapabilitiesListBothOperations()
    {
        Assert.Equal(new[] { "FS", "FZ", "PZ", "WZ" }, Rules.SupportedSymbols[Rules.Cancel]);
        Assert.Equal(new[] { "FZ", "PZ", "WZ" }, Rules.SupportedSymbols[Rules.Delete]);
        Assert.Equal(new[] { "expectedNumber", "expectedGrossTotal", "reason", "statusId", "validateOnly" }, Rules.SupportedFields);
    }

    // ---- What the request expects (409) ----

    [Fact]
    public void TheNumberAndTotalMustMatch()
    {
        var conflicts = Rules.CheckExpected(Doc(), Save(number: "PZ 13/12/2026", gross: 1230.01m));

        Assert.Equal(2, conflicts.Count);
        Assert.Equal("expectedNumber: documentId 130001 (PZ 12/12/2026) has number PZ 12/12/2026, the request expects PZ 13/12/2026; " +
                     "nothing was changed.", conflicts[0]);
        Assert.Equal("expectedGrossTotal: documentId 130001 (PZ 12/12/2026) has gross total 1230.00, the request expects 1230.01; " +
                     "nothing was changed.", conflicts[1]);
    }

    [Fact]
    public void TheNumberComparesWithoutCaseOrSpaces() =>
        Assert.Empty(Rules.CheckExpected(Doc(), Save(number: "pz12/12/2026")));

    [Fact]
    public void ValidateOnlyExpectsNothing() =>
        Assert.Empty(Rules.CheckExpected(Doc(), new DocumentRemovalRequest { ValidateOnly = true }));

    [Fact]
    public void TheTotalComparesToTheGrosz() =>
        Assert.Empty(Rules.CheckExpected(Doc(gross: 1229.996m), Save(gross: 1230m)));

    // ---- The document ----

    [Theory]
    [InlineData(Rules.Cancel)]
    [InlineData(Rules.Delete)]
    public void AFreeDocumentPasses(string operation) => Assert.Empty(Rules.CheckDocument(Doc(), operation, NoBranches));

    [Fact]
    public void ADocumentOfAnotherBranchIsAnsweredAsMissing()
    {
        var errors = Rules.CheckDocument(Doc(branch: "LDZ", corrections: 2), Rules.Delete, new[] { "DMs" });

        Assert.Equal(new[] { RequestBranch.NotAccessible("documentId", 130001) }, errors);
    }

    [Fact]
    public void ACancelledDocumentIsNeitherCancelledAgainNorDeleted()
    {
        Assert.Contains("it is cancelled already (status 9 'Unieważniony')", Assert.Single(Rules.CheckDocument(Doc(status: Cancelled), Rules.Cancel, NoBranches)));
        Assert.Contains("is not deleted in this version", Assert.Single(Rules.CheckDocument(Doc(status: Cancelled), Rules.Delete, NoBranches)));
    }

    [Fact]
    public void AnUnreadableStatusRefuses() =>
        Assert.Contains("its status (StatusDokumentu) could not be read", Assert.Single(Rules.CheckDocument(Doc(statusUnreadable: true), Rules.Cancel, NoBranches)));

    [Fact]
    public void AnInvoiceInKsefRefuses()
    {
        var error = Assert.Single(Rules.CheckDocument(Doc("FS", "FS 15/12/2026", ksefNumber: "5260000000-20261215-ABCDEF-12", ksefStatus: "PrzyjetoWKsef",
            stock: new Rules.Stock(0, 0, 0, 0, 0)), Rules.Cancel, NoBranches));

        Assert.Contains("it has KSeF number 5260000000-20261215-ABCDEF-12", error);
    }

    [Theory]
    [InlineData("DoWyslania")]
    [InlineData("WTrakcieWysylania")]
    [InlineData("Wyslano")]
    [InlineData("BladWysylki")]
    [InlineData("NumerNadanyRecznie")]
    [InlineData("Nieokreslony")]
    public void AKsefStatusOutsideTheAllowlistRefuses(string status) =>
        Assert.Contains($"its KSeF status is {status}", Assert.Single(Rules.CheckDocument(Doc(ksefStatus: status), Rules.Delete, NoBranches)));

    [Theory]
    [InlineData("DoWyslaniaNieWygenerowano")]
    [InlineData("NieDotyczy")]
    [InlineData("NiePodlegaWysylce")]
    public void AKsefStatusInTheAllowlistPasses(string status) =>
        Assert.Empty(Rules.CheckDocument(Doc(ksefStatus: status), Rules.Delete, NoBranches));

    [Fact]
    public void AnUnreadableKsefStatusRefuses() =>
        Assert.Contains("its KSeF status (KSeFExtensions.StatusKSeF) could not be read", Assert.Single(Rules.CheckDocument(Doc(ksefStatus: null), Rules.Cancel, NoBranches)));

    [Fact]
    public void EInvoicesRefuseLiveDeletedOrLinked()
    {
        var facts = Doc(electronic: 1) with
        {
            DeletedElectronicDocuments = 2,
            ElectronicDocumentLink = true,
            OfflineInvoiceForm = true,
        };

        var errors = Rules.CheckDocument(facts, Rules.Cancel, NoBranches);

        Assert.Equal(4, errors.Count);
        Assert.Contains("Nexo holds 1 e-invoice(s)", errors[0]);
        Assert.Contains("keeps 2 deleted e-invoice(s)", errors[1]);
        Assert.Contains("it is linked to an e-invoice", errors[2]);
        Assert.Contains("offline or emergency KSeF", errors[3]);
    }

    [Fact]
    public void ASettledOrTiedSettlementRefuses()
    {
        var settlements = new[]
        {
            new Party.Settlement(501, 1230m, 1230m, 0, 601),
            new Party.Settlement(502, 1230m, 230m, 1, 601),
            new Party.Settlement(503, 1230m, 1230m, 0, 601) { Attachments = new[] { "a bank order (DyspozycjaBankowa)" } },
        };

        var errors = Rules.CheckDocument(Doc(settlements: settlements), Rules.Delete, NoBranches);

        Assert.Equal(2, errors.Count);
        Assert.Contains("settlement 502 is settled (fully or in part: 1000.00 of 1230.00)", errors[0]);
        Assert.Contains("settlement 503 is tied to a bank order (DyspozycjaBankowa)", errors[1]);
    }

    [Fact]
    public void AnUnreadableSettlementRefuses() =>
        Assert.Contains("its settlements or payments could not be read",
            Assert.Single(Rules.CheckDocument(Doc() with { SettlementsUnreadable = true }, Rules.Delete, NoBranches)));

    [Fact]
    public void OnlyADeferredPaymentWithoutAFinanceDocumentPasses()
    {
        var payments = new[]
        {
            new Party.Payment(701, DocumentDatesRules.Deferred, 1230m, false),
            new Party.Payment(702, 1, 100m, false),
            new Party.Payment(703, DocumentDatesRules.Deferred, 50m, true),
        };

        var errors = Rules.CheckDocument(Doc(payments: payments), Rules.Cancel, NoBranches);

        Assert.Equal(2, errors.Count);
        Assert.Contains("payment 702 is not deferred (RodzajPlatnosci 1)", errors[0]);
        Assert.Contains("payment 703 has a finance document (PrzeplywFinansowy)", errors[1]);
    }

    [Theory]
    [InlineData((byte)3)]
    [InlineData((byte)4)]
    [InlineData((byte)5)]
    public void ABookedDocumentRefuses(byte status) =>
        Assert.Contains($"StatusKsiegowy {status}", Assert.Single(Rules.CheckDocument(Doc(booking: status), Rules.Delete, NoBranches)));

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    [InlineData((byte)6)]
    public void AnUnbookedDocumentPasses(byte status) => Assert.Empty(Rules.CheckDocument(Doc(booking: status), Rules.Delete, NoBranches));

    [Fact]
    public void ADocumentSentToTheAccountingOfficeRefuses() =>
        Assert.Contains("sent to the accounting office (DokumentDoKsiegowania.StatusWysylki 2)",
            Assert.Single(Rules.CheckDocument(Doc(sent: 2), Rules.Cancel, NoBranches)));

    [Fact]
    public void EveryDateInALockedPeriodRefusesOnce()
    {
        var errors = Rules.CheckDocument(Doc(subiektLock: new DateTime(2026, 12, 11), accountingLock: new DateTime(2026, 12, 12)), Rules.Delete, NoBranches);

        Assert.Equal(2, errors.Count);
        Assert.Contains("its DataWprowadzenia 2026-12-12 is in a locked period (Nexo's accounting lock is 2026-12-12)", errors[0]);
        Assert.Contains("its DataWydaniaWystawienia 2026-12-11 is in a locked period (Nexo's Subiekt lock is 2026-12-11)", errors[1]);
    }

    [Fact]
    public void DatesAfterTheLockPass() =>
        Assert.Empty(Rules.CheckDocument(Doc(subiektLock: new DateTime(2026, 11, 30), accountingLock: new DateTime(2026, 11, 30)), Rules.Delete, NoBranches));

    [Fact]
    public void AnUnreadableLockRefuses() =>
        Assert.Contains("period lock (BlokadaOkresowObrachunkowych) could not be read",
            Assert.Single(Rules.CheckDocument(Doc(lockUnreadable: true), Rules.Cancel, NoBranches)));

    [Fact]
    public void AnExportedJpkRefusesAnInvoiceOnly()
    {
        var vat = new[] { "JPK_V7M 2026-12-01–2026-12-31 (id 44, exported)" };

        Assert.Contains("a JPK_V7 file covering its dates was exported or sent (JPK_V7M 2026-12-01–2026-12-31 (id 44, exported))",
            Assert.Single(Rules.CheckDocument(Doc("FZ", "FZ 3/12/2026", stock: new Rules.Stock(0, 0, 0, 0, 0)) with { VatFiles = vat }, Rules.Delete, NoBranches)));
        Assert.Contains("the JPK_V7 files could not be read",
            Assert.Single(Rules.CheckDocument(Doc("FS", "FS 1/12/2026", stock: new Rules.Stock(0, 0, 0, 0, 0)) with { VatFilesUnreadable = true }, Rules.Cancel, NoBranches)));
        Assert.Empty(Rules.CheckDocument(Doc() with { VatFiles = vat, VatFilesUnreadable = true }, Rules.Delete, NoBranches));
    }

    [Fact]
    public void CorrectionsAndCostCorrectionsRefuse()
    {
        var errors = Rules.CheckDocument(Doc(corrections: 1) with { CostCorrections = 2 }, Rules.Delete, NoBranches);

        Assert.Equal(2, errors.Count);
        Assert.Contains("it has 1 correction(s)", errors[0]);
        Assert.Contains("it has 2 cost correction(s) (KorektyKosztowDokumentu)", errors[1]);
    }

    [Fact]
    public void ALinkEitherWayRefusesAndIsListed()
    {
        var linked = new[]
        {
            new Party.LinkedDocument(140001, "FZ", "FZ 3/12/2026", DocumentLinks.RealizedBy),
            new Party.LinkedDocument(110001, "ZD", "ZD 7/12/2026", Party.LinkedTo),
        };

        var error = Assert.Single(Rules.CheckDocument(Doc(linked: linked) with { LinkCount = 2 }, Rules.Delete, NoBranches));

        Assert.Contains("it is linked to FZ 3/12/2026 (id 140001, realized-by), ZD 7/12/2026 (id 110001, linked-to)", error);
        Assert.Contains("this version deletes one unlinked document only", error);
    }

    [Fact]
    public void ALinkCountedButNotListedStillRefuses() =>
        Assert.Contains("it is linked to 1 document(s) Nexo keeps a link to",
            Assert.Single(Rules.CheckDocument(Doc() with { LinkCount = 1 }, Rules.Cancel, NoBranches)));

    [Fact]
    public void UnreadableLinksRefuse() =>
        Assert.Contains("its linked documents could not be read",
            Assert.Single(Rules.CheckDocument(Doc() with { LinksUnreadable = true }, Rules.Cancel, NoBranches)));

    [Fact]
    public void StockTakenFromItsDeliveriesRefuses()
    {
        var error = Assert.Single(Rules.CheckDocument(Doc(stock: new Rules.Stock(2, 0, 2, 3, 1)), Rules.Delete, NoBranches));

        Assert.Contains("3 issue(s) and 1 reservation(s) or other disposition(s) were taken from its deliveries (Partia.Rozchody)", error);
        Assert.Contains("GET /api/documents/130001/line-links lists them.", error);
    }

    [Fact]
    public void UnreadableStockRefuses() =>
        Assert.Contains("its deliveries and issues could not be read",
            Assert.Single(Rules.CheckDocument(Doc(stockUnreadable: true), Rules.Cancel, NoBranches)));

    [Fact]
    public void AnInvoiceWhoseOwnLinesMoveStockRefuses() =>
        Assert.Contains("1 of its own line(s) move stock (Przyjecie or Wydanie)",
            Assert.Single(Rules.CheckDocument(Doc("FS", "FS 1/12/2026", stock: new Rules.Stock(0, 1, 0, 0, 0)), Rules.Cancel, NoBranches)));

    [Fact]
    public void AWzGivesItsGoodsBack() => Assert.Empty(Rules.CheckDocument(Doc("WZ", "WZ 5/12/2026", stock: new Rules.Stock(0, 3, 0, 0, 0)), Rules.Delete, NoBranches));

    [Fact]
    public void EveryReasonComesInOneAnswer()
    {
        var facts = Doc(ksefStatus: "Wyslano", booking: 5, corrections: 1, stock: new Rules.Stock(1, 0, 1, 1, 0),
            settlements: new[] { new Party.Settlement(501, 10m, 0m, 1, 601) }) with { LinkCount = 1 };

        var errors = Rules.CheckDocument(facts, Rules.Delete, NoBranches);

        Assert.Equal(6, errors.Count);
    }

    // ---- The cancel status ----

    private static readonly Rules.Status[] Statuses =
    {
        new(9, "Unieważniony", FsType | FzType, true),
        new(10, "Anulowany magazynowy", PzType | WzType, true),
        new(11, "Unieważniony (zwrot)", WzType, true),
        Open,
    };

    [Fact]
    public void TheOneCancelStatusOfTheTypeIsChosen()
    {
        var choice = Rules.ChooseCancelStatus("PZ 1", PzType, Statuses, null);

        Assert.Null(choice.Error);
        Assert.Equal(10, choice.Chosen!.Id);
        Assert.Equal(new[] { 10 }, choice.Candidates.Select(s => s.Id));
    }

    [Fact]
    public void SeveralCancelStatusesNeedAStatusId()
    {
        var choice = Rules.ChooseCancelStatus("WZ 1", WzType, Statuses, null);

        Assert.Null(choice.Chosen);
        Assert.Equal("statusId: Nexo has 2 cancel statuses for WZ 1's type (10 'Anulowany magazynowy', 11 'Unieważniony (zwrot)'); name one.", choice.Error);
        Assert.Equal(11, Rules.ChooseCancelStatus("WZ 1", WzType, Statuses, 11).Chosen!.Id);
    }

    [Fact]
    public void AStatusIdOutsideTheCandidatesRefuses()
    {
        Assert.Equal("statusId 9: not a cancel status of PZ 1's type; use one of 10 'Anulowany magazynowy'.",
            Rules.ChooseCancelStatus("PZ 1", PzType, Statuses, 9).Error);
        Assert.Null(Rules.ChooseCancelStatus("PZ 1", PzType, Statuses, 1).Chosen);
    }

    [Fact]
    public void NoCancelStatusOrAnUnreadableTypeRefuses()
    {
        Assert.Contains("Nexo has no cancel status", Rules.ChooseCancelStatus("RW 1", 64, Statuses, null).Error);
        Assert.Contains("its document type (Konfiguracja.TypDokumentu) could not be read", Rules.ChooseCancelStatus("RW 1", null, Statuses, null).Error);
    }

    // ---- What happens ----

    [Fact]
    public void CancelKeepsTheNumberAndDeleteReleasesIt()
    {
        Assert.Equal("kept: the cancelled document keeps PZ 12/12/2026.", Rules.NumberEffect(Rules.Cancel, "PZ 12/12/2026"));
        Assert.StartsWith("released: Nexo gives PZ 12/12/2026 back to its counter", Rules.NumberEffect(Rules.Delete, "PZ 12/12/2026"));
    }

    [Fact]
    public void TheStockEffectIsReported()
    {
        var effects = Rules.StockEffects(Rules.Cancel, new Rules.Stock(2, 0, 2, 0, 0), 3, 0);

        Assert.Equal(new[]
        {
            "2 line(s) with deliveries (2 lot(s)) lose their stock with the cancelled document.",
            "Stock effect (SkutekMagazynowy) SkutekMagazynowy → Brak.",
        }, effects);
        Assert.Equal(new[] { "3 line(s) with issues give their goods back to the lots they were issued from." },
            Rules.StockEffects(Rules.Delete, new Rules.Stock(0, 3, 0, 0, 0), 3, 3));
    }

    [Fact]
    public void TheOpenedCopyMustBeTheDocumentTheFactsRead()
    {
        Assert.Empty(Rules.CheckOpenedCopy(Doc(), "PZ 12/12/2026", 1230.004m));

        var errors = Rules.CheckOpenedCopy(Doc(), "PZ 13/12/2026", null);

        Assert.Equal(2, errors.Count);
        Assert.Contains("Nexo's copy has number PZ 13/12/2026, not PZ 12/12/2026; it changed meanwhile", errors[0]);
        Assert.Contains("Nexo's copy has gross total (unreadable), not 1230.00", errors[1]);
        Assert.Contains("gross total 1300.00, not 1230.00", Assert.Single(Rules.CheckOpenedCopy(Doc(), "PZ 12/12/2026", 1300m)));
    }

    [Fact]
    public void TheCancelledCopyMustHoldTheStatusAndTheNumber()
    {
        Assert.Empty(Rules.CheckCancelledCopy("PZ 1", "PZ 1", "pz 1", Statuses[1], 10));

        var errors = Rules.CheckCancelledCopy("PZ 1", "PZ 1", "PZ 2", Open, 10);

        Assert.Equal(2, errors.Count);
        Assert.Contains("Nexo's copy has number PZ 2 after the cancel status was set, not PZ 1", errors[0]);
        Assert.Contains("does not hold cancel status 10 after it was set (it holds 1 'Wprowadzony')", errors[1]);
    }

    [Fact]
    public void AfterACancelTheStatusNumberAndStockEffectAreRead()
    {
        Assert.Empty(Rules.NotKeptAfterCancel("PZ 1", 10, "PZ 1", 0, Statuses[1], "PZ 1", 0, exists: true));

        var notKept = Rules.NotKeptAfterCancel("PZ 1", 10, "PZ 1", 0, Open, "PZ 3", 3, exists: true);

        Assert.Equal(3, notKept.Count);
        Assert.Contains("its status is 1 'Wprowadzony' after the save, not cancel status 10", notKept[0]);
        Assert.Contains("its number is PZ 3 after the save, not PZ 1", notKept[1]);
        Assert.Contains("its stock effect is SkutekMagazynowy after the save; Nexo planned Brak", notKept[2]);
        Assert.Contains("it is gone after the cancel", Assert.Single(Rules.NotKeptAfterCancel("PZ 1", 10, "PZ 1", 0, null, null, null, exists: false)));
    }

    [Fact]
    public void AfterADeleteTheDocumentIsGone()
    {
        Assert.Empty(Rules.NotKeptAfterDelete("PZ 1", exists: false));
        Assert.Equal(new[] { "PZ 1: it is still there after the save; Nexo did not delete it." }, Rules.NotKeptAfterDelete("PZ 1", exists: true));
    }

    [Fact]
    public void ASettlementLeftAfterTheSaveIsReported()
    {
        var before = new[] { new Party.Settlement(501, 1230m, 1230m, 0, 601), new Party.Settlement(502, 10m, 10m, 0, 601) };

        var warnings = Rules.SettlementWarnings("PZ 1", Rules.Delete, before, new Dictionary<int, decimal> { [501] = 1230m });

        Assert.Equal(new[] { "PZ 1: settlement 501 is still there after the delete (1230.00 open); check it in Nexo." }, warnings);
    }

    [Theory]
    [InlineData(Writer.Status.Ok, 200)]
    [InlineData(Writer.Status.NotFound, 404)]
    [InlineData(Writer.Status.Refused, 400)]
    [InlineData(Writer.Status.NotAsExpected, 409)]
    [InlineData(Writer.Status.SaveFailed, 500)]
    [InlineData(Writer.Status.NotKept, 500)]
    public void EachOutcomeHasItsHttpStatus(Writer.Status status, int expected) =>
        Assert.Equal(expected, Writer.HttpStatusOf(status));

    // ---- The writer ----

    [Fact]
    public void TheWriterUsesTypedMembersAndSavesOnce()
    {
        var path = System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentRemovalWriter.cs");
        var code = string.Join("\n", File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        foreach (var forbidden in new[] { "dynamic", "SaveChanges", "GetType().GetProperty", "InvokeMember", "Uniewaznij" })
        {
            Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"DocumentRemovalWriter.cs mentions {forbidden}");
        }

        // IObiektBiznesowy.Usun() saves in the same call: never used. Delete goes through Delete() on the copy, then one Zapisz().
        Assert.DoesNotMatch(new Regex(@"\.Usun\(\s*\)"), code);
        Assert.Equal(2, Regex.Matches(code, Regex.Escape("document.Usun(UsuwaniePlatnosci.OdlaczPlatnosciNatychmiastowe)")).Count);
        Assert.Contains("document is not InsERT.Mox.BusinessObjects.IBusinessObject businessObject", code);
        Assert.Single(Regex.Matches(code, Regex.Escape(".Zapisz()")));
        Assert.Contains("catch (InsERT.Mox.BusinessObjects.CannotDeleteEntityException ex)", code);
        Assert.Contains("opened.BusinessObject.MoznaUsunac", code);
        Assert.Contains("canSave == null", code);

        // Cancel sets the status only, through Nexo's handlers; the stock effect is never written by the bridge.
        Assert.Single(Regex.Matches(code, Regex.Escape("data.StatusDokumentu = target;")));
        Assert.DoesNotMatch(new Regex(@"\.SkutekMagazynowy\s*=(?!=)"), code);

        // Expectations before refusals, links again on Nexo's copy, and discarding the copy never hides a save.
        Assert.True(code.IndexOf("Rules.CheckExpected(facts, request)", StringComparison.Ordinal)
                    < code.IndexOf("Rules.CheckDocument(facts, operation, grantedBranches)", StringComparison.Ordinal));
        Assert.Equal(2, Regex.Matches(code, Regex.Escape("PartyWriter.CopyLinks(")).Count);
        Assert.Equal(2, Regex.Matches(code, Regex.Escape("errors.AddRange(CheckOpenedCopy(")).Count);
        Assert.Matches(new Regex(@"finally\s*\{[^}]*Discard\(opened, id, logger\);", RegexOptions.Singleline), code);
        Assert.Contains("if (request.ValidateOnly)", code);
    }

    [Fact]
    public void TheControllerRoutesBothOperationsThroughTheLock()
    {
        var path = System.IO.Path.Combine(SourceRoot(), "Controllers", "DocumentsController.cs");
        var code = File.ReadAllText(path);

        Assert.Contains("[HttpPost(\"{id}/cancel\")]", code);
        Assert.Contains("[HttpDelete(\"{id}\")]", code);
        Assert.Contains("var invalid = DocumentRemovalRules.CheckRequest(request, operation);", code);
        Assert.Contains("DocumentRemovalWriter.Cancel(_sferaService.GetSfera(), id, request, grantedBranches, _logger)", code);
        Assert.Contains("DocumentRemovalWriter.Delete(_sferaService.GetSfera(), id, request, grantedBranches, _logger)", code);
        Assert.Contains("DocumentRemoval = DocumentRemovalRules.SupportedSymbols", code);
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

        throw new InvalidOperationException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
