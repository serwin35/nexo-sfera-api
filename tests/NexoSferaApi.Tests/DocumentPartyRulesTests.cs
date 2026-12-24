using System.Text.Json;
using System.Text.RegularExpressions;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.DocumentPartyRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// A saved document moves one party role to another contractor card only when nothing fixes its parties (KSeF, an
/// e-invoice, a settlement, a payment, booking, the period lock, corrections, linked documents), the target card is a
/// regular active card, and Nexo moves nothing else with it. The cases: FS 15/12/2026 (id 120001) issued to the duplicate
/// card 501 of a customer whose kept card is 502; its WZ; an FZ and a PZ of supplier 601 entered on the duplicate 602.
/// </summary>
public sealed class DocumentPartyRulesTests
{
    private const int Duplicate = 501;
    private const int Kept = 502;
    private const int OwnCompany = 1;
    private static readonly string[] NoBranches = Array.Empty<string>();

    private static Rules.PartyFields FsFields(int? recipient = null, int? payer = Duplicate, int? supplier = null) =>
        new(Duplicate, recipient, null, null, supplier, OwnCompany, payer);

    private static Rules.DocumentFacts Fs(
        string symbol = "FS",
        bool canceled = false,
        string? branch = "DMs",
        string? ksefNumber = null,
        string? ksefStatus = "DoWyslaniaNieWygenerowano",
        int electronic = 0,
        IReadOnlyList<Rules.Settlement>? settlements = null,
        IReadOnlyList<Rules.Payment>? payments = null,
        int corrections = 0,
        IReadOnlyList<Rules.LinkedDocument>? linked = null,
        byte? bookingStatus = 1,
        byte? sendStatus = 0,
        DateTime? subiektLock = null,
        DateTime? accountingLock = null,
        bool lockUnreadable = false,
        Rules.PartyFields? parties = null) =>
        new(
            120001, symbol, "FS 15/12/2026", branch, canceled, parties ?? FsFields(),
            ksefNumber, ksefStatus, electronic,
            settlements ?? new[] { new Rules.Settlement(9001, 1230m, 1230m, 0, Duplicate) },
            payments ?? new[] { new Rules.Payment(31, DocumentDatesRules.Deferred, 1230m, false) },
            corrections,
            linked ?? Array.Empty<Rules.LinkedDocument>(),
            bookingStatus, sendStatus,
            new[]
            {
                new Rules.DatedField("DataWprowadzenia", new DateTime(2026, 12, 3)),
                new Rules.DatedField("DataWydaniaWystawienia", new DateTime(2026, 12, 3)),
                new Rules.DatedField("DataSprzedazy", new DateTime(2026, 12, 2)),
            },
            subiektLock, accountingLock, lockUnreadable);

    private static DocumentPartyRequest Request(
        string? role = "buyer",
        int? contractorId = Kept,
        int? expectedContractorId = Duplicate,
        string? expectedNumber = "FS 15/12/2026",
        bool validateOnly = false,
        Dictionary<string, JsonElement>? unknown = null) =>
        new()
        {
            Role = role,
            ContractorId = contractorId,
            ExpectedContractorId = expectedContractorId,
            ExpectedNumber = expectedNumber,
            ValidateOnly = validateOnly,
            UnknownFields = unknown,
        };

    private static Rules.Contractor Card(int id = Kept, bool active = true, bool oneTime = false, bool undefined = false) =>
        new(id, "K0502", "Kowalski Sp. z o.o.", "5260000005", active, oneTime, undefined);

    private static Rules.Content Content(
        decimal net = 1000m,
        decimal gross = 1230m,
        string? currency = "PLN",
        byte? invoiceForm = 0,
        bool split = false,
        int? delivery = 3,
        IReadOnlyList<Rules.Line>? lines = null,
        IReadOnlyList<Rules.PaymentTerms>? payments = null) =>
        new(net, gross, gross, currency, Guid.Parse("8b5a3a8e-0000-0000-0000-000000000001"), "Krajowa", 1, true, split,
            invoiceForm, delivery,
            lines ?? new[] { new Rules.Line(71, 2m, 500m, 615m, 1000m, 1230m, "23") },
            payments ?? new[] { new Rules.PaymentTerms(31, DocumentDatesRules.Deferred, 1230m, new DateTime(2026, 12, 17)) });

    // ---- How Nexo reads each role (DokumentPodmiotExtensions._getters) ----

    [Fact]
    public void TheFirstRoleOfEachSymbolIsTheMainContractor()
    {
        var onlyMain = new Rules.PartyFields(77, null, null, null, null, null, null);
        foreach (var symbol in Rules.SupportedSymbols)
        {
            var main = Rules.Party(symbol, Rules.MainRole(symbol), onlyMain);
            Assert.Equal(77, main.ContractorId);
            Assert.Equal("Podmiot", main.Source);
        }

        Assert.Equal(Rules.Buyer, Rules.MainRole("FS"));
        Assert.Equal(Rules.Recipient, Rules.MainRole("WZ"));
        Assert.Equal(Rules.Seller, Rules.MainRole("FZ"));
        Assert.Equal(Rules.Supplier, Rules.MainRole("PZ"));
    }

    [Fact]
    public void AnFsRecipientIsTheBuyerUntilItHasItsOwn()
    {
        Assert.Equal(new Rules.RoleParty(Rules.Recipient, Duplicate, "Podmiot"), Rules.Party("FS", Rules.Recipient, FsFields()));
        Assert.Equal(new Rules.RoleParty(Rules.Recipient, 700, "Odbiorca"), Rules.Party("FS", Rules.Recipient, FsFields(recipient: 700)));
        Assert.Equal(new Rules.RoleParty(Rules.Payer, Duplicate, "Platnik"), Rules.Party("FS", Rules.Payer, FsFields()));
        Assert.Equal(new Rules.RoleParty(Rules.Payer, null, null), Rules.Party("FS", Rules.Payer, FsFields(payer: null)));
        Assert.Equal(new Rules.RoleParty(Rules.Seller, OwnCompany, "MojaFirma"), Rules.Party("FS", Rules.Seller, FsFields()));
        Assert.Equal(new Rules.RoleParty(Rules.Supplier, OwnCompany, "MojaFirma"), Rules.Party("FS", Rules.Supplier, FsFields()));
    }

    [Fact]
    public void AnFzSellerIsItsContractorAndItsSupplierFallsBackToIt()
    {
        var fz = new Rules.PartyFields(602, null, null, null, null, OwnCompany, null);
        Assert.Equal(602, Rules.Party("FZ", Rules.Seller, fz).ContractorId);
        Assert.Equal(new Rules.RoleParty(Rules.Supplier, 602, "Podmiot"), Rules.Party("FZ", Rules.Supplier, fz));
        Assert.Equal(new Rules.RoleParty(Rules.Supplier, 650, "Dostawca"), Rules.Party("FZ", Rules.Supplier, fz with { Supplier = 650 }));
        Assert.Equal(OwnCompany, Rules.Party("FZ", Rules.Buyer, fz).ContractorId);
        Assert.Equal(OwnCompany, Rules.Party("FZ", Rules.Recipient, fz).ContractorId);
    }

    [Fact]
    public void APzSupplierIsItsContractorAndItsSellerFallsBackToIt()
    {
        var pz = new Rules.PartyFields(602, null, null, null, null, OwnCompany, null);
        Assert.Equal(602, Rules.Party("PZ", Rules.Supplier, pz).ContractorId);
        Assert.Equal(new Rules.RoleParty(Rules.Seller, 602, "Podmiot"), Rules.Party("PZ", Rules.Seller, pz));
        Assert.Equal(new Rules.RoleParty(Rules.Seller, 660, "NabywcaSprzedawca"), Rules.Party("PZ", Rules.Seller, pz with { Other = 660 }));
        Assert.Equal(OwnCompany, Rules.Party("PZ", Rules.Recipient, pz).ContractorId);
    }

    [Theory]
    [InlineData((byte)0, 660, 501, 1)]
    [InlineData((byte)1, 501, 501, 660)]
    public void AWzReadsItsOtherPartyByItsRole(byte otherRole, int buyer, int recipient, int seller)
    {
        var wz = new Rules.PartyFields(Duplicate, null, 660, otherRole, null, OwnCompany, Duplicate);
        Assert.Equal(buyer, Rules.Party("WZ", Rules.Buyer, wz).ContractorId);
        Assert.Equal(recipient, Rules.Party("WZ", Rules.Recipient, wz).ContractorId);
        Assert.Equal(seller, Rules.Party("WZ", Rules.Seller, wz).ContractorId);
        Assert.Equal(Duplicate, Rules.Party("WZ", Rules.Payer, wz).ContractorId);
        Assert.Equal(OwnCompany, Rules.Party("WZ", Rules.Supplier, wz).ContractorId);
    }

    [Fact]
    public void AWzWithoutTheOtherPartysRoleHasItsRecipientAsBuyer()
    {
        var wz = new Rules.PartyFields(Duplicate, null, 660, null, null, OwnCompany, null);
        Assert.Equal(new Rules.RoleParty(Rules.Buyer, Duplicate, "Podmiot"), Rules.Party("WZ", Rules.Buyer, wz));
        Assert.Equal(OwnCompany, Rules.Party("WZ", Rules.Seller, wz).ContractorId);
    }

    [Fact]
    public void RolesFollowNexosTablePerSymbol()
    {
        Assert.Equal(Rules.AllRoles, Rules.Roles("FS"));
        Assert.Equal(Rules.AllRoles, Rules.Roles("WZ"));
        Assert.Equal(new[] { Rules.Seller, Rules.Buyer, Rules.Recipient, Rules.Supplier }, Rules.Roles("FZ"));
        Assert.Equal(new[] { Rules.Seller, Rules.Buyer, Rules.Recipient, Rules.Supplier }, Rules.Roles("PZ"));
        Assert.Empty(Rules.Roles("PA"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Rules.Party("FZ", Rules.Payer, FsFields()));
        Assert.Equal(new Dictionary<string, int?>
        {
            [Rules.Seller] = OwnCompany, [Rules.Buyer] = Duplicate, [Rules.Recipient] = Duplicate, [Rules.Supplier] = OwnCompany, [Rules.Payer] = Duplicate,
        }, Rules.Effective("FS", FsFields()));
    }

    // ---- The request ----

    [Fact]
    public void ACompleteRequestPasses()
    {
        Assert.Empty(Rules.CheckRequest(Request()));
        Assert.Empty(Rules.CheckRequest(Request(expectedContractorId: null, expectedNumber: null, validateOnly: true)));
    }

    [Fact]
    public void ASaveNeedsTheCurrentCardAndNumber()
    {
        var errors = Rules.CheckRequest(Request(expectedContractorId: null, expectedNumber: null));

        Assert.Contains(errors, e => e.StartsWith("expectedContractorId: required to save", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("expectedNumber: required to save", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "role: required")]
    [InlineData(" ", "role: required")]
    [InlineData("nabywca", "role: \"nabywca\" is not a party role")]
    [InlineData("owner", "role: \"owner\" is not a party role")]
    public void AMissingOrUnknownRoleIsRefused(string? role, string message)
    {
        Assert.Contains(Rules.CheckRequest(Request(role: role)), e => e.StartsWith(message, StringComparison.Ordinal));
    }

    [Fact]
    public void ARoleIsReadWithoutCaseOrSpaces()
    {
        Assert.Equal(Rules.Buyer, Rules.NormalizeRole(" Buyer "));
        Assert.Equal(Rules.Seller, Rules.NormalizeRole("SELLER"));
        Assert.Null(Rules.NormalizeRole("platnik"));
        Assert.Empty(Rules.CheckRequest(Request(role: "Payer")));
    }

    [Fact]
    public void TheTargetCardMustBeACardOtherThanTheCurrentOne()
    {
        Assert.Contains("contractorId: required (the contractor card the role moves to).", Rules.CheckRequest(Request(contractorId: null)));
        Assert.Contains("contractorId: must be a contractor card id (above 0).", Rules.CheckRequest(Request(contractorId: 0)));
        Assert.Contains("expectedContractorId: must be a contractor card id (above 0).", Rules.CheckRequest(Request(expectedContractorId: -1)));
        Assert.Contains("contractorId: it is expectedContractorId; nothing would change.", Rules.CheckRequest(Request(expectedContractorId: Kept)));
    }

    [Fact]
    public void ABlankOrLongNumberIsRefused()
    {
        Assert.Contains("expectedNumber: must not be blank.", Rules.CheckRequest(Request(expectedNumber: "  ")));
        Assert.Contains($"expectedNumber: at most {Rules.MaxNumberLength} characters.", Rules.CheckRequest(Request(expectedNumber: new string('1', 65))));
    }

    [Fact]
    public void AFieldTheEndpointDoesNotApplyIsRefused()
    {
        var unknown = new Dictionary<string, JsonElement> { ["customerNIP"] = JsonDocument.Parse("\"5260000000\"").RootElement };

        var error = Assert.Single(Rules.CheckRequest(Request(unknown: unknown)));
        Assert.StartsWith("customerNIP: not applied by this endpoint (fields: role, contractorId, expectedContractorId", error);
    }

    // ---- Symbols and roles ----

    [Fact]
    public void AnFzContractorIsItsSellerNotItsSupplier()
    {
        Assert.Null(Rules.CheckRole(130001, "FZ", "FZ 1/12/2026", Rules.Seller));
        var error = Rules.CheckRole(130001, "FZ", "FZ 1/12/2026", Rules.Supplier);
        Assert.Contains("the invoice's contractor is the seller (Nexo: UstawSprzedawceWedlugId)", error);
        Assert.Contains("Send role \"seller\"", error);
    }

    [Fact]
    public void APzContractorIsItsSupplier()
    {
        Assert.Null(Rules.CheckRole(140001, "PZ", "PZ 1/12/2026", Rules.Supplier));
        Assert.Contains("Send role \"supplier\"", Rules.CheckRole(140001, "PZ", "PZ 1/12/2026", Rules.Seller));
    }

    [Fact]
    public void OnlyTheListedRolesAndSymbolsChange()
    {
        Assert.Contains("the seller of a FS is not changed by this endpoint; it changes buyer, recipient, payer",
            Rules.CheckRole(120001, "FS", "FS 15/12/2026", Rules.Seller));
        Assert.Contains("only FS, WZ, FZ, PZ are changed by this endpoint", Rules.CheckRole(1, "PA", "PA 1/12/2026", Rules.Buyer));
        Assert.Contains("a correction (KFS) is not changed here", Rules.CheckRole(1, "KFS", "KFS 1/12/2026", Rules.Buyer));
        Assert.Null(Rules.CheckRole(1, "WZ", "WZ 1/12/2026", Rules.Payer));
    }

    // ---- The document ----

    [Fact]
    public void AnUnsettledUnbookedUnlinkedFsPasses()
    {
        Assert.Empty(Rules.CheckDocument(Fs(), Rules.Buyer, NoBranches));
        Assert.Empty(Rules.CheckDocument(Fs(), Rules.Buyer, new[] { "DMs" }));
    }

    [Fact]
    public void ADocumentOfAnotherBranchIsNotNamed()
    {
        var error = Assert.Single(Rules.CheckDocument(Fs(canceled: true), Rules.Buyer, new[] { "IT" }));
        Assert.Equal(RequestBranch.NotAccessible("documentId", 120001), error);
    }

    [Fact]
    public void ACancelledDocumentIsRefused()
    {
        Assert.Contains("documentId 120001 (FS 15/12/2026): it is cancelled.", Rules.CheckDocument(Fs(canceled: true), Rules.Buyer, NoBranches));
    }

    [Fact]
    public void AnInvoiceInKsefKeepsItsParties()
    {
        Assert.Contains(Rules.CheckDocument(Fs(ksefNumber: "5260000000-20261203-ABCDEF"), Rules.Buyer, NoBranches),
            e => e.Contains("it has KSeF number 5260000000-20261203-ABCDEF", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Fs(ksefStatus: "WTrakcieWysylania"), Rules.Buyer, NoBranches),
            e => e.Contains("its KSeF status is WTrakcieWysylania", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Fs(electronic: 1), Rules.Buyer, NoBranches),
            e => e.Contains("Nexo holds 1 e-invoice(s) for it (DokumentElektroniczny)", StringComparison.Ordinal));
    }

    [Fact]
    public void ASettledDocumentKeepsItsContractor()
    {
        var partly = Rules.CheckDocument(Fs(settlements: new[] { new Rules.Settlement(9001, 1230m, 230m, 0, Duplicate) }), Rules.Buyer, NoBranches);
        Assert.Contains(partly, e => e.Contains("settlement 9001 is already settled (fully or in part: 1000.00 of 1230.00)", StringComparison.Ordinal));

        var entries = Rules.CheckDocument(Fs(settlements: new[] { new Rules.Settlement(9001, 1230m, 1230m, 1, Duplicate) }), Rules.Buyer, NoBranches);
        Assert.Contains(entries, e => e.Contains("settlement 9001 is already settled", StringComparison.Ordinal));
    }

    [Fact]
    public void APaidDocumentKeepsItsContractor()
    {
        var cash = Rules.CheckDocument(Fs(payments: new[] { new Rules.Payment(32, 1, 1230m, false) }), Rules.Buyer, NoBranches);
        Assert.Contains(cash, e => e.Contains("payment 32 is not deferred (RodzajPlatnosci 1)", StringComparison.Ordinal));

        var flow = Rules.CheckDocument(Fs(payments: new[] { new Rules.Payment(33, DocumentDatesRules.Deferred, 1230m, true) }), Rules.Buyer, NoBranches);
        Assert.Contains(flow, e => e.Contains("payment 33 has a finance document (PrzeplywFinansowy)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData((byte)3, true)]
    [InlineData((byte)4, true)]
    [InlineData((byte)5, true)]
    [InlineData((byte)2, false)]
    public void ABookedDocumentKeepsItsContractor(byte status, bool refused)
    {
        var errors = Rules.CheckDocument(Fs(bookingStatus: status), Rules.Buyer, NoBranches);
        Assert.Equal(refused, errors.Any(e => e.Contains($"DokumentDoKsiegowania.StatusKsiegowy {status}", StringComparison.Ordinal)));
    }

    [Fact]
    public void ADocumentWithAnyDateInTheLockedPeriodIsRefused()
    {
        var errors = Rules.CheckDocument(Fs(subiektLock: new DateTime(2026, 12, 2)), Rules.Buyer, NoBranches);

        var error = Assert.Single(errors);
        Assert.Contains("its DataSprzedazy 2026-12-02 is in a locked period (Nexo's period lock is 2026-12-02)", error);
        Assert.Empty(Rules.CheckDocument(Fs(subiektLock: new DateTime(2026, 12, 1)), Rules.Buyer, NoBranches));
        Assert.Contains(Rules.CheckDocument(Fs(lockUnreadable: true), Rules.Buyer, NoBranches),
            e => e.Contains("Nexo's period lock (BlokadaOkresowObrachunkowych) could not be read", StringComparison.Ordinal));
    }

    [Fact]
    public void ACorrectedOrLinkedDocumentIsRefusedAndTheLinksListed()
    {
        Assert.Contains(Rules.CheckDocument(Fs(corrections: 1), Rules.Buyer, NoBranches),
            e => e.Contains("it has 1 correction(s)", StringComparison.Ordinal));

        var linked = new[] { new Rules.LinkedDocument(120002, "WZ", "WZ 40/12/2026", DocumentLinks.Related) };
        var error = Assert.Single(Rules.CheckDocument(Fs(linked: linked), Rules.Buyer, NoBranches));
        Assert.Contains("it is linked to WZ 40/12/2026 (id 120002, related)", error);
    }

    [Fact]
    public void EveryRefusalIsListedAtOnce()
    {
        var errors = Rules.CheckDocument(
            Fs(canceled: true, ksefNumber: "X", bookingStatus: 4, corrections: 2, subiektLock: new DateTime(2026, 12, 31)),
            Rules.Buyer, NoBranches);

        Assert.True(errors.Count >= 6, string.Join(" | ", errors));
    }

    [Fact]
    public void AnUnsupportedRoleIsTheOnlyRefusal()
    {
        var error = Assert.Single(Rules.CheckDocument(Fs(symbol: "FZ", canceled: true), Rules.Supplier, NoBranches));
        Assert.Contains("Send role \"seller\"", error);
    }

    [Theory]
    [InlineData("DoWyslaniaNieWygenerowano", false)]
    [InlineData("NieDotyczy", false)]
    [InlineData("NiePodlegaWysylce", false)]
    [InlineData("DoWyslania", true)]
    [InlineData("Wyslano", true)]
    [InlineData("PrzyjetoWKsef", true)]
    [InlineData("NiezgodneZeSchematem", true)]
    [InlineData("Nieokreslony", true)]
    public void OnlyAnInvoiceWithNoGeneratedEInvoicePasses(string status, bool refused)
    {
        var errors = Rules.CheckDocument(Fs(ksefStatus: status), Rules.Buyer, NoBranches);

        Assert.Equal(refused, errors.Any(e => e.Contains($"its KSeF status is {status}", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheKsefStatusesThatPassAreNexosOwn()
    {
        var names = Enum.GetNames(typeof(InsERT.Moria.Dokumenty.Logistyka.StatusKSeF));

        Assert.All(Rules.PassingKsefStatuses, status => Assert.Contains(status, names));
    }

    [Fact]
    public void AnUnreadableKsefStatusIsRefused()
    {
        Assert.Contains(Rules.CheckDocument(Fs(ksefStatus: null), Rules.Buyer, NoBranches),
            e => e.Contains("its KSeF status (KSeFExtensions.StatusKSeF) could not be read", StringComparison.Ordinal));
    }

    [Fact]
    public void ADeletedOrLinkedEInvoiceOrAnOfflineFormIsRefused()
    {
        Assert.Contains(Rules.CheckDocument(Fs() with { DeletedElectronicDocuments = 1 }, Rules.Buyer, NoBranches),
            e => e.Contains("1 deleted e-invoice(s) of it (DaneUsunietychDokumentowElektronicznych)", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Fs() with { ElectronicDocumentLink = true }, Rules.Buyer, NoBranches),
            e => e.Contains("it is linked to an e-invoice (PowiazanieZDokumentemElektronicznym", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Fs() with { ManualElectronicDocument = true }, Rules.Buyer, NoBranches),
            e => e.Contains("ReczniePowiazanyDokumentElektroniczny", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Fs() with { OfflineInvoiceForm = true }, Rules.Buyer, NoBranches),
            e => e.Contains("its invoice form is offline or emergency KSeF (KSEFOffline, KSEFAwaryjna)", StringComparison.Ordinal));
    }

    [Fact]
    public void ASettlementTiedToAnythingElseKeepsItsContractor()
    {
        var tied = new Rules.Settlement(9001, 1230m, 1230m, 0, Duplicate)
        {
            Attachments = new[] { "a bank order (DyspozycjaBankowa)", "2 accounting document line(s) (PozycjeDokumentowKsiegowych)" },
        };

        var error = Assert.Single(Rules.CheckDocument(Fs(settlements: new[] { tied }), Rules.Buyer, NoBranches));
        Assert.Contains("settlement 9001 is tied to a bank order (DyspozycjaBankowa), 2 accounting document line(s)", error);
    }

    [Fact]
    public void LinksThatCannotBeReadOrListedAreRefused()
    {
        Assert.Contains(Rules.CheckDocument(Fs() with { LinksUnreadable = true }, Rules.Buyer, NoBranches),
            e => e.Contains("its linked documents could not be read", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Fs() with { LinkCount = 1 }, Rules.Buyer, NoBranches),
            e => e.Contains("it is linked to 1 document(s) Nexo keeps a link to", StringComparison.Ordinal));

        // A WZ points to its FS through DokumentPowiazany.
        var wz = Fs(symbol: "WZ", linked: new[] { new Rules.LinkedDocument(120001, "FS", "FS 15/12/2026", Rules.LinkedTo) }) with { LinkCount = 1 };
        Assert.Contains("it is linked to FS 15/12/2026 (id 120001, linked-to)", Assert.Single(Rules.CheckDocument(wz, Rules.Recipient, NoBranches)));
    }

    [Theory]
    [InlineData(Rules.Automatic)]
    [InlineData(Rules.AutomaticOf)]
    [InlineData(Rules.WarehouseDocument)]
    [InlineData(Rules.AddsCostTo)]
    [InlineData(Rules.CostAddedBy)]
    public void TheLinksNexoCascadesOverRefuseAPartyChange(string relation)
    {
        // Gate B of #123 (M1): the shared link reader lists these too, and PUT party (#120) refuses them as any other link.
        var fs = Fs(linked: new[] { new Rules.LinkedDocument(120005, "WZ", "WZ 41/12/2026", relation) }) with { LinkCount = 1 };
        Assert.Contains(Rules.CheckDocument(fs, Rules.Buyer, NoBranches),
            e => e.Contains($"it is linked to WZ 41/12/2026 (id 120005, {relation})", StringComparison.Ordinal));
    }

    [Fact]
    public void APartyChangeReadsTheSharedLinkReaders()
    {
        // The party writer counts every link ReadLinks counts (also the counted-only ones: correction notes, a sale pickup),
        // and checks Nexo's copy with the same CopyLinks as cancel and delete.
        var path = System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs");
        var code = File.ReadAllText(path);
        Assert.Contains("var links = ReadLinks(sfera, id);", code);
        Assert.Contains("LinkCount = links?.Count ?? 0,", code);
        Assert.Contains("errors.AddRange(CopyLinks(data, name, logger));", code);
    }

    [Fact]
    public void AnExportedVatFileIsAWarning()
    {
        var name = "documentId 120001 (FS 15/12/2026)";
        Assert.Contains(Rules.Warnings(Fs() with { VatFiles = new[] { "JPK_V7M 2026-12-01–2026-12-31 (id 5, exported)" } }),
            w => w.StartsWith($"{name}: JPK_V7M 2026-12-01–2026-12-31 (id 5, exported) already covers its dates", StringComparison.Ordinal));
        Assert.Contains(Rules.Warnings(Fs() with { VatFilesUnreadable = true }),
            w => w.Contains("the JPK_V7 files could not be read", StringComparison.Ordinal));
        Assert.Empty(Rules.Warnings(Fs()));
    }

    // ---- The target card ----

    [Fact]
    public void TheTargetMustBeAnActiveRegularCard()
    {
        Assert.Empty(Rules.CheckTarget(Card(), Kept));
        Assert.Equal("contractorId: there is no contractor card 502.", Assert.Single(Rules.CheckTarget(null, Kept)));
        Assert.Contains("is inactive; Nexo does not put an inactive card on a document (PodmiotJestNieaktywny)",
            Assert.Single(Rules.CheckTarget(Card(active: false), Kept)));
        Assert.Contains("is Nexo's undefined contractor (Nieokreslony)", Assert.Single(Rules.CheckTarget(Card(undefined: true), Kept)));
        Assert.Contains("is a one-time card (Jednorazowy)", Assert.Single(Rules.CheckTarget(Card(oneTime: true), Kept)));
        Assert.Equal("contractor 502 (K0502, Kowalski Sp. z o.o.)", Rules.Label(Card()));
    }

    private static Rules.Contractor Other(int id = Duplicate, string? nip = "5260000005") =>
        new(id, "K0501", "Kowalski (duplikat)", nip, true, false, false);

    [Fact]
    public void ADuplicateCardOfTheSameTaxpayerPasses()
    {
        Assert.Empty(Rules.CheckSameTaxpayer("FS", Rules.Buyer, Duplicate, Other(nip: "PL 526-000-00-05"), Card()));
    }

    [Fact]
    public void AnotherTaxpayerIsOutOfScope()
    {
        var fs = Assert.Single(Rules.CheckSameTaxpayer("FS", Rules.Buyer, Duplicate, Other(nip: "7770000005"), Card()));
        Assert.Contains("contractor 502 (K0502, Kowalski Sp. z o.o.) has NIP 5260000005, contractor 501 (K0501, Kowalski (duplikat)) " +
                        "(the buyer now) has NIP 7770000005", fs);
        Assert.Contains("issue a correction invoice (KFS); that is out of scope here", fs);

        var fz = Assert.Single(Rules.CheckSameTaxpayer("FZ", Rules.Seller, 602, Other(602, "7770000005"), Card()));
        Assert.Contains("A different seller is another supplier's invoice", fz);
    }

    [Fact]
    public void AnEmptyNipOrRoleOrAnUnreadableCardIsRefused()
    {
        Assert.Contains("contractor 501 (K0501, Kowalski (duplikat)) has no NIP",
            Assert.Single(Rules.CheckSameTaxpayer("FS", Rules.Buyer, Duplicate, Other(nip: " - "), Card())));
        Assert.Contains("the recipient is empty",
            Assert.Single(Rules.CheckSameTaxpayer("FS", Rules.Recipient, null, null, Card())));
        Assert.Contains("contractor 501, the buyer now, could not be read",
            Assert.Single(Rules.CheckSameTaxpayer("FS", Rules.Buyer, Duplicate, null, Card())));
    }

    [Fact]
    public void ThePrintedNipMustStayAndOtherPrintedDataIsReported()
    {
        var before = new Rules.Printed(Duplicate, "Kowalski Sp. z o.o.", "526-000-00-00", "ul. Długa 1, 00-001 Warszawa");

        var same = Rules.CheckPrinted("FS", before, before with { ContractorId = Kept, Nip = "5260000000" });
        Assert.Empty(same.Errors);
        Assert.Empty(same.Warnings);

        var moved = Rules.CheckPrinted("FS", before, before with { Name = "Kowalski Spółka z o.o.", Address = "ul. Krótka 2, 00-002 Warszawa" });
        Assert.Empty(moved.Errors);
        Assert.Contains("name \"Kowalski Sp. z o.o.\" → \"Kowalski Spółka z o.o.\"; address \"ul. Długa 1, 00-001 Warszawa\" → " +
                        "\"ul. Krótka 2, 00-002 Warszawa\"", Assert.Single(moved.Warnings));

        var other = Rules.CheckPrinted("FS", before, before with { Nip = "7770000000" });
        Assert.Contains("Nexo would print NIP 7770000000 instead of 526-000-00-00", Assert.Single(other.Errors));
    }

    [Theory]
    [InlineData("5260000005", true)]
    [InlineData("PL5260000005", true)]
    [InlineData("DE123456789", true)]
    [InlineData("EL123456789", true)]
    [InlineData("ATU12345678", true)]
    [InlineData("5260000000", false)]
    [InlineData("1111111111", false)]
    [InlineData("0000000000", false)]
    [InlineData("BRAK", false)]
    [InlineData("DEBRAK", false)]
    [InlineData("PL12345", false)]
    [InlineData("US123456789", false)]
    [InlineData("", false)]
    public void ATaxIdMustBeAValidNipOrAnEuVatNumber(string nip, bool plausible)
    {
        Assert.Equal(plausible, Rules.IsPlausibleTaxId(CustomerNipRules.Normalize(nip)));
    }

    [Fact]
    public void TheSameButImplausibleNipIsRefused()
    {
        foreach (var nip in new[] { "BRAK", "5260000000", "1111111111" })
        {
            var error = Assert.Single(Rules.CheckSameTaxpayer("FS", Rules.Buyer, Duplicate, Other(nip: nip), Card() with { Nip = nip }));
            Assert.Contains($"both have NIP \"{nip}\", which is neither a Polish NIP with a valid check digit nor an EU VAT number", error);
        }

        Assert.Empty(Rules.CheckSameTaxpayer("FZ", Rules.Seller, 602, Other(602, "DE 123 456 789"), Card() with { Nip = "DE123456789" }));
    }

    [Fact]
    public void ThePrintedRecipientAndPayerKeepTheirNip()
    {
        var recipient = new Rules.Printed(Duplicate, "Kowalski Magazyn", "5260000005", "ul. Polna 3, 00-003 Warszawa");

        var same = Rules.CheckPrinted("FS", recipient, recipient with { ContractorId = Kept }, Rules.RecipientPrinted);
        Assert.Empty(same.Errors);
        Assert.Empty(same.Warnings);

        var other = Rules.CheckPrinted("FS", recipient, recipient with { Nip = "7770000005" }, Rules.RecipientPrinted);
        Assert.Contains("Nexo would print the recipient's NIP 7770000005 instead of 5260000005 (OdbiorcaWybrany)", Assert.Single(other.Errors));

        var gone = Rules.CheckPrinted("FS", recipient, null, Rules.RecipientPrinted);
        Assert.Contains("Nexo would no longer print its recipient \"Kowalski Magazyn\" (OdbiorcaWybrany)", Assert.Single(gone.Errors));

        var appears = Rules.CheckPrinted("FS", null, recipient, Rules.RecipientPrinted);
        Assert.Empty(appears.Errors);
        Assert.Contains("it would print a recipient it did not print before (OdbiorcaWybrany): \"Kowalski Magazyn\"", Assert.Single(appears.Warnings));

        Assert.Empty(Rules.CheckPrinted("FS", null, null, Rules.PayerPrinted).Errors);

        var payer = new Rules.Printed(Duplicate, "Kowalski Sp. z o.o.", "526-000-00-05", "ul. Długa 1, 00-001 Warszawa");
        var renamed = Rules.CheckPrinted("FS", payer, payer with { Name = "Kowalski Spółka z o.o." }, Rules.PayerPrinted);
        Assert.Empty(renamed.Errors);
        Assert.Contains("the printed payer (Platnik) data changes: name \"Kowalski Sp. z o.o.\" → \"Kowalski Spółka z o.o.\"",
            Assert.Single(renamed.Warnings));
        Assert.Contains("Nexo would print the payer's NIP 7770000005 instead of 526-000-00-05 (Platnik)",
            Assert.Single(Rules.CheckPrinted("FS", payer, payer with { Nip = "7770000005" }, Rules.PayerPrinted).Errors));

        // The main contractor is always printed: no record after the change is another NIP.
        Assert.Contains("Nexo would print NIP (none) instead of 526-000-00-05 (PodmiotWybrany)",
            Assert.Single(Rules.CheckPrinted("FS", payer, null).Errors));
    }

    [Fact]
    public void AClearedBankAccountIsTakenFromTheNewCardByNumber()
    {
        const string account = "61109010140000071219812874";
        var accounts = new[]
        {
            new Rules.BankAccount(12, false, account),
            new Rules.BankAccount(14, true, "27114020040000300201355387"),
            new Rules.BankAccount(15, true, account),
            new Rules.BankAccount(13, true, account),
        };

        var kept = Rules.KeepCustomerAccount("FZ", account, stillSet: false, Kept, accounts);
        Assert.Equal(13, kept.AccountId);
        Assert.Null(kept.Error);
        Assert.Contains("the bridge puts back the same number from contractor 502 (account 13)", kept.Warning);
        Assert.Equal(new Rules.AccountChoice(null, null), Rules.KeepCustomerAccount("FZ", account, stillSet: true, Kept, accounts));
        Assert.Equal(new Rules.AccountChoice(null, null), Rules.KeepCustomerAccount("FZ", null, stillSet: false, Kept, accounts));

        var missing = Rules.KeepCustomerAccount("FZ", account, stillSet: false, Kept, accounts.Take(2));
        Assert.Null(missing.AccountId);
        Assert.Contains("contractor 502 has no active account with that number. Add account 61********************2874 to card 502 " +
                        "first (Subiekt or PUT /api/customers/502 bankAccount), then retry", missing.Error);

        Assert.Contains("an account without a number cannot be found on the new card",
            Rules.KeepCustomerAccount("FZ", "(account 7 without a number)", stillSet: false, Kept, accounts).Error);
        Assert.Contains("names no main contractor",
            Rules.KeepCustomerAccount("FZ", account, stillSet: false, null, accounts).Error);

        Assert.Equal(account, Rules.AccountKey("PL 61 1090 1014 0000 0712 1981 2874"));
        Assert.Equal("(none)", Rules.MaskAccount(null));
        Assert.Equal("****", Rules.MaskAccount("1234"));
    }

    [Fact]
    public void ALiabilityRepaidByBankToTheOldCardsAccountIsRefused()
    {
        var liability = new Rules.Settlement(9001, 1230m, 1230m, 0, Duplicate)
        {
            RepaymentAccount = 77, RepaymentAccountOwner = Duplicate, RepaymentAccountNumber = "61 1090 1014 0000 0712 1981 2874",
            RepaymentMethod = 2, Kind = Rules.LiabilityKind,
        };

        var error = Assert.Single(Rules.CheckRepaymentAccounts("FZ", new[] { liability }, Kept));
        Assert.Contains("settlement 9001 is a liability repaid by bank to account 61********************2874 of contractor 501", error);
        Assert.Contains("Nexo clears that account when the settlement moves to contractor 502", error);
        Assert.Single(Rules.CheckRepaymentAccounts("FZ", new[] { liability with { RepaymentMethod = 3 } }, Kept));
        Assert.Single(Rules.CheckRepaymentAccounts("FZ", new[] { liability with { RepaymentAccountOwner = null } }, Kept));

        foreach (var kept in new[]
                 {
                     liability with { Kind = 1 },
                     liability with { Kind = null },
                     liability with { RepaymentMethod = 1 },
                     liability with { RepaymentMethod = 4 },
                     liability with { RepaymentAccount = null },
                     liability with { RepaymentAccountOwner = Kept },
                     liability with { ContractorId = Kept },
                 })
        {
            Assert.Empty(Rules.CheckRepaymentAccounts("FZ", new[] { kept }, Kept));
        }
    }

    [Fact]
    public void TheRepaymentValuesAreNexosOwn()
    {
        Assert.Equal(Rules.LiabilityKind, (byte)InsERT.Moria.Rozrachunki.TypRozrachunku.Zobowiazanie);
        Assert.Equal(
            new[] { (byte)InsERT.Moria.Rozrachunki.SposobRozliczaniaRozrachunku.OperacjaBankowa, (byte)InsERT.Moria.Rozrachunki.SposobRozliczaniaRozrachunku.DyspozycjaBankowa },
            Rules.BankRepaymentMethods);
    }

    [Fact]
    public void AWrongNumberIsAConflictEvenWhenTheRoleNamesTheCardAlready()
    {
        var conflict = Assert.Single(Rules.CheckExpectedNumber(Fs(), Request(expectedNumber: "FS 16/12/2026")));
        Assert.Contains("expectedNumber: documentId 120001 (FS 15/12/2026) has number FS 15/12/2026, not FS 16/12/2026", conflict);
        Assert.Empty(Rules.CheckExpectedNumber(Fs(), Request(expectedNumber: "fs 15/12/2026")));
    }

    // ---- What the client expects ----

    [Fact]
    public void AnotherNumberOrCardIsAConflict()
    {
        Assert.Empty(Rules.CheckExpected(Fs(), Request(expectedNumber: "fs 15/12/2026 "), Rules.Buyer, Duplicate));

        var conflicts = Rules.CheckExpected(Fs(), Request(expectedNumber: "FS 16/12/2026", expectedContractorId: 777), Rules.Buyer, Duplicate);
        Assert.Equal(2, conflicts.Count);
        Assert.Contains("expectedNumber: documentId 120001 (FS 15/12/2026) has number FS 15/12/2026, not FS 16/12/2026", conflicts[0]);
        Assert.Contains("expectedContractorId: the buyer of documentId 120001 (FS 15/12/2026) is contractor 501, not contractor 777", conflicts[1]);
    }

    [Fact]
    public void ARetryAfterTheSaveIsAlreadyApplied()
    {
        Assert.True(Rules.IsAlreadyApplied(Kept, Kept));
        Assert.False(Rules.IsAlreadyApplied(Duplicate, Kept));
        Assert.False(Rules.IsAlreadyApplied(null, Kept));
    }

    [Fact]
    public void TheAccountingOfficeAndLockAreWarnings()
    {
        Assert.Empty(Rules.Warnings(Fs()));
        Assert.Contains("was already sent to the accounting office", Assert.Single(Rules.Warnings(Fs(sendStatus: DocumentDatesRules.SentToOffice))));
        Assert.Contains("on or before the accounting lock (2026-12-31)", Assert.Single(Rules.Warnings(Fs(accountingLock: new DateTime(2026, 12, 31)))));
    }

    // ---- Nexo's own reading and the change in memory ----

    [Fact]
    public void NexoMustReadTheRolesAsTheFactsDo()
    {
        var facts = Rules.Effective("FS", FsFields());
        Assert.Empty(Rules.CheckRoles("FS 15/12/2026", Rules.Roles("FS"), facts, facts, "the database"));

        var nexo = new Dictionary<string, int?>(facts) { [Rules.Recipient] = 700 };
        var error = Assert.Single(Rules.CheckRoles("FS 15/12/2026", Rules.Roles("FS"), facts, nexo, "the database"));
        Assert.Contains("Nexo reads its recipient as contractor 700, the database as contractor 501", error);
    }

    [Fact]
    public void ThePayerAndRecipientOfTheOldCardFollowTheBuyer()
    {
        var before = Rules.Effective("FS", FsFields());
        var after = Rules.Effective("FS", new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, Kept));

        var plan = Rules.CheckPlanned("FS 15/12/2026", Rules.Buyer, Duplicate, Kept, Rules.Roles("FS"), before, after);

        Assert.Empty(plan.Errors);
        Assert.Equal(new[] { Rules.Recipient, Rules.Payer }, plan.Followed);
        Assert.Contains("Nexo moves its payer from contractor 501 to contractor 502 with the buyer.", plan.Warnings[1]);
    }

    [Fact]
    public void AnEmptyPayerSetWithTheBuyerIsAWarning()
    {
        var before = Rules.Effective("FS", FsFields(payer: null));
        var after = Rules.Effective("FS", new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, Kept));

        var plan = Rules.CheckPlanned("FS 15/12/2026", Rules.Buyer, Duplicate, Kept, Rules.Roles("FS"), before, after);

        Assert.Empty(plan.Errors);
        Assert.Contains(plan.Warnings, w => w.Contains("its payer was empty; Nexo sets it to contractor 502", StringComparison.Ordinal));
    }

    [Fact]
    public void ARoleMovedToAThirdCardIsRefused()
    {
        // The new buyer's card names another payer (Podmiot.Platnik): Nexo takes it, which was not asked.
        var before = Rules.Effective("FS", FsFields());
        var after = Rules.Effective("FS", new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, 900));

        var plan = Rules.CheckPlanned("FS 15/12/2026", Rules.Buyer, Duplicate, Kept, Rules.Roles("FS"), before, after);

        var error = Assert.Single(plan.Errors);
        Assert.Contains("Nexo would also change its payer from contractor 501 to contractor 900, which was not asked", error);
    }

    [Fact]
    public void AnOwnRecipientMovedAwayIsRefused()
    {
        var before = Rules.Effective("FS", FsFields(recipient: 700, payer: 700));
        var after = Rules.Effective("FS", new Rules.PartyFields(Kept, 700, null, null, null, OwnCompany, Kept));

        var plan = Rules.CheckPlanned("FS 15/12/2026", Rules.Buyer, Duplicate, Kept, Rules.Roles("FS"), before, after);

        Assert.Contains("change its payer from contractor 700 to contractor 502", Assert.Single(plan.Errors));
    }

    [Fact]
    public void ABuyerSwitchedToTheHeadOfficeIsRefused()
    {
        var before = Rules.Effective("FS", FsFields());
        var after = Rules.Effective("FS", new Rules.PartyFields(800, null, null, null, null, OwnCompany, 800));

        var plan = Rules.CheckPlanned("FS 15/12/2026", Rules.Buyer, Duplicate, Kept, Rules.Roles("FS"), before, after);

        Assert.Contains(plan.Errors, e => e.Contains("Nexo set its buyer to contractor 800, not contractor 502", StringComparison.Ordinal));
    }

    [Fact]
    public void TheAmountsVatAndPaymentsMustNotMove()
    {
        Assert.Empty(Rules.ContentChanges("FS 15/12/2026", Content(), Content()));

        var repriced = Content(net: 980m, gross: 1205.40m,
            lines: new[] { new Rules.Line(71, 2m, 490m, 602.70m, 980m, 1205.40m, "23") },
            payments: new[] { new Rules.PaymentTerms(31, DocumentDatesRules.Deferred, 1205.40m, new DateTime(2026, 12, 31)) });
        var changes = Rules.ContentChanges("FS 15/12/2026", Content(), repriced);

        Assert.Contains(changes, c => c.Contains("its net value from 1000.00 to 980.00", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Contains("line 71 from 2 × 500.00 net", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Contains("payment 31 from kind 3, 1230.00, due 2026-12-17, form (none) to kind 3, 1205.40, due 2026-12-31, form (none)", StringComparison.Ordinal));
    }

    [Fact]
    public void TheInvoiceFormSplitPaymentAndLinesMustNotMove()
    {
        Assert.Contains(Rules.ContentChanges("FS", Content(), Content(invoiceForm: 1)), c => c.Contains("invoice form (FormaFaktury) from 0 to 1", StringComparison.Ordinal));
        Assert.Contains(Rules.ContentChanges("FS", Content(), Content(split: true)), c => c.Contains("split payment flag", StringComparison.Ordinal));
        Assert.Contains(Rules.ContentChanges("FS", Content(), Content(currency: "EUR")), c => c.Contains("currency from PLN to EUR", StringComparison.Ordinal));

        var replaced = Content(lines: new[] { new Rules.Line(72, 2m, 500m, 615m, 1000m, 1230m, "23") });
        var changes = Rules.ContentChanges("FS", Content(), replaced);
        Assert.Contains(changes, c => c.Contains("remove or replace line 71", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Contains("add line 2 × 500.00", StringComparison.Ordinal));
    }

    [Fact]
    public void ANewDeliveryMethodIsAWarning()
    {
        Assert.Empty(Rules.SideEffects("FS", Content(), Content()));
        Assert.Contains("delivery method (SposobDostawy) from 3 to 5", Assert.Single(Rules.SideEffects("FS", Content(), Content(delivery: 5))));
        Assert.Empty(Rules.ContentChanges("FS", Content(), Content(delivery: 5)));
    }

    [Fact]
    public void VatJpkRatesBankAccountAndPaymentFormMustStay()
    {
        var before = Content() with
        {
            TaxIdKind = 0, JpkProcedures = 0, JpkDocumentType = 0, VatExemptionReason = null, DocumentExchangeRate = 1m,
            VatExchangeRate = 1m, VatCalculation = 0, Intrastat = false, CustomerBankAccount = "61109010140000071219812874",
        };

        Assert.Empty(Rules.ContentChanges("FS", before, before));
        foreach (var (after, what) in new (Rules.Content, string)[]
                 {
                     (before with { TaxIdKind = 1 }, "tax id kind (IdentyfikatorPodatkowyKlienta)"),
                     (before with { JpkProcedures = 4 }, "JPK_V7 procedures (ProceduryJpkVat)"),
                     (before with { JpkDocumentType = 1 }, "JPK_V7 document type (TypDokumentuJpkVat)"),
                     (before with { VatExemptionReason = 3 }, "VAT exemption reason (PrzyczynaZwolnieniaVAT)"),
                     (before with { DocumentExchangeRate = 4.25m }, "exchange rate (KursWalutyDokumentu) from 1 to 4.25"),
                     (before with { VatExchangeRate = 4.3m }, "VAT exchange rate (KursWalutyVat)"),
                     (before with { VatCalculation = 1 }, "VAT calculation (WyliczenieVAT)"),
                     (before with { Intrastat = true }, "Intrastat flag (PodlegaDeklaracjiIntrastat)"),
                     (before with { CustomerBankAccount = "27114020040000300201355387" },
                         "contractor bank account (RachunekBankowyKlienta) from 61********************2874 to 27********************5387"),
                     (before with { CustomerBankAccount = null }, "contractor bank account (RachunekBankowyKlienta) from 61********************2874 to (none)"),
                 })
        {
            Assert.Contains(Rules.ContentChanges("FS", before, after), c => c.Contains(what, StringComparison.Ordinal));
        }

        var transfer = Content(payments: new[] { new Rules.PaymentTerms(31, DocumentDatesRules.Deferred, 1230m, new DateTime(2026, 12, 17)) { FormId = 2 } });
        var card = Content(payments: new[] { new Rules.PaymentTerms(31, DocumentDatesRules.Deferred, 1230m, new DateTime(2026, 12, 17)) { FormId = 5 } });
        var change = Assert.Single(Rules.ContentChanges("FS", transfer, card));
        Assert.Contains("Nexo would change payment 31 from", change);
        Assert.Contains("form 2 to kind", change);
        Assert.Contains("form 5 (the new contractor's terms)", change);
    }

    // ---- After the save ----

    private static IReadOnlyDictionary<string, int?> Planned() =>
        Rules.Effective("FS", new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, Kept));

    private static Rules.SavedState Saved(
        int? main = Kept, int? payer = Kept, int? history = Kept, decimal net = 1000m, int? settlementContractor = Kept,
        int? repaymentAccount = 77, string? account = Account) =>
        new(new Rules.PartyFields(main, null, null, null, null, OwnCompany, payer), history, net, 1230m,
            new[] { new Rules.Settlement(9001, 1230m, 1230m, 0, settlementContractor) { RepaymentAccount = repaymentAccount } })
        {
            CustomerBankAccount = account,
        };

    /// <summary>The contractor bank account's key on the document before the change.</summary>
    private const string Account = "61109010140000071219812874";

    [Fact]
    public void TheContractorBankAccountIsReadBackByNumber()
    {
        Assert.Contains("the contractor bank account (RachunekBankowyKlienta) is (none), it was 61********************2874.",
            Assert.Single(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(account: null), Kept, 1000m, 1230m, SettlementsBefore(), Account)));
        Assert.Contains("is 27********************5387, it was 61********************2874.",
            Assert.Single(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(account: "27114020040000300201355387"), Kept, 1000m, 1230m,
                SettlementsBefore(), Account)));
        Assert.Empty(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(account: null), Kept, 1000m, 1230m, SettlementsBefore(), null));
    }

    private static IReadOnlyList<Rules.Settlement> SettlementsBefore() =>
        new[] { new Rules.Settlement(9001, 1230m, 1230m, 0, Duplicate) { RepaymentAccount = 77 } };

    [Fact]
    public void ASaveAsPlannedIsKept()
    {
        Assert.Empty(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(), Kept, 1000m, 1230m, SettlementsBefore(), Account));
    }

    [Fact]
    public void ARoleOrPrintedDataNotSavedAsPlannedIsNotKept()
    {
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(main: Duplicate, history: Duplicate), Kept, 1000m, 1230m, SettlementsBefore(), Account),
            e => e.StartsWith("buyer: saved as contractor 501, not contractor 502.", StringComparison.Ordinal));
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(payer: Duplicate), Kept, 1000m, 1230m, SettlementsBefore(), Account),
            e => e.StartsWith("payer: saved as contractor 501; Nexo had it as contractor 502", StringComparison.Ordinal));
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(history: Duplicate), Kept, 1000m, 1230m, SettlementsBefore(), Account),
            e => e.Contains("the printed contractor data (PodmiotWybrany) belongs to contractor 501", StringComparison.Ordinal));
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(net: 999m), Kept, 1000m, 1230m, SettlementsBefore(), Account),
            e => e.StartsWith("totals: net 1000.00 → 999.00", StringComparison.Ordinal));
    }

    [Fact]
    public void ASettlementLeftOnTheOldCardIsNotKept()
    {
        var errors = Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(settlementContractor: Duplicate), Kept, 1000m, 1230m, SettlementsBefore(), Account);

        Assert.Contains("settlement 9001 names contractor 501; the document's financial party is contractor 502", Assert.Single(errors));
    }

    [Fact]
    public void TheFieldsStillNamingTheOldCardAreListed()
    {
        var fields = new Rules.PartyFields(Kept, Duplicate, null, null, null, OwnCompany, Kept);
        var references = Rules.RemainingReferences(Duplicate, fields, new[] { new Rules.Settlement(9001, 1m, 1m, 0, Duplicate) });

        Assert.Equal(new[] { "Dokument.Odbiorca still names contractor 501.", "settlement 9001 still names contractor 501." }, references);
        Assert.Empty(Rules.RemainingReferences(null, fields, Array.Empty<Rules.Settlement>()));
    }

    [Fact]
    public void AMovedRepaymentAccountOrAMissingSettlementIsNotKept()
    {
        Assert.Contains("settlement 9001: its repayment bank account (RachunekBankowySplaty) moved from 77 to 78.",
            Assert.Single(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(repaymentAccount: 78), Kept, 1000m, 1230m, SettlementsBefore(), Account)));

        var gone = new Rules.SavedState(new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, Kept), Kept, 1000m, 1230m,
            Array.Empty<Rules.Settlement>()) { CustomerBankAccount = Account };
        Assert.Contains("settlement 9001 is no longer on the document.",
            Assert.Single(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), gone, Kept, 1000m, 1230m, SettlementsBefore(), Account)));
    }

    [Fact]
    public void TheFinancialPartyFollowsNexosTable()
    {
        var fs = new Rules.PartyFields(Kept, 700, null, null, null, OwnCompany, 800);
        Assert.Equal(800, Rules.FinancialParty("FS", fs));
        Assert.Equal(800, Rules.FinancialParty("WZ", fs));
        Assert.Equal(602, Rules.FinancialParty("FZ", new Rules.PartyFields(602, null, null, null, 900, OwnCompany, null)));
        Assert.Equal(603, Rules.FinancialParty("PZ", new Rules.PartyFields(602, null, 603, null, null, OwnCompany, null)));
        Assert.Equal(602, Rules.FinancialParty("PZ", new Rules.PartyFields(602, null, null, null, null, OwnCompany, null)));
    }

    [Fact]
    public void AReplayStillChecksTheSavedDocument()
    {
        var fields = new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, Kept);
        var onKept = new[] { new Rules.Settlement(9001, 1230m, 1230m, 0, Kept) };
        Assert.Empty(Rules.NotKeptOnReplay("FS", fields, Kept, onKept));

        var errors = Rules.NotKeptOnReplay("FS", fields, Duplicate, new[] { new Rules.Settlement(9001, 1230m, 1230m, 0, Duplicate) });
        Assert.Equal(2, errors.Count);
        Assert.Contains("the printed contractor data (PodmiotWybrany) belongs to contractor 501", errors[0]);
        Assert.Contains("settlement 9001 names contractor 501; the document's financial party is contractor 502", errors[1]);
    }

    // ---- The PZ supplier entered on the own company's card (a placeholder) ----

    /// <summary>The own company's NIP in these cases (a valid check digit).</summary>
    private const string OwnNip = "676-000-00-03";

    /// <summary>
    /// Nexo's own company card (<c>PodmiotMojaFirma</c>). As on PZ MG/2026/12/79 (id 120299) in production, the placeholder
    /// supplier is that card itself: the PZ's <c>Podmiot</c> and <c>MojaFirma</c> name the same card.
    /// </summary>
    private static Rules.Contractor OwnCard(int id = OwnCompany, string? nip = OwnNip) =>
        new(id, "MF", "Moja Firma Sp. z o.o.", nip, true, false, false);

    private static IReadOnlyList<Rules.Contractor> OwnCompanyCards(params Rules.Contractor[] cards) =>
        cards.Length == 0 ? new[] { OwnCard() } : cards;

    /// <summary>A PZ whose supplier (and seller, read from it) is the own company, unsettled, no payments.</summary>
    private static Rules.DocumentFacts PlaceholderPz(
        int? seller = null,
        int corrections = 0,
        IReadOnlyList<Rules.LinkedDocument>? linked = null,
        DateTime? subiektLock = null,
        bool canceled = false) =>
        Fs("PZ", canceled: canceled, settlements: Array.Empty<Rules.Settlement>(), payments: Array.Empty<Rules.Payment>(),
            corrections: corrections, linked: linked, subiektLock: subiektLock,
            parties: new Rules.PartyFields(OwnCompany, null, seller, null, null, OwnCompany, null));

    [Fact]
    public void OnAPzEnteredOnTheOwnCompanyTheSupplierAndTheSellerAreTheOwnCompany()
    {
        // The live read of PZ MG/2026/12/79: seller and supplier from Podmiot, buyer and recipient from MojaFirma, one card.
        var parties = PlaceholderPz().Parties;
        Assert.Equal(new Rules.RoleParty(Rules.Supplier, OwnCompany, "Podmiot"), Rules.Party("PZ", Rules.Supplier, parties));
        Assert.Equal(new Rules.RoleParty(Rules.Seller, OwnCompany, "Podmiot"), Rules.Party("PZ", Rules.Seller, parties));
        Assert.Equal(new Rules.RoleParty(Rules.Buyer, OwnCompany, "MojaFirma"), Rules.Party("PZ", Rules.Buyer, parties));
        Assert.Equal(new Rules.RoleParty(Rules.Recipient, OwnCompany, "MojaFirma"), Rules.Party("PZ", Rules.Recipient, parties));
        Assert.Equal(OwnCompany, Rules.FinancialParty("PZ", parties));
    }

    [Fact]
    public void OnlyAPzSupplierThatIsTheOwnCompanyFollowsTheException()
    {
        var own = OwnCompanyCards();
        Assert.Equal(Rules.SupplierFromOwnCompany, Rules.KindOf("PZ", Rules.Supplier, OwnCard(), Card(), own));

        // Another card with the own company's NIP is the own company too.
        Assert.Equal(Rules.SupplierFromOwnCompany, Rules.KindOf("PZ", Rules.Supplier, OwnCard(9, "PL6760000003"), Card(), own));

        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("FS", Rules.Buyer, OwnCard(), Card(), own));
        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("FZ", Rules.Seller, OwnCard(), Card(), own));
        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("PZ", Rules.Seller, OwnCard(), Card(), own));
        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("PZ", Rules.Supplier, Other(), Card(), own));
        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("PZ", Rules.Supplier, null, Card(), own));

        // Nexo's own company could not be read: nothing is taken for it.
        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("PZ", Rules.Supplier, OwnCard(), Card(), null));

        // A card of the own company that carries an implausible NIP is the own company only as the PodmiotMojaFirma card itself.
        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("PZ", Rules.Supplier, OwnCard(9, "BRAK"), Card(), OwnCompanyCards(OwnCard(nip: "BRAK"))));

        // Another card with the own company's NIP stays a same-taxpayer change, as before.
        Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("PZ", Rules.Supplier, OwnCard(), Card() with { Nip = "6760000003" }, own));
        Assert.Empty(Rules.CheckSameTaxpayer("PZ", Rules.Supplier, OwnCompany, OwnCard(), Card() with { Nip = "6760000003" }));
    }

    [Fact]
    public void TheOwnCompanyIsReadFromNexoNotWrittenInTheCode()
    {
        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"))
                   + File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyRules.cs"));
        Assert.Contains(".OfType<PodmiotMojaFirma>()", code);
        foreach (var literal in new[] { "100001", "8811500574", "881-150-05-74" })
        {
            Assert.DoesNotContain(literal, code);
        }
    }

    [Fact]
    public void ThePlaceholderSupplierMovesToAnActiveCardOfAnotherTaxpayer()
    {
        Assert.Empty(Rules.CheckSupplierFromOwnCompany(PlaceholderPz(), OwnCard(), Card(), OwnCompanyCards()));
        Assert.Empty(Rules.CheckSupplierFromOwnCompany(PlaceholderPz(), OwnCard(), Card() with { Nip = "DE 123 456 789" }, OwnCompanyCards()));
    }

    [Fact]
    public void ATargetWithoutAValidNipOrOfTheOwnCompanyIsRefused()
    {
        Assert.Contains("has no NIP; the supplier moves from the own company only to a card with a valid NIP",
            Assert.Single(Rules.CheckSupplierFromOwnCompany(PlaceholderPz(), OwnCard(), Card() with { Nip = " - " }, OwnCompanyCards())));

        foreach (var nip in new[] { "BRAK", "5260000000", "1111111111" })
        {
            Assert.Contains($"has NIP \"{nip}\", which is neither a Polish NIP with a valid check digit nor an EU VAT number",
                Assert.Single(Rules.CheckSupplierFromOwnCompany(PlaceholderPz(), OwnCard(), Card() with { Nip = nip }, OwnCompanyCards())));
        }

        // A second own company card, with a NIP of its own.
        var second = OwnCard(3, "851-000-00-03");
        var errors = Rules.CheckSupplierFromOwnCompany(PlaceholderPz(), OwnCard(), second, OwnCompanyCards(OwnCard(), second));
        Assert.Equal(2, errors.Count);
        Assert.Contains("contractor 3 (MF, Moja Firma Sp. z o.o.) is Nexo's own company card (PodmiotMojaFirma)", errors[0]);
        Assert.Contains("carries the own company's NIP 851-000-00-03; it is not a supplier", errors[1]);
    }

    [Fact]
    public void AnOwnCompanyWithoutAValidNipRefuses()
    {
        var error = Assert.Single(Rules.CheckSupplierFromOwnCompany(PlaceholderPz(), OwnCard(nip: null), Card(), OwnCompanyCards(OwnCard(nip: null))));
        Assert.Contains("no own company card (PodmiotMojaFirma) has a valid NIP", error);
    }

    [Fact]
    public void APzWithASeparateSellerKeepsItsSupplier()
    {
        Assert.Contains("its seller is a separate card (NabywcaSprzedawca, contractor 660), which would not follow the supplier",
            Assert.Single(Rules.CheckSupplierFromOwnCompany(PlaceholderPz(seller: 660), OwnCard(), Card(), OwnCompanyCards())));
    }

    [Fact]
    public void TheExceptionKeepsEveryRefusalOfTheDocument()
    {
        // The writer runs CheckDocument for every change, before it chooses the rule; these hold on a placeholder PZ too.
        Assert.Empty(Rules.CheckDocument(PlaceholderPz(), Rules.Supplier, NoBranches));

        var fz = new Rules.LinkedDocument(140100, "FZ", "FZ 7/12/2026", DocumentLinks.RealizedBy);
        Assert.Contains("it is linked to FZ 7/12/2026 (id 140100, realized-by)",
            Assert.Single(Rules.CheckDocument(PlaceholderPz(linked: new[] { fz }), Rules.Supplier, NoBranches)));
        Assert.Contains("it has 1 correction(s)",
            Assert.Single(Rules.CheckDocument(PlaceholderPz(corrections: 1), Rules.Supplier, NoBranches)));
        Assert.Contains(Rules.CheckDocument(PlaceholderPz(subiektLock: new DateTime(2026, 12, 31)), Rules.Supplier, NoBranches),
            e => e.Contains("is in a locked period", StringComparison.Ordinal));
        Assert.Contains("it is cancelled",
            Assert.Single(Rules.CheckDocument(PlaceholderPz(canceled: true), Rules.Supplier, NoBranches)));

        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"));
        Assert.True(code.IndexOf("Rules.CheckDocument(facts, role, grantedBranches)", StringComparison.Ordinal)
                    < code.IndexOf("Rules.KindOf(symbol, role, previousCard, targetCard, ownCompany)", StringComparison.Ordinal));
        Assert.Contains("Rules.CheckTarget(targetCard, target)", code);
        Assert.Contains("canSave == false", code);
    }

    [Fact]
    public void AnotherSupplierOfAPzNamesTheException()
    {
        var error = Assert.Single(Rules.CheckSameTaxpayer("PZ", Rules.Supplier, 602, Other(602, "7770000005"), Card()));
        Assert.Contains("unless the PZ names the own company (Nexo's PodmiotMojaFirma card, or a card with its NIP)", error);
        Assert.Contains("could not be read", Rules.OwnCompanyUnreadable("PZ", Rules.Supplier, null));
        Assert.Null(Rules.OwnCompanyUnreadable("PZ", Rules.Supplier, OwnCompanyCards()));
        Assert.Null(Rules.OwnCompanyUnreadable("FS", Rules.Buyer, null));
    }

    private static Dictionary<string, int?> PzRoles(int seller, int buyer, int recipient, int supplier) =>
        new(StringComparer.Ordinal) { [Rules.Seller] = seller, [Rules.Buyer] = buyer, [Rules.Recipient] = recipient, [Rules.Supplier] = supplier };

    [Fact]
    public void TheSellerFollowsTheSupplierAndTheOwnCompanyStaysBuyer()
    {
        var before = PzRoles(OwnCompany, OwnCompany, OwnCompany, OwnCompany);
        var after = PzRoles(Kept, OwnCompany, OwnCompany, Kept);
        var plan = Rules.CheckPlanned("PZ", Rules.Supplier, OwnCompany, Kept, Rules.Roles("PZ"), before, after);
        Assert.Empty(plan.Errors);
        Assert.Equal(new[] { Rules.Seller }, plan.Followed);
        Assert.Empty(Rules.CheckOwnCompanyPlan("PZ", Kept, before, after));

        Assert.Contains("its seller would be contractor 1, not contractor 502",
            Assert.Single(Rules.CheckOwnCompanyPlan("PZ", Kept, before, PzRoles(OwnCompany, OwnCompany, OwnCompany, Kept))));

        // CheckPlanned alone takes a buyer that moved from the own company to the target for a role that followed.
        var buyerMoved = PzRoles(Kept, Kept, OwnCompany, Kept);
        Assert.Empty(Rules.CheckPlanned("PZ", Rules.Supplier, OwnCompany, Kept, Rules.Roles("PZ"), before, buyerMoved).Errors);
        Assert.Contains("Nexo would move its buyer from contractor 1 to contractor 502; on a PZ it is the own company (MojaFirma) and stays",
            Assert.Single(Rules.CheckOwnCompanyPlan("PZ", Kept, before, buyerMoved)));
    }

    [Fact]
    public void ThePrintedSupplierMovesFromTheOwnCompanyToTheTarget()
    {
        var own = Rules.OwnCompanyNips(OwnCompanyCards());
        var before = new Rules.Printed(OwnCompany, "MOJA FIRMA SPÓŁKA Z O.O.", "6760000003", "ul. Długa 1, 00-001 Warszawa");
        var after = new Rules.Printed(Kept, "KOWALSKI SPÓŁKA Z O.O.", "526-000-00-05", "ul. Krótka 2, 00-002 Warszawa");

        var moved = Rules.CheckPrintedSupplierFromOwnCompany("PZ", before, after, own, Card());
        Assert.Empty(moved.Errors);
        Assert.Contains("the printed supplier changes from the own company \"MOJA FIRMA SPÓŁKA Z O.O.\", NIP 6760000003",
            Assert.Single(moved.Warnings));

        // The regular check refuses exactly this: another printed NIP.
        Assert.Single(Rules.CheckPrinted("PZ", before, after).Errors);

        Assert.Contains("Nexo would print NIP 7770000005 (PodmiotWybrany), contractor 502 (K0502, Kowalski Sp. z o.o.) has NIP 5260000005",
            Assert.Single(Rules.CheckPrintedSupplierFromOwnCompany("PZ", before, after with { Nip = "7770000005" }, own, Card()).Errors));
        Assert.Contains("Nexo would print the data of contractor 601 (PodmiotWybrany), not of contractor 502",
            Assert.Single(Rules.CheckPrintedSupplierFromOwnCompany("PZ", before, after with { ContractorId = 601 }, own, Card()).Errors));
        Assert.Contains("it prints NIP 7770000005 (PodmiotWybrany), not the own company's",
            Assert.Single(Rules.CheckPrintedSupplierFromOwnCompany("PZ", before with { Nip = "7770000005" }, after, own, Card()).Errors));
        Assert.Equal(2, Rules.CheckPrintedSupplierFromOwnCompany("PZ", before, null, own, Card()).Errors.Count);
    }

    [Fact]
    public void TheSavedPrintedNipMustBeTheNewSuppliers()
    {
        var planned = Rules.Effective("PZ", new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, null));
        Rules.SavedState Pz(string? nip) =>
            new(new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, null), Kept, 1000m, 1230m, Array.Empty<Rules.Settlement>())
            {
                MainHistoryNip = nip,
            };

        Assert.Empty(Rules.NotKept("PZ", Rules.Supplier, Kept, planned, Pz("5260000005"), Kept, 1000m, 1230m,
            Array.Empty<Rules.Settlement>(), null, "526-000-00-05"));
        Assert.Contains("the printed contractor data (PodmiotWybrany) has NIP 6760000003, the new supplier's card has NIP 526-000-00-05.",
            Assert.Single(Rules.NotKept("PZ", Rules.Supplier, Kept, planned, Pz("6760000003"), Kept, 1000m, 1230m,
                Array.Empty<Rules.Settlement>(), null, "526-000-00-05")));

        // Without an expected NIP (a same-taxpayer change) the printed NIP is not read back, as before.
        Assert.Empty(Rules.NotKept("PZ", Rules.Supplier, Kept, planned, Pz("6760000003"), Kept, 1000m, 1230m,
            Array.Empty<Rules.Settlement>(), null));
    }

    /// <summary>
    /// The stock of a PZ line as on PZ MG/2026/12/79 in production: one lot of 6, its receipt, and two issues of WZ
    /// MG/2026/12/28 that took all 6.
    /// </summary>
    private static List<Rules.StockRecord> Stock() => new()
    {
        new(Rules.StockLot, 7001, 159001, 7001, null, 6m, null, null, null, null, null),
        new(Rules.StockReceipt, 8001, 159001, 7001, 8001, 6m, new DateTime(2026, 12, 11), "MG", null, null, null),
        new(Rules.StockIssue, 9001, 159001, 7001, 8001, 2m, new DateTime(2026, 12, 11), "MG", 130028, "WZ MG/2026/12/28", 40m)
            { IssuingUnit = DocumentUnit.In("DMs") },
        new(Rules.StockIssue, 9002, 159001, 7001, 8001, 4m, new DateTime(2026, 12, 11), "MG", 130028, "WZ MG/2026/12/28", 80m)
            { IssuingUnit = DocumentUnit.In("DMs") },
    };

    [Fact]
    public void TheStockOfAPzMustNotMoveWithItsSupplier()
    {
        Assert.True(Rules.ChecksStock("PZ"));
        Assert.False(Rules.ChecksStock("FS"));
        Assert.False(Rules.ChecksStock("WZ"));

        // Same records, other order, decimals written differently: unchanged.
        var same = Stock().AsEnumerable().Reverse().Select(r => r with { Quantity = r.Quantity * 1.000m }).ToList();
        Assert.Empty(Rules.StockChanges(Stock(), same, NoBranches).Changed);

        var less = Stock();
        less[2] = less[2] with { Quantity = 1m };
        Assert.Contains("stock: (issue 9001 of line 159001, lot 7001, receipt 8001, quantity 2, 2026-12-11, warehouse MG, by WZ MG/2026/12/28 (id 130028), cost 40.00) is now (issue 9001 of line 159001, lot 7001, receipt 8001, quantity 1,",
            Assert.Single(Rules.StockChanges(Stock(), less, NoBranches).Changed));

        var reposted = Stock();
        reposted[1] = reposted[1] with { Id = 8002, ReceiptId = 8002 };
        reposted[2] = reposted[2] with { ReceiptId = 8002 };
        reposted[3] = reposted[3] with { ReceiptId = 8002 };
        var changes = Rules.StockChanges(Stock(), reposted, NoBranches).Changed;
        Assert.Equal(4, changes.Count);
        Assert.Contains(changes, c => c.StartsWith("stock: (receipt 8001 of line 159001", StringComparison.Ordinal) && c.EndsWith("is gone.", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.StartsWith("stock: (receipt 8002 of line 159001", StringComparison.Ordinal) && c.EndsWith("is new.", StringComparison.Ordinal));
        Assert.Equal(2, changes.Count(c => c.Contains("receipt 8001", StringComparison.Ordinal) && c.Contains("is now", StringComparison.Ordinal)));

        Assert.Contains("stock: (issue 9002 of line 159001", Assert.Single(Rules.StockChanges(Stock(), Stock().Take(3).ToList(), NoBranches).Changed));
    }

    [Fact]
    public void AnIssuingDocumentOfAnotherBranchIsWithheld()
    {
        // As GET {id}/line-links: a key limited to IT does not learn the id, number or cost of a WZ entered in DMs.
        var itOnly = new[] { "IT" };
        var issue = Stock()[2];
        Assert.True(Rules.IssuerReadable(issue, NoBranches));
        Assert.True(Rules.IssuerReadable(issue, new[] { "DMs" }));
        Assert.False(Rules.IssuerReadable(issue, itOnly));
        Assert.Same(issue, Rules.RedactStock(issue, new[] { "DMs" }));

        var hidden = Rules.RedactStock(issue, itOnly);
        Assert.Null(hidden.DocumentId);
        Assert.Null(hidden.DocumentNumber);
        Assert.Null(hidden.Cost);
        Assert.True(hidden.Withheld);
        Assert.Equal(issue.Quantity, hidden.Quantity);
        Assert.Equal(issue.ReceiptId, hidden.ReceiptId);

        // A document without a unit belongs to no branch; an issuing document whose unit was not read is hidden.
        Assert.True(Rules.IssuerReadable(issue with { IssuingUnit = DocumentUnit.None }, itOnly));
        Assert.False(Rules.IssuerReadable(issue with { IssuingUnit = null }, itOnly));

        // A lot, a receipt and a reservation have no issuing document to hide.
        Assert.All(Stock().Take(2), r => Assert.Same(r, Rules.RedactStock(r, itOnly)));

        // The comparison takes the records whole; the messages name nothing of the other branch.
        var less = Stock();
        less[2] = less[2] with { Quantity = 1m };
        var message = Assert.Single(Rules.StockChanges(Stock(), less, itOnly).Changed);
        Assert.Contains("quantity 2, 2026-12-11, warehouse MG, by a document in a branch this API key was not granted) is now", message);
        foreach (var secret in new[] { "130028", "WZ MG/2026/12/28", "40.00", "cost" })
        {
            Assert.DoesNotContain(secret, message);
        }

        var costOnly = Stock();
        costOnly[2] = costOnly[2] with { Cost = 41m };
        var costMessage = Assert.Single(Rules.StockChanges(Stock(), costOnly, itOnly).Changed);
        Assert.EndsWith("changed in a field of a document in a branch this API key was not granted.", costMessage);
        Assert.DoesNotContain("41", costMessage);
        Assert.Contains("is now", Assert.Single(Rules.StockChanges(Stock(), costOnly, NoBranches).Changed));

        // Only the issuing document's unit changed: a key without a branch limit is not told of another branch.
        var moved = Stock();
        moved[2] = moved[2] with { IssuingUnit = DocumentUnit.In("IT") };
        Assert.EndsWith("changed the unit of the document that issued it.", Assert.Single(Rules.StockChanges(Stock(), moved, NoBranches).Changed));
        Assert.Contains("is now", Assert.Single(Rules.StockChanges(Stock(), moved, new[] { "DMs" }).Changed));

        Assert.DoesNotContain("WZ MG/2026/12/28", string.Join("|", Rules.StockChanges(Stock(), Stock().Take(3).ToList(), itOnly).Changed));

        // The writer answers and describes the records redacted, and compares them whole.
        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"));
        Assert.Contains("MapStock(stockBefore, grantedBranches)", code);
        Assert.Contains("MapStock(stockAfter, change.GrantedBranches)", code);
        Assert.Contains("Rules.StockChanges(applied.StockBefore, stockAfter, change.GrantedBranches)", code);
        Assert.Contains("records.Select(record => Rules.RedactStock(record, grantedBranches))", code);
        Assert.Contains("Dokument.MiejsceWprowadzeniaId != null", code);
    }

    [Fact]
    public void AStockIssueMadeMeanwhileIsReportedApartFromAChange()
    {
        // Another WZ, and a reservation, taken in Subiekt between the read and the save: every record read before is as it was.
        var wz = new Rules.StockRecord(Rules.StockIssue, 9003, 159001, 7001, 8001, 1m, new DateTime(2026, 12, 22), "MG", 130500, "WZ MG/2026/12/99", 20m)
            { IssuingUnit = DocumentUnit.In("DMs") };
        var reservation = new Rules.StockRecord(Rules.StockReservation, 9004, 159001, 7001, 8001, 1m, new DateTime(2026, 12, 22), "MG", null, null, 20m);
        var meanwhile = Rules.StockChanges(Stock(), Stock().Append(wz).Append(reservation).ToList(), NoBranches);
        Assert.Empty(meanwhile.Changed);
        Assert.Equal(2, meanwhile.TakenMeanwhile.Count);
        Assert.Contains("stock: (issue 9003 of line 159001, lot 7001, receipt 8001, quantity 1, 2026-12-22, warehouse MG, by WZ MG/2026/12/99 (id 130500), cost 20.00) is new", meanwhile.TakenMeanwhile[0]);
        Assert.Contains("(reservation 9004 of line 159001", meanwhile.TakenMeanwhile[1]);

        // A limited key does not learn the new WZ of another branch.
        var hidden = Assert.Single(Rules.StockChanges(Stock(), Stock().Append(wz).ToList(), new[] { "IT" }).TakenMeanwhile);
        Assert.DoesNotContain("130500", hidden);
        Assert.DoesNotContain("WZ MG/2026/12/99", hidden);
    }

    [Fact]
    public void ANewStockRecordThatMayComeFromTheSaveIsAChange()
    {
        Rules.StockRecord Issue(int id, int? document, int receipt = 8001) =>
            new(Rules.StockIssue, id, 159001, 7001, receipt, 1m, new DateTime(2026, 12, 22), "MG", document, "WZ", 20m) { IssuingUnit = DocumentUnit.In("DMs") };
        void IsChange(params Rules.StockRecord[] added)
        {
            var differences = Rules.StockChanges(Stock(), Stock().Concat(added).ToList(), NoBranches);
            Assert.Equal(added.Length, differences.Changed.Count);
            Assert.Empty(differences.TakenMeanwhile);
        }

        // A new lot or receipt; another issue of a WZ that took from the PZ before; an issue whose document or receipt is not known.
        IsChange(new Rules.StockRecord(Rules.StockLot, 7002, 159001, 7002, null, 6m, null, null, null, null, null));
        IsChange(new Rules.StockRecord(Rules.StockReceipt, 8002, 159001, 7001, 8002, 6m, new DateTime(2026, 12, 11), "MG", null, null, null));
        IsChange(Issue(9003, 130028));
        IsChange(Issue(9003, null));
        IsChange(Issue(9003, 130500, receipt: 8009));

        // Next to a record that is gone, a new one may be the same goods posted again: both are changes.
        var reissued = Stock().Take(3).Append(Issue(9003, 130500)).ToList();
        var both = Rules.StockChanges(Stock(), reissued, NoBranches);
        Assert.Equal(2, both.Changed.Count);
        Assert.Empty(both.TakenMeanwhile);

        // A reservation that became an issue (the same Rozchod) is one changed record, not one gone and one new.
        var reserved = Stock();
        reserved[3] = reserved[3] with { Kind = Rules.StockReservation, DocumentId = null, DocumentNumber = null, IssuingUnit = null };
        var issued = Rules.StockChanges(reserved, Stock(), NoBranches);
        Assert.Contains("stock: (reservation 9002 of line 159001", Assert.Single(issued.Changed));
        Assert.Contains("is now (issue 9002 of line 159001", issued.Changed[0]);
    }

    [Fact]
    public void TheStockIsReadAgainRightBeforeTheSave()
    {
        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"));
        var apply = code[code.IndexOf("private static Applied Apply(", StringComparison.Ordinal)..code.IndexOf("private static Outcome Saved(", StringComparison.Ordinal)];
        var reread = apply.IndexOf("stockBefore = ReadStock(sfera, facts.Id, logger);", StringComparison.Ordinal);
        Assert.True(reread > apply.IndexOf("if (request.ValidateOnly)", StringComparison.Ordinal));
        Assert.True(reread < apply.IndexOf(".Zapisz();", StringComparison.Ordinal));
        Assert.Contains("result.Warnings.AddRange(stock.TakenMeanwhile);", code);
        Assert.Contains("result.NotKept.AddRange(stock.Changed);", code);
    }

    [Fact]
    public void ARetryAfterAPrintedNipThatWasNotKeptIsNotAnsweredAsConsistent()
    {
        // The save answered 500 notKept because the PZ still prints the own company's NIP; the card id alone looks right.
        var fields = new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, null);
        var none = Array.Empty<Rules.Settlement>();
        var expected = Rules.PrintedNipOnReplay("PZ", Rules.Supplier, OwnCard(), Card());
        Assert.Equal(Card().Nip, expected);
        Assert.Contains("the printed contractor data (PodmiotWybrany) has NIP 6760000003, the new supplier's card has NIP 5260000005.",
            Assert.Single(Rules.NotKeptOnReplay("PZ", fields, Kept, none, "6760000003", expected)));
        Assert.Empty(Rules.NotKeptOnReplay("PZ", fields, Kept, none, "526-000-00-05", expected));

        // The previous card is not known (expectedContractorId is optional with validateOnly, or its card was deleted): checked too.
        Assert.Equal(Card().Nip, Rules.PrintedNipOnReplay("PZ", Rules.Supplier, null, Card()));

        // Two cards of one taxpayer, and other documents: the save does not compare the printed NIP with the card, nor does a replay.
        Assert.Null(Rules.PrintedNipOnReplay("PZ", Rules.Supplier, Other(), Card()));
        Assert.Null(Rules.PrintedNipOnReplay("FS", Rules.Buyer, OwnCard(), Card()));
        Assert.Null(Rules.PrintedNipOnReplay("PZ", Rules.Supplier, OwnCard(), null));
    }

    [Fact]
    public void ACheckWithoutTheExpectedCardOnlyWarnsOfAnotherPrintedNip()
    {
        var expected = Rules.PrintedNipOnReplay("PZ", Rules.Supplier, null, Card());
        var warning = Rules.ReplayNipWarning("PZ", "6760000003", expected);
        Assert.Contains("has NIP 6760000003, the new supplier's card has NIP 5260000005.", warning);
        Assert.Contains("Send expectedContractorId", warning);
        Assert.Null(Rules.ReplayNipWarning("PZ", "526-000-00-05", expected));
        Assert.Null(Rules.ReplayNipWarning("PZ", "6760000003", null));

        // A save always names the expected card, so its retry keeps the 500.
        var request = new DocumentPartyRequest { Role = Rules.Supplier, ContractorId = Kept, ExpectedNumber = "PZ 1" };
        Assert.Contains(Rules.CheckRequest(request), error => error.StartsWith("expectedContractorId:", StringComparison.Ordinal));
        Assert.Equal((expected, null), Rules.ReplayNip("PZ", OwnCompany, "6760000003", expected));
        Assert.Equal((null, warning), Rules.ReplayNip("PZ", null, "6760000003", expected));
        Assert.Equal((null, null), Rules.ReplayNip("PZ", null, "526-000-00-05", expected));
    }

    [Fact]
    public void AReplayReturnsTheStockAndSaysItWasNotCompared()
    {
        var warning = Rules.ReplayStockWarning("PZ", read: true);
        Assert.Contains("stockAfter is its stock now; it was not compared with the stock before the change", warning);
        Assert.Contains("does not confirm the stock", warning);
        Assert.Contains("could not be read", Rules.ReplayStockWarning("PZ", read: false));

        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"));
        var replayed = code[code.IndexOf("private static Outcome Replayed(", StringComparison.Ordinal)..code.IndexOf("private static Applied Apply(", StringComparison.Ordinal)];
        Assert.Contains("ReadStock(sfera, id, logger)", replayed);
        Assert.Contains("result.StockAfter = MapStock(stock, grantedBranches);", replayed);
        Assert.Contains("Rules.ReplayStockWarning(name, stock != null)", replayed);
        Assert.Contains("read.Printed.Nip, printedNip)", replayed);

        // The card the client expected is read too: it tells the own company from a duplicate card.
        Assert.Contains("before.Values.Append(target).Append(request.ExpectedContractorId)", code);
    }

    [Fact]
    public void AChangeThatWasNotKeptSaysTheEndpointDoesNotUndoIt()
    {
        var note = Rules.OneWay("PZ");
        Assert.Contains("neither back to the own company nor on to another taxpayer", note);
        Assert.Contains("in Subiekt", note);

        // As the note says: the new supplier is not the own company, so both ways are refused.
        var own = OwnCompanyCards();
        foreach (var target in new[] { OwnCard(), Card(660) with { Nip = "7770000005" } })
        {
            Assert.Equal(Rules.SameTaxpayer, Rules.KindOf("PZ", Rules.Supplier, Card(), target, own));
            Assert.Single(Rules.CheckSameTaxpayer("PZ", Rules.Supplier, Kept, Card(), target));
        }

        // Said on a replay that is not consistent, after the save, and when reading back fails.
        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"));
        Assert.Equal(2, Regex.Matches(code, Regex.Escape("result.NotKept.Add(Rules.OneWay(name));")).Count);
        Assert.Contains("failed.Errors.Add(Rules.OneWay(name));", code);
    }

    [Fact]
    public void ALinkedDocumentOfAnotherBranchIsWithheld()
    {
        // As GET {id}/line-links: only the symbol and the relation of a document outside the key's branches.
        var fz = new Rules.LinkedDocument(140100, "FZ", "FZ 7/12/2026", DocumentLinks.RealizedBy) { Unit = DocumentUnit.In("IT") };
        var dmsOnly = new[] { "DMs" };
        foreach (var granted in new[] { NoBranches, new[] { "IT" } })
        {
            var shown = Rules.Link(fz, granted);
            Assert.Equal((140100, "FZ 7/12/2026", true), (shown.Id, shown.Number, shown.Accessible));
        }

        var hidden = Rules.Link(fz, dmsOnly);
        Assert.Null(hidden.Id);
        Assert.Null(hidden.Number);
        Assert.False(hidden.Accessible);
        Assert.Equal("FZ", hidden.Symbol);
        Assert.Equal(DocumentLinks.RealizedBy, hidden.RelationType);

        // No unit: no branch owns it. A unit that was not read: hidden.
        Assert.True(Rules.Link(fz with { Unit = DocumentUnit.None }, dmsOnly).Accessible);
        Assert.False(Rules.Link(fz with { Unit = null }, dmsOnly).Accessible);

        var visible = new Rules.LinkedDocument(120002, "WZ", "WZ 40/12/2026", DocumentLinks.Related) { Unit = DocumentUnit.In("DMs") };
        var error = Assert.Single(Rules.CheckDocument(PlaceholderPz(linked: new[] { fz, visible }), Rules.Supplier, dmsOnly));
        Assert.Contains("it is linked to FZ in a branch this API key was not granted (realized-by), WZ 40/12/2026 (id 120002, related)", error);
        Assert.DoesNotContain("140100", error);
        Assert.DoesNotContain("7/12/2026", error);

        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs"));
        Assert.Contains("Rules.Link(l, grantedBranches)", code);
        Assert.Contains("HasUnit = d.MiejsceWprowadzeniaId != null", code);
    }

    // ---- The writer ----

    /// <summary>
    /// <c>saved</c> as the response states it: true once <c>Zapisz()</c> succeeded (also when the read-back then finds the
    /// change not kept), false when nothing was saved (refusals, 404, 409, <c>validateOnly</c>, a replay), absent when
    /// <c>Zapisz()</c> threw and the outcome is unknown.
    /// </summary>
    [Theory]
    [InlineData(DocumentPartyWriter.Status.Ok, true, true)]
    [InlineData(DocumentPartyWriter.Status.Ok, false, false)]
    [InlineData(DocumentPartyWriter.Status.NotKept, true, true)]
    [InlineData(DocumentPartyWriter.Status.NotKept, false, false)]
    [InlineData(DocumentPartyWriter.Status.Refused, false, false)]
    [InlineData(DocumentPartyWriter.Status.NotAsExpected, false, false)]
    [InlineData(DocumentPartyWriter.Status.NotFound, null, false)]
    [InlineData(DocumentPartyWriter.Status.SaveFailed, null, null)]
    public void SavedIsStatedForEveryOutcome(DocumentPartyWriter.Status status, bool? savedOnResult, bool? expected)
    {
        var result = status == DocumentPartyWriter.Status.NotFound
            ? null
            : new NexoSferaApi.Models.Dto.DocumentPartyDto { Saved = savedOnResult };

        Assert.Equal(expected, DocumentPartyWriter.SavedOf(new DocumentPartyWriter.Outcome { Status = status, Result = result }));
    }

    [Fact]
    public void TheEndpointStatesSaved()
    {
        var method = typeof(NexoSferaApi.Controllers.DocumentsController).GetMethod(nameof(NexoSferaApi.Controllers.DocumentsController.ChangeDocumentParty))!;
        Assert.Single(method.GetCustomAttributes(typeof(NexoSferaApi.Filters.StatesSavedAttribute), true));
        var code = File.ReadAllText(System.IO.Path.Combine(SourceRoot(), "Controllers", "DocumentsController.cs"));
        Assert.Contains("Saved = DocumentPartyWriter.SavedOf(outcome),", code);
    }

    [Fact]
    public void TheWriterUsesNexosRefusingSettersAndNoDynamicCode()
    {
        // SprobujUstawic… returns Nexo's refusal; Ustaw… throws, and PodmiotyDokumentu is the only way in (comments aside).
        var path = System.IO.Path.Combine(SourceRoot(), "Helpers", "DocumentPartyWriter.cs");
        var code = string.Join("\n", File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        foreach (var forbidden in new[]
                 {
                     "dynamic", "SaveChanges", ".UstawNabywce", ".UstawOdbiorce", ".UstawPlatnika", ".UstawSprzedawce",
                     ".UstawDostawce",
                 })
        {
            Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"DocumentPartyWriter.cs mentions {forbidden}");
        }

        // No party field is assigned directly: only Nexo's party service sets them.
        Assert.DoesNotMatch(new Regex(@"\.(Podmiot|PodmiotWybrany|Odbiorca|OdbiorcaWybrany|NabywcaSprzedawca|NabywcaSprzedawcaWybrany|Dostawca|DostawcaWybrany|Platnik|RolaInnegoPodmiotu)\s*=(?!=)"), code);

        foreach (var setter in new[]
                 {
                     "SprobujUstawicNabywceWedlugId", "SprobujUstawicOdbiorceWedlugId", "SprobujUstawicPlatnikaWedlugId",
                     "SprobujUstawicSprzedawceWedlugId", "SprobujUstawicDostawceWedlugId",
                 })
        {
            Assert.Contains(setter, code);
        }

        // Links are read in SQL and fail closed (DocumentLinks.Read gives an empty list when a collection fails), and checked
        // again on Nexo's copy; an unreadable MoznaZapisac refuses; discarding the copy never hides a save.
        Assert.DoesNotContain("DocumentLinks.Read(", code);
        Assert.Contains("d.DokumentPowiazany", code);
        Assert.Contains("CopyLinks(data, name, logger)", code);
        Assert.Contains("canSave == null", code);
        Assert.Matches(new Regex(@"finally\s*\{[^}]*Discard\(opened, id, logger\);", RegexOptions.Singleline), code);

        // The number is checked before the replay, so a wrong id never answers 200; the cleared bank account is put back
        // only from the new card's own accounts; a liability's repayment account is checked against the financial party.
        Assert.True(code.IndexOf("Rules.CheckExpectedNumber(facts, request)", StringComparison.Ordinal)
                    < code.IndexOf("Rules.IsAlreadyApplied(current, target)", StringComparison.Ordinal));
        Assert.Contains("card?.Rachunki", code);
        Assert.Contains("data.RachunekBankowyKlienta = accounts.First(r => r.Id == accountId);", code);
        Assert.Contains("Rules.CheckRepaymentAccounts(name, facts.Settlements, financialParty.Value)", code);
        Assert.Contains("r.RachunekBankowySplaty.Wlasciciel.Id", code);
        Assert.Contains("Rules.CheckPrinted(name, read.RecipientPrinted, RecipientPrintedOf(data), Rules.RecipientPrinted)", code);
        Assert.Contains("Rules.CheckPrinted(name, read.PayerPrinted, PayerPrintedOf(data), Rules.PayerPrinted)", code);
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
