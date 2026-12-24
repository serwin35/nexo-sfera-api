using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Party = NexoSferaApi.Helpers.DocumentPartyRules;
using PartyWriter = NexoSferaApi.Helpers.DocumentPartyWriter;
using Rules = NexoSferaApi.Helpers.DocumentRemovalRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Cancels (unieważnia) or deletes one saved document, typed through its business object, in one <c>Zapisz()</c>. Every
/// check runs before the save; any refusal saves nothing. Linked documents refuse the request: nothing is cancelled or
/// deleted with it.
/// </summary>
/// <remarks>
/// <para>
/// Members, SDK 62.0.0.9537: <c>DokumentyZakupu()</c>, <c>PrzyjeciaZewnetrzne()</c>,
/// <c>WydaniaZewnetrzne()</c> → <c>Znajdz(entity)</c> (each its own copy until <c>Zapisz()</c>);
/// <c>IMagazynier.IloscWolna(DateTime?, Asortyment, Magazyn)</c> for the free quantity a removed receipt takes out;
/// <c>StatusyDokumentow()</c>; <c>IObiektBiznesowy.MoznaUsunac</c>, <c>MoznaZapisac</c>, <c>Bledy</c>, <c>Zapisz()</c>;
/// <c>IPrzyjecieZewnetrzne.Usun(UsuwaniePlatnosci)</c> and <c>IWydanieZewnetrzne.Usun(UsuwaniePlatnosci)</c> (Nexo's
/// <c>Delete()</c> on the copy, no save [IL]); for an FZ, which has no such member, <c>InsERT.Mox.BusinessObjects
/// .IBusinessObject.Delete()</c>, which <c>DokumentZakupuBO</c> implements through <c>BusinessObject`3</c> [metadata];
/// <c>InsERT.Mox.BusinessObjects.CannotDeleteEntityException</c> carries Nexo's reason.
/// </para>
/// <para>
/// Order: SQL facts and every refusal (branch, symbol, cancelled, KSeF and e-invoices, any settlement or payment,
/// booking, period lock, JPK_V7, corrections, cost corrections, linked documents, stock taken from its deliveries, an
/// invoice's own stock effect, free quantity a receipt would leave below zero), then the document is opened (Nexo locks
/// it), its links, number and gross total are checked again on Nexo's copy, and the facts are read again in SQL and on the
/// copy (KSeF status, settlements, payments, stock): any change or refusal now refuses. Cancel: the cancel status is set
/// on the copy and Nexo's own status handlers run; the stock effect Nexo plans must be Brak; the cancel note goes to the
/// notes (<c>Uwagi</c>). Delete: Nexo's <c>MoznaUsunac</c>, then <c>Delete()</c> on the copy. A cancel then
/// asks Nexo's <c>MoznaZapisac</c>; <c>validateOnly</c> stops here and discards the copy. Before <c>Zapisz()</c> the attempt is
/// written to the audit log (<see cref="DocumentRemovalAudit"/>); no line, no save. After the save the document is read
/// back in SQL: gone, or cancelled with its number, the stock effect Nexo planned and the cancel note; the outcome is
/// written to the audit log.
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class DocumentRemovalWriter
{
    /// <summary>How the request ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>Cancelled or deleted and saved, or checked (<c>validateOnly</c>).</summary>
        Ok,
        NotFound,

        /// <summary>Refused, nothing saved (400).</summary>
        Refused,

        /// <summary>The document's number or gross total is not the expected one (409), nothing saved.</summary>
        NotAsExpected,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>Saved, but Nexo did not do what it planned or reading it back failed (500).</summary>
        NotKept,

        /// <summary>The audit log could not be written before the save, so nothing was saved (500).</summary>
        AuditFailed,
    }

    /// <summary>
    /// The HTTP status of each outcome: 200, 404, 400, 409, and 500 for a save whose outcome is unknown or not as planned.
    /// </summary>
    public static int HttpStatusOf(Status status) => status switch
    {
        Status.Ok => StatusCodes.Status200OK,
        Status.NotFound => StatusCodes.Status404NotFound,
        Status.NotAsExpected => StatusCodes.Status409Conflict,
        Status.SaveFailed or Status.NotKept or Status.AuditFailed => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status400BadRequest,
    };

    /// <summary>
    /// <c>saved</c> as the response states it: true once <c>Zapisz()</c> succeeded (also when the read-back finds it not
    /// as planned), false when nothing was saved (400, 404, 409, <c>validateOnly</c>, the audit log unwritable), null
    /// (absent) when <c>Zapisz()</c> threw and the outcome is unknown.
    /// </summary>
    public static bool? SavedOf(Outcome outcome) =>
        outcome.Status == Status.SaveFailed ? null : outcome.Result?.Saved ?? false;

    /// <summary>Result of <see cref="Cancel"/> and <see cref="Delete"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public DocumentRemovalDto? Result { get; init; }
    }

    /// <summary>
    /// Cancels document <paramref name="id"/>; saves unless <c>validateOnly</c>. The request has passed
    /// <see cref="Rules.CheckRequest"/>. <paramref name="grantedBranches"/>: the API key's branches; empty: no limit.
    /// </summary>
    public static Outcome Cancel(
        Uchwyt sfera, int id, DocumentRemovalRequest request, IReadOnlyCollection<string> grantedBranches,
        DocumentRemovalAudit.Context audit, ILogger logger) =>
        Run(sfera, id, Rules.Cancel, request, grantedBranches, audit, logger);

    /// <summary>Deletes document <paramref name="id"/>; saves unless <c>validateOnly</c>. As <see cref="Cancel"/>.</summary>
    public static Outcome Delete(
        Uchwyt sfera, int id, DocumentRemovalRequest request, IReadOnlyCollection<string> grantedBranches,
        DocumentRemovalAudit.Context audit, ILogger logger) =>
        Run(sfera, id, Rules.Delete, request, grantedBranches, audit, logger);

    private static Outcome Run(
        Uchwyt sfera,
        int id,
        string operation,
        DocumentRemovalRequest request,
        IReadOnlyCollection<string> grantedBranches,
        DocumentRemovalAudit.Context audit,
        ILogger logger)
    {
        var header = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { d.Symbol, Number = d.NumerWewnetrzny.PelnaSygnatura, Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol })
            .FirstOrDefault();

        // A document outside the key's branches is answered exactly as a missing one, before anything else is said of it.
        if (header == null || !RequestBranch.Grants(grantedBranches, OrganizationUnits.Symbol(header.Branch)))
        {
            return NotAccessible(id);
        }

        var done = Rules.Done(operation);
        var result = new DocumentRemovalDto
        {
            DocumentId = id,
            Symbol = header.Symbol,
            Number = header.Number,
            Operation = operation,
            ValidateOnly = request.ValidateOnly,
            Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
        };
        var name = Rules.Name(id, header.Symbol, header.Number);
        if (Rules.CheckSymbol(operation, id, header.Symbol, header.Number) is { } symbolError)
        {
            return Refused($"{name} was not {done}", new List<string> { symbolError }, result);
        }

        var symbol = header.Symbol!;
        var facts = ReadFacts(sfera, id, symbol);
        if (facts == null)
        {
            return Refused($"{name} was not {done}", new List<string> { $"{name}: Nexo does not list it among {symbol} documents." }, result);
        }

        name = Rules.Name(facts);
        Fill(result, facts, operation, grantedBranches);

        // The expectations first: a request sent to the wrong id answers 409 before anything else is said of the document.
        var conflicts = Rules.CheckExpected(facts, request);
        if (conflicts.Count > 0)
        {
            return NotAsExpected(name, conflicts, result);
        }

        var errors = Rules.CheckDocument(facts, operation, grantedBranches);
        Rules.Status? cancelStatus = null;
        if (operation == Rules.Cancel)
        {
            var statuses = ReadCancelStatuses(sfera);
            if (statuses == null)
            {
                errors.Add($"{name}: Nexo's document statuses could not be read, so its cancel status cannot be chosen; nothing was changed.");
            }
            else
            {
                var choice = Rules.ChooseCancelStatus(name, facts.DocumentType, statuses, request.StatusId);
                result.CancelStatuses = choice.Candidates.Select(s => Map(s)!).ToList();
                cancelStatus = choice.Chosen;
                if (choice.Error != null)
                {
                    errors.Add(choice.Error);
                }
            }
        }

        if (errors.Count > 0)
        {
            return Refused($"{name} was not {done}", errors, result);
        }

        // For cancel the stock effect Nexo plans is read from its copy below; here it is not known yet.
        result.StockEffects = Rules.StockEffects(operation, facts.StockFacts, facts.StockEffect, null);
        result.FreeStock = facts.FreeStock
            .Select(f => new DocumentRemovalFreeStockDto
            {
                ProductId = f.ProductId, ProductSymbol = f.Product, WarehouseSymbol = f.Warehouse, TakenOut = f.TakenOut,
                FreeOnDay = f.FreeOnDay, FreeAnyDay = f.FreeAnyDay,
            })
            .ToList();

        Opened? opened;
        try
        {
            opened = Open(sfera, symbol, id);
        }
        catch (Exception ex)
        {
            // Znajdz locks the document; another user editing it, or Nexo's own edit rules, refuse here.
            logger.LogWarning(ex, "[DocumentRemoval] Nexo did not open document {Id}", id);
            return Refused($"{name} was not {done}", new List<string> { $"{name}: Nexo did not open it: " +
                SdkRejection.Text(ex, logger, $"[DocumentRemoval] Opening document {id}") }, result);
        }

        if (opened == null)
        {
            return NotAccessible(id);
        }

        Applied applied;
        try
        {
            // Now that Nexo holds the document: what changes without its lock is read again, in SQL and on the copy.
            var changed = CheckAgain(sfera, opened.Data, id, symbol, operation, facts, grantedBranches, logger);
            applied = operation == Rules.Cancel
                ? ApplyCancel(sfera, opened, request, facts, cancelStatus!, changed, result, name, audit, logger)
                : ApplyDelete(opened, request, facts, changed, result, name, audit, logger);
        }
        finally
        {
            // After a save, a failure to discard the copy must not hide that the document was saved.
            Discard(opened, id, logger);
        }

        if (applied.Answer != null)
        {
            return applied.Answer;
        }

        result.Saved = true;
        logger.LogInformation(
            "[DocumentRemoval] Document {Id} ({Symbol} {Number}, gross {Gross}) {Done}; reason: {Reason}",
            id, symbol, facts.Number, Rules.Money(facts.GrossTotal), done, OneLine(result.Reason));
        var outcome = operation == Rules.Cancel
            ? SavedCancel(sfera, id, facts, cancelStatus!, applied.PlannedStockEffect, applied.Note, result, name, logger)
            : SavedDelete(sfera, id, facts, result, name, logger);
        AuditAfter(audit, outcome.Status == Status.Ok ? DocumentRemovalAudit.Saved : DocumentRemovalAudit.NotKept, operation, facts,
            cancelStatus?.Id, request, outcome.Message, result, logger);
        return outcome;
    }

    /// <summary>
    /// What the answer says of the document as it was read: a linked document the key may not see with its symbol and
    /// relation only (<see cref="Party.Link"/>). No SDK here.
    /// </summary>
    public static void Fill(
        DocumentRemovalDto result, Rules.DocumentFacts facts, string operation, IReadOnlyCollection<string> grantedBranches)
    {
        result.Number = facts.Number;
        result.GrossTotal = facts.GrossTotal;
        result.StatusBefore = Map(facts.CurrentStatus);
        result.StockEffectBefore = Rules.StockEffectName(facts.StockEffect);
        result.NumberEffect = Rules.NumberEffect(operation, facts.Number);
        result.Settlements = facts.Settlements
            .Select(s => new DocumentRemovalSettlementDto { Id = s.Id, Amount = s.Amount, Remaining = s.Remaining })
            .ToList();
        result.LinkedDocuments = facts.Linked
            .Select(l => Party.Link(l, grantedBranches))
            .ToList();
    }

    /// <summary>Sets the cancel status on Nexo's copy, checks it and saves unless <c>validateOnly</c>.</summary>
    private static Applied ApplyCancel(
        Uchwyt sfera,
        Opened opened,
        DocumentRemovalRequest request,
        Rules.DocumentFacts facts,
        Rules.Status chosen,
        List<string> changed,
        DocumentRemovalDto result,
        string name,
        DocumentRemovalAudit.Context audit,
        ILogger logger)
    {
        var data = opened.Data;
        var errors = PartyWriter.CopyLinks(data, name, logger);
        errors.AddRange(CheckOpenedCopy(data, facts));
        errors.AddRange(changed);

        // On the opened copy: the status this save would replace, not the one the query saw before.
        var copyStatus = SdkMember.Read<int?>(() => data.StatusDokumentuId, null);
        if (copyStatus == null || copyStatus != facts.CurrentStatus?.Id)
        {
            errors.Add($"{name}: Nexo's copy holds status {copyStatus?.ToString() ?? "(unreadable)"}, the facts read status " +
                       $"{facts.CurrentStatus?.Id.ToString() ?? "(none)"}; it changed meanwhile. Nothing was saved.");
        }

        if (errors.Count > 0)
        {
            return Applied.Refusal(Refused($"{name} was not cancelled", errors, result));
        }

        var target = sfera.StatusyDokumentow().Dane.Wszystkie().FirstOrDefault(s => s.Id == chosen.Id);
        if (target == null || !target.Uniewazniony)
        {
            return Applied.Refusal(Refused($"{name} was not cancelled",
                new List<string> { $"{name}: cancel status {chosen.Id} is gone or no longer cancels; nothing was saved." }, result));
        }

        try
        {
            // Nexo's own handlers run here: stock effect and reservations of the status, realizations, payments, KSeF.
            data.StatusDokumentu = target;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[DocumentRemoval] Nexo refused cancel status {Status} for document {Id}", chosen.Id, facts.Id);
            var refusal = new List<string> { $"{name}: Nexo refused the cancel status: " +
                SdkRejection.Text(ex, logger, $"[DocumentRemoval] Setting the cancel status of document {facts.Id}") };
            refusal.AddRange(SdkErrors.Of(opened.BusinessObject));
            return Applied.Refusal(Refused($"{name} was not cancelled", refusal, result));
        }

        var numberOnCopy = SdkMember.Text(() => data.NumerWewnetrzny.PelnaSygnatura);
        var statusOnCopy = SdkMember.Read<Rules.Status?>(
            () => data.StatusDokumentu == null
                ? null
                : new Rules.Status(data.StatusDokumentu.Id, data.StatusDokumentu.Nazwa, data.StatusDokumentu.TypyDokumentow, data.StatusDokumentu.Uniewazniony),
            null);
        var planned = SdkMember.Read<StockEffectRead>(() => new StockEffectRead(data.SkutekMagazynowy, true), new StockEffectRead(null, false));
        result.StatusAfter = Map(statusOnCopy);
        result.StockEffectAfter = Rules.StockEffectName(planned.Value);
        result.StockEffects = Rules.StockEffects(Rules.Cancel, facts.StockFacts, facts.StockEffect, planned.Readable ? planned.Value : null);

        errors.AddRange(Rules.CheckCancelledCopy(name, facts.Number, numberOnCopy, statusOnCopy, chosen.Id));
        if (!planned.Readable)
        {
            errors.Add($"{name}: the stock effect Nexo gives the cancelled copy (SkutekMagazynowy) could not be read, so it " +
                       "cannot be checked after the save; nothing was saved.");
        }
        else if (Rules.CheckPlannedStockEffect(name, facts.Symbol, planned.Value) is { } effectError)
        {
            errors.Add(effectError);
        }

        // The reason goes to the notes, in the same save; with validateOnly only on the copy, which is discarded.
        var note = Rules.CancelNote(result.Reason ?? "validateOnly", audit.ApiKey, DateTime.Now);
        string? notesBefore;
        try
        {
            notesBefore = data.Uwagi;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            notesBefore = null;
            errors.Add($"{name}: its notes (Uwagi) could not be read on Nexo's copy (" +
                ServerError.Logged(logger, ex, $"[DocumentRemoval] Reading the notes of document {facts.Id}") + "); nothing was saved.");
        }

        if (Rules.CheckNotes(name, notesBefore, note) is { } notesError)
        {
            errors.Add(notesError);
        }

        if (errors.Count > 0)
        {
            return Applied.Refusal(Refused($"{name} was not cancelled", errors, result));
        }

        try
        {
            var notes = Rules.NotesWithCancelNote(notesBefore, note);
            data.Uwagi = notes;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var refusal = new List<string> { $"{name}: Nexo refused the cancel note in its notes (Uwagi): " +
                SdkRejection.Text(ex, logger, $"[DocumentRemoval] Writing the cancel note of document {facts.Id}") };
            refusal.AddRange(SdkErrors.Of(opened.BusinessObject));
            return Applied.Refusal(Refused($"{name} was not cancelled", refusal, result));
        }

        result.CancelNote = note;
        var finished = Finish(opened, request, facts, result, name, Rules.Cancel, planned.Value, chosen.Id, audit, logger);
        return finished with { Note = note };
    }

    /// <summary>Asks Nexo whether it deletes the copy, deletes it there, and saves unless <c>validateOnly</c>.</summary>
    private static Applied ApplyDelete(
        Opened opened,
        DocumentRemovalRequest request,
        Rules.DocumentFacts facts,
        List<string> changed,
        DocumentRemovalDto result,
        string name,
        DocumentRemovalAudit.Context audit,
        ILogger logger)
    {
        var errors = PartyWriter.CopyLinks(opened.Data, name, logger);
        errors.AddRange(CheckOpenedCopy(opened.Data, facts));
        errors.AddRange(changed);
        if (errors.Count > 0)
        {
            return Applied.Refusal(Refused($"{name} was not deleted", errors, result));
        }

        // Nexo's own verdict first (CanDelete: its parts throw CannotDeleteEntityException with the reason).
        bool? canDelete;
        string? reason = null;
        try
        {
            canDelete = opened.BusinessObject.MoznaUsunac;
        }
        catch (InsERT.Mox.BusinessObjects.CannotDeleteEntityException ex)
        {
            canDelete = false;
            reason = SdkRejection.Text(ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            canDelete = null;
            reason = SdkRejection.Text(ex, logger, $"[DocumentRemoval] Asking whether document {facts.Id} can be deleted");
        }

        if (canDelete != true)
        {
            var refusal = new List<string>
            {
                canDelete == null
                    ? $"{name}: Nexo's MoznaUsunac could not be read ({reason}), so it is not known whether Nexo deletes it; nothing was saved."
                    : $"{name}: Nexo does not delete it: {reason ?? "MoznaUsunac is false"}",
            };
            refusal.AddRange(SdkErrors.Of(opened.BusinessObject));
            return Applied.Refusal(Refused($"{name} was not deleted", refusal, result));
        }

        try
        {
            // Nexo's Deleting handlers run on the copy (stock, numbering, payments); nothing is written before Zapisz().
            if (!opened.DeleteOnCopy())
            {
                var refusal = SdkErrors.Of(opened.BusinessObject);
                refusal.Insert(0, $"{name}: Nexo did not delete it.");
                return Applied.Refusal(Refused($"{name} was not deleted", refusal, result));
            }
        }
        catch (InsERT.Mox.BusinessObjects.CannotDeleteEntityException ex)
        {
            return Applied.Refusal(Refused($"{name} was not deleted", new List<string> { $"{name}: Nexo does not delete it: " +
                SdkRejection.Text(ex) }, result));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[DocumentRemoval] Delete() on the copy of document {Id} failed", facts.Id);
            return Applied.Refusal(Refused($"{name} was not deleted", new List<string> { $"{name}: Nexo did not delete it: " +
                SdkRejection.Text(ex, logger, $"[DocumentRemoval] Deleting document {facts.Id}") }, result));
        }

        return Finish(opened, request, facts, result, name, Rules.Delete, null, null, audit, logger);
    }

    /// <summary>
    /// Gate B, L3: the facts read again once <c>Znajdz</c> holds the document: in SQL (projections, so not the values the
    /// shared context cached) and on Nexo's copy (KSeF status, settlements, payments). See <see cref="Rules.CheckAgain"/>.
    /// </summary>
    private static List<string> CheckAgain(
        Uchwyt sfera, Dokument data, int id, string symbol, string operation, Rules.DocumentFacts facts,
        IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        Rules.DocumentFacts? again;
        try
        {
            again = ReadFacts(sfera, id, symbol);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[DocumentRemoval] Document {Id} could not be read again once opened", id);
            again = null;
        }

        var copy = new Rules.CopyFacts(
            SdkMember.Read<string?>(() => KSeFExtensions.StatusKSeF(data).ToString(), null),
            SdkMember.Read<int?>(() => CopySettlements(data), null),
            SdkMember.Read<int?>(() => data.PlatnosciDokumentow.Count, null));
        return Rules.CheckAgain(facts, again, copy, operation, grantedBranches);
    }

    /// <summary>Distinct settlements on Nexo's copy: its own and its payments'.</summary>
    private static int CopySettlements(Dokument data) =>
        data.PlatnosciDokumentow
            .Select(p => p.Rozrachunek == null ? (int?)null : p.Rozrachunek.Id)
            .Append(data.Rozrachunek == null ? null : data.Rozrachunek.Id)
            .Where(s => s != null)
            .Distinct()
            .Count();

    /// <summary>The number and gross total on Nexo's copy as opened, against the facts.</summary>
    private static List<string> CheckOpenedCopy(Dokument data, Rules.DocumentFacts facts) =>
        Rules.CheckOpenedCopy(facts,
            SdkMember.Text(() => data.NumerWewnetrzny.PelnaSygnatura),
            SdkMember.Read<decimal?>(() => data.Wartosc.BruttoPoRabacie, null));

    /// <summary>
    /// Nexo's <c>MoznaZapisac</c> (a cancel only, <see cref="Rules.ChecksCopyBeforeSave"/>), then the save unless
    /// <c>validateOnly</c>.
    /// </summary>
    private static Applied Finish(
        Opened opened,
        DocumentRemovalRequest request,
        Rules.DocumentFacts facts,
        DocumentRemovalDto result,
        string name,
        string operation,
        byte? plannedStockEffect,
        int? statusId,
        DocumentRemovalAudit.Context audit,
        ILogger logger)
    {
        var done = Rules.Done(operation);
        var checksCopy = Rules.ChecksCopyBeforeSave(operation);
        var canSave = checksCopy ? SdkMember.Read<bool?>(() => opened.BusinessObject.MoznaZapisac, null) : true;
        if (canSave == null)
        {
            var errors = new List<string>
            {
                $"{name}: Nexo's MoznaZapisac could not be read, so it is not known whether Nexo accepts it; nothing was saved.",
            };
            errors.AddRange(SdkErrors.Of(opened.BusinessObject));
            return Applied.Refusal(Refused($"{name} was not {done}", errors, result));
        }

        if (canSave == false)
        {
            var messages = SdkErrors.Of(opened.BusinessObject);
            return Applied.Refusal(Refused($"{name} was not {done}",
                messages.Count > 0 ? messages : new List<string> { $"{name}: Nexo says it cannot be saved without naming a reason." }, result));
        }

        // Nexo's info and warnings, read from the entities: Bledy is empty now. A deleted copy has none left to read.
        if (checksCopy)
        {
            result.NexoMessages.AddRange(SdkErrors.Notes(opened.BusinessObject));
        }

        if (request.ValidateOnly)
        {
            return Applied.Refusal(new Outcome
            {
                Status = Status.Ok,
                Message = $"Validate only: {name} passes every check and Nexo {(operation == Rules.Cancel ? "cancelled" : "deleted")} " +
                          "its own copy; nothing was saved",
                Result = result,
            });
        }

        // No audit line, no save: the reason of a deleted document lives only there.
        try
        {
            DocumentRemovalAudit.Append(audit.Path, AuditEntry(audit, DocumentRemovalAudit.Attempt, operation, facts, statusId, request, null));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "[DocumentRemoval] The audit log {Path} could not be written; document {Id} was not {Done}", audit.Path, facts.Id, done);
            var unaudited = new Outcome
            {
                Status = Status.AuditFailed,
                Message = $"{name} was not {done}: the bridge's audit log could not be written; nothing was saved",
                Result = result,
            };
            unaudited.Errors.Add("The audit log (DocumentRemoval:AuditLog) could not be written; the details are in the bridge log.");
            return Applied.Refusal(unaudited);
        }

        bool saved;
        try
        {
            saved = opened.BusinessObject.Zapisz();
        }
        catch (Exception ex)
        {
            // Not retried: a fiscal write whose outcome is unknown.
            result.Saved = null;
            var failed = new Outcome
            {
                Status = Status.SaveFailed,
                Message = $"Saving {name} failed; read GET /api/documents/{facts.Id} before trying again",
                Result = result,
            };
            failed.Errors.Add("Zapisz() threw: " +
                ServerError.Logged(logger, ex, $"[DocumentRemoval] Zapisz() threw for document {facts.Id} ({operation})"));
            AuditAfter(audit, DocumentRemovalAudit.SaveFailed, operation, facts, statusId, request, ex.Message, result, logger);
            return Applied.Refusal(failed);
        }

        if (!saved)
        {
            var reasons = SdkErrors.Of(opened.BusinessObject);
            if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
            AuditAfter(audit, DocumentRemovalAudit.SaveRefused, operation, facts, statusId, request, string.Join(" | ", reasons), result, logger);
            return Applied.Refusal(Refused($"Nexo refused to save {name}; nothing was saved", reasons, result));
        }

        return new Applied(null, plannedStockEffect);
    }

    private static DocumentRemovalAudit.Entry AuditEntry(
        DocumentRemovalAudit.Context audit, string @event, string operation, Rules.DocumentFacts facts, int? statusId,
        DocumentRemovalRequest request, string? message) =>
        new(DateTimeOffset.Now, @event, operation, facts.Id, facts.Symbol, facts.Number, facts.GrossTotal, statusId,
            request.Reason?.Trim(), audit.ApiKey, message);

    /// <summary>The outcome line after a save attempt; a failure to write it is logged and warned, never thrown.</summary>
    private static void AuditAfter(
        DocumentRemovalAudit.Context audit, string @event, string operation, Rules.DocumentFacts facts, int? statusId,
        DocumentRemovalRequest request, string? message, DocumentRemovalDto result, ILogger logger)
    {
        try
        {
            DocumentRemovalAudit.Append(audit.Path, AuditEntry(audit, @event, operation, facts, statusId, request, message));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "[DocumentRemoval] The audit log {Path} could not take the {Event} line of document {Id}", audit.Path, @event, facts.Id);
            result.Warnings.Add($"The outcome ({@event}) could not be written to the bridge's audit log; the attempt was. Details in the bridge log.");
        }
    }

    /// <summary>Reads the cancelled document back in SQL. Anything that fails here still answers that it was saved.</summary>
    private static Outcome SavedCancel(
        Uchwyt sfera,
        int id,
        Rules.DocumentFacts facts,
        Rules.Status chosen,
        byte? plannedStockEffect,
        string? note,
        DocumentRemovalDto result,
        string name,
        ILogger logger)
    {
        try
        {
            var row = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .Select(d => new
                {
                    Number = d.NumerWewnetrzny.PelnaSygnatura,
                    StatusId = d.StatusDokumentu == null ? (int?)null : d.StatusDokumentu.Id,
                    StatusName = d.StatusDokumentu == null ? null : d.StatusDokumentu.Nazwa,
                    StatusTypes = d.StatusDokumentu == null ? 0 : d.StatusDokumentu.TypyDokumentow,
                    Cancels = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                    d.SkutekMagazynowy,
                    Notes = d.Uwagi,
                })
                .FirstOrDefault();
            var statusAfter = row?.StatusId is int statusId ? new Rules.Status(statusId, row.StatusName, row.StatusTypes, row.Cancels) : null;
            result.StatusAfter = Map(statusAfter);
            result.StockEffectAfter = Rules.StockEffectName(row?.SkutekMagazynowy);
            result.NotKept = Rules.NotKeptAfterCancel(name, chosen.Id, facts.Number, plannedStockEffect, statusAfter, row?.Number,
                row?.SkutekMagazynowy, row != null, note, row?.Notes);

            var stockAfter = ReadStock(sfera, id);
            if (stockAfter != null)
            {
                result.StockEffects.Add($"After the save: {stockAfter.ReceiptLines} line(s) with deliveries, {stockAfter.IssueLines} with issues.");
            }

            SettlementsAfter(sfera, facts, result, name, Rules.Cancel);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ReadBackFailed(id, name, ex, result, logger);
        }

        return Kept(id, name, result, $"{name} cancelled (status {chosen.Id} '{chosen.Name}'); it keeps its number", logger);
    }

    /// <summary>Reads back that the deleted document is gone. Anything that fails here still answers that it was saved.</summary>
    private static Outcome SavedDelete(Uchwyt sfera, int id, Rules.DocumentFacts facts, DocumentRemovalDto result, string name, ILogger logger)
    {
        try
        {
            var exists = sfera.Dokumenty().Dane.Wszystkie().Any(d => d.Id == id);
            result.NotKept = Rules.NotKeptAfterDelete(name, exists);
            SettlementsAfter(sfera, facts, result, name, Rules.Delete);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ReadBackFailed(id, name, ex, result, logger);
        }

        return Kept(id, name, result, $"{name} deleted; {facts.Number ?? "its number"} went back to Nexo's counter", logger);
    }

    /// <summary>The document's settlements after the save; what is still there is reported, not refused (unverified).</summary>
    private static void SettlementsAfter(Uchwyt sfera, Rules.DocumentFacts facts, DocumentRemovalDto result, string name, string operation)
    {
        var ids = facts.Settlements.Select(s => s.Id).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var remaining = sfera.Rozrachunki().Dane.Wszystkie()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.KwotaPozostala })
            .ToList()
            .ToDictionary(r => r.Id, r => r.KwotaPozostala);
        foreach (var settlement in result.Settlements)
        {
            settlement.ExistsAfter = remaining.ContainsKey(settlement.Id);
            settlement.RemainingAfter = remaining.TryGetValue(settlement.Id, out var left) ? left : null;
        }

        result.Warnings.AddRange(Rules.SettlementWarnings(name, operation, facts.Settlements, remaining));
    }

    private static Outcome Kept(int id, string name, DocumentRemovalDto result, string message, ILogger logger)
    {
        if (result.NotKept.Count == 0)
        {
            return new Outcome { Status = Status.Ok, Message = message, Result = result };
        }

        logger.LogError("[DocumentRemoval] Document {Id} saved but not as planned: {NotKept}", id, string.Join(" | ", result.NotKept));
        var notKept = new Outcome
        {
            Status = Status.NotKept,
            Message = $"{name} was saved, but Nexo did not do what it planned; check it in Nexo (documentId {id})",
            Result = result,
        };
        notKept.Errors.AddRange(result.NotKept);
        return notKept;
    }

    private static Outcome ReadBackFailed(int id, string name, Exception ex, DocumentRemovalDto result, ILogger logger)
    {
        var failed = new Outcome { Status = Status.NotKept, Message = $"{name} was saved, but reading it back failed", Result = result };
        failed.Errors.Add(DocumentDatesRules.ReadBackFailed(id, ServerError.Logged(logger, ex, $"[DocumentRemoval] Reading document {id} back")));
        return failed;
    }

    /// <summary>
    /// The document's facts, read in SQL (projections: entities the shared context loaded earlier keep the values they had
    /// then). Null when the typed manager of <paramref name="symbol"/> does not list it.
    /// </summary>
    private static Rules.DocumentFacts? ReadFacts(Uchwyt sfera, int id, string symbol)
    {
        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new RemovalRow
            {
                Id = d.Id,
                Symbol = d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                StatusId = d.StatusDokumentu == null ? (int?)null : d.StatusDokumentu.Id,
                StatusName = d.StatusDokumentu == null ? null : d.StatusDokumentu.Nazwa,
                StatusTypes = d.StatusDokumentu == null ? 0 : d.StatusDokumentu.TypyDokumentow,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                DocumentType = d.Konfiguracja == null ? (int?)null : d.Konfiguracja.TypDokumentu,
                StockEffect = d.SkutekMagazynowy,
                Gross = d.Wartosc.BruttoPoRabacie,
                KsefNumber = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                ElectronicDocuments = d.DokumentyElektroniczne.Count(),
                DeletedElectronicDocuments = d.DaneUsunietychDokumentowElektronicznych.Count(),
                ElectronicDocumentLink = d.PowiazanieZDokumentemElektronicznym != null,
                ManualElectronicDocument = d.ReczniePowiazanyDokumentElektroniczny != null,
                InvoiceForm = d.FormaFaktury,
                EntryDate = d.DataWprowadzenia,
                IssueDate = d.DataWydaniaWystawienia,
                CostCorrections = d.KorektyKosztowDokumentu.Count(),
            })
            .FirstOrDefault();
        var typed = PartyWriter.ReadTypedFacts(sfera, symbol, id);
        if (row == null || typed == null)
        {
            return null;
        }

        List<Party.Settlement> settlements;
        List<Party.Payment> payments;
        var settlementsUnreadable = false;
        try
        {
            settlements = PartyWriter.ReadSettlements(sfera, id);
            payments = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .SelectMany(d => d.PlatnosciDokumentow)
                .Select(p => new { p.Id, p.RodzajPlatnosci, p.KwotaDokumentu, HasCashFlow = p.PrzeplywFinansowy != null })
                .ToList()
                .OrderBy(p => p.Id)
                .Select(p => new Party.Payment(p.Id, p.RodzajPlatnosci, p.KwotaDokumentu, p.HasCashFlow))
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            settlements = new List<Party.Settlement>();
            payments = new List<Party.Payment>();
            settlementsUnreadable = true;
        }

        var links = PartyWriter.ReadLinks(sfera, id);
        var entity = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        var ksefStatus = entity == null ? null : SdkMember.Read<string?>(() => KSeFExtensions.StatusKSeF(entity).ToString(), null);
        var offline = row.InvoiceForm is byte form && SdkMember.Read(() => KSeFExtensions.FormaFakturyNienatychmiastowa(form), true);
        var periodLock = PeriodLock.Read(sfera, entity);

        var dates = new List<Party.DatedField>
        {
            new(nameof(Dokument.DataWprowadzenia), row.EntryDate),
            new(nameof(Dokument.DataWydaniaWystawienia), row.IssueDate),
        };
        if (typed.SaleDate.HasValue)
        {
            dates.Add(new Party.DatedField(nameof(DokumentHandlowy.DataSprzedazy), typed.SaleDate));
        }

        var vatFiles = PartyWriter.ReadVatFiles(sfera, symbol, dates);
        var status = row.StatusId is int statusId ? new Rules.Status(statusId, row.StatusName, row.StatusTypes, row.Canceled) : null;

        // A receipt in stock takes its goods out when it goes: they must still be free (quantity reservations).
        var receiptInStock = symbol == "PZ" && row.StockEffect is byte effect && effect != Rules.NoStockEffect;
        var freeStock = receiptInStock ? ReadFreeStock(sfera, entity, row.EntryDate) : new List<Rules.FreeStock>();
        return new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, OrganizationUnits.Symbol(row.Branch), status, row.Gross, row.StockEffect, row.DocumentType,
            string.IsNullOrWhiteSpace(row.KsefNumber) ? null : row.KsefNumber, ksefStatus, row.ElectronicDocuments, settlements, payments,
            typed.Corrections, typed.BookingStatus, typed.BookingSendStatus, dates, periodLock.Subiekt, periodLock.Accounting,
            periodLock.Unreadable, links?.Documents ?? new List<Party.LinkedDocument>(), ReadStock(sfera, id))
        {
            DeletedElectronicDocuments = row.DeletedElectronicDocuments,
            ElectronicDocumentLink = row.ElectronicDocumentLink,
            ManualElectronicDocument = row.ManualElectronicDocument,
            OfflineInvoiceForm = offline,
            CostCorrections = row.CostCorrections,
            LinksUnreadable = links == null,
            LinkCount = links?.Count ?? 0,
            SettlementsUnreadable = settlementsUnreadable,
            VatFiles = vatFiles ?? new List<string>(),
            VatFilesUnreadable = vatFiles == null,
            FreeStock = freeStock ?? new List<Rules.FreeStock>(),
            FreeStockUnreadable = freeStock == null,
            StockDay = receiptInStock ? row.EntryDate.Date : null,
        };
    }

    /// <summary>
    /// The free quantity of each stock product of the receipt, per warehouse, base unit, against what its removal takes out
    /// (<c>IMagazynier.IloscWolna</c> at the end of <paramref name="day"/> and with no date, as purchase corrections read
    /// it). Null when unreadable.
    /// </summary>
    private static List<Rules.FreeStock>? ReadFreeStock(Uchwyt sfera, Dokument? entity, DateTime day)
    {
        if (entity == null)
        {
            return null;
        }

        try
        {
            var takenOut = new Dictionary<(int Product, int? Warehouse), (Asortyment Product, Magazyn? Warehouse, decimal Quantity)>();
            foreach (var line in entity.Pozycje)
            {
                var product = line.AsortymentAktualny;
                if (product == null || !SdkMember.Read(() => product.Rodzaj.StanyMagazynowe, true))
                {
                    continue;
                }

                var warehouse = line.Magazyn ?? entity.Magazyn;
                var quantity = SdkMember.Read(() => line.IloscWJednostceBazowej, line.Ilosc);
                var key = (product.Id, warehouse?.Id);
                var sum = takenOut.TryGetValue(key, out var known) ? known.Quantity : 0m;
                takenOut[key] = (product, warehouse, sum + quantity);
            }

            var magazynier = sfera.PodajObiektTypu<IMagazynier>();
            var at = StockAtDate.EndOfDay(day);
            return takenOut.Values
                .Select(t => new Rules.FreeStock(t.Product.Id, t.Product.Symbol, t.Warehouse?.Symbol, t.Quantity,
                    StockAtDate.Free(magazynier, at, t.Product, t.Warehouse),
                    StockAtDate.Free(magazynier, null, t.Product, t.Warehouse)))
                .OrderBy(f => f.Product, StringComparer.Ordinal)
                .ThenBy(f => f.Warehouse, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// The document's deliveries and issues, and what was taken from its deliveries (<c>Partia.Rozchody</c>, and
    /// <c>Przychod.Rozchody</c> of the lots' receipts, as <c>GET {id}/line-links</c> counts them). Null when unreadable.
    /// </summary>
    private static Rules.Stock? ReadStock(Uchwyt sfera, int id)
    {
        try
        {
            var lines = sfera.Dokumenty().Dane.Wszystkie().Where(d => d.Id == id).SelectMany(d => d.Pozycje);
            var receiptLines = lines.Count(p => p.Przyjecie != null);
            var issueLines = lines.Count(p => p.Wydanie != null);
            var lots = lines.Where(p => p.Przyjecie != null).SelectMany(p => p.Przyjecie.Partie);
            var lotCount = lots.Count();
            var issuedFromLots = lots.SelectMany(lot => lot.Rozchody).Count(r => r.Wydanie != null);
            var issuedFromReceipts = lots.SelectMany(lot => lot.Przychody).SelectMany(r => r.Rozchody).Count(r => r.Wydanie != null);
            var dispositions = lots.SelectMany(lot => lot.Rozchody).Count(r => r.Wydanie == null);
            return new Rules.Stock(receiptLines, issueLines, lotCount, Math.Max(issuedFromLots, issuedFromReceipts), dispositions);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Every cancel status (<c>StatusDokumentu.Uniewazniony</c>); null when they cannot be read.</summary>
    private static List<Rules.Status>? ReadCancelStatuses(Uchwyt sfera)
    {
        try
        {
            return sfera.StatusyDokumentow().Dane.Wszystkie()
                .Where(s => s.Uniewazniony)
                .Select(s => new { s.Id, s.Nazwa, s.TypyDokumentow })
                .ToList()
                .Select(s => new Rules.Status(s.Id, s.Nazwa, s.TypyDokumentow, true))
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens Nexo's copy of the document with the typed manager of its symbol, and the way that symbol is deleted on the
    /// copy without saving; null when absent.
    /// </summary>
    private static Opened? Open(Uchwyt sfera, string symbol, int id)
    {
        switch (symbol)
        {
            case "FZ":
            {
                var all = sfera.DokumentyZakupu();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document, document.Dane, () => DeleteWithoutSaving(document));
            }
            case "PZ":
            {
                var all = sfera.PrzyjeciaZewnetrzne();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                // Immediate payments refuse the request before this, so none is deleted or detached here.
                return new Opened(document, document, document.Dane, () => document.Usun(UsuwaniePlatnosci.OdlaczPlatnosciNatychmiastowe));
            }
            case "WZ":
            {
                var all = sfera.WydaniaZewnetrzne();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document, document.Dane, () => document.Usun(UsuwaniePlatnosci.OdlaczPlatnosciNatychmiastowe));
            }
            default:
                throw new InvalidOperationException($"a {symbol} is not cancelled or deleted by this endpoint");
        }
    }

    /// <summary>
    /// <c>Delete()</c> of the business object: what <c>IObiektBiznesowy.Usun()</c> runs before it saves. An object that
    /// does not offer it refuses; <c>Usun()</c> itself is never called, as it saves in the same step.
    /// </summary>
    private static bool DeleteWithoutSaving(IObiektBiznesowy document)
    {
        if (document is not InsERT.Mox.BusinessObjects.IBusinessObject businessObject)
        {
            throw new NotSupportedException("Nexo's business object does not offer Delete() without saving");
        }

        businessObject.Delete();
        return true;
    }

    /// <summary>Discards Nexo's copy; a failure is logged, never thrown, so a saved document is still reported as saved.</summary>
    private static void Discard(Opened opened, int id, ILogger logger)
    {
        try
        {
            opened.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[DocumentRemoval] Discarding the business object of document {Id} failed", id);
        }
    }

    private static DocumentRemovalStatusDto? Map(Rules.Status? status) =>
        status == null ? null : new DocumentRemovalStatusDto { Id = status.Id, Name = status.Name, Cancels = status.Cancels };

    /// <summary>The reason on one line for the log.</summary>
    private static string? OneLine(string? text) =>
        text == null ? null : string.Join(' ', text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));

    private static Outcome NotAccessible(int id) =>
        new() { Status = Status.NotFound, Message = RequestBranch.NotAccessible("documentId", id) };

    private static Outcome NotAsExpected(string name, List<string> conflicts, DocumentRemovalDto result)
    {
        var outcome = new Outcome { Status = Status.NotAsExpected, Message = $"{name} is not as expected; nothing was changed", Result = result };
        outcome.Errors.AddRange(conflicts);
        return outcome;
    }

    private static Outcome Refused(string message, List<string> errors, DocumentRemovalDto? result)
    {
        var refused = new Outcome { Status = Status.Refused, Message = message, Result = result };
        refused.Errors.AddRange(errors);
        return refused;
    }

    /// <summary>An opened business object, its data, and how it is deleted on the copy; disposing discards the copy.</summary>
    private sealed class Opened(IDisposable owner, IObiektBiznesowy businessObject, Dokument data, Func<bool> deleteOnCopy) : IDisposable
    {
        public IObiektBiznesowy BusinessObject { get; } = businessObject;
        public Dokument Data { get; } = data;
        public Func<bool> DeleteOnCopy { get; } = deleteOnCopy;

        public void Dispose() => owner.Dispose();
    }

    /// <summary>
    /// What an apply step ended with: an answer, or (null) the save, with the stock effect Nexo planned and the cancel note
    /// written to the notes.
    /// </summary>
    private sealed record Applied(Outcome? Answer, byte? PlannedStockEffect, string? Note = null)
    {
        public static Applied Refusal(Outcome answer) => new(answer, null);
    }

    /// <summary><c>SkutekMagazynowy</c> is nullable: <see cref="Readable"/> tells an empty value from a failed read.</summary>
    private readonly record struct StockEffectRead(byte? Value, bool Readable);

    private sealed class RemovalRow
    {
        public int Id { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public string? Branch { get; set; }
        public int? StatusId { get; set; }
        public string? StatusName { get; set; }
        public int StatusTypes { get; set; }
        public bool Canceled { get; set; }
        public int? DocumentType { get; set; }
        public byte? StockEffect { get; set; }
        public decimal Gross { get; set; }
        public string? KsefNumber { get; set; }
        public int ElectronicDocuments { get; set; }
        public int DeletedElectronicDocuments { get; set; }
        public bool ElectronicDocumentLink { get; set; }
        public bool ManualElectronicDocument { get; set; }
        public byte? InvoiceForm { get; set; }
        public DateTime EntryDate { get; set; }
        public DateTime? IssueDate { get; set; }
        public int CostCorrections { get; set; }
    }
}
