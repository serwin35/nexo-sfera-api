using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Numeracja;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.DocumentDatesRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Corrects the issue, receipt, purchase and due dates of a saved purchase invoice (FZ), typed through its business
/// object (<c>IDokumentZakupu</c>), in one <c>Zapisz()</c>. Nexo renumbers the invoice itself when the receipt date moves
/// it into another numbering period (see <see cref="DocumentDatesRules"/>). Every check runs before the save; any refusal
/// saves nothing.
/// </summary>
/// <remarks>
/// <para>
/// Members, SDK 62.0.0.9537: <c>DokumentyZakupu().Znajdz(DokumentDZ)</c> → <c>IDokumentZakupu</c> (its own copy until
/// <c>Zapisz()</c>); <c>Dokument.DataWprowadzenia</c>, <c>DataWydaniaWystawienia</c>, <c>DokumentHandlowy.DataSprzedazy</c>,
/// <c>PlatnoscDokumentu.Termin</c>; <c>IObiektNumerowany.PodajPodgladNumeru</c>, <c>ZarezerwujNumer(int)</c>,
/// <c>SprawdzOstrzezeniaRezerwacji</c>, <c>ZwolnijNumer</c> ("Zwalnia zarezerwowany numer"; on a saved document it gives
/// back only the new reservation, never the original number: <c>ObslugaNumeracji.ZwolnijNumer()</c> =
/// <c>ZwolnijNumer(false, false, true)</c>); <c>IZrodloNumerow.CzyDataNadaniaNumeru</c>, <c>MoznaNadacNumerRecznie</c>,
/// <c>DostepneNumery</c>; <c>IObiektBiznesowy.MoznaZapisac</c>, <c>Bledy</c>, <c>Zapisz()</c>.
/// </para>
/// <para>
/// A date change that moves the invoice into another period makes Nexo reserve a number in that period at once. When
/// nothing is saved (<c>validateOnly</c>, a refusal, <c>Zapisz()</c> returning false) the reservation is given back with
/// <c>ZwolnijNumer()</c>, as <see cref="ExplicitDocumentNumber"/> does for new documents. After <c>Zapisz()</c> threw it
/// is not: the bridge cannot tell whether the save went through, and a number given back under a saved invoice could be
/// taken twice.
/// </para>
/// <para>
/// Order: SQL facts and checks (period lock read or refused, duplicate supplier invoice number → 409), then the dates,
/// then a stated number only when Nexo already moved the invoice to another counter (<see cref="Rules.CheckBeforeReserve"/>),
/// then the due date. So <c>ZarezerwujNumer(int)</c>, which releases the reservation held before it, can only release
/// Nexo's new reservation, never the saved number. After the save, changes and warnings are recomputed from the
/// read-back, not from the plan.
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class DocumentDatesWriter
{
    private const int MaxNumberRanges = 20;

    /// <summary>How the change ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>Changed and saved, checked (<c>validateOnly</c>), or already as requested.</summary>
        Ok,
        NotFound,

        /// <summary>Refused, nothing saved (400).</summary>
        Refused,

        /// <summary>The invoice's number is not <c>expectedNumber</c> (409), nothing saved.</summary>
        NotAsExpected,

        /// <summary>Another active invoice of the supplier has the same supplier invoice number (409), nothing saved.</summary>
        Duplicate,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>Saved, but Nexo did not keep every requested value, or reading it back failed (500).</summary>
        NotKept,
    }

    /// <summary>Result of <see cref="Change"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public DocumentDatesDto? Result { get; init; }
    }

    /// <summary>
    /// Checks and changes the dates of document <paramref name="id"/>; saves unless <c>validateOnly</c>. The request has
    /// passed <see cref="Rules.CheckRequest"/>. <paramref name="grantedBranches"/>: the API key's branches
    /// (<see cref="RequestBranch.Granted"/>); empty: no limit.
    /// </summary>
    public static Outcome Change(
        Uchwyt sfera,
        int id,
        DocumentDatesRequest request,
        IReadOnlyCollection<string> grantedBranches,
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

        var other = Placeholder(id, header.Symbol, header.Number, OrganizationUnits.Symbol(header.Branch));
        if (!Rules.SupportedSymbols.Contains(header.Symbol, StringComparer.Ordinal))
        {
            return Refused($"{Rules.Name(other)} was not changed", Rules.CheckDocument(other, request, grantedBranches), null);
        }

        var facts = ReadFacts(sfera, id);
        if (facts == null)
        {
            return Refused($"{Rules.Name(other)} was not changed",
                new List<string> { $"{Rules.Name(other)}: Nexo does not list it among purchase documents (DokumentyZakupu)." }, null);
        }

        var name = Rules.Name(facts);
        var before = Rules.Of(facts);
        var result = NewResult(facts, request, before);

        if (Rules.IsAlreadyApplied(request, facts))
        {
            result.Changed = false;
            result.Number = facts.Number;
            result.After = Map(before);
            result.Vat = Rules.VatImpact(before, before, facts.Transaction, DateTime.Today);
            result.Warnings.AddRange(Rules.AlreadyAppliedWarnings(request, facts));
            return new Outcome { Status = Status.Ok, Message = $"{name} already has these values; nothing was changed", Result = result };
        }

        if (Rules.CheckExpected(request, facts) is { } conflict)
        {
            var outcome = new Outcome { Status = Status.NotAsExpected, Message = $"{name} does not have the expected number; nothing was changed", Result = result };
            outcome.Errors.Add(conflict);
            return outcome;
        }

        // A year typo is where a second copy of the same supplier invoice hides: checked before anything is opened.
        if (string.IsNullOrWhiteSpace(facts.ExternalNumber))
        {
            result.Warnings.Add($"{name} has no supplier invoice number (NumerZewnetrzny); duplicates were not checked.");
        }
        else
        {
            // Scoped to the key's branches: a match in another branch blocks the save but is never named.
            var duplicates = Rules.CheckDuplicates(facts, SupplierInvoices(sfera, facts.SupplierId, id), grantedBranches);
            result.DuplicateInvoices = duplicates.Visible
                .Select(i => new SupplierInvoiceDto { Id = i.Id, Number = i.Number, ExternalNumber = i.ExternalNumber, Canceled = i.Canceled })
                .ToList();
            // Refused only when a year moves (the typo case); otherwise, or with matching expectedDuplicateIds, a warning.
            var (duplicateRefusal, duplicateWarnings) = Rules.DuplicateDecision(facts, request, duplicates);
            result.Warnings.AddRange(duplicateWarnings);
            if (duplicateRefusal != null)
            {
                var duplicate = new Outcome { Status = Status.Duplicate, Message = $"{name} has a duplicate supplier invoice number; nothing was changed", Result = result };
                duplicate.Errors.Add(duplicateRefusal);
                return duplicate;
            }
        }

        var errors = Rules.CheckDocument(facts, request, grantedBranches);
        if (errors.Count > 0)
        {
            return Refused($"{name} was not changed", errors, result);
        }

        result.Warnings.AddRange(Rules.OldDatesInLockedPeriod(facts, request));

        IDokumentZakupu? document;
        try
        {
            var purchases = sfera.DokumentyZakupu();
            var entity = purchases.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
            document = entity == null ? null : purchases.Znajdz(entity);
        }
        catch (Exception ex)
        {
            // Znajdz locks the document; another user editing it refuses here.
            logger.LogWarning(ex, "[DocumentDates] Nexo did not open document {Id} for editing", id);
            return Refused($"{name} was not changed", new List<string> { $"{name}: Nexo did not open it for editing: {ex.Message}" }, result);
        }

        if (document == null)
        {
            return NotAccessible(id);
        }

        Rules.Snapshot planned;
        using (document)
        {
            var numbered = (IObiektNumerowany)document;
            var businessObject = (IObiektBiznesowy)document;
            var data = document.Dane;

            var opened = Read(document);
            if (!Rules.SameNumber(SdkMember.Text(() => data.NumerWewnetrzny.PelnaSygnatura), facts.Number)
                || opened.EntryDate?.Date != facts.EntryDate.Date || opened.IssueDate?.Date != facts.IssueDate?.Date
                || opened.SaleDate?.Date != facts.SaleDate?.Date)
            {
                return Refused($"{name} was not changed",
                    new List<string> { $"{name}: it changed while it was being checked; read it again." }, result);
            }

            // From here the business object's own copy is the "before" (it also holds the VAT flags the SQL facts do not).
            before = opened;
            result.Before = Map(before);

            // Whatever ends this block without a save gives back a number Nexo reserved for the change; a save that threw
            // does not (see the class remarks).
            var saved = false;
            var saveThrew = false;
            try
            {
                var source = SdkMember.Read(() => numbered.ZrodloNumerowRezerwujace, null);
                var numberingDate = Rules.NumberingDate(
                    facts,
                    SdkMember.Read<bool?>(() => source?.CzyDataNadaniaNumeru(nameof(Dokument.DataWprowadzenia)), null),
                    SdkMember.Read<bool?>(() => source?.CzyDataNadaniaNumeru(nameof(Dokument.DataWydaniaWystawienia)), null));
                result.NumberingDate = numberingDate;

                // Dates first: Nexo moves the invoice to another counter (or not) as they change. A stated number is
                // reserved only once the invoice is already in another counter, so ZarezerwujNumer can only release Nexo's
                // new reservation, never the saved number.
                ApplyDates(document, request, errors);
                if (request.Number is int stated && errors.Count == 0)
                {
                    if (Rules.CheckBeforeReserve(request, numberingDate, before, Read(document)) is { } notReserved)
                    {
                        errors.Add(notReserved);
                    }
                    else
                    {
                        Reserve(numbered, stated, errors);
                    }
                }

                ApplyDueDate(document, request, errors);

                planned = Read(document);
                if (planned.DueDate?.Date != before.DueDate?.Date)
                {
                    // Nexo rebuilds the settlement from the payment only on save: the old value stays, marked as such.
                    planned = planned with { SettlementRebuiltOnSave = true };
                }

                result.After = Map(planned);
                result.Number = planned.Number;
                result.NumberChanges = !Rules.SameNumber(before.Number, planned.Number);
                result.Changes = Rules.Changes(request, before, planned);
                result.Changed = result.Changes.Count > 0;
                result.Vat = Rules.VatImpact(before, planned, facts.Transaction, DateTime.Today);
                result.Warnings.AddRange(DateWarnings(request, planned));

                var preview = SdkMember.Text(() => numbered.PodajPodgladNumeru()?.ToString());
                if (preview != null && !Rules.SameNumber(preview, planned.Number))
                {
                    result.Warnings.Add($"Nexo's number preview shows {preview}, the invoice {planned.Number}.");
                }

                if (errors.Count == 0)
                {
                    errors.AddRange(Rules.CheckPlanned(request, numberingDate, before, planned, facts.Linked));
                }

                if (result.NumberChanges)
                {
                    result.ChronologicalNumbers = AvailableNumbers(source, data, logger);
                }

                if (errors.Count == 0)
                {
                    var canSave = SdkMember.Read<bool?>(() => businessObject.MoznaZapisac, null);
                    var messages = SdkErrors.Of(businessObject);
                    if (canSave == false)
                    {
                        errors.AddRange(messages.Count > 0 ? messages : new List<string> { $"{name}: Nexo says it cannot be saved without naming a reason." });
                    }
                    else
                    {
                        // MoznaZapisac: what is left are Nexo's info and warnings (e.g. the renumbering info).
                        result.NexoMessages.AddRange(messages);
                    }
                }

                if (errors.Count > 0)
                {
                    return Refused($"{name} was not changed", errors, result);
                }

                if (request.ValidateOnly)
                {
                    return new Outcome
                    {
                        Status = Status.Ok,
                        Message = result.Changed
                            ? $"Validate only: {name} passes every check; nothing was saved"
                            : $"Validate only: {name} already has these values",
                        Result = result,
                    };
                }

                try
                {
                    saved = businessObject.Zapisz();
                }
                catch (Exception ex)
                {
                    // Not retried and the number not given back: a fiscal write whose outcome is unknown.
                    saveThrew = true;
                    logger.LogError(ex, "[DocumentDates] Zapisz() threw for document {Id} ({Before} -> {After})", id, before.Number, planned.Number);
                    var failed = new Outcome
                    {
                        Status = Status.SaveFailed,
                        Message = $"Saving {name} failed; read GET /api/documents/{id} before trying again",
                        Result = result,
                    };
                    failed.Errors.Add("Zapisz() threw; the details are in the bridge log.");
                    return failed;
                }

                if (!saved)
                {
                    var reasons = SdkErrors.Of(businessObject);
                    if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
                    return Refused($"Nexo refused to save {name}; nothing was saved", reasons, result);
                }
            }
            finally
            {
                if (!saved && !saveThrew)
                {
                    GiveBack(numbered, result, id, logger);
                }
            }
        }

        result.Saved = true;
        logger.LogInformation(
            "[DocumentDates] Document {Id}: {Before} -> {After}; changes {Changes}",
            id, before.Number, planned.Number,
            string.Join("; ", result.Changes.Select(c => $"{c.Field} {c.Before} -> {c.After}")));
        return Saved(sfera, id, request, before, planned, result, name, logger);
    }

    /// <summary>
    /// Sets the requested dates on the business object's copy, receipt date first (Nexo renumbers on it). A value Nexo
    /// rejects is a refusal in <paramref name="errors"/>.
    /// </summary>
    private static void ApplyDates(IDokumentZakupu document, DocumentDatesRequest request, List<string> errors)
    {
        var data = document.Dane;
        Set(errors, Rules.EntryField, request.EntryDate, () => data.DataWprowadzenia, d => data.DataWprowadzenia = d);
        Set(errors, Rules.IssueField, request.IssueDate, () => data.DataWydaniaWystawienia, d => data.DataWydaniaWystawienia = d);
        Set(errors, Rules.SaleField, request.SaleDate, () => data.DataSprzedazy, d => data.DataSprzedazy = d);
    }

    /// <summary>The due date of the single payment, set after the dates: Nexo may move a due date that follows them.</summary>
    private static void ApplyDueDate(IDokumentZakupu document, DocumentDatesRequest request, List<string> errors)
    {
        var data = document.Dane;
        if (request.DueDate is DateTime due && errors.Count == 0)
        {
            var payments = data.PlatnosciDokumentow.ToList();
            if (payments.Count != 1)
            {
                errors.Add($"dueDate: Nexo holds {payments.Count} payments on the invoice, not one; nothing was saved.");
                return;
            }

            Set(errors, Rules.DueField, due, () => payments[0].Termin, d => payments[0].Termin = d);
        }
    }

    private static void Set(List<string> errors, string field, DateTime? requested, Func<DateTime?> read, Action<DateTime> write)
    {
        if (requested is not DateTime value || read()?.Date == value.Date)
        {
            return;
        }

        try
        {
            write(value.Date);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A rule refusing the value throws from the setter (e.g. "Pole jest tylko do odczytu").
            errors.Add($"{field}: Nexo rejected {Rules.Day(value)} ({ex.Message}); nothing was saved.");
        }
    }

    /// <summary>
    /// Reserves <paramref name="number"/> in the series the corrected date gave the invoice. The series must allow manual
    /// numbers, the reservation must not throw or warn; the result is checked by <see cref="Rules.CheckPlanned"/>.
    /// </summary>
    private static void Reserve(IObiektNumerowany numbered, int number, List<string> errors)
    {
        bool manual;
        try
        {
            manual = numbered.ZrodloNumerowRezerwujace?.MoznaNadacNumerRecznie ?? false;
        }
        catch (Exception ex)
        {
            errors.Add($"number {number}: the numbering of the series could not be read ({ex.Message}); nothing was saved.");
            return;
        }

        if (!manual)
        {
            errors.Add($"number {number}: the numbering of this series does not allow manual numbers; leave number out and " +
                       "take the number Nexo gives.");
            return;
        }

        try
        {
            numbered.ZarezerwujNumer(number);
        }
        catch (NumeracjaException ex)
        {
            // A numbering refusal from Nexo (for example a taken number); its message is for the user.
            errors.Add($"number {number}: Nexo refused the number: {ex.Message}");
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add($"number {number}: the number could not be reserved ({ex.Message}); nothing was saved.");
            return;
        }

        var warnings = SdkMember.Text(() => numbered.SprawdzOstrzezeniaRezerwacji());
        if (warnings != null)
        {
            errors.Add($"number {number}: Nexo reported a problem with the number: {warnings}");
        }
    }

    /// <summary>
    /// Gives back a number Nexo reserved for the change (the corrected period's, or a stated one) when nothing is saved.
    /// The original number stays the invoice's (see the class remarks).
    /// </summary>
    private static void GiveBack(IObiektNumerowany numbered, DocumentDatesDto result, int id, ILogger logger)
    {
        try
        {
            // Without a reservation (no period move, or nothing applied yet) this does nothing: ObslugaNumeracji
            // .ZwolnijAktualnaRezerwacje returns when IstniejeRezerwacja() is false.
            numbered.ZwolnijNumer();
            if (result.NumberChanges)
            {
                logger.LogInformation("[DocumentDates] Document {Id}: gave back number {Number} reserved for the change", id, result.Number);
            }
        }
        catch (Exception ex)
        {
            // A reservation that stays can block the number; the log and the warning are the only trace of it.
            logger.LogError(ex, "[DocumentDates] Document {Id}: giving back number {Number} failed", id, result.Number);
            result.Warnings.Add($"The number {result.Number} Nexo reserved for the check could not be given back; Nexo may skip it.");
        }
    }

    /// <summary>Free chronological numbers in the invoice's (new) series, at most <see cref="MaxNumberRanges"/> ranges.</summary>
    private static List<AvailableNumberRangeDto> AvailableNumbers(IZrodloNumerow? source, Dokument data, ILogger logger)
    {
        if (source == null) return new List<AvailableNumberRangeDto>();

        try
        {
            return source.DostepneNumery(data, data.NumerWewnetrzny?.RozszerzenieNumeru)
                .Take(MaxNumberRanges)
                .Select(r => new AvailableNumberRangeDto { From = r.Poczatek, To = r.Koniec, FirstDate = r.PierwszaData, LastDate = r.OstatniaData })
                .ToList();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[DocumentDates] Reading the free numbers of the series failed");
            return new List<AvailableNumberRangeDto>();
        }
    }

    /// <summary>
    /// The outcome after a save: number, dates, payment and settlement due date read back in SQL, and each requested
    /// value Nexo did not keep (500, as <c>allowTradeCredit</c> does).
    /// </summary>
    private static Outcome Saved(
        Uchwyt sfera,
        int id,
        DocumentDatesRequest request,
        Rules.Snapshot before,
        Rules.Snapshot planned,
        DocumentDatesDto result,
        string name,
        ILogger logger)
    {
        Rules.Snapshot saved;
        try
        {
            saved = ReadSaved(sfera, id);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[DocumentDates] Could not read back document {Id} after the save", id);
            var unread = new Outcome { Status = Status.NotKept, Message = $"{name}: saved; reading it back failed", Result = result };
            unread.Errors.Add(Rules.ReadBackFailed(id, ex.Message));
            result.NotKept.AddRange(unread.Errors);
            return unread;
        }

        // What the save left, not what was planned: changes, VAT periods and warnings are recomputed from the read-back.
        result.After = Map(saved);
        result.Number = saved.Number;
        result.NumberChanges = !Rules.SameNumber(before.Number, saved.Number);
        result.Changes = Rules.Changes(request, before, saved);
        result.Changed = result.Changes.Count > 0;
        result.Vat = Rules.VatImpact(before, saved, result.Transaction, DateTime.Today);
        var plannedWarnings = DateWarnings(request, planned);
        result.Warnings.RemoveAll(plannedWarnings.Contains);
        result.Warnings.AddRange(DateWarnings(request, saved).Where(w => !result.Warnings.Contains(w)));

        result.NotKept.AddRange(Rules.NotKept(id, request, planned, saved));

        if (result.NotKept.Count > 0)
        {
            foreach (var problem in result.NotKept)
            {
                logger.LogWarning("[DocumentDates] Document {Id}: {Problem}", id, problem);
            }

            var notKept = new Outcome { Status = Status.NotKept, Message = $"{name} saved, but not as requested", Result = result };
            notKept.Errors.AddRange(result.NotKept);
            return notKept;
        }

        return new Outcome { Status = Status.Ok, Message = $"{name}: dates changed{(result.NumberChanges ? $", now {saved.Number}" : string.Empty)}", Result = result };
    }

    /// <summary>
    /// The invoice's facts, read in SQL (projections: entities the shared context loaded earlier keep the values they had
    /// then). Null when there is no such FZ.
    /// </summary>
    private static Rules.DocumentFacts? ReadFacts(Uchwyt sfera, int id)
    {
        var row = sfera.DokumentyZakupu().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new FactsRow
            {
                Id = d.Id,
                Symbol = d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Sequence = d.NumerWewnetrzny.Numer,
                IssueDate = d.DataWydaniaWystawienia,
                EntryDate = d.DataWprowadzenia,
                SaleDate = d.DataSprzedazy,
                WarehouseDate = d.DataMagazynowa,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                KsefNumber = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                SettlementId = d.Rozrachunek == null ? (int?)null : d.Rozrachunek.Id,
                SettlementAmount = d.Rozrachunek == null ? 0m : d.Rozrachunek.Kwota,
                SettlementRemaining = d.Rozrachunek == null ? 0m : d.Rozrachunek.KwotaPozostala,
                SettlementEntries = d.Rozrachunek == null ? 0 : d.Rozrachunek.Pozycje.SelectMany(h => h.Rozliczenia).Count(),
                Corrections = d.KorektyDokumentuZakupu.Count(),
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                BookingResultType = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.TypWynikowegoDokumentuKsiegowego,
                BookingSendStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
                TransactionSymbol = d.TransakcjaHandlowa == null ? null : d.TransakcjaHandlowa.Symbol,
                TransactionName = d.TransakcjaHandlowa == null ? null : d.TransakcjaHandlowa.Nazwa,
                SettlementDueDate = d.Rozrachunek == null ? (DateTime?)null : d.Rozrachunek.TerminPlatnosci,
                ExternalNumber = d.NumerZewnetrzny,
                SupplierId = d.PodmiotId,
            })
            .FirstOrDefault();
        if (row == null) return null;

        var payments = sfera.DokumentyZakupu().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .SelectMany(d => d.PlatnosciDokumentow)
            .Select(p => new PaymentRow
            {
                Id = p.Id,
                Kind = p.RodzajPlatnosci,
                Amount = p.KwotaDokumentu,
                DueDate = p.Termin,
                DueDays = p.TerminDni,
                HasFinanceDocument = p.PrzeplywFinansowy != null || p.Rozrachunek != null,
            })
            .ToList()
            .OrderBy(p => p.Id)
            .Select(p => new Rules.Payment(p.Id, p.Kind, p.Amount, p.DueDate, p.DueDays, p.HasFinanceDocument))
            .ToList();

        var entity = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        var linked = entity == null
            ? new List<Rules.LinkedDocument>()
            : DocumentLinks.Read(entity)
                .Select(l => new Rules.LinkedDocument(l.Id, l.Symbol, l.Number, l.RelationType ?? DocumentLinks.Related, l.Date))
                .ToList();
        var ksefStatus = entity == null ? null : SdkMember.Read<string?>(() => KSeFExtensions.StatusKSeF(entity).ToString(), null);
        // A lock that cannot be read refuses the change (Rules.CheckDocument). Read as a query, so no row means no lock
        // (Znajdz() may throw when there is none); several rows give the latest dates.
        DateTime? subiektLock = null;
        DateTime? accountingLock = null;
        var lockUnreadable = false;
        try
        {
            var locks = sfera.BlokadyOkresowObrachunkowych().Dane.Wszystkie()
                .Select(b => new { b.DoSubiekt, b.Do })
                .ToList();
            subiektLock = locks.Max(b => b.DoSubiekt);
            accountingLock = locks.Max(b => b.Do);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lockUnreadable = true;
        }

        // Nexo locks on one configured date per document type: the receipt date or the original's (issue) date.
        string? lockField = null;
        var lockSettingUnreadable = false;
        try
        {
            var configuration = entity == null ? null : sfera.Konfiguracje().PobierzParametryKonfiguracji(entity);
            var kind = configuration == null ? (DataDlaBlokadyOkresu?)null : sfera.ParametryDokumentow().RodzajDatyDlaBlokadyOkresu(configuration);
            lockField = kind switch
            {
                DataDlaBlokadyOkresu.DataOtrzymania => Rules.EntryField,
                DataDlaBlokadyOkresu.DataOryginalu => Rules.IssueField,
                _ => null,
            };
            lockSettingUnreadable = lockField == null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lockSettingUnreadable = true;
        }


        var transaction = row.TransactionSymbol == null
            ? null
            : string.IsNullOrWhiteSpace(row.TransactionName) ? row.TransactionSymbol : $"{row.TransactionSymbol} ({row.TransactionName})";

        return new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, row.Sequence, row.IssueDate, row.EntryDate, row.SaleDate, row.WarehouseDate,
            row.Canceled, row.Currency, OrganizationUnits.Symbol(row.Branch),
            string.IsNullOrWhiteSpace(row.KsefNumber) ? null : row.KsefNumber, ksefStatus,
            row.SettlementId, row.SettlementAmount, row.SettlementRemaining, row.SettlementEntries, payments, row.Corrections,
            row.BookingStatus, row.BookingResultType, row.BookingSendStatus, transaction,
            subiektLock, linked, accountingLock, lockUnreadable, row.SettlementDueDate,
            string.IsNullOrWhiteSpace(row.ExternalNumber) ? null : row.ExternalNumber.Trim(), row.SupplierId,
            lockField, lockSettingUnreadable);
    }

    /// <summary>
    /// Date warnings of a snapshot: a date after today is reported once, by <see cref="Rules.FutureDates"/>;
    /// <see cref="Rules.DistantDates"/> adds the past ones far from the issue date.
    /// </summary>
    private static List<string> DateWarnings(DocumentDatesRequest request, Rules.Snapshot snapshot)
    {
        var future = Rules.FutureDates(snapshot, DateTime.Today);
        return future
            .Concat(Rules.DistantDates(request, snapshot).Where(w => !future.Any(f => f.Split(' ')[0] == w.Split(' ')[0])))
            .ToList();
    }

    /// <summary>
    /// The supplier's other purchase invoices (<c>FZ*</c>, any year, every branch, cancelled ones flagged) that have a
    /// supplier invoice number, with their branch, read in SQL as <c>purchase-invoice/from-receipts</c> does; compared
    /// normalised in memory and filtered by the key's branches in <see cref="Rules.CheckDuplicates"/>.
    /// </summary>
    private static List<Rules.SupplierInvoice> SupplierInvoices(Uchwyt sfera, int? supplierId, int id)
    {
        if (supplierId is not int supplier)
        {
            return new List<Rules.SupplierInvoice>();
        }

        return sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.PodmiotId == supplier && d.Id != id && d.Symbol.StartsWith("FZ") && d.NumerZewnetrzny != null)
            .Select(d => new
            {
                d.Id,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                d.NumerZewnetrzny,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
            })
            .ToList()
            .Select(d => new Rules.SupplierInvoice(d.Id, d.Number, d.NumerZewnetrzny, d.Canceled, OrganizationUnits.Symbol(d.Branch)))
            .ToList();
    }

    /// <summary>Number, dates, the single payment's due date and the settlement's due date, read back in SQL after the save.</summary>
    private static Rules.Snapshot ReadSaved(Uchwyt sfera, int id)
    {
        var row = sfera.DokumentyZakupu().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Sequence = d.NumerWewnetrzny.Numer,
                d.DataWydaniaWystawienia,
                d.DataWprowadzenia,
                d.DataSprzedazy,
                d.DataMagazynowa,
                d.VatPodlegaOdliczeniu,
                d.WymagaPodzielonejPlatnosci,
                Counter = d.NumerWewnetrzny.IdLicznika,
                Exemption = d.PrzyczynaZwolnieniaVAT == null ? null : d.PrzyczynaZwolnieniaVAT.Nazwa,
                SettlementDue = d.Rozrachunek == null ? (DateTime?)null : d.Rozrachunek.TerminPlatnosci,
                Payments = d.PlatnosciDokumentow.Select(p => new { p.Termin, p.TerminDni }),
            })
            .FirstOrDefault() ?? throw new InvalidOperationException($"document {id} is not found after the save");

        var payments = row.Payments.ToList();
        var single = payments.Count == 1 ? payments[0] : null;
        return new Rules.Snapshot(row.Number, row.Sequence, row.DataWydaniaWystawienia, row.DataWprowadzenia, row.DataSprzedazy,
            row.DataMagazynowa, single?.Termin, single?.TerminDni, row.VatPodlegaOdliczeniu, row.WymagaPodzielonejPlatnosci,
            row.Counter, row.SettlementDue, row.Exemption);
    }

    /// <summary>The invoice as its business object holds it now (number, dates, the single payment's due date).</summary>
    private static Rules.Snapshot Read(IDokumentZakupu document)
    {
        var data = document.Dane;
        var payments = SdkMember.Read(() => data.PlatnosciDokumentow.ToList(), new List<PlatnoscDokumentu>());
        var single = payments.Count == 1 ? payments[0] : null;
        var preview = SdkMember.Read(() => ((IObiektNumerowany)document).PodajPodgladNumeru(), null);
        var number = SdkMember.Text(() => data.NumerWewnetrzny.PelnaSygnatura) ?? SdkMember.Text(() => preview?.ToString());
        var sequence = SdkMember.Read(() => data.NumerWewnetrzny.Numer, null) ?? ExplicitDocumentNumber.ParseNumber(preview?.Numer);
        return new Rules.Snapshot(
            number,
            sequence,
            data.DataWydaniaWystawienia,
            data.DataWprowadzenia,
            SdkMember.Read<DateTime?>(() => data.DataSprzedazy, null),
            SdkMember.Read(() => data.DataMagazynowa, null),
            single?.Termin,
            single?.TerminDni,
            SdkMember.Read(() => data.VatPodlegaOdliczeniu, null),
            SdkMember.Read<bool?>(() => data.WymagaPodzielonejPlatnosci, null),
            SdkMember.Read(() => data.NumerWewnetrzny.IdLicznika, null),
            SdkMember.Read(() => data.Rozrachunek == null ? null : data.Rozrachunek.TerminPlatnosci, null),
            SdkMember.Text(() => data.PrzyczynaZwolnieniaVAT == null ? null : data.PrzyczynaZwolnieniaVAT.Nazwa));
    }

    private static DocumentDatesDto NewResult(Rules.DocumentFacts facts, DocumentDatesRequest request, Rules.Snapshot before)
    {
        var result = new DocumentDatesDto
        {
            DocumentId = facts.Id,
            Symbol = facts.Symbol,
            NumberBefore = facts.Number,
            Number = facts.Number,
            ValidateOnly = request.ValidateOnly,
            Before = Map(before),
            Transaction = facts.Transaction,
            Booking = facts.BookingStatus == null && facts.BookingResultType == null && facts.BookingSendStatus == null
                ? null
                : new DocumentBookingDto { Status = facts.BookingStatus, ResultType = facts.BookingResultType, SendStatus = facts.BookingSendStatus },
            PeriodLock = new DocumentPeriodLockDto
            {
                Subiekt = facts.LockDate,
                Accounting = facts.AccountingLockDate,
                FollowsDate = facts.LockDateField,
                Unreadable = facts.LockUnreadable || facts.LockSettingUnreadable,
            },
            LinkedDocuments = facts.Linked
                .Select(l => new RelatedDocumentDto { Id = l.Id, Symbol = l.Symbol, Number = l.Number, RelationType = l.Relation, Date = l.Date })
                .ToList(),
        };
        result.Warnings.AddRange(Rules.Warnings(facts, request));
        return result;
    }

    private static DocumentDatesSnapshotDto Map(Rules.Snapshot snapshot) => new()
    {
        Number = snapshot.Number,
        IssueDate = snapshot.IssueDate,
        EntryDate = snapshot.EntryDate,
        SaleDate = snapshot.SaleDate,
        WarehouseDate = snapshot.WarehouseDate,
        DueDate = snapshot.DueDate,
        DueDays = snapshot.DueDays,
        VatDeductible = snapshot.VatDeductible,
        SplitPaymentRequired = snapshot.SplitPayment,
        VatExemptionReason = snapshot.VatExemption,
        SettlementDueDate = snapshot.SettlementDueDate,
        SettlementDueDateRebuiltOnSave = snapshot.SettlementRebuiltOnSave,
    };

    /// <summary>The facts of a document that is not an FZ: enough for <see cref="Rules.CheckDocument"/> to name and refuse it.</summary>
    private static Rules.DocumentFacts Placeholder(int id, string? symbol, string? number, string? branch) => new(
        id, symbol, number, null, null, DateTime.MinValue, null, null, false, null, branch, null, null, null, 0m, 0m, 0,
        Array.Empty<Rules.Payment>(), 0, null, null, null, null, null, Array.Empty<Rules.LinkedDocument>());

    private static Outcome NotAccessible(int id) =>
        new() { Status = Status.NotFound, Message = RequestBranch.NotAccessible("documentId", id) };

    private static Outcome Refused(string message, List<string> errors, DocumentDatesDto? result)
    {
        var refused = new Outcome { Status = Status.Refused, Message = message, Result = result };
        refused.Errors.AddRange(errors);
        return refused;
    }

    private sealed class FactsRow
    {
        public int Id { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public int? Sequence { get; set; }
        public DateTime? IssueDate { get; set; }
        public DateTime EntryDate { get; set; }
        public DateTime SaleDate { get; set; }
        public DateTime? WarehouseDate { get; set; }
        public bool Canceled { get; set; }
        public string? Currency { get; set; }
        public string? Branch { get; set; }
        public string? KsefNumber { get; set; }
        public int? SettlementId { get; set; }
        public decimal SettlementAmount { get; set; }
        public decimal SettlementRemaining { get; set; }
        public int SettlementEntries { get; set; }
        public int Corrections { get; set; }
        public byte? BookingStatus { get; set; }
        public byte? BookingResultType { get; set; }
        public byte? BookingSendStatus { get; set; }
        public string? TransactionSymbol { get; set; }
        public string? TransactionName { get; set; }
        public DateTime? SettlementDueDate { get; set; }
        public string? ExternalNumber { get; set; }
        public int? SupplierId { get; set; }
    }

    private sealed class PaymentRow
    {
        public int Id { get; set; }
        public byte Kind { get; set; }
        public decimal Amount { get; set; }
        public DateTime? DueDate { get; set; }
        public int? DueDays { get; set; }
        public bool HasFinanceDocument { get; set; }
    }
}
