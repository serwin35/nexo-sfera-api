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
        string? ksefStatus = null,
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
        new(id, "K0502", "Kowalski Sp. z o.o.", "5260000000", active, oneTime, undefined);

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
        Assert.Empty(Rules.CheckDocument(Fs(ksefStatus: "NieWyslano"), Rules.Buyer, NoBranches));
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
        Assert.Contains(changes, c => c.Contains("payment 31 from kind 3, 1230.00, due 2026-12-17 to kind 3, 1205.40, due 2026-12-31", StringComparison.Ordinal));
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

    // ---- After the save ----

    private static IReadOnlyDictionary<string, int?> Planned() =>
        Rules.Effective("FS", new Rules.PartyFields(Kept, null, null, null, null, OwnCompany, Kept));

    private static Rules.SavedState Saved(
        int? main = Kept, int? payer = Kept, int? history = Kept, decimal net = 1000m, int? settlementContractor = Kept) =>
        new(new Rules.PartyFields(main, null, null, null, null, OwnCompany, payer), history, net, 1230m,
            new[] { new Rules.Settlement(9001, 1230m, 1230m, 0, settlementContractor) });

    [Fact]
    public void ASaveAsPlannedIsKept()
    {
        Assert.Empty(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(), Kept, 1000m, 1230m));
    }

    [Fact]
    public void ARoleOrPrintedDataNotSavedAsPlannedIsNotKept()
    {
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(main: Duplicate, history: Duplicate), Kept, 1000m, 1230m),
            e => e.StartsWith("buyer: saved as contractor 501, not contractor 502.", StringComparison.Ordinal));
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(payer: Duplicate), Kept, 1000m, 1230m),
            e => e.StartsWith("payer: saved as contractor 501; Nexo had it as contractor 502", StringComparison.Ordinal));
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(history: Duplicate), Kept, 1000m, 1230m),
            e => e.Contains("the printed contractor data (PodmiotWybrany) belongs to contractor 501", StringComparison.Ordinal));
        Assert.Contains(Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(net: 999m), Kept, 1000m, 1230m),
            e => e.StartsWith("totals: net 1000.00 → 999.00", StringComparison.Ordinal));
    }

    [Fact]
    public void ASettlementLeftOnTheOldCardIsNotKept()
    {
        var errors = Rules.NotKept("FS", Rules.Buyer, Kept, Planned(), Saved(settlementContractor: Duplicate), Kept, 1000m, 1230m);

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

    // ---- The writer ----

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
