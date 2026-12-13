using System.Globalization;
using System.Text.Json;
using NexoSferaApi.Models.Requests;
using Party = NexoSferaApi.Helpers.DocumentPartyRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Rules of <c>POST /api/documents/{id}/cancel</c> and <c>DELETE /api/documents/{id}</c> that need no SDK: which
/// document symbols each operation takes, what refuses it before Nexo opens the document, which cancel status Nexo gives
/// it, and what must hold after the save.
/// </summary>
/// <remarks>
/// <para>
/// SDK 62.0.0.9537, read from metadata and IL. Cancel has no member of its own: a document is cancelled by a
/// <c>StatusDokumentu</c> with <c>Uniewazniony</c> whose <c>TypyDokumentow</c> holds the document's
/// <c>Konfiguracja.TypDokumentu</c>. Setting it runs Nexo's own handlers on the business object
/// (<c>DokumentPart.StatusDokumentuOfDokumentSetting</c>/<c>…Set</c>, <c>DokumentHandlowyPart</c>,
/// <c>PlatnoscDokumentuPart</c>, <c>KoordynatorDS</c>/<c>DZ</c>/<c>PZ</c>/<c>WZ.ObsluzZmianeStatusu…</c>): the stock
/// effect becomes the status's (<c>DokumentPart.PodajSkutekDlaStatusu</c>: <c>SkutekMagazynowyPrzyjecia</c> for PZ, KPZ,
/// PW, KPW, MMP, otherwise <c>SkutekMagazynowyWydania</c>), automatic documents of a trade document get the cancel status
/// too and realizations are unlinked. The number stays.
/// </para>
/// <para>
/// Delete is <c>Delete()</c> of the business object (Mox <c>BusinessObject.Delete</c>: <c>CanDelete()</c>, Nexo's
/// <c>Deleting</c> handlers, <c>Repository.Delete</c>), then <c>Zapisz()</c>; <c>IObiektBiznesowy.Usun()</c> is the
/// two in one call. <c>IPrzyjecieZewnetrzne.Usun(UsuwaniePlatnosci)</c> and <c>IWydanieZewnetrzne.Usun(…)</c> set how
/// immediate payments go and call <c>Delete()</c> without saving. Nexo releases the number to its counter on delete
/// (<c>DokumentPart.Deleting</c> → <c>ObslugaNumeracji.ObsluzUsuwanie</c> → <c>ZwolnijOryginalnyNumer</c>).
/// </para>
/// </remarks>
public static class DocumentRemovalRules
{
    public const string Cancel = "cancel";
    public const string Delete = "delete";

    /// <summary>The symbols <c>POST {id}/cancel</c> takes.</summary>
    public static readonly IReadOnlyList<string> CancelSymbols = new[] { "FS", "FZ", "PZ", "WZ" };

    /// <summary>
    /// The symbols <c>DELETE {id}</c> takes. An issued sales invoice (FS) is cancelled, not deleted: its number is a
    /// record for VAT and JPK.
    /// </summary>
    public static readonly IReadOnlyList<string> DeleteSymbols = new[] { "FZ", "PZ", "WZ" };

    /// <summary>The body fields both endpoints apply; <c>statusId</c> only on cancel.</summary>
    public static readonly IReadOnlyList<string> SupportedFields = new[]
    {
        "expectedNumber", "expectedGrossTotal", "reason", "statusId", "validateOnly",
    };

    /// <summary>The symbols each operation takes, for the capabilities endpoint.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> SupportedSymbols =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [Cancel] = CancelSymbols,
            [Delete] = DeleteSymbols,
        };

    public const int MaxNumberLength = 64;
    public const int MinReasonLength = 3;
    public const int MaxReasonLength = 500;

    /// <summary><c>DokumentDoKsiegowania.StatusWysylki</c> 2: sent to the accounting office.</summary>
    public const byte SentToOffice = 2;

    /// <summary><c>SkutekMagazynowy</c> values (InsERT.Moria.Dokumenty.Logistyka, SDK 62).</summary>
    public static string? StockEffectName(byte? value) => value switch
    {
        null => null,
        0 => "Brak",
        1 => "Rezerwacja",
        2 => "RezerwacjaCzesciowa",
        3 => "SkutekMagazynowy",
        _ => value.Value.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>A document status as the checks need it.</summary>
    public sealed record Status(int Id, string? Name, int DocumentTypes, bool Cancels);

    /// <summary>The document's stock facts, read in SQL.</summary>
    /// <param name="ReceiptLines">Lines with a delivery (<c>PozycjaDokumentu.Przyjecie</c>).</param>
    /// <param name="IssueLines">Lines with an issue (<c>PozycjaDokumentu.Wydanie</c>).</param>
    /// <param name="Lots">Lots of its deliveries (<c>Przyjecie.Partie</c>).</param>
    /// <param name="IssuedFromLots">Issues taken from those lots (<c>Partia.Rozchody</c> with a <c>Wydanie</c>).</param>
    /// <param name="DispositionsOnLots">
    /// Dispositions on those lots (<c>Partia.Rozchody</c> without a <c>Wydanie</c>: reservations and the like).
    /// </param>
    public sealed record Stock(int ReceiptLines, int IssueLines, int Lots, int IssuedFromLots, int DispositionsOnLots);

    /// <summary>The document's facts, read in SQL before anything is opened.</summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        string? Branch,
        Status? CurrentStatus,
        decimal GrossTotal,
        byte? StockEffect,
        int? DocumentType,
        string? KsefNumber,
        string? KsefStatus,
        int ElectronicDocuments,
        IReadOnlyList<Party.Settlement> Settlements,
        IReadOnlyList<Party.Payment> Payments,
        int Corrections,
        byte? BookingStatus,
        byte? BookingSendStatus,
        IReadOnlyList<Party.DatedField> Dates,
        DateTime? SubiektLock,
        DateTime? AccountingLock,
        bool LockUnreadable,
        IReadOnlyList<Party.LinkedDocument> Linked,
        Stock? StockFacts)
    {
        /// <summary>Deleted e-invoices Nexo keeps for the document (<c>DaneUsunietychDokumentowElektronicznych</c>).</summary>
        public int DeletedElectronicDocuments { get; init; }

        /// <summary><c>PowiazanieZDokumentemElektronicznym</c> is set.</summary>
        public bool ElectronicDocumentLink { get; init; }

        /// <summary><c>ReczniePowiazanyDokumentElektroniczny</c> is set.</summary>
        public bool ManualElectronicDocument { get; init; }

        /// <summary>The invoice form is offline or emergency KSeF (<c>KSEFOffline</c>, <c>KSEFAwaryjna</c>).</summary>
        public bool OfflineInvoiceForm { get; init; }

        /// <summary>Cost corrections of the document (<c>KorektyKosztowDokumentu</c>).</summary>
        public int CostCorrections { get; init; }

        /// <summary>The links could not be read; the request is refused.</summary>
        public bool LinksUnreadable { get; init; }

        /// <summary>Links counted apart from <see cref="DocumentFacts.Linked"/> (see <c>DocumentPartyWriter.ReadLinks</c>).</summary>
        public int LinkCount { get; init; }

        /// <summary>The settlements or payments could not be read; the request is refused.</summary>
        public bool SettlementsUnreadable { get; init; }

        /// <summary>Exported or sent JPK_V7 files whose period covers a date of an FS or FZ.</summary>
        public IReadOnlyList<string> VatFiles { get; init; } = Array.Empty<string>();

        /// <summary>The JPK_V7 files could not be read; an FS or FZ is refused.</summary>
        public bool VatFilesUnreadable { get; init; }
    }

    /// <summary>True for <see cref="Cancel"/> and <see cref="Delete"/>.</summary>
    public static bool IsOperation(string operation) => operation is Cancel or Delete;

    /// <summary>
    /// Checks of the request that need no SDK, one message per problem, prefixed with the field. Fields the endpoint does
    /// not know are refused, not ignored.
    /// </summary>
    public static List<string> CheckRequest(DocumentRemovalRequest request, string operation)
    {
        if (!IsOperation(operation))
        {
            throw new ArgumentOutOfRangeException(nameof(operation), operation, "cancel or delete");
        }

        var errors = new List<string>();
        var fields = operation == Cancel ? SupportedFields : SupportedFields.Where(f => f != "statusId").ToList();
        errors.AddRange((request.UnknownFields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => $"{key}: not applied by this endpoint (fields: {string.Join(", ", fields)})."));

        if (request.ExpectedNumber is { } number)
        {
            if (string.IsNullOrWhiteSpace(number))
            {
                errors.Add("expectedNumber: must not be blank.");
            }
            else if (number.Length > MaxNumberLength)
            {
                errors.Add($"expectedNumber: at most {MaxNumberLength} characters.");
            }
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedNumber: required to save (the document's current full number); optional with validateOnly.");
        }

        if (request.ExpectedGrossTotal is decimal gross)
        {
            if (decimal.Round(gross, 2) != gross)
            {
                errors.Add("expectedGrossTotal: at most two decimal places (the gross total to the grosz).");
            }
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedGrossTotal: required to save (the document's gross total after discounts); optional with validateOnly.");
        }

        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            if (!request.ValidateOnly)
            {
                errors.Add($"reason: required to save ({MinReasonLength}–{MaxReasonLength} characters, why the document is " +
                           $"{(operation == Cancel ? "cancelled" : "deleted")}); optional with validateOnly.");
            }
        }
        else if (reason.Length < MinReasonLength || reason.Length > MaxReasonLength)
        {
            errors.Add($"reason: {MinReasonLength}–{MaxReasonLength} characters.");
        }
        else if (reason.Any(char.IsControl))
        {
            errors.Add("reason: one line of text, without control characters (line breaks, tabs).");
        }

        if (request.StatusId is int statusId)
        {
            if (operation == Delete)
            {
                errors.Add("statusId: cancel only; DELETE does not set a status.");
            }
            else if (statusId <= 0)
            {
                errors.Add("statusId: must be a document status id (above 0).");
            }
        }

        return errors;
    }

    /// <summary>"documentId 113535 (PZ 12/12/2026)".</summary>
    public static string Name(int id, string? symbol, string? number) => Party.Name(id, symbol, number);

    public static string Name(DocumentFacts document) => Name(document.Id, document.Symbol, document.Number);

    /// <summary>Null when <paramref name="operation"/> takes a <paramref name="symbol"/> document; otherwise why not.</summary>
    public static string? CheckSymbol(string operation, int id, string? symbol, string? number)
    {
        var name = Name(id, symbol, number);
        var supported = operation == Cancel ? CancelSymbols : DeleteSymbols;
        if (symbol != null && supported.Contains(symbol, StringComparer.Ordinal))
        {
            return null;
        }

        return (operation, symbol) switch
        {
            (Delete, "FS") => $"{name}: an issued sales invoice is not deleted; its number is a record for VAT and JPK. Cancel " +
                              $"it with POST /api/documents/{id}/cancel, or correct it.",
            (_, "KFS" or "KFZ" or "KWZ" or "KPZ") =>
                $"{name}: corrections ({symbol}) are not {Done(operation)} by this endpoint in this version.",
            (_, "PA" or "ZW") => $"{name}: a receipt ({symbol}) is fiscal; it is not {Done(operation)} by this endpoint.",
            _ => $"{name}: only {string.Join(", ", supported)} are {Done(operation)} by this endpoint in this version.",
        };
    }

    /// <summary>
    /// The expectations of the request that do not hold (409), the number first: a request sent to the wrong id answers
    /// 409. Empty when the request expects nothing (only with <c>validateOnly</c>).
    /// </summary>
    public static List<string> CheckExpected(DocumentFacts document, DocumentRemovalRequest request)
    {
        var conflicts = new List<string>();
        var name = Name(document);
        if (request.ExpectedNumber != null && !DocumentDatesRules.SameNumber(request.ExpectedNumber, document.Number))
        {
            conflicts.Add($"expectedNumber: {name} has number {document.Number ?? "(none)"}, the request expects " +
                          $"{request.ExpectedNumber.Trim()}; nothing was changed.");
        }

        if (request.ExpectedGrossTotal is decimal gross && decimal.Round(document.GrossTotal, 2) != gross)
        {
            conflicts.Add($"expectedGrossTotal: {name} has gross total {Money(document.GrossTotal)}, the request expects " +
                          $"{Money(gross)}; nothing was changed.");
        }

        return conflicts;
    }

    /// <summary>
    /// Every refusal of the document before Nexo opens it, one message per problem. A document outside the key's branches
    /// gives only <see cref="RequestBranch.NotAccessible"/>.
    /// </summary>
    public static List<string> CheckDocument(DocumentFacts document, string operation, IReadOnlyCollection<string> grantedBranches)
    {
        if (!RequestBranch.Grants(grantedBranches, document.Branch))
        {
            return new List<string> { RequestBranch.NotAccessible("documentId", document.Id) };
        }

        var errors = new List<string>();
        var name = Name(document);
        if (CheckSymbol(operation, document.Id, document.Symbol, document.Number) is { } symbolError)
        {
            errors.Add(symbolError);
            return errors;
        }

        var done = Done(operation);
        if (document.CurrentStatus == null)
        {
            errors.Add($"{name}: its status (StatusDokumentu) could not be read, so it cannot be shown that it is not cancelled; " +
                       "nothing was changed.");
        }
        else if (document.CurrentStatus.Cancels)
        {
            errors.Add(operation == Cancel
                ? $"{name}: it is cancelled already (status {document.CurrentStatus.Id} '{document.CurrentStatus.Name}'); nothing was changed."
                : $"{name}: it is cancelled (status {document.CurrentStatus.Id} '{document.CurrentStatus.Name}'); a cancelled " +
                  "document keeps its number as a record and is not deleted in this version.");
        }

        CheckKsef(document, name, done, errors);
        CheckSettlements(document, name, done, errors);

        if (document.BookingStatus is byte status && DocumentDatesRules.LockingBookingStatuses.Contains(status))
        {
            errors.Add($"{name}: its accounting status is DokumentDoKsiegowania.StatusKsiegowy {status}; a document the " +
                       $"accountant is booking or has booked is not {done}.");
        }

        if (document.BookingSendStatus == SentToOffice)
        {
            errors.Add($"{name}: it was sent to the accounting office (DokumentDoKsiegowania.StatusWysylki {SentToOffice}); the " +
                       $"office keeps it, so it is not {done} here.");
        }

        CheckPeriod(document, name, done, errors);

        if (document.Corrections > 0)
        {
            errors.Add($"{name}: it has {document.Corrections} correction(s); a corrected document is not {done} (Nexo: \"Nie " +
                       "można usunąć dokumentu, do którego istnieje korekta.\").");
        }

        if (document.CostCorrections > 0)
        {
            errors.Add($"{name}: it has {document.CostCorrections} cost correction(s) (KorektyKosztowDokumentu); it is not {done}.");
        }

        if (document.LinksUnreadable)
        {
            errors.Add($"{name}: its linked documents could not be read, so it cannot be shown that none would be {done} or " +
                       "changed with it; nothing was changed.");
        }
        else if (document.Linked.Count > 0 || document.LinkCount > 0)
        {
            var listed = document.Linked.Count > 0
                ? string.Join(", ", document.Linked.Select(Party.Describe))
                : $"{document.LinkCount} document(s) Nexo keeps a link to";
            errors.Add($"{name}: it is linked to {listed}; Nexo would change or unlink them with it, and this version " +
                       $"{Does(operation)} one unlinked document only. Each is listed in linkedDocuments.");
        }

        CheckStock(document, name, operation, errors);
        return errors;
    }

    /// <summary>
    /// The cancel status for a document of <paramref name="documentType"/> (<c>Konfiguracja.TypDokumentu</c>): the one
    /// status with <c>Uniewazniony</c> whose <c>TypyDokumentow</c> holds the type, or the one the request names among them.
    /// <see cref="CancelChoice.Candidates"/> lists them all.
    /// </summary>
    public static CancelChoice ChooseCancelStatus(string name, int? documentType, IEnumerable<Status> statuses, int? requested)
    {
        if (documentType is not > 0)
        {
            return new CancelChoice(null, Array.Empty<Status>(),
                $"{name}: its document type (Konfiguracja.TypDokumentu) could not be read, so its cancel status cannot be chosen; " +
                "nothing was changed.");
        }

        var candidates = statuses
            .Where(s => s.Cancels && (s.DocumentTypes & documentType.Value) != 0)
            .OrderBy(s => s.Id)
            .ToList();
        if (candidates.Count == 0)
        {
            return new CancelChoice(null, candidates,
                $"{name}: Nexo has no cancel status (StatusDokumentu with Uniewazniony) for its type ({documentType}); it cannot " +
                "be cancelled.");
        }

        if (requested is int id)
        {
            var match = candidates.FirstOrDefault(s => s.Id == id);
            return match != null
                ? new CancelChoice(match, candidates, null)
                : new CancelChoice(null, candidates,
                    $"statusId {id}: not a cancel status of {name}'s type; use one of {List(candidates)}.");
        }

        return candidates.Count == 1
            ? new CancelChoice(candidates[0], candidates, null)
            : new CancelChoice(null, candidates,
                $"statusId: Nexo has {candidates.Count} cancel statuses for {name}'s type ({List(candidates)}); name one.");
    }

    /// <summary>The cancel status chosen, every candidate, or why none.</summary>
    public sealed record CancelChoice(Status? Chosen, IReadOnlyList<Status> Candidates, string? Error);

    /// <summary>What happens to the document's number.</summary>
    public static string NumberEffect(string operation, string? number) => operation == Cancel
        ? $"kept: the cancelled document keeps {number ?? "its number"}."
        : $"released: Nexo gives {number ?? "the number"} back to its counter (ObslugaNumeracji.ObsluzUsuwanie). Whether a " +
          "later document takes it or it stays a gap depends on the counter.";

    /// <summary>What happens to the document's stock, from its facts and, for cancel, the stock effect Nexo plans.</summary>
    public static List<string> StockEffects(string operation, Stock? stock, byte? before, byte? after)
    {
        var effects = new List<string>();
        if (stock == null)
        {
            return effects;
        }

        if (stock.ReceiptLines > 0)
        {
            effects.Add($"{stock.ReceiptLines} line(s) with deliveries ({stock.Lots} lot(s)) " +
                        (operation == Delete ? "are deleted with the document." : "lose their stock with the cancelled document."));
        }

        if (stock.IssueLines > 0)
        {
            effects.Add($"{stock.IssueLines} line(s) with issues give their goods back to the lots they were issued from" +
                        (operation == Delete ? "." : " when Nexo withdraws the stock effect."));
        }

        if (operation == Cancel && before != after)
        {
            effects.Add($"Stock effect (SkutekMagazynowy) {StockEffectName(before) ?? "(none)"} → {StockEffectName(after) ?? "(none)"}.");
        }

        return effects;
    }

    /// <summary>
    /// Refusals of Nexo's copy as opened, before anything is changed on it: it must carry the number and gross total the
    /// facts read (and the request expects); otherwise the document changed between the SQL read and <c>Znajdz</c>.
    /// </summary>
    public static List<string> CheckOpenedCopy(DocumentFacts document, string? numberOnCopy, decimal? grossOnCopy)
    {
        var errors = new List<string>();
        var name = Name(document);
        if (!DocumentDatesRules.SameNumber(document.Number, numberOnCopy))
        {
            errors.Add($"{name}: Nexo's copy has number {numberOnCopy ?? "(unreadable)"}, not {document.Number ?? "(none)"}; it " +
                       "changed meanwhile. Nothing was saved.");
        }

        if (grossOnCopy is not decimal gross || decimal.Round(gross, 2) != decimal.Round(document.GrossTotal, 2))
        {
            errors.Add($"{name}: Nexo's copy has gross total {(grossOnCopy is decimal g ? Money(g) : "(unreadable)")}, not " +
                       $"{Money(document.GrossTotal)}; it changed meanwhile. Nothing was saved.");
        }

        return errors;
    }

    /// <summary>
    /// Refusals of Nexo's copy after the cancel status was set: the number changed meanwhile, the status is not the cancel
    /// status, or the stock effect is not one the bridge can let through (a receipt's stock that was issued is refused
    /// before; here only the copy's status is checked).
    /// </summary>
    public static List<string> CheckCancelledCopy(string name, string? numberBefore, string? numberOnCopy, Status? statusOnCopy, int chosen)
    {
        var errors = new List<string>();
        if (!DocumentDatesRules.SameNumber(numberBefore, numberOnCopy))
        {
            errors.Add($"{name}: Nexo's copy has number {numberOnCopy ?? "(none)"} after the cancel status was set, not " +
                       $"{numberBefore ?? "(none)"}; nothing was saved.");
        }

        if (statusOnCopy == null || statusOnCopy.Id != chosen || !statusOnCopy.Cancels)
        {
            errors.Add($"{name}: Nexo's copy does not hold cancel status {chosen} after it was set (it holds " +
                       $"{(statusOnCopy == null ? "none" : $"{statusOnCopy.Id} '{statusOnCopy.Name}'")}); nothing was saved.");
        }

        return errors;
    }

    /// <summary>
    /// What Nexo did not do as planned, read back in SQL after a cancel: the status, the number and the stock effect.
    /// </summary>
    public static List<string> NotKeptAfterCancel(
        string name, int chosen, string? numberBefore, byte? plannedStockEffect, Status? statusAfter, string? numberAfter,
        byte? stockEffectAfter, bool exists)
    {
        var notKept = new List<string>();
        if (!exists)
        {
            notKept.Add($"{name}: it is gone after the cancel; a cancelled document stays in Nexo.");
            return notKept;
        }

        if (statusAfter == null || statusAfter.Id != chosen || !statusAfter.Cancels)
        {
            notKept.Add($"{name}: its status is {(statusAfter == null ? "none" : $"{statusAfter.Id} '{statusAfter.Name}'")} after the " +
                        $"save, not cancel status {chosen}.");
        }

        if (!DocumentDatesRules.SameNumber(numberBefore, numberAfter))
        {
            notKept.Add($"{name}: its number is {numberAfter ?? "(none)"} after the save, not {numberBefore ?? "(none)"}.");
        }

        if (plannedStockEffect != stockEffectAfter)
        {
            notKept.Add($"{name}: its stock effect is {StockEffectName(stockEffectAfter) ?? "(none)"} after the save; Nexo planned " +
                        $"{StockEffectName(plannedStockEffect) ?? "(none)"}.");
        }

        return notKept;
    }

    /// <summary>What Nexo did not do as planned, read back in SQL after a delete: the document must be gone.</summary>
    public static List<string> NotKeptAfterDelete(string name, bool exists) => exists
        ? new List<string> { $"{name}: it is still there after the save; Nexo did not delete it." }
        : new List<string>();

    /// <summary>
    /// Warnings about settlements read back after the save. What Nexo does with an open settlement of a cancelled or
    /// deleted document is not verified, so a settlement that is still there, or still open, is reported, not refused.
    /// </summary>
    public static List<string> SettlementWarnings(string name, string operation, IReadOnlyList<Party.Settlement> before,
        IReadOnlyDictionary<int, decimal> remainingAfter)
    {
        var warnings = new List<string>();
        foreach (var settlement in before)
        {
            if (!remainingAfter.TryGetValue(settlement.Id, out var remaining))
            {
                continue;
            }

            warnings.Add(operation == Delete
                ? $"{name}: settlement {settlement.Id} is still there after the delete ({Money(remaining)} open); check it in Nexo."
                : $"{name}: settlement {settlement.Id} is still there after the cancel ({Money(remaining)} open); check that the " +
                  "cancelled document no longer counts as owed.");
        }

        return warnings;
    }

    /// <summary>"cancelled" or "deleted".</summary>
    public static string Done(string operation) => operation == Cancel ? "cancelled" : "deleted";

    /// <summary>"cancels" or "deletes".</summary>
    public static string Does(string operation) => operation == Cancel ? "cancels" : "deletes";

    public static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static void CheckKsef(DocumentFacts document, string name, string done, List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(document.KsefNumber))
        {
            errors.Add($"{name}: it has KSeF number {document.KsefNumber}; an invoice in KSeF is not {done} (Nexo: \"Nie można " +
                       "unieważnić dokumentu, gdy wygenerowana e-Faktura ma nadany numer KSeF.\"). Issue a correction.");
        }
        else if (document.KsefStatus == null)
        {
            errors.Add($"{name}: its KSeF status (KSeFExtensions.StatusKSeF) could not be read, so it cannot be shown that no " +
                       "e-invoice was sent; nothing was changed.");
        }
        else if (!Party.PassingKsefStatuses.Contains(document.KsefStatus, StringComparer.Ordinal))
        {
            errors.Add($"{name}: its KSeF status is {document.KsefStatus}; an e-invoice was generated or sent. Only " +
                       $"{string.Join(", ", Party.PassingKsefStatuses)} are {done} here.");
        }

        if (document.ElectronicDocuments > 0)
        {
            errors.Add($"{name}: Nexo holds {document.ElectronicDocuments} e-invoice(s) for it (DokumentElektroniczny); it is not {done}.");
        }

        if (document.DeletedElectronicDocuments > 0)
        {
            errors.Add($"{name}: Nexo keeps {document.DeletedElectronicDocuments} deleted e-invoice(s) of it " +
                       $"(DaneUsunietychDokumentowElektronicznych); one was generated, so it is not {done}.");
        }

        if (document.ElectronicDocumentLink || document.ManualElectronicDocument)
        {
            errors.Add($"{name}: it is linked to an e-invoice (PowiazanieZDokumentemElektronicznym or " +
                       $"ReczniePowiazanyDokumentElektroniczny); it is not {done}.");
        }

        if (document.OfflineInvoiceForm)
        {
            errors.Add($"{name}: its invoice form is offline or emergency KSeF (KSEFOffline, KSEFAwaryjna); the invoice was " +
                       $"handed over and still goes to KSeF, so it is not {done}.");
        }
    }

    private static void CheckSettlements(DocumentFacts document, string name, string done, List<string> errors)
    {
        if (document.SettlementsUnreadable)
        {
            errors.Add($"{name}: its settlements or payments could not be read, so it cannot be shown that nothing was paid; " +
                       "nothing was changed.");
            return;
        }

        foreach (var settlement in document.Settlements)
        {
            if (settlement.Entries > 0 || settlement.Remaining != settlement.Amount)
            {
                errors.Add($"{name}: settlement {settlement.Id} is settled (fully or in part: " +
                           $"{Money(settlement.Amount - settlement.Remaining)} of {Money(settlement.Amount)}); a paid document is " +
                           $"not {done}. Undo the settlement first.");
            }

            if (settlement.Attachments.Count > 0)
            {
                errors.Add($"{name}: settlement {settlement.Id} is tied to {string.Join(", ", settlement.Attachments)}; it is not " +
                           $"{done}. Undo those first.");
            }
        }

        foreach (var payment in document.Payments)
        {
            if (payment.Kind != DocumentDatesRules.Deferred)
            {
                errors.Add($"{name}: payment {payment.Id} is not deferred (RodzajPlatnosci {payment.Kind}); a paid or prepaid " +
                           $"document is not {done}.");
            }
            else if (payment.HasCashFlow)
            {
                errors.Add($"{name}: payment {payment.Id} has a finance document (PrzeplywFinansowy); it is not {done}.");
            }
        }
    }

    private static void CheckPeriod(DocumentFacts document, string name, string done, List<string> errors)
    {
        if (document.LockUnreadable)
        {
            errors.Add($"{name}: Nexo's period lock (BlokadaOkresowObrachunkowych) could not be read, so the document cannot be " +
                       "checked against it; nothing was changed.");
        }
        else
        {
            // Every date of the document, not only the one Nexo's lock follows, against both locks: the whole document goes.
            foreach (var date in document.Dates.Where(d => d.Date.HasValue))
            {
                var day = date.Date!.Value.Date;
                var (lockName, locked) = document.SubiektLock is DateTime subiekt && day <= subiekt.Date
                    ? ("Subiekt", subiekt)
                    : document.AccountingLock is DateTime accounting && day <= accounting.Date
                        ? ("accounting", accounting)
                        : (null, default(DateTime));
                if (lockName != null)
                {
                    errors.Add($"{name}: its {date.Field} {DocumentDatesRules.Day(date.Date)} is in a locked period (Nexo's " +
                               $"{lockName} lock is {DocumentDatesRules.Day(locked)}); it is not {done}.");
                }
            }
        }

        if (document.Symbol is "FS" or "FZ")
        {
            if (document.VatFilesUnreadable)
            {
                errors.Add($"{name}: the JPK_V7 files could not be read, so it cannot be shown that none covers it; nothing was changed.");
            }
            else if (document.VatFiles.Count > 0)
            {
                errors.Add($"{name}: a JPK_V7 file covering its dates was exported or sent ({string.Join(", ", document.VatFiles)}); " +
                           $"it is not {done}. The accountant corrects the period first.");
            }
        }
    }

    private static void CheckStock(DocumentFacts document, string name, string operation, List<string> errors)
    {
        var done = Done(operation);
        if (document.StockFacts is not { } stock)
        {
            errors.Add($"{name}: its deliveries and issues could not be read, so it cannot be shown that no stock was issued " +
                       "from it; nothing was changed.");
            return;
        }

        if (stock.IssuedFromLots > 0 || stock.DispositionsOnLots > 0)
        {
            var what = new List<string>();
            if (stock.IssuedFromLots > 0) what.Add($"{stock.IssuedFromLots} issue(s)");
            if (stock.DispositionsOnLots > 0) what.Add($"{stock.DispositionsOnLots} reservation(s) or other disposition(s)");
            errors.Add($"{name}: {string.Join(" and ", what)} were taken from its deliveries (Partia.Rozchody); Nexo would have to " +
                       $"move them to other deliveries or refuse (\"z którego rozchodowano pozycje\"), so it is not {done}. " +
                       $"GET /api/documents/{document.Id}/line-links lists them.");
        }

        if (document.Symbol is "FS" or "FZ" && (stock.ReceiptLines > 0 || stock.IssueLines > 0))
        {
            errors.Add($"{name}: {stock.ReceiptLines + stock.IssueLines} of its own line(s) move stock (Przyjecie or Wydanie); " +
                       $"this version {Does(operation)} a trade document only when its stock moves " +
                       "through linked WZ/PZ documents (which refuse) or not at all.");
        }
    }

    private static string List(IEnumerable<Status> statuses) =>
        string.Join(", ", statuses.Select(s => $"{s.Id} '{s.Name}'"));
}
