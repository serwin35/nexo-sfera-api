using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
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
/// <para>
/// Version 1 is deliberately narrow until first use shows the effects: off unless <see cref="EnabledKey"/> is true, no FS
/// (KSeF, fiscal and linked-document effects of cancelling a sales invoice are not verified: a correction is issued
/// instead), no document with a settlement or payment, no link Nexo would cascade over, a cancelled PZ/WZ only when the
/// cancel status withdraws its stock effect, and no removal that leaves a product's free quantity below zero.
/// </para>
/// </remarks>
public static class DocumentRemovalRules
{
    public const string Cancel = "cancel";
    public const string Delete = "delete";

    /// <summary>
    /// The configuration flag that turns both endpoints on. Off (absent or false): they answer 404 and capabilities do not
    /// list them.
    /// </summary>
    public const string EnabledKey = "DocumentRemoval:Enabled";

    /// <summary>Whether <see cref="EnabledKey"/> is true.</summary>
    public static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>(EnabledKey);

    /// <summary>
    /// The symbols <c>POST {id}/cancel</c> takes. Not FS in this version: what cancelling an issued sales invoice does to
    /// KSeF, fiscal data and the documents linked to it is not verified, so a correction (KFS) is issued instead.
    /// </summary>
    public static readonly IReadOnlyList<string> CancelSymbols = new[] { "FZ", "PZ", "WZ" };

    /// <summary>
    /// The symbols <c>DELETE {id}</c> takes. An issued sales invoice (FS) is never deleted: its number is a record for VAT
    /// and JPK.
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

    /// <summary><c>SkutekMagazynowy.Brak</c>: no stock effect.</summary>
    public const byte NoStockEffect = 0;

    /// <summary>Length of <c>Dokument.Uwagi</c> (nvarchar(4000)), which takes the cancel note.</summary>
    public const int MaxNotesLength = ShopSaleRules.MaxNotesLength;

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

    /// <summary>
    /// The free quantity of one product a removed receipt takes out of a warehouse, base unit: <c>IMagazynier.IloscWolna</c>
    /// at the end of the receipt's day (<paramref name="FreeOnDay"/>) and with no date (<paramref name="FreeAnyDay"/>).
    /// </summary>
    public sealed record FreeStock(int ProductId, string? Product, string? Warehouse, decimal TakenOut, decimal FreeOnDay, decimal FreeAnyDay);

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

        /// <summary>
        /// The free quantity of each product a receipt (PZ with a stock effect) takes out of stock when it goes; empty for
        /// any other document.
        /// </summary>
        public IReadOnlyList<FreeStock> FreeStock { get; init; } = Array.Empty<FreeStock>();

        /// <summary>The free quantity could not be read; the request is refused.</summary>
        public bool FreeStockUnreadable { get; init; }

        /// <summary>The receipt's day <see cref="FreeStock"/> was read at (<c>DataWprowadzenia</c>, the day received).</summary>
        public DateTime? StockDay { get; init; }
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
            (Delete, "FS") => $"{name}: an issued sales invoice is not deleted; its number is a record for VAT and JPK. Issue a " +
                              "correction (KFS).",
            (Cancel, "FS") => $"{name}: this version does not cancel a sales invoice (KSeF, fiscal and linked-document effects " +
                              "are not verified). Issue a correction (KFS).",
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
        CheckSettlements(document, name, operation, errors);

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
                ? string.Join(", ", document.Linked.Select(d => Party.Describe(d, grantedBranches)))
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

    /// <summary>
    /// What happens to the document's stock, from its facts and, for cancel, the stock effect Nexo plans for the cancelled
    /// copy (<paramref name="planned"/>; null: not read yet).
    /// </summary>
    public static List<string> StockEffects(string operation, Stock? stock, byte? before, byte? planned)
    {
        var effects = new List<string>();
        if (stock == null)
        {
            return effects;
        }

        var lots = $"{stock.ReceiptLines} line(s) with deliveries ({stock.Lots} lot(s))";
        var issues = $"{stock.IssueLines} line(s) with issues";
        if (operation == Delete)
        {
            if (stock.ReceiptLines > 0) effects.Add($"{lots} are deleted with the document.");
            if (stock.IssueLines > 0) effects.Add($"{issues} give their goods back to the lots they were issued from.");
            return effects;
        }

        var status = $"the cancel status's stock effect is {StockEffectName(planned)}.";
        if (stock.ReceiptLines > 0)
        {
            effects.Add(planned switch
            {
                null => $"{lots}: what the cancel does to their stock is read from Nexo's copy (the cancel status's stock effect).",
                NoStockEffect => $"{lots} lose their stock: {status}",
                _ => $"{lots} keep their stock: {status}",
            });
        }

        if (stock.IssueLines > 0)
        {
            effects.Add(planned switch
            {
                null => $"{issues}: what the cancel does to their stock is read from Nexo's copy (the cancel status's stock effect).",
                NoStockEffect => $"{issues} give their goods back to the lots they were issued from: {status}",
                _ => $"{issues} keep their issue: {status}",
            });
        }

        if (planned != null && before != planned)
        {
            effects.Add($"Stock effect (SkutekMagazynowy) {StockEffectName(before) ?? "(none)"} → {StockEffectName(planned)}.");
        }

        return effects;
    }

    /// <summary>
    /// Null when the stock effect Nexo plans for the cancelled copy lets the cancel through: Brak (0) for a PZ or WZ, Brak
    /// or none for an FZ. Anything else would leave the cancelled document moving or reserving stock.
    /// </summary>
    public static string? CheckPlannedStockEffect(string name, string? symbol, byte? planned)
    {
        var passes = planned == NoStockEffect || (planned == null && symbol is "FS" or "FZ");
        return passes
            ? null
            : $"{name}: Nexo plans stock effect {StockEffectName(planned) ?? "(none)"} for it once cancelled; this version cancels " +
              "it only when the cancel status withdraws its stock effect (Brak). Name a cancel status whose stock effect is " +
              "Brak (statusId), or cancel it in Subiekt. Nothing was saved.";
    }

    /// <summary>The cancel note written to the document's notes (<c>Uwagi</c>), in Polish as Subiekt shows it.</summary>
    public static string CancelNote(string reason, string? apiKey, DateTime at) =>
        $"Unieważniono przez API {at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}" +
        (string.IsNullOrWhiteSpace(apiKey) ? string.Empty : $" (klucz {apiKey.Trim()})") + $": {reason.Trim()}";

    /// <summary>The notes with the cancel note on a line of its own after them.</summary>
    public static string NotesWithCancelNote(string? notes, string note) =>
        string.IsNullOrWhiteSpace(notes) ? note : $"{notes.TrimEnd()}\r\n{note}";

    /// <summary>Null when the notes take the cancel note within <see cref="MaxNotesLength"/>; otherwise why not.</summary>
    public static string? CheckNotes(string name, string? notes, string note) =>
        NotesWithCancelNote(notes, note).Length <= MaxNotesLength
            ? null
            : $"{name}: its notes (Uwagi, {notes?.Length ?? 0} characters) cannot take the cancel note ({note.Length} characters) " +
              $"within {MaxNotesLength} characters; shorten the notes in Subiekt or the reason. Nothing was saved.";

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
    /// What Nexo's copy says of the facts that change without Nexo's lock on the document, read once it is opened.
    /// </summary>
    /// <param name="KsefStatus"><c>KSeFExtensions.StatusKSeF</c> of the copy; null when unreadable.</param>
    /// <param name="Settlements">
    /// Distinct settlements on the copy (<c>Rozrachunek</c> and its payments' <c>Rozrachunek</c>); null when unreadable.
    /// </param>
    /// <param name="Payments">Payments on the copy (<c>PlatnosciDokumentow</c>); null when unreadable.</param>
    public sealed record CopyFacts(string? KsefStatus, int? Settlements, int? Payments);

    /// <summary>
    /// The check after <c>Znajdz</c> (gate B, L3): the facts were read in SQL before Nexo opened the document, and a bank
    /// import, an issue from its lots or a KSeF send can change them meanwhile without editing the document. Read again in
    /// SQL (<paramref name="again"/>, null when unreadable) and on Nexo's copy (<paramref name="copy"/>): any change to its
    /// status, number, gross total, KSeF state, settlements, payments or stock taken from its deliveries refuses, and so
    /// does every refusal of <see cref="CheckDocument"/> on what is true now (a reservation made meanwhile, a link, a
    /// booking). A change after this check and before <c>Zapisz()</c> is not seen here.
    /// </summary>
    public static List<string> CheckAgain(
        DocumentFacts before, DocumentFacts? again, CopyFacts copy, string operation, IReadOnlyCollection<string> grantedBranches)
    {
        var name = Name(before);
        var done = Done(operation);
        var retry = $"Nothing was saved; read it again (GET /api/documents/{before.Id}) before retrying.";
        if (again == null)
        {
            return new List<string>
            {
                $"{name}: it could not be read again once Nexo opened it, so it cannot be shown that nothing changed since it " +
                $"was checked; it is not {done}. {retry}",
            };
        }

        var changes = new List<string>();
        if (again.CurrentStatus?.Id != before.CurrentStatus?.Id)
        {
            changes.Add($"status {before.CurrentStatus?.Id.ToString() ?? "(none)"} → {again.CurrentStatus?.Id.ToString() ?? "(unreadable)"}");
        }

        if (!DocumentDatesRules.SameNumber(before.Number, again.Number))
        {
            changes.Add($"number {before.Number ?? "(none)"} → {again.Number ?? "(none)"}");
        }

        if (decimal.Round(again.GrossTotal, 2) != decimal.Round(before.GrossTotal, 2))
        {
            changes.Add($"gross total {Money(before.GrossTotal)} → {Money(again.GrossTotal)}");
        }

        if (copy.KsefStatus == null && before.KsefStatus != null)
        {
            changes.Add("its KSeF status could not be read on Nexo's copy");
        }
        else if (!string.Equals(copy.KsefStatus, before.KsefStatus, StringComparison.Ordinal))
        {
            changes.Add($"KSeF status {before.KsefStatus ?? "(unreadable)"} → {copy.KsefStatus} on Nexo's copy");
        }

        if (!string.Equals(again.KsefStatus, before.KsefStatus, StringComparison.Ordinal))
        {
            changes.Add($"KSeF status {before.KsefStatus ?? "(unreadable)"} → {again.KsefStatus ?? "(unreadable)"}");
        }

        if (!string.Equals(again.KsefNumber, before.KsefNumber, StringComparison.Ordinal))
        {
            changes.Add($"KSeF number {before.KsefNumber ?? "(none)"} → {again.KsefNumber ?? "(none)"}");
        }

        if (again.ElectronicDocuments != before.ElectronicDocuments)
        {
            changes.Add($"e-invoices {before.ElectronicDocuments} → {again.ElectronicDocuments}");
        }

        if (again.SettlementsUnreadable)
        {
            changes.Add("its settlements and payments could not be read again");
        }
        else
        {
            if (!before.Settlements.Select(SettlementText).SequenceEqual(again.Settlements.Select(SettlementText), StringComparer.Ordinal))
            {
                changes.Add($"settlements {Listed(before.Settlements.Select(SettlementText))} → {Listed(again.Settlements.Select(SettlementText))}");
            }

            if (!before.Payments.Select(PaymentText).SequenceEqual(again.Payments.Select(PaymentText), StringComparer.Ordinal))
            {
                changes.Add($"payments {Listed(before.Payments.Select(PaymentText))} → {Listed(again.Payments.Select(PaymentText))}");
            }
        }

        if (copy.Settlements != before.Settlements.Count)
        {
            changes.Add(copy.Settlements is int settlementsOnCopy
                ? $"settlements {before.Settlements.Count} → {settlementsOnCopy} on Nexo's copy"
                : "its settlements could not be read on Nexo's copy");
        }

        if (copy.Payments != before.Payments.Count)
        {
            changes.Add(copy.Payments is int paymentsOnCopy
                ? $"payments {before.Payments.Count} → {paymentsOnCopy} on Nexo's copy"
                : "its payments could not be read on Nexo's copy");
        }

        if (again.StockFacts == null && before.StockFacts != null)
        {
            changes.Add("what was taken from its deliveries could not be read again");
        }
        else if (again.StockFacts != before.StockFacts)
        {
            changes.Add($"stock {StockText(before.StockFacts)} → {StockText(again.StockFacts)}");
        }

        var errors = new List<string>();
        if (changes.Count > 0)
        {
            errors.Add($"{name}: it changed since it was checked, before Nexo opened it: {string.Join("; ", changes)}. {retry}");
        }

        // What is true now refuses as it would have before (a reservation made meanwhile lowers the free quantity).
        errors.AddRange(CheckDocument(again, operation, grantedBranches).Select(e => $"Read again once Nexo opened it: {e}"));
        return errors;
    }

    private static string SettlementText(Party.Settlement s) => $"{s.Id} ({Money(s.Amount)}, {Money(s.Remaining)} open)";

    private static string PaymentText(Party.Payment p) =>
        $"{p.Id} (RodzajPlatnosci {p.Kind}, {Money(p.Amount)}{(p.HasCashFlow ? ", with a finance document" : "")})";

    private static string StockText(Stock? s) =>
        s == null
            ? "(unreadable)"
            : $"{s.Lots} lot(s), {s.IssuedFromLots} issue(s) and {s.DispositionsOnLots} disposition(s) from its lots, " +
              $"{s.ReceiptLines} receipt and {s.IssueLines} issue line(s)";

    private static string Listed(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count == 0 ? "(none)" : string.Join(", ", list);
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
        byte? stockEffectAfter, bool exists, string? note = null, string? notesAfter = null)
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

        if (note != null && (notesAfter == null || !notesAfter.Contains(note, StringComparison.Ordinal)))
        {
            notKept.Add($"{name}: its notes (Uwagi) do not hold the cancel note after the save (\"{note}\").");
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

    /// <summary>
    /// Whether Nexo's <c>MoznaZapisac</c> is asked before the save: for a cancel only. After <c>Delete()</c> the copy has
    /// lost its links (warehouse, company, currency), so it always fails ("Nie ustawiono powiązanego obiektu"), and Nexo
    /// itself goes from <c>Delete()</c> straight to <c>Zapisz()</c> (<c>BusinessObject`3.Usun3rdParty</c> [IL, 63.0.0.9652]).
    /// </summary>
    public static bool ChecksCopyBeforeSave(string operation) => operation != Delete;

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

    /// <summary>
    /// Version 1 refuses any settlement or payment, open or settled, deferred or not: what Nexo does with them on cancel
    /// and delete is not verified (fail closed until first use shows it).
    /// </summary>
    private static void CheckSettlements(DocumentFacts document, string name, string operation, List<string> errors)
    {
        if (document.SettlementsUnreadable)
        {
            errors.Add($"{name}: its settlements or payments could not be read, so it cannot be shown that it has none; " +
                       "nothing was changed.");
            return;
        }

        var why = $"this version {Does(operation)} only a document without settlements or payments, because what Nexo does " +
                  "with them is not verified yet. Do it in Subiekt.";
        if (document.Settlements.Count > 0)
        {
            errors.Add($"{name}: it has settlement(s) " +
                       string.Join(", ", document.Settlements.Select(s => $"{s.Id} ({Money(s.Amount)}, {Money(s.Remaining)} open)")) +
                       $"; {why}");
        }

        if (document.Payments.Count > 0)
        {
            errors.Add($"{name}: it has payment(s) " +
                       string.Join(", ", document.Payments.Select(p =>
                           $"{p.Id} (RodzajPlatnosci {p.Kind}, {Money(p.Amount)}{(p.HasCashFlow ? ", with a finance document" : string.Empty)})")) +
                       $"; {why}");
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

        if (document.Symbol is "FS" or "FZ")
        {
            if (stock.ReceiptLines > 0 || stock.IssueLines > 0)
            {
                errors.Add($"{name}: {stock.ReceiptLines + stock.IssueLines} of its own line(s) move stock (Przyjecie or Wydanie); " +
                           $"this version {Does(operation)} a trade document only when its stock moves " +
                           "through linked WZ/PZ documents (which refuse) or not at all.");
            }

            // Defense in depth behind the link count: an invoice that moves stock of its own, or through automatic
            // documents the links missed, has a stock effect.
            if (document.StockEffect is byte effect && effect != NoStockEffect)
            {
                errors.Add($"{name}: its own stock effect is {StockEffectName(effect)} (SkutekMagazynowy); this version {Does(operation)} " +
                           "a trade document only without one (Brak).");
            }
        }

        if (document.FreeStockUnreadable)
        {
            errors.Add($"{name}: the free quantity of its goods (IMagazynier.IloscWolna) could not be read, so it cannot be shown " +
                       "that no quantity reservation would be left without stock; nothing was changed.");
        }

        foreach (var free in document.FreeStock.Where(f => f.TakenOut > Math.Min(f.FreeOnDay, f.FreeAnyDay)))
        {
            errors.Add($"{name}: it takes {Quantity(free.TakenOut)} of {free.Product ?? free.ProductId.ToString(CultureInfo.InvariantCulture)} " +
                       $"out of {free.Warehouse ?? "the warehouse"}, but only {Quantity(Math.Min(free.FreeOnDay, free.FreeAnyDay))} is " +
                       $"free (on {DocumentDatesRules.Day(document.StockDay)} {Quantity(free.FreeOnDay)}, any day {Quantity(free.FreeAnyDay)}); " +
                       "the free quantity would fall below zero (quantity reservations or issues not taken from its lots), so it " +
                       $"is not {done}.");
        }
    }

    private static string Quantity(decimal quantity) => quantity.ToString("0.####", CultureInfo.InvariantCulture);

    private static string List(IEnumerable<Status> statuses) =>
        string.Join(", ", statuses.Select(s => $"{s.Id} '{s.Name}'"));
}
