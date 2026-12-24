using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.DocumentDatesRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// A saved purchase invoice gets corrected dates, and the number of the corrected period, only when nothing settles,
/// books or locks it and Nexo's numbering follows the corrected date; anything else is refused before the save. The two
/// invoices behind the change: FZ 2924/11/1 (entry date typed 2924-11-08) and FZ 2024/04/62 (issued 2023-04-23).
/// </summary>
public sealed class DocumentDatesRulesTests
{
    private static readonly DateTime Today = new(2026, 12, 9);
    private static readonly string[] NoBranches = Array.Empty<string>();

    /// <summary>FZ 2924/11/1 (id 113535, DEPOL, FV 1517/11/2024): received "2924-11-08", unsettled, one deferred payment.</summary>
    private static Rules.DocumentFacts Depol(
        string symbol = "FZ",
        bool canceled = false,
        string? currency = "PLN",
        string? branch = "DMs",
        string? ksefNumber = null,
        string? ksefStatus = null,
        decimal remaining = 1230.00m,
        int settlementEntries = 0,
        IReadOnlyList<Rules.Payment>? payments = null,
        int corrections = 0,
        byte? bookingStatus = 1,
        byte? sendStatus = 0,
        string? transaction = "Krajowa",
        DateTime? lockDate = null,
        IReadOnlyList<Rules.LinkedDocument>? linked = null,
        DateTime? saleDate = null) =>
        new(
            113535, symbol, "FZ 2924/11/1", 1,
            new DateTime(2024, 11, 5), new DateTime(2924, 11, 8), saleDate ?? new DateTime(2024, 11, 5), new DateTime(2924, 11, 8),
            canceled, currency, branch, ksefNumber, ksefStatus,
            900, 1230.00m, remaining, settlementEntries,
            payments ?? new[] { new Rules.Payment(31, Rules.Deferred, 1230.00m, new DateTime(2924, 11, 22), 14, false) },
            corrections, bookingStatus, 0, sendStatus, transaction, lockDate,
            linked ?? new[] { new Rules.LinkedDocument(104001, "PZ", "PZ MG/2024/11/12", DocumentLinks.Realizes, new DateTime(2024, 11, 5)) });

    /// <summary>FZ 2024/04/62 (id 115622, BEHAPEX II, F/000189/04/24): issued "2023-04-23", due "2023-05-07".</summary>
    private static Rules.DocumentFacts Behapex(DateTime? lockDate = null) =>
        new(
            115622, "FZ", "FZ 2024/04/62", 62,
            new DateTime(2023, 4, 23), new DateTime(2024, 4, 25), new DateTime(2023, 4, 23), new DateTime(2024, 4, 25),
            false, "PLN", "DMs", null, null,
            901, 615.00m, 615.00m, 0,
            new[] { new Rules.Payment(32, Rules.Deferred, 615.00m, new DateTime(2023, 5, 7), 14, false) },
            0, 1, 0, 0, "Krajowa", lockDate, Array.Empty<Rules.LinkedDocument>());

    private static DocumentDatesRequest DepolFix(bool validateOnly = false) => new()
    {
        EntryDate = new DateTime(2024, 11, 8),
        ExpectedNumber = "FZ 2924/11/1",
        ValidateOnly = validateOnly,
    };

    private static DocumentDatesRequest BehapexFix() => new()
    {
        IssueDate = new DateTime(2024, 4, 23),
        DueDate = new DateTime(2024, 5, 7),
        ExpectedNumber = "FZ 2024/04/62",
    };

    private static Rules.Snapshot DepolBefore() => Rules.Of(Depol());

    private static Rules.Snapshot DepolAfter(string number = "FZ 2024/11/57", int? sequence = 57, DateTime? warehouse = null) =>
        DepolBefore() with
        {
            Number = number,
            Sequence = sequence,
            EntryDate = new DateTime(2024, 11, 8),
            WarehouseDate = warehouse ?? new DateTime(2024, 11, 8),
            DueDate = new DateTime(2024, 11, 22),
        };

    // ---------------------------------------------------------------- request

    [Fact]
    public void TheTwoCorrectionsPassTheRequestChecks()
    {
        Assert.Empty(Rules.CheckRequest(DepolFix(), Today));
        Assert.Empty(Rules.CheckRequest(BehapexFix(), Today));
    }

    [Fact]
    public void ARequestWithoutAnyFieldIsRefused()
    {
        var errors = Rules.CheckRequest(new DocumentDatesRequest { ValidateOnly = true }, Today);
        Assert.Contains("Send at least one of issueDate, entryDate, saleDate, dueDate, number.", errors);
    }

    [Fact]
    public void ASaveNeedsTheCurrentNumberAndAValidateOnlyDoesNot()
    {
        var save = Rules.CheckRequest(new DocumentDatesRequest { EntryDate = new DateTime(2024, 11, 8) }, Today);
        Assert.Contains(save, e => e.StartsWith("expectedNumber: required to save", StringComparison.Ordinal));

        Assert.Empty(Rules.CheckRequest(new DocumentDatesRequest { EntryDate = new DateTime(2024, 11, 8), ValidateOnly = true }, Today));
        Assert.Contains("expectedNumber: must not be empty.",
            Rules.CheckRequest(new DocumentDatesRequest { EntryDate = new DateTime(2024, 11, 8), ExpectedNumber = " " }, Today));
    }

    [Fact]
    public void DatesAfterTodayBeforeTwoThousandOrWithATimeAreRefused()
    {
        var errors = Rules.CheckRequest(new DocumentDatesRequest
        {
            EntryDate = new DateTime(2924, 11, 8),
            IssueDate = new DateTime(1999, 12, 31),
            SaleDate = new DateTime(2024, 11, 8, 10, 30, 0),
            ValidateOnly = true,
        }, Today);

        Assert.Contains("entryDate: 2924-11-08 is after today (2026-12-09).", errors);
        Assert.Contains("issueDate: must not be before 2000-01-01.", errors);
        Assert.Contains("saleDate: send a date without a time (yyyy-MM-dd).", errors);
    }

    [Fact]
    public void ADueDateMayLieAfterToday()
    {
        Assert.Empty(Rules.CheckRequest(new DocumentDatesRequest { DueDate = new DateTime(2027, 1, 15), ValidateOnly = true }, Today));
    }

    [Fact]
    public void AnEntryDateBeforeTheIssueDateAndADueDateBeforeItAreRefused()
    {
        var errors = Rules.CheckRequest(new DocumentDatesRequest
        {
            IssueDate = new DateTime(2024, 4, 23),
            EntryDate = new DateTime(2024, 4, 22),
            DueDate = new DateTime(2024, 4, 1),
            ValidateOnly = true,
        }, Today);

        Assert.Contains("entryDate: 2024-04-22 is before issueDate 2024-04-23; an invoice is received on or after its date.", errors);
        Assert.Contains("dueDate: 2024-04-01 is before issueDate 2024-04-23.", errors);
    }

    [Fact]
    public void AStatedNumberNeedsADateAndARange()
    {
        var alone = Rules.CheckRequest(new DocumentDatesRequest { Number = 57, ValidateOnly = true }, Today);
        Assert.Contains(alone, e => e.StartsWith("number: send it with the corrected date", StringComparison.Ordinal));

        var zero = Rules.CheckRequest(new DocumentDatesRequest { EntryDate = new DateTime(2024, 11, 8), Number = 0, ValidateOnly = true }, Today);
        Assert.Contains($"number: must be between 1 and {Rules.MaxNumber}.", zero);
    }

    [Fact]
    public void AFieldTheEndpointDoesNotApplyIsRefused()
    {
        var request = DepolFix();
        request.UnknownFields = new Dictionary<string, JsonElement> { ["dataWprowadzenia"] = JsonDocument.Parse("\"2024-11-08\"").RootElement };

        var errors = Rules.CheckRequest(request, Today);

        Assert.Single(errors);
        Assert.StartsWith("dataWprowadzenia: not applied by this endpoint", errors[0], StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- expected number and replay

    [Fact]
    public void TheExpectedNumberIsComparedWithoutCaseAndWhitespace()
    {
        Assert.Null(Rules.CheckExpected(new DocumentDatesRequest { ExpectedNumber = "fz2924/11/1" }, Depol()));
        Assert.Null(Rules.CheckExpected(new DocumentDatesRequest(), Depol()));

        var conflict = Rules.CheckExpected(new DocumentDatesRequest { ExpectedNumber = "FZ 2024/11/1" }, Depol());
        Assert.Equal("expectedNumber: documentId 113535 (FZ 2924/11/1) has number FZ 2924/11/1, the request expects FZ 2024/11/1; " +
                     "nothing was changed.", conflict);
    }

    [Fact]
    public void ARetryAfterTheSaveIsRecognisedThoughTheNumberMoved()
    {
        var saved = Depol() with { Number = "FZ 2024/11/57", Sequence = 57, EntryDate = new DateTime(2024, 11, 8) };

        Assert.True(Rules.IsAlreadyApplied(DepolFix(), saved));
        Assert.False(Rules.IsAlreadyApplied(DepolFix(), Depol()));
        Assert.False(Rules.IsAlreadyApplied(new DocumentDatesRequest { EntryDate = new DateTime(2024, 11, 8), Number = 12 }, saved));
    }

    [Fact]
    public void ADueDateIsReplayedOnlyOnASinglePayment()
    {
        var request = new DocumentDatesRequest { DueDate = new DateTime(2023, 5, 7) };
        Assert.True(Rules.IsAlreadyApplied(request, Behapex()));

        var twoPayments = Behapex() with
        {
            Payments = new[]
            {
                new Rules.Payment(1, Rules.Deferred, 300m, new DateTime(2023, 5, 7), 14, false),
                new Rules.Payment(2, Rules.Deferred, 315m, new DateTime(2023, 6, 7), 45, false),
            },
        };
        Assert.False(Rules.IsAlreadyApplied(request, twoPayments));
    }

    // ---------------------------------------------------------------- document

    [Fact]
    public void BothInvoicesMayBeCorrected()
    {
        Assert.Empty(Rules.CheckDocument(Depol(), DepolFix(), NoBranches));
        Assert.Empty(Rules.CheckDocument(Behapex(), BehapexFix(), NoBranches));
    }

    [Fact]
    public void ADocumentOutsideTheKeysBranchesGetsOnlyTheNotFoundAnswer()
    {
        var errors = Rules.CheckDocument(Depol(branch: "IT", canceled: true), DepolFix(), new[] { "DMs" });

        Assert.Equal(new[] { RequestBranch.NotAccessible("documentId", 113535) }, errors);
        Assert.False(Rules.Accessible(Depol(branch: "IT"), new[] { "DMs" }));
        Assert.True(Rules.Accessible(Depol(branch: "IT"), NoBranches));
    }

    [Fact]
    public void OnlyAPurchaseInvoiceIsChanged()
    {
        Assert.Contains(Rules.CheckDocument(Depol(symbol: "KFZ"), DepolFix(), NoBranches),
            e => e.Contains("a purchase correction (KFZ) is not changed here", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Depol(symbol: "FS"), DepolFix(), NoBranches),
            e => e.EndsWith("only FZ is changed by this endpoint.", StringComparison.Ordinal));
    }

    [Fact]
    public void CancelledForeignCurrencyAndKsefInvoicesAreRefused()
    {
        var name = "documentId 113535 (FZ 2924/11/1)";
        Assert.Contains($"{name}: it is cancelled.", Rules.CheckDocument(Depol(canceled: true), DepolFix(), NoBranches));
        Assert.Contains(Rules.CheckDocument(Depol(currency: "EUR"), DepolFix(), NoBranches),
            e => e.StartsWith($"{name}: it is in EUR; its exchange rate follows the dates", StringComparison.Ordinal));
        Assert.Contains($"{name}: it has KSeF number 5260250274-20241105-ABC; the e-invoice in KSeF fixes its dates.",
            Rules.CheckDocument(Depol(ksefNumber: "5260250274-20241105-ABC"), DepolFix(), NoBranches));
        Assert.Contains($"{name}: its KSeF status is PrzyjetoWKsef; the e-invoice in KSeF fixes its dates.",
            Rules.CheckDocument(Depol(ksefStatus: "PrzyjetoWKsef"), DepolFix(), NoBranches));
        Assert.Empty(Rules.CheckDocument(Depol(ksefStatus: "NiePodlega"), DepolFix(), NoBranches));
    }

    [Fact]
    public void ACorrectedInvoiceIsRefused()
    {
        Assert.Contains(Rules.CheckDocument(Depol(corrections: 1), DepolFix(), NoBranches),
            e => e.Contains("it has 1 correction(s) (KFZ)", StringComparison.Ordinal));
    }

    [Fact]
    public void ASettledInvoiceIsRefusedFullyOrInPart()
    {
        Assert.Contains(Rules.CheckDocument(Depol(remaining: 230.00m), DepolFix(), NoBranches),
            e => e.Contains("it is already settled (fully or in part: 1000.00 of 1230.00)", StringComparison.Ordinal));
        Assert.Contains(Rules.CheckDocument(Depol(settlementEntries: 1), DepolFix(), NoBranches),
            e => e.Contains("it is already settled", StringComparison.Ordinal));
    }

    [Fact]
    public void AnImmediatePaymentOrAFinanceDocumentIsRefused()
    {
        var immediate = Depol(payments: new[] { new Rules.Payment(31, 2, 1230.00m, null, null, true) });
        Assert.Contains(Rules.CheckDocument(immediate, DepolFix(), NoBranches),
            e => e.Contains("payment 31 is not deferred", StringComparison.Ordinal) &&
                 e.Contains("PUT /api/documents/113535/payment-terms", StringComparison.Ordinal));

        var withFinance = Depol(payments: new[] { new Rules.Payment(31, Rules.Deferred, 1230.00m, null, 14, true) });
        Assert.Contains(Rules.CheckDocument(withFinance, DepolFix(), NoBranches),
            e => e.Contains("payment 31 has a finance document", StringComparison.Ordinal));
    }

    [Fact]
    public void ADueDateNeedsExactlyOnePayment()
    {
        var request = BehapexFix();
        Assert.Contains("dueDate: documentId 113535 (FZ 2924/11/1) has no payment to carry a due date.",
            Rules.CheckDocument(Depol(payments: Array.Empty<Rules.Payment>()), new DocumentDatesRequest { DueDate = new DateTime(2024, 11, 22) }, NoBranches));

        var two = Behapex() with
        {
            Payments = new[]
            {
                new Rules.Payment(1, Rules.Deferred, 300m, new DateTime(2023, 5, 7), 14, false),
                new Rules.Payment(2, Rules.Deferred, 315m, new DateTime(2023, 6, 7), 45, false),
            },
        };
        Assert.Contains(Rules.CheckDocument(two, request, NoBranches), e => e.StartsWith("dueDate: documentId 115622", StringComparison.Ordinal));

        // Without a due date, the dates of an invoice paid in instalments may change.
        Assert.Empty(Rules.CheckDocument(two, new DocumentDatesRequest { IssueDate = new DateTime(2024, 4, 23) }, NoBranches));
    }

    [Theory]
    [InlineData((byte)3, true)]
    [InlineData((byte)4, true)]
    [InlineData((byte)5, true)]
    [InlineData((byte)0, false)]
    [InlineData((byte)1, false)]
    [InlineData((byte)2, false)]
    [InlineData((byte)6, false)]
    public void ADocumentBeingBookedOrBookedIsRefused(byte status, bool refused)
    {
        var errors = Rules.CheckDocument(Depol(bookingStatus: status), DepolFix(), NoBranches);
        Assert.Equal(refused, errors.Any(e => e.Contains("DokumentDoKsiegowania.StatusKsiegowy", StringComparison.Ordinal)));
    }

    [Fact]
    public void ANewDateInTheLockedPeriodIsRefused()
    {
        // The lock follows the receipt date; the new one, 2024-11-08, lies in the period locked up to 2024-12-31.
        var locked = Depol(lockDate: new DateTime(2024, 12, 31)) with { LockDateField = Rules.EntryField };
        Assert.Contains("entryDate: the new date 2024-11-08 is in a locked period (Nexo's period lock is 2024-12-31); unlock it in Nexo first.",
            Rules.CheckDocument(locked, DepolFix(), NoBranches));

        // acceptOldDateInLockedPeriod never lets a new date into the locked period.
        var accepted = DepolFix();
        accepted.AcceptOldDateInLockedPeriod = true;
        Assert.Contains(Rules.CheckDocument(locked, accepted, NoBranches), e => e.StartsWith("entryDate: the new date", StringComparison.Ordinal));

        Assert.Empty(Rules.CheckDocument(Depol(lockDate: new DateTime(2024, 10, 31)) with { LockDateField = Rules.EntryField }, DepolFix(), NoBranches));
    }

    [Fact]
    public void AnOldDateInTheLockedPeriodNeedsTheExplicitOverride()
    {
        // FZ 2024/04/62 with a lock that follows the original's (issue) date and 2023 locked: the typo 2023-04-23 is locked.
        var facts = Behapex(lockDate: new DateTime(2023, 12, 31)) with { LockDateField = Rules.IssueField };

        var refused = Rules.CheckDocument(facts, BehapexFix(), NoBranches);
        Assert.Contains(refused, e => e.StartsWith("issueDate: the current date 2023-04-23 is in a locked period", StringComparison.Ordinal)
                                     && e.Contains("acceptOldDateInLockedPeriod: true", StringComparison.Ordinal));
        Assert.Empty(Rules.OldDatesInLockedPeriod(facts, BehapexFix()));

        var accepted = BehapexFix();
        accepted.AcceptOldDateInLockedPeriod = true;
        Assert.Empty(Rules.CheckDocument(facts, accepted, NoBranches));
        var warning = Assert.Single(Rules.OldDatesInLockedPeriod(facts, accepted));
        Assert.StartsWith("WARNING issueDate: the current date 2023-04-23 lies in the period locked up to 2023-12-31", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLockIsCheckedOnlyOnTheDateNexoLocksOn()
    {
        // Lock on the receipt date: the issue date of FZ 2024/04/62 is not checked against it, old or new.
        var onEntry = Behapex(lockDate: new DateTime(2023, 12, 31)) with { LockDateField = Rules.EntryField };
        Assert.Empty(Rules.CheckDocument(onEntry, BehapexFix(), NoBranches));
        Assert.Empty(Rules.OldDatesInLockedPeriod(onEntry, BehapexFix()));
    }

    [Fact]
    public void AnUnreadableLockSettingRefusesOnlyWhenALockIsSet()
    {
        var unreadable = Behapex(lockDate: new DateTime(2023, 12, 31)) with { LockSettingUnreadable = true };
        Assert.Contains(Rules.CheckDocument(unreadable, BehapexFix(), NoBranches),
            e => e.Contains("RodzajDatyDlaBlokadyOkresu) could not be read", StringComparison.Ordinal));

        Assert.Empty(Rules.CheckDocument(Behapex() with { LockSettingUnreadable = true }, BehapexFix(), NoBranches));
    }

    [Fact]
    public void TheReceiptDateMayNotFallBeforeTheIssueDate()
    {
        var errors = Rules.CheckDocument(Depol(), new DocumentDatesRequest { EntryDate = new DateTime(2024, 11, 4) }, NoBranches);
        Assert.Contains("documentId 113535 (FZ 2924/11/1): the receipt date 2024-11-04 would be before the issue date 2024-11-05.", errors);
    }

    [Fact]
    public void ADueDateBeforeTheIssueDateIsRefused()
    {
        var errors = Rules.CheckDocument(Behapex(), new DocumentDatesRequest { DueDate = new DateTime(2023, 4, 1) }, NoBranches);
        Assert.Contains("dueDate: 2023-04-01 is before the issue date 2023-04-23 of documentId 115622 (FZ 2024/04/62).", errors);
    }

    [Fact]
    public void AnInvoiceSentToTheAccountingOfficeIsAWarningOnly()
    {
        var facts = Depol(sendStatus: Rules.SentToOffice);
        Assert.Empty(Rules.CheckDocument(facts, DepolFix(), NoBranches));
        Assert.Contains(Rules.Warnings(facts, DepolFix()), w => w.Contains("sent to the accounting office", StringComparison.Ordinal));
        Assert.Empty(Rules.Warnings(Depol(), DepolFix()));
    }

    // ---------------------------------------------------------------- numbering

    [Fact]
    public void TheNumberingDateIsNexosAnswerElseTheDateTheNumberCarries()
    {
        Assert.Equal(Rules.IssueField, Rules.NumberingDate(Depol(), false, true));
        Assert.Equal(Rules.EntryField, Rules.NumberingDate(Depol(), null, null));
        Assert.Equal(Rules.EntryField, Rules.NumberingDate(Behapex(), null, null));

        var yearly = Behapex() with { Number = "FZ 62/2024" };
        Assert.Null(Rules.NumberingDate(yearly, null, null));
    }

    [Theory]
    [InlineData("FZ 2924/11/1", 2924, 11, true)]
    [InlineData("FZ 2024/04/62", 2024, 4, true)]
    [InlineData("FZ 2024/04/62", 2023, 4, false)]
    [InlineData("FZ 24/11/000007", 2024, 11, true)]
    [InlineData("FZ 7/11/2024", 2024, 11, true)]
    [InlineData("FZ 62/2024", 2024, 4, false)]
    [InlineData(null, 2024, 4, false)]
    public void APeriodIsFoundInTheNumber(string? number, int year, int month, bool expected)
    {
        Assert.Equal(expected, Rules.ContainsPeriod(number, new DateTime(year, month, 1)));
    }

    [Fact]
    public void FZ2924RenumberedIntoTheCorrectedPeriodPasses()
    {
        Assert.Empty(Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), DepolAfter(), Depol().Linked, NoBranches));
    }

    [Fact]
    public void ANumberNexoKeptInTheOldPeriodIsRefused()
    {
        var kept = DepolAfter(number: "FZ 2924/11/1", sequence: 1);
        var errors = Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), kept, Depol().Linked, NoBranches);
        Assert.Contains("number: Nexo would number the invoice FZ 2924/11/1, which is not in the period of the corrected entryDate " +
                        "(2024-11); nothing was saved.", errors);

        var wrong = DepolAfter(number: "FZ 2024/12/3", sequence: 3);
        Assert.Contains(Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), wrong, Depol().Linked, NoBranches),
            e => e.StartsWith("number: Nexo would number the invoice FZ 2024/12/3", StringComparison.Ordinal));
    }

    [Fact]
    public void FZ2024IssueDateFixKeepsItsNumber()
    {
        var before = Rules.Of(Behapex());
        var after = before with { IssueDate = new DateTime(2024, 4, 23), DueDate = new DateTime(2024, 5, 7) };

        Assert.Empty(Rules.CheckPlanned(BehapexFix(), Rules.EntryField, before, after, Array.Empty<Rules.LinkedDocument>(), NoBranches));

        var renumbered = after with { Number = "FZ 2024/04/63", Sequence = 63 };
        Assert.Contains("number: Nexo would renumber the invoice from FZ 2024/04/62 to FZ 2024/04/63 although its entryDate stays " +
                        "in 2024-04; nothing was saved.",
            Rules.CheckPlanned(BehapexFix(), Rules.EntryField, before, renumbered, Array.Empty<Rules.LinkedDocument>(), NoBranches));
    }

    [Fact]
    public void ARenumberTheBridgeCannotPlaceIsRefused()
    {
        var before = Rules.Of(Behapex() with { Number = "FZ 62/2024" });
        var after = before with { Number = "FZ 1/2023", Sequence = 1, EntryDate = new DateTime(2023, 12, 1) };
        var request = new DocumentDatesRequest { EntryDate = new DateTime(2023, 12, 1), ExpectedNumber = "FZ 62/2024" };

        Assert.Contains(Rules.CheckPlanned(request, null, before, after, Array.Empty<Rules.LinkedDocument>(), NoBranches),
            e => e.Contains("cannot tell which date the series follows", StringComparison.Ordinal));
    }

    [Fact]
    public void AStatedNumberMustBeTheOneNexoShows()
    {
        var request = DepolFix();
        request.Number = 31;

        Assert.Empty(Rules.CheckPlanned(request, Rules.EntryField, DepolBefore(), DepolAfter("FZ 2024/11/31", 31), Depol().Linked, NoBranches));
        Assert.Contains("number: Nexo shows FZ 2024/11/57 after reserving 31; nothing was saved.",
            Rules.CheckPlanned(request, Rules.EntryField, DepolBefore(), DepolAfter(), Depol().Linked, NoBranches));
    }

    [Fact]
    public void AStatedNumberWithoutAPeriodMoveIsRefused()
    {
        var before = Rules.Of(Behapex());
        var request = BehapexFix();
        request.Number = 70;
        var after = before with { IssueDate = new DateTime(2024, 4, 23), DueDate = new DateTime(2024, 5, 7) };

        Assert.Contains("number: the corrected dates keep the invoice in its numbering period (2024-04); its number FZ 2024/04/62 stays.",
            Rules.CheckPlanned(request, Rules.EntryField, before, after, Array.Empty<Rules.LinkedDocument>(), NoBranches));
    }

    [Fact]
    public void ARequestedValueNexoDidNotHoldIsRefused()
    {
        var before = Rules.Of(Behapex());
        var after = before with { IssueDate = new DateTime(2024, 4, 23) };

        Assert.Contains("dueDate: Nexo holds 2023-05-07 after the change, the request 2024-05-07; nothing was saved.",
            Rules.CheckPlanned(BehapexFix(), Rules.EntryField, before, after, Array.Empty<Rules.LinkedDocument>(), NoBranches));
    }

    [Fact]
    public void ANumberMissingAfterTheChangeIsRefused()
    {
        var after = DepolAfter(number: "FZ 2024/11/Auto", sequence: null);
        Assert.Contains(Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), after, Depol().Linked, NoBranches),
            e => e.StartsWith("number: Nexo shows no number after the change", StringComparison.Ordinal));
    }

    [Fact]
    public void AWarehouseDateMoveIsRefusedOnlyWithAnOwnStockDocument()
    {
        // Realizing a PZ ("Faktura zakupu do PZ"): the PZ is not the invoice's own stock document.
        Assert.Empty(Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), DepolAfter(), Depol().Linked, NoBranches));

        var automatic = new[] { new Rules.LinkedDocument(104002, "PZ", "PZ MG/2924/11/1", DocumentLinks.Related, new DateTime(2924, 11, 8)) };
        Assert.Contains(Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), DepolAfter(), automatic, NoBranches),
            e => e.StartsWith("warehouseDate: Nexo would also move the warehouse date from 2924-11-08 to 2024-11-08", StringComparison.Ordinal)
                 && e.Contains("PZ MG/2924/11/1", StringComparison.Ordinal));

        // The warehouse date kept: no refusal even with an own stock document.
        Assert.Empty(Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), DepolAfter(warehouse: new DateTime(2924, 11, 8)), automatic, NoBranches));
    }

    [Fact]
    public void ALinkedDocumentOfAnotherBranchIsWithheld()
    {
        var other = new Rules.LinkedDocument(104002, "PZ", "PZ IT/2924/11/1", DocumentLinks.Related, new DateTime(2924, 11, 8))
        {
            Unit = DocumentUnit.In("IT"),
        };
        var own = new Rules.LinkedDocument(104003, "PZ", "PZ MG/2924/11/2", DocumentLinks.Related, new DateTime(2924, 11, 8))
        {
            Unit = DocumentUnit.In("DMs"),
        };
        var facts = Depol(linked: new[] { other, own });
        var key = new[] { "DMs" };

        var links = DocumentDatesWriter.NewResult(facts, DepolFix(), DepolBefore(), key).LinkedDocuments;
        Assert.Equal((null, null, null, false), (links[0].Id, links[0].Number, links[0].Date, links[0].Accessible));
        Assert.Equal(("PZ", DocumentLinks.Related), (links[0].Symbol, links[0].RelationType));
        Assert.Equal((104003, "PZ MG/2924/11/2", new DateTime(2924, 11, 8), true),
            (links[1].Id, links[1].Number, links[1].Date, links[1].Accessible));

        var error = Assert.Single(Rules.CheckPlanned(DepolFix(), Rules.EntryField, DepolBefore(), DepolAfter(), facts.Linked, key));
        Assert.Contains("(PZ in a branch this API key was not granted (related), PZ MG/2924/11/2 (id 104003, related))", error);

        // A unit that was not read is withheld too; a key without a branch limit sees both.
        var unread = Depol(linked: new[] { other with { Unit = null } });
        Assert.Null(Assert.Single(DocumentDatesWriter.NewResult(unread, DepolFix(), DepolBefore(), key).LinkedDocuments).Id);
        Assert.Equal(new int?[] { 104002, 104003 },
            DocumentDatesWriter.NewResult(facts, DepolFix(), DepolBefore(), NoBranches).LinkedDocuments.Select(l => l.Id));
    }

    // ---------------------------------------------------------------- report

    [Fact]
    public void TheChangesListTheNumberAndWhatNexoChangedItself()
    {
        var changes = Rules.Changes(DepolFix(), DepolBefore(), DepolAfter());

        Assert.Equal(new[] { "number", "entryDate", "warehouseDate", "dueDate" }, changes.Select(c => c.Field).ToArray());
        var number = changes[0];
        Assert.Equal(("FZ 2924/11/1", "FZ 2024/11/57", false), (number.Before, number.After, number.Requested));
        Assert.True(changes[1].Requested);
        Assert.Equal(("2924-11-08", "2024-11-08"), (changes[1].Before, changes[1].After));
        Assert.False(changes[2].Requested);
        Assert.False(changes[3].Requested);
    }

    [Fact]
    public void TheVatFlagsNexoReevaluatesAreReportedWhenTheyChange()
    {
        var before = Rules.Of(Behapex()) with { VatDeductible = true, SplitPayment = false };
        var after = before with { IssueDate = new DateTime(2024, 4, 23), DueDate = new DateTime(2024, 5, 7), SplitPayment = true };

        var changes = Rules.Changes(BehapexFix(), before, after);

        Assert.Equal(new[] { "issueDate", "dueDate", "splitPayment" }, changes.Select(c => c.Field).ToArray());
        Assert.Equal(("false", "true", false), (changes[2].Before, changes[2].After, changes[2].Requested));
        Assert.Equal("WymagaPodzielonejPlatnosci", changes[2].NexoField);

        // A flag that could not be read is not reported as a change.
        Assert.DoesNotContain(Rules.Changes(BehapexFix(), Rules.Of(Behapex()), after), c => c.Field == "vatDeductible" || c.Field == "splitPayment");
    }

    [Fact]
    public void ADateStillInTheFutureIsAWarning()
    {
        var after = DepolAfter() with { SaleDate = new DateTime(2924, 11, 8) };
        Assert.Equal(new[] { "saleDate is still 2924-11-08, after today; send saleDate if it carries the same typo." },
            Rules.FutureDates(after, Today));
        Assert.Empty(Rules.FutureDates(DepolAfter(), Today));

        // The endpoint never sets a warehouse date, so it does not ask for one.
        Assert.Equal(new[] { "warehouseDate is still 2924-11-08, after today; this endpoint does not change warehouse dates, check it in Subiekt." },
            Rules.FutureDates(DepolAfter(warehouse: new DateTime(2924, 11, 8)), Today));
    }

    [Fact]
    public void APurchaseDateFarFromTheIssueDateIsAWarning()
    {
        var before = Rules.Of(Behapex());
        var after = before with { IssueDate = new DateTime(2024, 4, 23), DueDate = new DateTime(2024, 5, 7), WarehouseDate = new DateTime(2024, 4, 25) };

        Assert.Equal(new[] { "saleDate is 2023-04-23, more than 90 days from issueDate 2024-04-23; send saleDate if it carries the same typo." },
            Rules.DistantDates(BehapexFix(), after));

        var withSale = BehapexFix();
        withSale.SaleDate = new DateTime(2024, 4, 23);
        Assert.Empty(Rules.DistantDates(withSale, after));
        Assert.Empty(Rules.DistantDates(BehapexFix(), after with { SaleDate = new DateTime(2024, 4, 20) }));
    }

    [Fact]
    public void FZ2924MovesFromVatPeriod2924_11To2024_11()
    {
        var vat = Rules.VatImpact(DepolBefore(), DepolAfter(), "Krajowa", Today);

        Assert.Equal(("2924-11", "2024-11", true), (vat.PeriodBefore, vat.PeriodAfter, vat.PeriodMoves));
        Assert.True(vat.EntryDateChanges);
        Assert.False(vat.IssueDateChanges);
        // December 2026: the art. 86 ust. 11 window for 2024-11 (JPK_V7 up to 2025-02, due 2025-03-25) has long passed.
        var note = Assert.Single(vat.Notes);
        Assert.Contains("(2024-11 to 2025-02, the last JPK_V7 due 2025-03-25) has passed (today 2026-12-09)", note, StringComparison.Ordinal);
        Assert.Contains("needs a correction for 2024-11 (art. 86 ust. 13); whether a later period within the ust. 11 window " +
                        "(2024-12 to 2025-02) is accepted is the accountant's decision.", note, StringComparison.Ordinal);
    }

    [Fact]
    public void FZ2024KeepsItsVatPeriodButItsPurchaseRowDateChanges()
    {
        var before = Rules.Of(Behapex());
        var vat = Rules.VatImpact(before, before with { IssueDate = new DateTime(2024, 4, 23) }, "Krajowa", Today);

        Assert.Equal(("2024-04", "2024-04", false), (vat.PeriodBefore, vat.PeriodAfter, vat.PeriodMoves));
        Assert.True(vat.IssueDateChanges);
        Assert.Single(vat.Notes);
        Assert.Contains("DataZakupu", vat.Notes[0], StringComparison.Ordinal);
        Assert.Contains("does not move", vat.Notes[0], StringComparison.Ordinal);
    }

    [Fact]
    public void AnIntraEuAcquisitionGetsItsOwnNote()
    {
        var vat = Rules.VatImpact(DepolBefore(), DepolAfter(), "WNT (Wewnątrzwspólnotowe nabycie towarów)", Today);
        Assert.Contains(vat.Notes, n => n.StartsWith("The trade transaction is WNT", StringComparison.Ordinal));
        Assert.DoesNotContain(Rules.VatImpact(DepolBefore(), DepolAfter(), "Krajowa", Today).Notes,
            n => n.StartsWith("The trade transaction", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatNexoDidNotKeepIsReportedPerField()
    {
        var planned = DepolAfter();
        Assert.Empty(Rules.NotKept(113535, DepolFix(), planned, planned));

        var problems = Rules.NotKept(113535, DepolFix(), planned,
            planned with { EntryDate = new DateTime(2924, 11, 8), Number = "FZ 2024/11/58" });
        Assert.Equal(2, problems.Count);
        Assert.StartsWith("entryDate: document 113535 was saved, but Nexo keeps 2924-11-08 (the request 2024-11-08)", problems[0], StringComparison.Ordinal);
        Assert.StartsWith("number: document 113535 was saved as FZ 2024/11/58, but Nexo showed FZ 2024/11/57 before the save", problems[1], StringComparison.Ordinal);

        Assert.Equal("document 113535 was saved, but reading it back failed (timeout); check it with GET /api/documents/113535.",
            Rules.ReadBackFailed(113535, "timeout"));
    }

    // ---------------------------------------------------------------- review fixes

    [Fact]
    public void AStatedNumberIsReservedOnlyOnceNexoMovedTheInvoiceToAnotherCounter()
    {
        var request = DepolFix();
        request.Number = 31;
        var before = DepolBefore() with { Counter = 7 };

        Assert.Null(Rules.CheckBeforeReserve(request, Rules.EntryField, before, DepolAfter() with { Counter = 12 }));
        Assert.Null(Rules.CheckBeforeReserve(request, Rules.EntryField, DepolBefore(), DepolAfter()));
        Assert.Null(Rules.CheckBeforeReserve(DepolFix(), Rules.EntryField, before, before));

        var kept = Rules.CheckBeforeReserve(request, Rules.EntryField, before, DepolAfter("FZ 2924/11/1", 1) with { Counter = 7 });
        Assert.Equal("number 31: after the corrected entryDate Nexo still shows FZ 2924/11/1 (counter 7), not a number of 2024-11; " +
                     "nothing was reserved.", kept);

        var sameCounter = Rules.CheckBeforeReserve(request, Rules.EntryField, before, DepolAfter() with { Counter = 7 });
        Assert.StartsWith("number 31: after the corrected entryDate Nexo still shows FZ 2024/11/57 (counter 7)", sameCounter, StringComparison.Ordinal);

        var behapex = BehapexFix();
        behapex.Number = 70;
        var behapexBefore = Rules.Of(Behapex());
        Assert.Equal("number 70: the corrected dates keep the invoice in its numbering period (2024-04); its number FZ 2024/04/62 " +
                     "stays. Nothing was reserved.",
            Rules.CheckBeforeReserve(behapex, Rules.EntryField, behapexBefore, behapexBefore with { IssueDate = new DateTime(2024, 4, 23) }));
    }

    /// <summary>The supplier's invoices around FZ 2024/04/62: its own row, a duplicate, another number, a cancelled duplicate.</summary>
    private static Rules.SupplierInvoice[] BehapexInvoices(string duplicateBranch = "DMs", string cancelledBranch = "DMs") => new[]
    {
        new Rules.SupplierInvoice(115622, "FZ 2024/04/62", "F/000189/04/24", false, "DMs"),
        new Rules.SupplierInvoice(98001, "FZ 2023/04/40", "f/000189/04/24 ", false, duplicateBranch),
        new Rules.SupplierInvoice(98002, "FZ 2023/04/41", "F/000189/04/23", false, "DMs"),
        new Rules.SupplierInvoice(98003, "FZ 2023/05/2", "F / 000189/04/24", true, cancelledBranch),
    };

    private static Rules.DocumentFacts BehapexWithNumber() => Behapex() with { ExternalNumber = "F/000189/04/24", SupplierId = 501 };

    [Fact]
    public void AnotherActiveInvoiceWithTheSameSupplierNumberIsADuplicate()
    {
        var facts = BehapexWithNumber();

        var check = Rules.CheckDuplicates(facts, BehapexInvoices(), NoBranches);

        Assert.True(check.Blocks);
        Assert.False(check.HiddenActive);
        Assert.Equal(new[] { 98001, 98003 }, check.Visible.Select(d => d.Id).ToArray());
        Assert.Equal(new[] { 98001 }, check.VisibleActive.Select(d => d.Id).ToArray());
        Assert.Equal("externalNumber: documentId 115622 (FZ 2024/04/62) has supplier invoice number \"F/000189/04/24\", and the " +
                     "supplier already has FZ 2023/04/40 (id 98001) with it; settle which one is the real invoice before correcting " +
                     "its dates. Nothing was changed.", Rules.DuplicateMessage(facts, check));
        Assert.EndsWith("check that this is not the same invoice entered twice.", Rules.DuplicateMessage(facts, check, refused: false), StringComparison.Ordinal);
        Assert.Equal(new[] { "externalNumber: the supplier's cancelled FZ 2023/05/2 (id 98003) has the same invoice number \"F / 000189/04/24\"." },
            Rules.CancelledDuplicates(check));

        var noNumber = Rules.CheckDuplicates(Behapex(), BehapexInvoices(), NoBranches);
        Assert.False(noNumber.Blocks);
        Assert.Empty(noNumber.Visible);
    }

    [Fact]
    public void ADuplicateInAGrantedBranchIsNamed()
    {
        var check = Rules.CheckDuplicates(BehapexWithNumber(), BehapexInvoices(), new[] { "DMs" });

        Assert.True(check.Blocks);
        Assert.False(check.HiddenActive);
        Assert.Equal(new[] { 98001, 98003 }, check.Visible.Select(d => d.Id).ToArray());
        Assert.Contains("FZ 2023/04/40 (id 98001)", Rules.DuplicateMessage(BehapexWithNumber(), check), StringComparison.Ordinal);
        Assert.DoesNotContain(Rules.HiddenDuplicate, Rules.DuplicateMessage(BehapexWithNumber(), check), StringComparison.Ordinal);
    }

    [Fact]
    public void ADuplicateInABranchTheKeyCannotSeeBlocksButIsNeverNamed()
    {
        var facts = BehapexWithNumber();
        var check = Rules.CheckDuplicates(facts, BehapexInvoices(duplicateBranch: "IT", cancelledBranch: "IT"), new[] { "DMs" });

        Assert.True(check.Blocks);
        Assert.True(check.HiddenActive);
        Assert.Empty(check.Visible);
        Assert.Empty(Rules.CancelledDuplicates(check));

        var message = Rules.DuplicateMessage(facts, check);
        Assert.Equal("externalNumber: documentId 115622 (FZ 2024/04/62) has supplier invoice number \"F/000189/04/24\", and a " +
                     "purchase invoice with this supplier invoice number exists in a branch this API key cannot access; settle which " +
                     "one is the real invoice before correcting its dates. Nothing was changed.", message);
        foreach (var hidden in new[] { "98001", "98003", "FZ 2023/04/40", "FZ 2023/05/2", "IT" })
        {
            Assert.DoesNotContain(hidden, message, StringComparison.Ordinal);
        }

        // A match without a branch is seen only by an unlimited key.
        var unbranched = new[] { new Rules.SupplierInvoice(98001, "FZ 2023/04/40", "F/000189/04/24", false) };
        Assert.True(Rules.CheckDuplicates(facts, unbranched, new[] { "DMs" }).HiddenActive);
        Assert.False(Rules.CheckDuplicates(facts, unbranched, NoBranches).HiddenActive);

        // Only a cancelled match elsewhere: nothing blocks and nothing is said.
        var cancelledElsewhere = Rules.CheckDuplicates(facts, new[] { new Rules.SupplierInvoice(98003, "FZ 2023/05/2", "F/000189/04/24", true, "IT") }, new[] { "DMs" });
        Assert.False(cancelledElsewhere.Blocks);
        Assert.Empty(cancelledElsewhere.Visible);
    }

    [Fact]
    public void MixedDuplicatesNameOnlyTheGrantedOnes()
    {
        var facts = BehapexWithNumber();
        var invoices = BehapexInvoices().Append(new Rules.SupplierInvoice(97000, "FZ 2022/04/9", "F/000189/04/24", false, "IT")).ToArray();

        var check = Rules.CheckDuplicates(facts, invoices, new[] { "DMs" });

        Assert.True(check.Blocks);
        Assert.True(check.HiddenActive);
        Assert.Equal(new[] { 98001, 98003 }, check.Visible.Select(d => d.Id).ToArray());
        var message = Rules.DuplicateMessage(facts, check);
        Assert.Contains("the supplier already has FZ 2023/04/40 (id 98001) with it; " + Rules.HiddenDuplicate, message, StringComparison.Ordinal);
        Assert.DoesNotContain("97000", message, StringComparison.Ordinal);
        Assert.DoesNotContain("FZ 2022/04/9", message, StringComparison.Ordinal);
    }

    [Fact]
    public void AYearMovesInTheTypoCasesOnly()
    {
        Assert.True(Rules.YearMoves(Depol(), DepolFix()));
        Assert.True(Rules.YearMoves(Behapex(), BehapexFix()));
        Assert.False(Rules.YearMoves(Behapex(), new DocumentDatesRequest { DueDate = new DateTime(2024, 5, 7) }));
        Assert.False(Rules.YearMoves(Behapex(), new DocumentDatesRequest { IssueDate = new DateTime(2023, 4, 24) }));
    }

    [Fact]
    public void AYearMoveWithAVisibleDuplicateIsRefusedUnlessTheIdsAreConfirmed()
    {
        var facts = BehapexWithNumber();
        var check = Rules.CheckDuplicates(facts, BehapexInvoices(), NoBranches);

        var (refusal, warnings) = Rules.DuplicateDecision(facts, BehapexFix(), check);
        Assert.NotNull(refusal);
        Assert.EndsWith("Nothing was changed. To go ahead anyway, send expectedDuplicateIds: [98001].", refusal!, StringComparison.Ordinal);
        Assert.Single(warnings); // the cancelled duplicate

        var confirmed = BehapexFix();
        confirmed.ExpectedDuplicateIds = new List<int> { 98001 };
        (refusal, warnings) = Rules.DuplicateDecision(facts, confirmed, check);
        Assert.Null(refusal);
        Assert.Contains(warnings, w => w.StartsWith("WARNING externalNumber:", StringComparison.Ordinal)
                                       && w.EndsWith("Accepted with expectedDuplicateIds.", StringComparison.Ordinal));

        var wrong = BehapexFix();
        wrong.ExpectedDuplicateIds = new List<int> { 98001, 98002 };
        Assert.NotNull(Rules.DuplicateDecision(facts, wrong, check).Refusal);

        var stale = BehapexFix();
        stale.ExpectedDuplicateIds = new List<int> { 98001 };
        var noDuplicates = Rules.CheckDuplicates(facts, BehapexInvoices().Where(i => i.Id != 98001), NoBranches);
        Assert.StartsWith("expectedDuplicateIds: [98001] does not match the duplicates", Rules.DuplicateDecision(facts, stale, noDuplicates).Refusal,
            StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAYearMoveADuplicateIsAWarning()
    {
        var facts = BehapexWithNumber();
        var dueOnly = new DocumentDatesRequest { DueDate = new DateTime(2024, 5, 7), ExpectedNumber = "FZ 2024/04/62" };

        var (refusal, warnings) = Rules.DuplicateDecision(facts, dueOnly, Rules.CheckDuplicates(facts, BehapexInvoices(), NoBranches));
        Assert.Null(refusal);
        Assert.Contains(warnings, w => w.StartsWith("WARNING externalNumber:", StringComparison.Ordinal) && w.Contains("(id 98001)", StringComparison.Ordinal));

        // Hidden: a generic warning, never an id.
        var hidden = Rules.CheckDuplicates(facts, BehapexInvoices(duplicateBranch: "IT", cancelledBranch: "IT"), new[] { "DMs" });
        (refusal, warnings) = Rules.DuplicateDecision(facts, dueOnly, hidden);
        Assert.Null(refusal);
        var warning = Assert.Single(warnings);
        Assert.Contains(Rules.HiddenDuplicate, warning, StringComparison.Ordinal);
        Assert.DoesNotContain("98001", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void AHiddenDuplicateBlocksAYearMoveAndCannotBeConfirmed()
    {
        var facts = BehapexWithNumber();
        var hidden = Rules.CheckDuplicates(facts, BehapexInvoices(duplicateBranch: "IT"), new[] { "DMs" });
        var guessed = BehapexFix();
        guessed.ExpectedDuplicateIds = new List<int> { 98001 };

        var refusal = Rules.DuplicateDecision(facts, guessed, hidden).Refusal;

        Assert.NotNull(refusal);
        Assert.Contains(Rules.HiddenDuplicate, refusal!, StringComparison.Ordinal);
        Assert.DoesNotContain("98001", refusal!, StringComparison.Ordinal);
    }

    [Fact]
    public void ExpectedDuplicateIdsAreValidated()
    {
        var request = BehapexFix();
        request.ExpectedDuplicateIds = new List<int> { 98001, 98001 };
        Assert.Contains("expectedDuplicateIds: each id once.", Rules.CheckRequest(request, Today));
        request.ExpectedDuplicateIds = new List<int> { 0 };
        Assert.Contains("expectedDuplicateIds: every id must be greater than 0.", Rules.CheckRequest(request, Today));
    }

    [Fact]
    public void ASettlementRebuiltOnSaveIsMarkedNotWarned()
    {
        var planned = DepolAfter() with { SettlementDueDate = new DateTime(2924, 11, 22), SettlementRebuiltOnSave = true };

        Assert.DoesNotContain(Rules.FutureDates(planned, Today), w => w.StartsWith("settlementDueDate", StringComparison.Ordinal));
        Assert.DoesNotContain(Rules.DistantDates(DepolFix(), planned), w => w.StartsWith("settlementDueDate", StringComparison.Ordinal));
    }

    [Fact]
    public void ASettlementDueDateThatDidNotFollowThePaymentIsNotKept()
    {
        var request = BehapexFix();
        var planned = Rules.Of(Behapex()) with { IssueDate = new DateTime(2024, 4, 23), DueDate = new DateTime(2024, 5, 7) };

        var problems = Rules.NotKept(115622, request, planned, planned with { SettlementDueDate = new DateTime(2023, 5, 7) });
        Assert.Contains(problems, p => p.StartsWith("settlementDueDate: document 115622 was saved with payment due date 2024-05-07, but its settlement", StringComparison.Ordinal));

        Assert.Empty(Rules.NotKept(115622, request, planned, planned with { SettlementDueDate = new DateTime(2024, 5, 7) }));
        // No due date requested: the settlement is not compared.
        Assert.Empty(Rules.NotKept(115622, new DocumentDatesRequest { IssueDate = new DateTime(2024, 4, 23) }, planned,
            planned with { SettlementDueDate = new DateTime(2023, 5, 7) }));
    }

    [Fact]
    public void AVatChangeDuringTheSaveIsNotKept()
    {
        var request = BehapexFix();
        var planned = Rules.Of(Behapex()) with
        {
            IssueDate = new DateTime(2024, 4, 23), DueDate = new DateTime(2024, 5, 7), VatDeductible = true, SplitPayment = false,
        };

        var problems = Rules.NotKept(115622, request, planned,
            planned with { SplitPayment = true, VatExemption = "art. 113 ust. 1" });

        Assert.Contains(problems, p => p.StartsWith("splitPayment: document 115622 was saved with WymagaPodzielonejPlatnosci true, but the plan showed false", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("vatExemptionReason: document 115622 was saved with PrzyczynaZwolnieniaVAT art. 113 ust. 1", StringComparison.Ordinal));
        Assert.Empty(Rules.NotKept(115622, request, planned, planned));
    }

    [Fact]
    public void ALeftoverDueDateOf2924IsAWarning()
    {
        var after = DepolAfter() with { DueDate = new DateTime(2924, 11, 22), SettlementDueDate = new DateTime(2924, 11, 22) };

        var future = Rules.FutureDates(after, Today);
        Assert.Contains("dueDate is still 2924-11-22, more than 365 days after today; send dueDate if it carries the same typo.", future);
        Assert.Contains(future, w => w.StartsWith("settlementDueDate is still 2924-11-22", StringComparison.Ordinal)
                                     && w.Contains("Nexo rebuilds the settlement from the payment on save", StringComparison.Ordinal));

        var distant = Rules.DistantDates(DepolFix(), after);
        Assert.Contains("dueDate is 2924-11-22, more than 365 days from issueDate 2024-11-05; send dueDate if it carries the same typo.", distant);
        Assert.Contains(distant, w => w.StartsWith("settlementDueDate is 2924-11-22", StringComparison.Ordinal));

        // Requested, or a normal term: no warning.
        var withDue = DepolFix();
        withDue.DueDate = new DateTime(2024, 11, 22);
        Assert.DoesNotContain(Rules.DistantDates(withDue, after), w => w.StartsWith("dueDate", StringComparison.Ordinal));
        Assert.Empty(Rules.FutureDates(DepolAfter(), Today));
        Assert.Empty(Rules.DistantDates(DepolFix(), DepolAfter()));
    }

    [Fact]
    public void AVatFlagNexoChangesNeedsAnAcknowledgement()
    {
        var before = Rules.Of(Behapex()) with { VatDeductible = true, SplitPayment = false };
        var after = before with { IssueDate = new DateTime(2024, 4, 23), DueDate = new DateTime(2024, 5, 7), VatDeductible = false };

        Assert.Contains("vatDeductible: with the corrected dates Nexo would change VatPodlegaOdliczeniu from true to false; send " +
                        "acceptVatFlagChanges: true to accept it. Nothing was saved.",
            Rules.CheckPlanned(BehapexFix(), Rules.EntryField, before, after, Array.Empty<Rules.LinkedDocument>(), NoBranches));

        var accepted = BehapexFix();
        accepted.AcceptVatFlagChanges = true;
        Assert.Empty(Rules.CheckPlanned(accepted, Rules.EntryField, before, after, Array.Empty<Rules.LinkedDocument>(), NoBranches));
    }

    [Fact]
    public void AChangedVatExemptionReasonIsReported()
    {
        var before = Rules.Of(Behapex()) with { VatExemption = null };
        var after = before with { IssueDate = new DateTime(2024, 4, 23), VatExemption = "art. 113 ust. 1" };

        var change = Assert.Single(Rules.Changes(new DocumentDatesRequest { IssueDate = new DateTime(2024, 4, 23) }, before, after),
            c => c.Field == "vatExemptionReason");
        Assert.Equal((null, "art. 113 ust. 1", false, "PrzyczynaZwolnieniaVAT"), (change.Before, change.After, change.Requested, change.NexoField));
    }

    [Fact]
    public void AnUnreadablePeriodLockRefusesAndTheAccountingLockWarns()
    {
        var unreadable = Depol() with { LockUnreadable = true };
        Assert.Contains(Rules.CheckDocument(unreadable, DepolFix(), NoBranches),
            e => e.Contains("period lock (BlokadaOkresowObrachunkowych) could not be read", StringComparison.Ordinal));

        var accounting = Depol() with { AccountingLockDate = new DateTime(2025, 12, 31) };
        Assert.Empty(Rules.CheckDocument(accounting, DepolFix(), NoBranches));
        Assert.Equal(new[] { "entryDate: 2024-11-08 is on or before the accounting lock (2025-12-31, BlokadaOkresowObrachunkowych.Do); tell the accountant before saving." },
            Rules.Warnings(accounting, DepolFix()));
    }

    [Fact]
    public void TheVatNoteStillOffersTheDeductionInsideTheWindow()
    {
        var note = Assert.Single(Rules.VatImpact(DepolBefore(), DepolAfter(), "Krajowa", new DateTime(2025, 1, 10)).Notes);
        Assert.Contains("may be deducted in JPK_V7 for 2024-11 or one of the next three periods (2024-12 to 2025-02, art. 86 ust. 11)",
            note, StringComparison.Ordinal);
    }

    [Fact]
    public void AReplayWhoseNumberKeptTheOldPeriodWarns()
    {
        var stale = Depol() with { EntryDate = new DateTime(2024, 11, 8) };
        Assert.Equal(new[] { "number: the dates are already as requested, but FZ 2924/11/1 carries another period than the receipt " +
                             "date 2024-11-08; Nexo did not renumber it. Check it in Subiekt." },
            Rules.AlreadyAppliedWarnings(DepolFix(), stale));

        Assert.Empty(Rules.AlreadyAppliedWarnings(DepolFix(), stale with { Number = "FZ 2024/11/57" }));
        Assert.Empty(Rules.AlreadyAppliedWarnings(new DocumentDatesRequest { DueDate = new DateTime(2024, 11, 22) }, stale));
        Assert.True(Rules.CarriesAnyPeriod("FZ 2924/11/1"));
        Assert.False(Rules.CarriesAnyPeriod("FZ 62"));
    }

    // ---------------------------------------------------------------- writer source

    [Fact]
    public void TheWriterLeavesNumberingToNexoAndNeverSwitchesRulesOff()
    {
        var path = Path.Combine(SourceRoot(), "Helpers", "DocumentDatesWriter.cs");
        var lines = File.ReadAllLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToList();
        var code = string.Join("\n", lines.Where(line => !line.TrimStart().StartsWith("///", StringComparison.Ordinal)));

        foreach (var forbidden in new[]
                 {
                     ".Zarezerwuj(", "ZatwierdzRezerwacje", "ZwolnijOryginalnyNumer", "SaveChanges", "NieSprawdzajEdycyjnosci",
                     "WylaczSprawdzanieEdycyjnosci", "ObsluzZaburzenieChronologii", "dynamic ",
                 })
        {
            Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"DocumentDatesWriter.cs mentions {forbidden}");
        }

        Assert.Single(lines, line => line.Contains(".Zapisz()", StringComparison.Ordinal));
        // The document's own branch is checked first (404), and the duplicate check gets the key's branches.
        Assert.True(code.IndexOf("RequestBranch.Grants(grantedBranches", StringComparison.Ordinal) < code.IndexOf("SupplierInvoices(sfera", StringComparison.Ordinal),
            "the document's branch is checked before the supplier's invoices are read");
        Assert.Contains("Rules.CheckDuplicates(facts, SupplierInvoices(sfera, facts.SupplierId, id), grantedBranches)", code, StringComparison.Ordinal);
        Assert.True(code.IndexOf("Rules.CheckBeforeReserve(", StringComparison.Ordinal) < code.IndexOf("Reserve(numbered, stated", StringComparison.Ordinal),
            "a stated number is reserved only after CheckBeforeReserve");
        Assert.True(code.IndexOf("ApplyDates(document", StringComparison.Ordinal) < code.IndexOf("Rules.CheckBeforeReserve(", StringComparison.Ordinal),
            "the dates are set before the reservation is considered");
        Assert.Single(lines, line => line.Contains(".ZwolnijNumer()", StringComparison.Ordinal));
        Assert.Single(lines, line => line.Contains(".ZarezerwujNumer(", StringComparison.Ordinal));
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

        throw new InvalidOperationException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
