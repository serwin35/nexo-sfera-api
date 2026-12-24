using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
    /// <summary>The builder's default stock effect: none on an FS/FZ, <c>SkutekMagazynowy</c> (3) on a PZ/WZ.</summary>
    private const byte DefaultEffect = 255;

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
        bool stockUnreadable = false,
        byte? stockEffect = DefaultEffect) =>
        new(130001, symbol, number, branch, statusUnreadable ? null : status ?? Open, gross,
            stockEffect == DefaultEffect ? (symbol is "FS" or "FZ" ? null : (byte?)3) : stockEffect, PzType, ksefNumber, ksefStatus,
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
    public void ADeletedCopyIsNotAskedWhetherItCanBeSaved()
    {
        // Delete() takes the copy's links away, so MoznaZapisac refused every deletion (five PZ, 23.12.2026).
        Assert.False(Rules.ChecksCopyBeforeSave(Rules.Delete));
        Assert.True(Rules.ChecksCopyBeforeSave(Rules.Cancel));
    }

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
    [InlineData(Rules.Cancel, "FZ")]
    [InlineData(Rules.Cancel, "PZ")]
    [InlineData(Rules.Cancel, "WZ")]
    [InlineData(Rules.Delete, "FZ")]
    [InlineData(Rules.Delete, "PZ")]
    [InlineData(Rules.Delete, "WZ")]
    public void TheseSymbolsAreTaken(string operation, string symbol) =>
        Assert.Null(Rules.CheckSymbol(operation, 1, symbol, null));

    [Fact]
    public void AnIssuedSalesInvoiceIsCorrectedNeitherDeletedNorCancelled()
    {
        Assert.Equal("documentId 120001 (FS 15/12/2026): an issued sales invoice is not deleted; its number is a record for VAT " +
                     "and JPK. Issue a correction (KFS).", Rules.CheckSymbol(Rules.Delete, 120001, "FS", "FS 15/12/2026"));

        Assert.Equal("documentId 120001 (FS 15/12/2026): this version does not cancel a sales invoice (KSeF, fiscal and " +
                     "linked-document effects are not verified). Issue a correction (KFS).",
            Rules.CheckSymbol(Rules.Cancel, 120001, "FS", "FS 15/12/2026"));
    }

    [Theory]
    [InlineData("KFS", "corrections (KFS) are not cancelled by this endpoint in this version.")]
    [InlineData("KPZ", "corrections (KPZ) are not cancelled by this endpoint in this version.")]
    [InlineData("PA", "a receipt (PA) is fiscal; it is not cancelled by this endpoint.")]
    [InlineData("RW", "only FZ, PZ, WZ are cancelled by this endpoint in this version.")]
    [InlineData(null, "only FZ, PZ, WZ are cancelled by this endpoint in this version.")]
    public void OtherSymbolsAreRefusedWithTheReason(string? symbol, string expected) =>
        Assert.EndsWith(expected, Rules.CheckSymbol(Rules.Cancel, 7, symbol, null));

    [Fact]
    public void CapabilitiesListBothOperations()
    {
        Assert.Equal(new[] { "FZ", "PZ", "WZ" }, Rules.SupportedSymbols[Rules.Cancel]);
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
        var error = Assert.Single(Rules.CheckDocument(Doc("FZ", "FZ 15/12/2026", ksefNumber: "5260000000-20261215-ABCDEF-12", ksefStatus: "PrzyjetoWKsef",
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
    public void AnySettlementRefusesOpenOrNot()
    {
        var settlements = new[]
        {
            new Party.Settlement(501, 1230m, 1230m, 0, 601),
            new Party.Settlement(502, 1230m, 230m, 1, 601),
        };

        var error = Assert.Single(Rules.CheckDocument(Doc(settlements: settlements), Rules.Delete, NoBranches));

        Assert.Equal("documentId 130001 (PZ 12/12/2026): it has settlement(s) 501 (1230.00, 1230.00 open), 502 (1230.00, " +
                     "230.00 open); this version deletes only a document without settlements or payments, because what Nexo " +
                     "does with them is not verified yet. Do it in Subiekt.", error);
    }

    [Fact]
    public void AnUnreadableSettlementRefuses() =>
        Assert.Contains("its settlements or payments could not be read",
            Assert.Single(Rules.CheckDocument(Doc() with { SettlementsUnreadable = true }, Rules.Delete, NoBranches)));

    [Fact]
    public void AnyPaymentRefusesDeferredOrNot()
    {
        var payments = new[]
        {
            new Party.Payment(701, DocumentDatesRules.Deferred, 1230m, false),
            new Party.Payment(702, 1, 100m, true),
        };

        var error = Assert.Single(Rules.CheckDocument(Doc(payments: payments), Rules.Cancel, NoBranches));

        Assert.Equal("documentId 130001 (PZ 12/12/2026): it has payment(s) 701 (RodzajPlatnosci 3, 1230.00), 702 " +
                     "(RodzajPlatnosci 1, 100.00, with a finance document); this version cancels only a document without " +
                     "settlements or payments, because what Nexo does with them is not verified yet. Do it in Subiekt.", error);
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
            Assert.Single(Rules.CheckDocument(Doc("FZ", "FZ 1/12/2026", stock: new Rules.Stock(0, 0, 0, 0, 0)) with { VatFilesUnreadable = true }, Rules.Cancel, NoBranches)));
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

    [Theory]
    [InlineData(Rules.Cancel)]
    [InlineData(Rules.Delete)]
    public void ALinkedDocumentOfAnotherBranchIsWithheld(string operation)
    {
        var linked = new[]
        {
            new Party.LinkedDocument(140001, "FZ", "FZ 3/12/2026", DocumentLinks.RealizedBy) { Unit = DocumentUnit.In("IT") },
            new Party.LinkedDocument(110001, "ZD", "ZD 7/12/2026", Party.LinkedTo) { Unit = DocumentUnit.In("DMs") },
        };
        var document = Doc(linked: linked) with { LinkCount = 2 };

        var error = Assert.Single(Rules.CheckDocument(document, operation, new[] { "DMs" }));
        Assert.Contains("it is linked to FZ in a branch this API key was not granted (realized-by), ZD 7/12/2026 (id 110001, linked-to)", error);
        Assert.DoesNotContain("140001", error);
        Assert.DoesNotContain("3/12/2026", error);

        // The same once Nexo opened the document, and a unit that was not read is withheld too.
        var again = Rules.CheckAgain(document, document, new Rules.CopyFacts("NieDotyczy", 0, 0), operation, new[] { "DMs" });
        Assert.DoesNotContain("140001", Assert.Single(again));
        var unread = Doc(linked: new[] { linked[0] with { Unit = null } });
        Assert.DoesNotContain("140001", Assert.Single(Rules.CheckDocument(unread, operation, new[] { "DMs" })));

        // A key without a branch limit sees both.
        Assert.Contains("FZ 3/12/2026 (id 140001, realized-by)", Assert.Single(Rules.CheckDocument(document, operation, NoBranches)));
    }

    [Fact]
    public void TheResponseListsLinksAsThePartyChangeDoes()
    {
        var facts = Doc(linked: new[]
        {
            new Party.LinkedDocument(140001, "FZ", "FZ 3/12/2026", DocumentLinks.RealizedBy) { Unit = DocumentUnit.In("IT") },
            new Party.LinkedDocument(110001, "ZD", "ZD 7/12/2026", Party.LinkedTo) { Unit = DocumentUnit.In("DMs") },
        });
        var result = new NexoSferaApi.Models.Dto.DocumentRemovalDto();

        Writer.Fill(result, facts, Rules.Cancel, new[] { "DMs" });

        Assert.Equal(1230m, result.GrossTotal);
        Assert.Collection(result.LinkedDocuments,
            hidden =>
            {
                Assert.Equal(("FZ", DocumentLinks.RealizedBy, false), (hidden.Symbol, hidden.RelationType, hidden.Accessible));
                Assert.Null(hidden.Id);
                Assert.Null(hidden.Number);
            },
            shown => Assert.Equal((110001, "ZD 7/12/2026", true), (shown.Id, shown.Number, shown.Accessible)));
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
            Assert.Single(Rules.CheckDocument(Doc("FZ", "FZ 1/12/2026", stock: new Rules.Stock(0, 1, 0, 0, 0)), Rules.Cancel, NoBranches)));

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    [InlineData((byte)3)]
    public void AnInvoiceWithAStockEffectOfItsOwnRefuses(byte effect) =>
        Assert.Contains("its own stock effect is " + Rules.StockEffectName(effect),
            Assert.Single(Rules.CheckDocument(Doc("FZ", "FZ 1/12/2026", stock: new Rules.Stock(0, 0, 0, 0, 0), stockEffect: effect),
                Rules.Delete, NoBranches)));

    [Theory]
    [InlineData(null)]
    [InlineData((byte)0)]
    public void AnInvoiceWithoutAStockEffectPasses(byte? effect) =>
        Assert.Empty(Rules.CheckDocument(Doc("FZ", "FZ 1/12/2026", stock: new Rules.Stock(0, 0, 0, 0, 0), stockEffect: effect),
            Rules.Cancel, NoBranches));

    // ---- Free stock after the removal (M3) ----

    [Fact]
    public void AReceiptWhoseGoodsAreReservedRefuses()
    {
        var free = new[]
        {
            new Rules.FreeStock(501, "KURTKA-M", "MG", 10m, 10m, 6m),
            new Rules.FreeStock(502, "HELM", "MG", 2m, 5m, 5m),
        };

        var error = Assert.Single(Rules.CheckDocument(Doc() with { FreeStock = free, StockDay = new DateTime(2026, 12, 12) },
            Rules.Delete, NoBranches));

        Assert.Equal("documentId 130001 (PZ 12/12/2026): it takes 10 of KURTKA-M out of MG, but only 6 is free (on " +
                     "2026-12-12 10, any day 6); the free quantity would fall below zero (quantity reservations or issues not " +
                     "taken from its lots), so it is not deleted.", error);
    }

    [Fact]
    public void UnreadableFreeStockRefuses() =>
        Assert.Contains("the free quantity of its goods (IMagazynier.IloscWolna) could not be read",
            Assert.Single(Rules.CheckDocument(Doc() with { FreeStockUnreadable = true }, Rules.Cancel, NoBranches)));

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
    public void TheStockEffectIsWordedFromThePlannedValue()
    {
        Assert.Equal(new[]
        {
            "2 line(s) with deliveries (2 lot(s)) lose their stock: the cancel status's stock effect is Brak.",
            "Stock effect (SkutekMagazynowy) SkutekMagazynowy → Brak.",
        }, Rules.StockEffects(Rules.Cancel, new Rules.Stock(2, 0, 2, 0, 0), 3, 0));
        Assert.Equal(new[]
        {
            "3 line(s) with issues keep their issue: the cancel status's stock effect is SkutekMagazynowy.",
        }, Rules.StockEffects(Rules.Cancel, new Rules.Stock(0, 3, 0, 0, 0), 3, 3));
        Assert.Equal(new[]
        {
            "2 line(s) with deliveries (2 lot(s)): what the cancel does to their stock is read from Nexo's copy (the cancel " +
            "status's stock effect).",
        }, Rules.StockEffects(Rules.Cancel, new Rules.Stock(2, 0, 2, 0, 0), 3, null));
        Assert.Equal(new[] { "3 line(s) with issues give their goods back to the lots they were issued from." },
            Rules.StockEffects(Rules.Delete, new Rules.Stock(0, 3, 0, 0, 0), 3, 3));
    }

    [Theory]
    [InlineData("PZ", (byte)0, true)]
    [InlineData("WZ", (byte)0, true)]
    [InlineData("PZ", (byte)3, false)]
    [InlineData("WZ", (byte)1, false)]
    [InlineData("PZ", null, false)]
    [InlineData("FZ", null, true)]
    [InlineData("FZ", (byte)0, true)]
    [InlineData("FZ", (byte)3, false)]
    public void ACancelledDocumentMustLoseItsStockEffect(string symbol, byte? planned, bool passes)
    {
        var error = Rules.CheckPlannedStockEffect($"{symbol} 1", symbol, planned);

        if (passes)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.StartsWith($"{symbol} 1: Nexo plans stock effect {Rules.StockEffectName(planned) ?? "(none)"} for it once " +
                              "cancelled; this version cancels it only when the cancel status withdraws its stock effect (Brak)", error);
        }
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
    public void TheCancelNoteIsAppendedToTheNotes()
    {
        var note = Rules.CancelNote("duplicate entry", "WolfFire", new DateTime(2026, 12, 14, 9, 5, 0));

        Assert.Equal("Unieważniono przez API 2026-12-14 09:05 (klucz WolfFire): duplicate entry", note);
        Assert.Equal(note, Rules.NotesWithCancelNote(null, note));
        Assert.Equal(note, Rules.NotesWithCancelNote("  ", note));
        Assert.Equal("dostawa 12/12\r\n" + note, Rules.NotesWithCancelNote("dostawa 12/12\r\n", note));
        Assert.Equal("Unieważniono przez API 2026-12-14 09:05: duplicate entry", Rules.CancelNote("duplicate entry", null, new DateTime(2026, 12, 14, 9, 5, 0)));
    }

    [Fact]
    public void NotesThatWouldOverflowRefuse()
    {
        Assert.Null(Rules.CheckNotes("PZ 1", new string('x', 10), "note"));
        Assert.Equal("PZ 1: its notes (Uwagi, 3998 characters) cannot take the cancel note (4 characters) within 4000 " +
                     "characters; shorten the notes in Subiekt or the reason. Nothing was saved.",
            Rules.CheckNotes("PZ 1", new string('x', 3998), "note"));
    }

    [Fact]
    public void TheCancelNoteIsReadBack()
    {
        Assert.Empty(Rules.NotKeptAfterCancel("PZ 1", 10, "PZ 1", 0, Statuses[1], "PZ 1", 0, exists: true, note: "n", notesAfter: "a\r\nn"));
        Assert.Contains("its notes (Uwagi) do not hold the cancel note after the save",
            Assert.Single(Rules.NotKeptAfterCancel("PZ 1", 10, "PZ 1", 0, Statuses[1], "PZ 1", 0, exists: true, note: "n", notesAfter: "a")));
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

    [Theory]
    [InlineData(Writer.Status.Ok, true, true)]
    [InlineData(Writer.Status.Ok, false, false)]
    [InlineData(Writer.Status.NotKept, true, true)]
    [InlineData(Writer.Status.Refused, false, false)]
    [InlineData(Writer.Status.NotAsExpected, false, false)]
    [InlineData(Writer.Status.NotFound, null, false)]
    [InlineData(Writer.Status.SaveFailed, null, null)]
    [InlineData(Writer.Status.AuditFailed, false, false)]
    public void SavedIsStatedForEveryOutcome(Writer.Status status, bool? savedOnResult, bool? expected)
    {
        var result = savedOnResult == null && status == Writer.Status.NotFound
            ? null
            : new NexoSferaApi.Models.Dto.DocumentRemovalDto { Saved = savedOnResult };

        Assert.Equal(expected, Writer.SavedOf(new Writer.Outcome { Status = status, Result = result }));
    }

    [Fact]
    public void AnAuditFailureIsAServerError() => Assert.Equal(500, Writer.HttpStatusOf(Writer.Status.AuditFailed));

    // ---- Read again once Nexo holds the document (gate B, L3) ----

    private static Rules.CopyFacts Copy(string? ksefStatus = "NieDotyczy", int? settlements = 0, int? payments = 0) =>
        new(ksefStatus, settlements, payments);

    [Fact]
    public void NothingChangedOnceOpenedPasses()
    {
        Assert.Empty(Rules.CheckAgain(Doc(), Doc(), Copy(), Rules.Delete, NoBranches));
        Assert.Empty(Rules.CheckAgain(Doc(), Doc(), Copy(), Rules.Cancel, NoBranches));
    }

    [Fact]
    public void ASettlementMadeMeanwhileRefuses()
    {
        // A bank import settles a payment between the first read and Znajdz.
        var again = Doc(settlements: new[] { new Party.Settlement(501, 1230m, 0m, 1, 7) },
            payments: new[] { new Party.Payment(701, 3, 1230m, true) });

        var errors = Rules.CheckAgain(Doc(), again, Copy(settlements: 1, payments: 1), Rules.Cancel, NoBranches);

        var changed = errors[0];
        Assert.StartsWith("documentId 130001 (PZ 12/12/2026): it changed since it was checked, before Nexo opened it: ", changed);
        Assert.Contains("settlements (none) → 501 (1230.00, 0.00 open)", changed);
        Assert.Contains("payments (none) → 701 (RodzajPlatnosci 3, 1230.00, with a finance document)", changed);
        Assert.Contains("settlements 0 → 1 on Nexo's copy", changed);
        Assert.Contains("payments 0 → 1 on Nexo's copy", changed);
        Assert.EndsWith("Nothing was saved; read it again (GET /api/documents/130001) before retrying.", changed);
        Assert.Contains(errors, e => e.StartsWith(
            "Read again once Nexo opened it: documentId 130001 (PZ 12/12/2026): it has settlement(s) 501", StringComparison.Ordinal));
    }

    [Fact]
    public void ACopyThatDisagreesRefusesEvenWhenSqlDoesNot()
    {
        var changed = Assert.Single(Rules.CheckAgain(Doc(), Doc(), Copy(ksefStatus: "DoWyslaniaWygenerowano", payments: 1), Rules.Delete, NoBranches));
        Assert.Contains("KSeF status NieDotyczy → DoWyslaniaWygenerowano on Nexo's copy", changed);
        Assert.Contains("payments 0 → 1 on Nexo's copy", changed);
    }

    [Fact]
    public void AKsefSendOrAnIssueMeanwhileRefuses()
    {
        var again = Doc(ksefStatus: "Wyslano", stock: NoStockTaken with { IssuedFromLots = 1 }, status: new Rules.Status(9, "Wysłany", 0, false));

        var changed = Rules.CheckAgain(Doc(), again, Copy(ksefStatus: "Wyslano"), Rules.Delete, NoBranches)[0];

        Assert.Contains("status 1 → 9", changed);
        Assert.Contains("KSeF status NieDotyczy → Wyslano on Nexo's copy", changed);
        Assert.Contains("KSeF status NieDotyczy → Wyslano;", changed);
        Assert.Contains("stock 2 lot(s), 0 issue(s) and 0 disposition(s) from its lots, 2 receipt and 0 issue line(s) → " +
                        "2 lot(s), 1 issue(s) and 0 disposition(s) from its lots", changed);
    }

    [Fact]
    public void WhatCannotBeReadAgainRefuses()
    {
        Assert.Contains("it could not be read again once Nexo opened it",
            Assert.Single(Rules.CheckAgain(Doc(), null, Copy(), Rules.Cancel, NoBranches)));

        var again = Doc(stockUnreadable: true) with { SettlementsUnreadable = true };
        var changed = Rules.CheckAgain(Doc(), again, new Rules.CopyFacts(null, null, null), Rules.Delete, NoBranches)[0];

        Assert.Contains("its KSeF status could not be read on Nexo's copy", changed);
        Assert.Contains("its settlements and payments could not be read again", changed);
        Assert.Contains("its settlements could not be read on Nexo's copy", changed);
        Assert.Contains("its payments could not be read on Nexo's copy", changed);
        Assert.Contains("what was taken from its deliveries could not be read again", changed);
    }

    [Fact]
    public void ARefusalTrueOnlyNowRefuses()
    {
        // A quantity reservation made meanwhile: the document is the same, but its goods are no longer free.
        var again = Doc() with
        {
            FreeStock = new[] { new Rules.FreeStock(501, "KURTKA-M", "MG", 10m, 10m, 6m) },
            StockDay = new DateTime(2026, 12, 12),
        };

        var error = Assert.Single(Rules.CheckAgain(Doc(), again, Copy(), Rules.Delete, NoBranches));

        Assert.StartsWith("Read again once Nexo opened it: documentId 130001 (PZ 12/12/2026): it takes 10 of KURTKA-M out of MG, " +
                          "but only 6 is free", error);
    }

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

        // A save is written to the audit log first; no audit line, no save.
        Assert.True(code.IndexOf("DocumentRemovalAudit.Append(", StringComparison.Ordinal)
                    < code.IndexOf(".Zapisz()", StringComparison.Ordinal));
        Assert.Contains("Status = Status.AuditFailed", code);
        Assert.Single(Regex.Matches(code, Regex.Escape("data.Uwagi = notes;")));
        Assert.Contains("StockAtDate.Free(magazynier, ", code);
        Assert.Contains("Rules.CheckPlannedStockEffect(", code);
    }

    [Fact]
    public void TheControllerRoutesBothOperationsThroughTheLock()
    {
        var path = System.IO.Path.Combine(SourceRoot(), "Controllers", "DocumentsController.cs");
        var code = File.ReadAllText(path);

        Assert.Contains("[HttpPost(\"{id}/cancel\")]", code);
        Assert.Contains("[HttpDelete(\"{id}\")]", code);
        Assert.Contains("var invalid = DocumentRemovalRules.CheckRequest(request, operation);", code);
        Assert.Contains("DocumentRemovalWriter.Cancel(_sferaService.GetSfera(), id, request, grantedBranches, audit, _logger)", code);
        Assert.Contains("DocumentRemovalWriter.Delete(_sferaService.GetSfera(), id, request, grantedBranches, audit, _logger)", code);
        Assert.Contains("DocumentRemoval = removalEnabled ? DocumentRemovalRules.SupportedSymbols : null", code);
        Assert.Contains("DocumentRemovalFields = removalEnabled ? DocumentRemovalRules.SupportedFields : null", code);
    }

    /// <summary>
    /// The links Nexo cascades over on cancel and delete (automatic WZ/PZ/KWZ/KPZ of a trade document, the trade document
    /// of an automatic WZ/PZ, RW and DS documents, the line a document adds cost to, correction notes, the sale pickup)
    /// are counted in SQL and again on Nexo's copy; PUT {id}/party shares both readers and refuses them too.
    /// </summary>
    [Fact]
    public void BothLinkReadersCountEveryLinkNexoKeeps()
    {
        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"));
        var readLinks = Body(code, "internal static Links? ReadLinks(");
        var copyLinks = Body(code, "internal static List<string> CopyLinks(");
        foreach (var member in new[]
                 {
                     "AutomatyczneWZ", "AutomatycznePZ", "AutomatyczneKWZ", "AutomatyczneKPZ", "NotyKorygujace", "DokumentZrodlowy",
                     "DokumentyRW", "DokumentyDS", "PozycjaDlaKtorejDokumentZwiekszaKoszt", "DokumentyZwiekszajaceKoszty",
                     "OdbiorSprzedazy",
                 })
        {
            Assert.True(readLinks.Contains(member, StringComparison.Ordinal), $"ReadLinks does not count {member}");
            Assert.True(copyLinks.Contains(member, StringComparison.Ordinal), $"CopyLinks does not count {member}");
        }
    }

    [Fact]
    public void TheFactsAreReadAgainOnceNexoHoldsTheDocument()
    {
        var path = System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentRemovalWriter.cs");
        var code = string.Join("\n", File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        var run = Body(code, "private static Outcome Run(");
        var open = run.IndexOf("Open(sfera, symbol, id)", StringComparison.Ordinal);
        var again = run.IndexOf("CheckAgain(sfera, opened.Data, id, symbol, operation, facts, grantedBranches, logger)", StringComparison.Ordinal);
        Assert.True(open >= 0 && again > open, "the facts are not read again after Znajdz");
        Assert.True(again < run.IndexOf("ApplyCancel(", StringComparison.Ordinal), "the facts are read again after the cancel");
        Assert.True(again < run.IndexOf("ApplyDelete(", StringComparison.Ordinal), "the facts are read again after the delete");
        Assert.Equal(2, Regex.Matches(code, @"errors\.AddRange\(changed\);").Count);

        var reread = Body(code, "private static List<string> CheckAgain(");
        Assert.Contains("again = ReadFacts(sfera, id, symbol);", reread);
        Assert.Contains("KSeFExtensions.StatusKSeF(data)", reread);
        Assert.Contains("CopySettlements(data)", reread);
        Assert.Contains("data.PlatnosciDokumentow.Count", reread);
        Assert.Contains("Rules.CheckAgain(facts, again, copy, operation, grantedBranches)", reread);
    }

    /// <summary>The text of the member that starts with <paramref name="signature"/>, up to the next member's doc comment.</summary>
    private static string Body(string code, string signature)
    {
        var start = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} not found");
        var end = code.IndexOf("/// <summary>", start, StringComparison.Ordinal);
        return code[start..(end < 0 ? code.Length : end)];
    }

    // ---- The kill switch (DocumentRemoval:Enabled) ----

    [Theory]
    [InlineData(nameof(NexoSferaApi.Controllers.DocumentsController.CancelDocument))]
    [InlineData(nameof(NexoSferaApi.Controllers.DocumentsController.DeleteDocument))]
    public void BothEndpointsAreBehindTheFlagAndStateSaved(string action)
    {
        var method = typeof(NexoSferaApi.Controllers.DocumentsController).GetMethod(action)!;

        var flag = Assert.Single(method.GetCustomAttributes(typeof(NexoSferaApi.Filters.ConfigurationFlagAttribute), true)
            .Cast<NexoSferaApi.Filters.ConfigurationFlagAttribute>());
        Assert.Equal("DocumentRemoval:Enabled", flag.ConfigurationKey);
        Assert.Equal(Rules.EnabledKey, flag.ConfigurationKey);
        Assert.Single(method.GetCustomAttributes(typeof(NexoSferaApi.Filters.StatesSavedAttribute), true));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("False", false)]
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
    public void TheFlagFilterAnswersNotFoundWhileOff()
    {
        Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(RunFlagFilter(null));
        Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(RunFlagFilter("false"));
        Assert.Null(RunFlagFilter("true"));
    }

    private static Microsoft.AspNetCore.Mvc.IActionResult? RunFlagFilter(string? value)
    {
        var settings = new Dictionary<string, string?>();
        if (value != null) settings[Rules.EnabledKey] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .BuildServiceProvider();
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services };
        var action = new Microsoft.AspNetCore.Mvc.ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(),
            new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var context = new Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext(action,
            new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>(),
            new List<Microsoft.AspNetCore.Mvc.ModelBinding.IValueProviderFactory>());
        new NexoSferaApi.Filters.ConfigurationFlagAttribute(Rules.EnabledKey).OnResourceExecuting(context);
        return context.Result;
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
