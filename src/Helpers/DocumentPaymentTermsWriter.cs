using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;
using ImmediateRules = NexoSferaApi.Helpers.DocumentImmediatePaymentRules;
using Rules = NexoSferaApi.Helpers.DocumentPaymentTermsRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Replaces the payment of a saved FS, KFS, FZ or KFZ with one deferred payment, or of an FS or FZ with one immediate
/// payment (<c>paymentDate</c>), typed through the document's business
/// object (<c>IPlatnosciNaDokumencie</c>), in one <c>Zapisz()</c>. Every check runs before the save; any refusal saves
/// nothing.
/// </summary>
/// <remarks>
/// <para>
/// Members, SDK 62.0.0.9537: the business object is opened by symbol (<c>DokumentySprzedazy()</c>,
/// <c>KorektyDokumentowSprzedazy()</c>, <c>DokumentyZakupu()</c>, <c>KorektyDokumentowZakupu()</c> →
/// <c>Znajdz(entity)</c>, which edits its own copy until <c>Zapisz()</c>); then <c>Platnosci.Usun(PlatnoscDokumentu)</c>,
/// <c>Platnosci.CzyMoznaDodacPlatnosc(FormaPlatnosci)</c>, <c>Platnosci.DodajPlatnoscOdroczona(FormaPlatnosci)</c> (the
/// amount still unpaid, i.e. the whole amount) and <c>PlatnoscDokumentu.Termin</c> or <c>TerminDni</c>.
/// <c>RodzajPlatnosci</c> cannot be changed on a payment (<c>PlatnoscDokumentuBO</c> throws), so the payment is replaced.
/// </para>
/// <para>
/// <c>Usun</c> only takes the payment off the document. On <c>Zapisz()</c> Nexo synchronises the finance documents
/// (<c>PlatnoscDokumentuPart.AktualizujFinanse</c> → <c>ZsynchronizujPlatnosciNatychmiastowe</c>): the removed immediate
/// payment's settlement entry is undone (<c>UsunRozliczenie</c>) and its KP/KW, bank operation or settlement record is
/// deleted (<c>PlatnoscNatychmiastowaBase.Usun</c> → <c>KoordynatorPlatnosci.DeleteOrCancel</c> →
/// <c>IBusinessObject.Delete()</c>), in the same save, as the Subiekt window does. A failure there fails the save.
/// </para>
/// <para>
/// An immediate payment (SDK 63.0.0.9652): <c>DodajPlatnoscNatychmiastowa(FormaPlatnosci, kwota)</c> and
/// <c>PlatnoscDokumentu.Data</c>. The KP/KW or bank operation is made by <c>AktualizujDokumentyFinansowe()</c>, the
/// synchronisation <c>Zapisz()</c> runs anyway; it is called here first, so that a dry run shows the finance document and
/// Nexo's refusals, and because Nexo leaves a bank operation's effective date (<c>DataEfektywna</c>) at today when the
/// payment has its own date. The cash register is the document's (<c>Dokument.StanowiskoKasowe</c>); a document without one
/// gets its branch's main register.
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class DocumentPaymentTermsWriter
{
    /// <summary>How the change ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>Changed and saved, checked (dry run), or already as requested.</summary>
        Ok,
        NotFound,

        /// <summary>Refused, nothing saved (400).</summary>
        Refused,

        /// <summary>The document's payment is not the <c>expected</c> one (409), nothing saved.</summary>
        NotAsExpected,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>Saved, but what Nexo holds differs from the request or reading it back failed (500).</summary>
        NotKept,
    }

    /// <summary>
    /// The HTTP status of each outcome: 200, 404, 400, 409, and 500 for a save whose outcome is unknown or not as requested.
    /// </summary>
    public static int HttpStatusOf(Status status) => status switch
    {
        Status.Ok => StatusCodes.Status200OK,
        Status.NotFound => StatusCodes.Status404NotFound,
        Status.NotAsExpected => StatusCodes.Status409Conflict,
        Status.SaveFailed or Status.NotKept => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status400BadRequest,
    };

    /// <summary>The response body of an outcome; <c>success</c> only for <see cref="Status.Ok"/>.</summary>
    public static ApiResponse<DocumentPaymentTermsDto> ResponseOf(Outcome outcome) => new()
    {
        Success = outcome.Status == Status.Ok,
        Data = outcome.Result,
        Message = outcome.Message,
        Errors = outcome.Errors,
    };

    /// <summary>Result of <see cref="Change"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public DocumentPaymentTermsDto? Result { get; init; }
    }

    /// <summary>
    /// Checks and replaces document <paramref name="id"/>'s payment; saves unless <c>dryRun</c>. The request has passed
    /// <see cref="Rules.CheckRequest"/>. <paramref name="grantedBranches"/>: the API key's branches
    /// (<see cref="RequestBranch.Granted"/>); empty: no limit.
    /// </summary>
    public static Outcome Change(
        Uchwyt sfera,
        int id,
        DocumentPaymentTermsRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var read = ReadFacts(sfera, id);
        // A document outside the key's branches is answered exactly as a missing one, before anything else is said of it:
        // not its number, payments, KSeF data, settlement or finance documents, nor a replay or the expected payment.
        if (read == null || !Rules.Accessible(read.Value.Facts, grantedBranches))
        {
            return NotAccessible(id);
        }

        var (facts, paymentsBefore) = read.Value;
        var name = Rules.Name(facts);

        var errors = new List<string>();
        var form = ResolveForm(sfera, request, errors);
        if (form == null)
        {
            return Refused($"{name} was not changed", errors);
        }

        var dueDate = request.DueDate?.Date;
        var paymentDate = request.PaymentDate?.Date;
        if (paymentDate is DateTime paidOn
                ? ImmediateRules.IsAlreadyApplied(facts, form.Id, paidOn)
                : Rules.IsAlreadyApplied(facts, form.Id, dueDate, request.DueDays))
        {
            return Replayed(
                Result(facts, request.DryRun, false, paymentsBefore, paymentsBefore, ReadSettlement(sfera, id),
                    created: paymentDate == null ? null : facts.Payments[0].Finance),
                name, paymentDate != null, logger);
        }

        if (request.Expected != null)
        {
            var differences = Rules.CheckExpected(request.Expected, facts);
            if (differences.Count > 0)
            {
                var conflict = new Outcome
                {
                    Status = Status.NotAsExpected,
                    Message = $"{name} does not have the expected payment; nothing was changed",
                    Result = Result(facts, request.DryRun, false, paymentsBefore, paymentsBefore, ReadSettlement(sfera, id)),
                };
                conflict.Errors.AddRange(differences);
                return conflict;
            }
        }

        StanowiskoKasowe? register = null;
        if (paymentDate is DateTime payOn)
        {
            (var state, register) = ReadImmediateState(sfera, facts);
            errors.AddRange(ImmediateRules.Check(facts, FormFacts(form), state, payOn, DateTime.Today));
        }
        else
        {
            errors.AddRange(Rules.CheckDocument(facts, grantedBranches));
            errors.AddRange(Rules.CheckForm(FormFacts(form), facts));
        }

        if (errors.Count > 0)
        {
            return Refused($"{name} was not changed", errors);
        }

        var current = facts.Payments[0];
        Opened? opened;
        try
        {
            opened = Open(sfera, facts.Symbol!, id);
        }
        catch (Exception ex)
        {
            // Znajdz locks the document; another user editing it, or a closed period, refuses here.
            logger.LogWarning(ex, "[PaymentTerms] Nexo did not open document {Id} for editing", id);
            return Refused($"{name} was not changed", new List<string> { $"{name}: Nexo did not open it for editing: " +
                SdkRejection.Text(ex, logger, $"[PaymentTerms] Opening document {id} for editing") });
        }

        if (opened == null)
        {
            return NotAccessible(id);
        }

        using (opened)
        {
            // The status above came from an entity the shared context may have loaded earlier: an e-invoice generated since is
            // seen in SQL and on Nexo's own copy.
            var now = KsefNow(sfera, facts, opened.Data);
            if ((paymentDate == null ? Rules.KsefRefusal(now) : ImmediateRules.KsefRefusal(now)) is { } ksef)
            {
                return Refused($"{name} was not changed", new List<string> { ksef });
            }

            Rules.FinanceDocument? created = null;
            var planned = paymentDate is DateTime date
                ? ReplaceWithImmediate(opened, current, form, date, register, facts, name, errors, out created)
                : Replace(opened, current, form, dueDate, request.DueDays, facts.AmountToPay, name, errors);
            if (errors.Count > 0)
            {
                return Refused($"{name} was not changed", errors);
            }

            var canSave = SdkMember.Read<bool?>(() => opened.BusinessObject.MoznaZapisac, null);
            if (canSave == false)
            {
                var pending = SdkErrors.Of(opened.BusinessObject);
                if (pending.Count == 0) pending.Add($"{name}: Nexo says it cannot be saved without naming a reason.");
                return Refused($"Nexo reports errors on {name}; nothing was saved", pending);
            }

            var removed = Removed(current.Finance);
            if (request.DryRun)
            {
                // Nexo removes the finance document and rebuilds the settlement only in Zapisz(), so the settlement is today's.
                var dryRun = Result(facts, true, true, paymentsBefore, new List<DocumentPaymentDto> { planned! },
                    ReadSettlement(sfera, id), removed, created);
                if (paymentDate != null) dryRun.RemainingAmount = 0m;
                return new Outcome
                {
                    Status = Status.Ok,
                    Message = $"Dry run: {name} passes every check; nothing was saved",
                    Result = dryRun,
                };
            }

            bool saved;
            try
            {
                saved = opened.BusinessObject.Zapisz();
            }
            catch (Exception ex)
            {
                // Not retried: a fiscal write. The client reads the document before trying again.
                var failed = new Outcome
                {
                    Status = Status.SaveFailed,
                    Message = $"Saving {name} failed; read GET /api/documents/{id} before trying again",
                };
                failed.Errors.Add("Zapisz() threw: " +
                    ServerError.Logged(logger, ex, $"[PaymentTerms] Zapisz() threw for document {id}"));
                return failed;
            }

            if (!saved)
            {
                var reasons = SdkErrors.Of(opened.BusinessObject);
                if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
                return Refused($"Nexo refused to save {name}; nothing was saved", reasons);
            }
        }

        logger.LogInformation(
            "[PaymentTerms] Document {Id} ({Number}): payment {Payment} ({Kind}) replaced by {New} in form {Form}; removed {Finance}",
            id, facts.Number, current.Id, Rules.KindName(current.Kind),
            paymentDate == null ? "a deferred payment" : "an immediate payment", form.Id,
            current.Finance == null ? "nothing" : Rules.Describe(current.Finance));
        return paymentDate is DateTime savedOn
            ? SavedImmediate(sfera, facts, paymentsBefore, form.Id, savedOn, name, logger)
            : Saved(sfera, facts, paymentsBefore, current, form.Id, dueDate, request.DueDays, name, logger);
    }

    /// <summary>
    /// Removes the deferred payment <paramref name="current"/> and adds an immediate one of the whole amount on
    /// <paramref name="date"/>; has Nexo make its finance document in memory and checks it. Returns the payment and
    /// <paramref name="created"/>, or null with the reasons in <paramref name="errors"/>.
    /// </summary>
    private static DocumentPaymentDto? ReplaceWithImmediate(
        Opened opened,
        Rules.Payment current,
        FormaPlatnosci form,
        DateTime date,
        StanowiskoKasowe? register,
        Rules.DocumentFacts facts,
        string name,
        List<string> errors,
        out Rules.FinanceDocument? created)
    {
        created = null;
        var data = opened.Data;
        var totals = Totals(data);
        if (data.StanowiskoKasowe == null) data.StanowiskoKasowe = register;

        var payments = data.PlatnosciDokumentow.ToList();
        var payment = payments.Count == 1 ? payments[0] : null;
        if (payment == null || payment.Id != current.Id || payment.RodzajPlatnosci != current.Kind || payment.KwotaDokumentu != current.Amount)
        {
            errors.Add($"{name}: płatności dokumentu zmieniły się w trakcie sprawdzania; odczytaj go jeszcze raz.");
            return null;
        }

        opened.Payments.Usun(payment);
        if (!opened.Payments.CzyMoznaDodacPlatnosc(form))
        {
            errors.Add($"paymentMethod: nexo nie pozwala na formę płatności {form.Nazwa} ({form.Id}) na {name} " +
                       $"(stanowisko kasowe {SdkMember.Read(() => data.StanowiskoKasowe?.Symbol, null) ?? "brak"}).");
            return null;
        }

        var added = opened.Payments.DodajPlatnoscNatychmiastowa(form, facts.AmountToPay);
        if (added == null)
        {
            errors.Add($"{name}: nexo nie dodało płatności {form.Nazwa} ({form.Id}).");
            return null;
        }

        added.Data = date;
        opened.Payments.AktualizujDokumentyFinansowe();

        var pending = SdkErrors.Of(opened.BusinessObject);
        if (pending.Count > 0)
        {
            errors.AddRange(pending);
            return null;
        }

        var now = data.PlatnosciDokumentow.Concat(new[] { added }).Distinct().ToList();
        if (now.Count != 1) errors.Add($"{name}: po zmianie nexo ma {now.Count} płatności, a nie jedną.");
        if (added.RodzajPlatnosci != Rules.Immediate || added.KwotaDokumentu != facts.AmountToPay || added.FormaPlatnosci?.Id != form.Id)
        {
            errors.Add($"{name}: nexo zrobiło inną płatność, niż żądano ({Rules.KindName(added.RodzajPlatnosci)}, " +
                       $"{added.FormaPlatnosci?.Nazwa}, {Money(added.KwotaDokumentu)}).");
        }

        // Nexo sets the effective date with the document's date only; with the payment's own date it stays at today.
        if (added.PrzeplywFinansowy is OperacjaBankowa bank && bank.DataEfektywna?.Date != date) bank.DataEfektywna = date;

        created = Created(added);
        if (created == null || created.Date?.Date != date || Math.Abs(created.Amount) != facts.AmountToPay)
        {
            errors.Add($"{name}: dokument finansowy nexo ma inną datę albo kwotę, niż żądano " +
                       $"({created?.Date?.ToString("yyyy-MM-dd") ?? "brak"}, {Money(created?.Amount ?? 0m)}).");
        }

        if (Totals(data) != totals) errors.Add($"{name}: zmiana płatności zmieniła wartości dokumentu; nic nie zapisano.");
        return errors.Count > 0 ? null : Map(added, form.Nazwa, form.Id);
    }

    /// <summary>Net, VAT, gross and the amount to pay, which a change of payment must keep.</summary>
    private static (decimal Net, decimal Vat, decimal Gross, decimal ToPay) Totals(Dokument data) =>
        (data.Wartosc.NettoPoRabacie, data.Wartosc.VatPoRabacie, data.Wartosc.BruttoPoRabacie, data.KwotaDoZaplaty);

    /// <summary>The finance document of an unsaved immediate payment, as Nexo holds it in memory (no id yet).</summary>
    private static Rules.FinanceDocument? Created(PlatnoscDokumentu payment)
    {
        switch (payment.PrzeplywFinansowy)
        {
            case OperacjaKasowa cash:
                return new Rules.FinanceDocument(
                    cash.Wplyw ? Rules.FinanceKind.CashReceipt : Rules.FinanceKind.CashDisbursement, 0,
                    SdkMember.Text(() => cash.Numer), cash.Kwota, cash.Data, SdkMember.Text(() => cash.Stanowisko.Symbol), null,
                    null, null, false, false);
            case OperacjaBankowa bank:
                return new Rules.FinanceDocument(
                    bank.Wplyw ? Rules.FinanceKind.BankReceipt : Rules.FinanceKind.BankDisbursement, 0,
                    null, bank.Kwota, bank.Data, null, SdkMember.Text(() => bank.Rachunek.Nazwa), null, null, false, false);
        }

        var record = payment.Rozrachunek;
        return record == null
            ? null
            : new Rules.FinanceDocument(Rules.FinanceKind.SettlementOnly, 0, null, record.Kwota, record.DataPowstania, null, null,
                null, null, false, false);
    }

    /// <summary>
    /// What <see cref="ImmediateRules.Check"/> needs beyond the facts, read in SQL, and the cash register the document's
    /// immediate payment uses.
    /// </summary>
    private static (ImmediateRules.State State, StanowiskoKasowe? Register) ReadImmediateState(Uchwyt sfera, Rules.DocumentFacts facts)
    {
        var id = facts.Id;
        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                Issued = (DateTime?)d.DataWydaniaWystawienia,
                Entered = (DateTime?)d.DataWprowadzenia,
                RegisterId = d.StanowiskoKasowe == null ? (int?)null : d.StanowiskoKasowe.Id,
                BranchId = d.MiejsceWprowadzenia == null ? (int?)null : d.MiejsceWprowadzenia.Id,
            })
            .First();

        // Null for a symbol the rules refuse anyway (a correction, a receipt).
        var accounting = facts.Symbol switch
        {
            "FS" => sfera.DokumentySprzedazy().Dane.Wszystkie().Where(d => d.Id == id)
                .Select(d => new AccountingRow
                {
                    Corrections = d.KorektyDokumentuSprzedazy.Count() + d.KorektyZbiorcze.Count(),
                    Booking = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                    Sent = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
                })
                .FirstOrDefault(),
            "FZ" => sfera.DokumentyZakupu().Dane.Wszystkie().Where(d => d.Id == id)
                .Select(d => new AccountingRow
                {
                    Corrections = d.KorektyDokumentuZakupu.Count() + d.KorektyZbiorcze.Count(),
                    Booking = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                    Sent = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
                })
                .FirstOrDefault(),
            _ => null,
        };

        var registers = sfera.StanowiskaKasowe().Dane.Wszystkie();
        var register = row.RegisterId is int registerId
            ? registers.FirstOrDefault(r => r.Id == registerId)
            : row.BranchId is int branchId
                ? registers.FirstOrDefault(r => r.JednostkiOrganizacyjneDlaKtorychGlowne.Any(u => u.Id == branchId))
                : null;

        DateTime? lastReport = null;
        DateTime? sessionOpened = null;
        if (register != null)
        {
            var usedId = register.Id;
            var kasaId = registers.Where(r => r.Id == usedId).Select(r => (int?)r.Kasa.Id).FirstOrDefault();
            lastReport = sfera.RaportyKasowe().Dane.Wszystkie()
                .Where(r => r.Kasa.Id == kasaId)
                .Max(r => (DateTime?)r.Okres.DataKoncowa);
            sessionOpened = sfera.SesjeKasowe().Dane.Wszystkie()
                .Where(s => s.StanowiskoBiezacejSesji.Id == usedId)
                .Max(s => s.DataOtwarcia);
        }

        var entity = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        var periodLock = PeriodLock.Read(sfera, entity);
        var lockDate = periodLock.Field == DocumentDatesRules.IssueField ? row.Issued
            : periodLock.Field == DocumentDatesRules.EntryField ? row.Entered
            : null;
        return (new ImmediateRules.State(
            SdkMember.Text(() => register!.Symbol), lastReport, sessionOpened, accounting?.Booking, accounting?.Sent,
            accounting?.Corrections ?? 0,
            periodLock.Subiekt, periodLock.Accounting, periodLock.Unreadable, lockDate, row.Issued), register);
    }

    /// <summary>
    /// The outcome after an immediate payment was saved: the facts read back in SQL and compared with the request; what
    /// differs is <see cref="Status.NotKept"/> (the save stands).
    /// </summary>
    private static Outcome SavedImmediate(
        Uchwyt sfera,
        Rules.DocumentFacts before,
        List<DocumentPaymentDto> paymentsBefore,
        int formId,
        DateTime date,
        string name,
        ILogger logger)
    {
        DocumentPaymentTermsDto result;
        try
        {
            var (facts, payments) = ReadFacts(sfera, before.Id)
                ?? throw new InvalidOperationException($"Document {before.Id} is gone after the save");
            var created = facts.Payments.Count == 1 ? facts.Payments[0].Finance : null;
            result = Result(facts, false, true, paymentsBefore, payments, ReadSettlement(sfera, before.Id), created: created);
            result.NotKept.AddRange(ImmediateRules.SavedDifferences(before, facts, formId, date, result.RemainingAmount));
        }
        catch (Exception ex)
        {
            // Saved, but not shown to be as requested. A retry is safe: the same payment answers changed: false.
            result = Result(before, false, true, paymentsBefore, new List<DocumentPaymentDto>(), null);
            result.NotKept.Add($"Zapisano, ale odczyt po zapisie się nie udał ({ReadBackError(logger, ex, before.Id)}); " +
                               $"sprawdź GET /api/documents/{before.Id}.");
        }

        return AfterSave(result, $"{name}: płatność zmieniona na natychmiastową",
            $"{name}: płatność zapisano, ale nie potwierdzono, że jest taka, jak żądano; sprawdź dokument w nexo", logger);
    }

    /// <summary>
    /// The outcome of a request whose payment the document already has; nothing is changed. It may repeat a save that was
    /// answered <see cref="Status.NotKept"/>: an immediate payment that leaves something to settle is that again, and a
    /// deferred one comes with a warning, because a KP/KW Nexo kept is no longer tied to the document and is not seen here.
    /// </summary>
    public static Outcome Replayed(DocumentPaymentTermsDto result, string name, bool immediate, ILogger logger)
    {
        if (!immediate)
        {
            result.Warnings.Add(Rules.ReplayWarning(name));
            return new Outcome
            {
                Status = Status.Ok,
                Message = $"{name} already has this deferred payment; nothing was changed",
                Result = result,
            };
        }

        if (ImmediateRules.RemainingDifference(result.RemainingAmount) is not { } difference)
        {
            return new Outcome
            {
                Status = Status.Ok,
                Message = $"{name}: dokument ma już tę płatność natychmiastową; nic nie zmieniono",
                Result = result,
            };
        }

        if (result.DryRun)
        {
            // A check that found nothing to save is not a failure of the bridge.
            result.Warnings.Add(difference);
            return new Outcome
            {
                Status = Status.Ok,
                Message = $"{name}: dokument ma już tę płatność natychmiastową, ale nie jest nią rozliczony; sprawdź dokument w nexo",
                Result = result,
            };
        }

        result.NotKept.Add(difference);
        logger.LogError("[PaymentTerms] Document {Id} already has the requested payment, but is not settled by it: {NotKept}",
            result.DocumentId, difference);
        var notKept = new Outcome
        {
            Status = Status.NotKept,
            Message = $"{name}: dokument ma już tę płatność natychmiastową, ale nie jest nią rozliczony; nic nie zmieniono, sprawdź dokument w nexo",
            Result = result,
        };
        notKept.Errors.Add(difference);
        return notKept;
    }

    private static string ReadBackError(ILogger logger, Exception ex, int id) =>
        ServerError.Logged(logger, ex, $"[PaymentTerms] Reading back document {id} after the save");

    /// <summary>
    /// The outcome of a saved change: <see cref="Status.Ok"/> only when <paramref name="result"/> holds nothing Nexo did not
    /// keep; otherwise <see cref="Status.NotKept"/> with the differences as errors.
    /// </summary>
    public static Outcome AfterSave(DocumentPaymentTermsDto result, string kept, string notKept, ILogger logger)
    {
        foreach (var warning in result.Warnings)
        {
            logger.LogWarning("[PaymentTerms] Document {Id}: {Warning}", result.DocumentId, warning);
        }

        if (result.NotKept.Count == 0)
        {
            return new Outcome { Status = Status.Ok, Message = kept, Result = result };
        }

        logger.LogError("[PaymentTerms] Document {Id} was saved, but not as requested: {NotKept}",
            result.DocumentId, string.Join(" | ", result.NotKept));
        var outcome = new Outcome { Status = Status.NotKept, Message = notKept, Result = result };
        outcome.Errors.AddRange(result.NotKept);
        return outcome;
    }

    /// <summary>
    /// Removes <paramref name="current"/> and adds the deferred payment in the business object, then reads it back. Returns
    /// the new payment as Nexo holds it in memory, or null with the reasons in <paramref name="errors"/>.
    /// </summary>
    private static DocumentPaymentDto? Replace(
        Opened opened,
        Rules.Payment current,
        FormaPlatnosci form,
        DateTime? dueDate,
        int? dueDays,
        decimal amountToPay,
        string name,
        List<string> errors)
    {
        var data = opened.Data;

        // The business object's own copy: the document changed since it was read in SQL, or the copy differs, refuses.
        var payments = data.PlatnosciDokumentow.ToList();
        var payment = payments.Count == 1 ? payments[0] : null;
        if (payment == null || payment.Id != current.Id || payment.RodzajPlatnosci != current.Kind || payment.KwotaDokumentu != current.Amount)
        {
            errors.Add($"{name}: its payments changed while it was being checked; read it again.");
            return null;
        }

        opened.Payments.Usun(payment);
        if (!opened.Payments.CzyMoznaDodacPlatnosc(form))
        {
            errors.Add($"paymentMethod: Nexo does not allow payment form {form.Nazwa} ({form.Id}) on {name}.");
            return null;
        }

        var added = opened.Payments.DodajPlatnoscOdroczona(form).ToList();
        if (added.Count != 1)
        {
            errors.Add($"{name}: Nexo made {added.Count} payments of payment form {form.Nazwa} ({form.Id}), not one.");
            return null;
        }

        var deferred = added[0];
        if (dueDate is DateTime date) deferred.Termin = date;
        if (dueDays is int days) deferred.TerminDni = days;

        // Read back after the add: the collection may not list the new payment before the save (as ShopSaleCreator).
        var now = data.PlatnosciDokumentow.Concat(added).Distinct().ToList();
        if (now.Count != 1)
        {
            errors.Add($"{name}: Nexo holds {now.Count} payments after the change, not one.");
            return null;
        }

        var formId = SdkMember.Read(() => deferred.FormaPlatnosci == null ? (int?)null : deferred.FormaPlatnosci.Id, null);
        if (deferred.RodzajPlatnosci != Rules.Deferred) errors.Add($"{name}: Nexo did not make the new payment deferred.");
        if (formId != form.Id) errors.Add($"{name}: Nexo put payment form {formId?.ToString() ?? "none"} on the new payment, not {form.Id}.");
        if (deferred.KwotaDokumentu != amountToPay)
        {
            errors.Add($"{name}: Nexo made the new payment {Money(deferred.KwotaDokumentu)}, the amount to pay is {Money(amountToPay)}.");
        }

        if (dueDate is DateTime expected && deferred.Termin?.Date != expected)
        {
            errors.Add($"dueDate: Nexo kept {deferred.Termin?.ToString("yyyy-MM-dd") ?? "no due date"}, the request {expected:yyyy-MM-dd}.");
        }

        if (dueDays is int expectedDays && deferred.TerminDni != expectedDays)
        {
            errors.Add($"dueDays: Nexo kept {deferred.TerminDni?.ToString() ?? "no term"}, the request {expectedDays}.");
        }

        return errors.Count > 0 ? null : Map(deferred, form.Nazwa, form.Id);
    }

    /// <summary>
    /// The outcome after a save: the payments and settlement read back in SQL and whether the finance document is gone;
    /// what differs from the request is <see cref="Status.NotKept"/> (the save stands).
    /// </summary>
    private static Outcome Saved(
        Uchwyt sfera,
        Rules.DocumentFacts facts,
        List<DocumentPaymentDto> paymentsBefore,
        Rules.Payment current,
        int formId,
        DateTime? dueDate,
        int? dueDays,
        string name,
        ILogger logger)
    {
        DocumentPaymentTermsDto result;
        var removed = Removed(current.Finance);
        try
        {
            var payments = ReadPaymentRows(sfera, facts.Id).Select(Map).OrderBy(p => p.DueDate ?? DateTime.MinValue).ToList();
            var settlement = ReadSettlement(sfera, facts.Id);
            if (removed != null && current.Finance!.Kind != Rules.FinanceKind.SettlementOnly)
            {
                removed.StillExists = FinanceExists(sfera, current.Finance);
            }

            result = Result(facts, false, true, paymentsBefore, payments, settlement, removed);
            result.NotKept.AddRange(Rules.SavedDifferences(
                payments, formId, facts.AmountToPay, dueDate, dueDays, removed?.StillExists == true ? current.Finance : null));
        }
        catch (Exception ex)
        {
            // Saved, but not shown to be as requested. A retry is safe: the same payment answers changed: false.
            result = Result(facts, false, true, paymentsBefore, new List<DocumentPaymentDto>(), null, removed);
            result.NotKept.Add($"Saved, but reading it back failed ({ReadBackError(logger, ex, facts.Id)}); see GET /api/documents/{facts.Id}.");
        }

        return AfterSave(result, $"{name}: payment changed to deferred",
            $"{name} was saved, but its payment is not shown to be as requested; check it in Nexo", logger);
    }

    /// <summary>
    /// The payment form by id, or the single one with the name (an active one when several share it).
    /// </summary>
    private static FormaPlatnosci? ResolveForm(Uchwyt sfera, DocumentPaymentTermsRequest request, List<string> errors)
    {
        var forms = sfera.FormyPlatnosci().Dane.Wszystkie();
        if (request.PaymentMethodId is int formId)
        {
            var byId = forms.FirstOrDefault(f => f.Id == formId);
            if (byId == null) errors.Add($"paymentMethodId: payment form {formId} not found.");
            return byId;
        }

        var key = request.PaymentMethod!.Trim();
        var matches = forms.Where(f => f.Nazwa == key).OrderBy(f => f.Id).Take(10).ToList();
        if (matches.Count > 1)
        {
            var active = matches.Where(f => f.Aktywna).ToList();
            if (active.Count == 1) return active[0];
        }

        if (matches.Count == 1) return matches[0];

        errors.Add(matches.Count == 0
            ? $"paymentMethod: no payment form named '{key}'."
            : $"paymentMethod: '{key}' names payment forms {string.Join(", ", matches.Select(f => f.Id))}; send paymentMethodId.");
        return null;
    }

    private static Rules.FormFacts FormFacts(FormaPlatnosci form) => new(
        form.Id,
        SdkMember.Text(() => form.Nazwa),
        form.Aktywna,
        SdkMember.Read<bool?>(() => form.TypPlatnosci.Odroczony, null),
        SdkMember.Read<bool?>(() => form.TypPlatnosci.Sprzedazy, null),
        SdkMember.Read<bool?>(() => form.TypPlatnosci.Zakupu, null),
        SdkMember.Read(() => form.Waluta?.Symbol, null),
        SdkMember.Read<bool?>(() => form.TypPlatnosci.Kasowy, null));

    /// <summary>
    /// The document's facts and its payments as <c>GET /api/documents/{id}</c> shows them, read in SQL: entities the shared
    /// context loaded earlier keep the values they had then. Null when there is no such document.
    /// </summary>
    /// <summary>
    /// 404 for a document Nexo does not hold or one outside the API key's branches: one status and one message for both
    /// (<see cref="RequestBranch.NotAccessible"/>).
    /// </summary>
    private static Outcome NotAccessible(int id) =>
        new() { Status = Status.NotFound, Message = RequestBranch.NotAccessible("documentId", id) };

    private static (Rules.DocumentFacts Facts, List<DocumentPaymentDto> Payments)? ReadFacts(Uchwyt sfera, int id)
    {
        var documents = sfera.Dokumenty().Dane.Wszystkie().Where(d => d.Id == id);
        var row = documents
            .Select(d => new DocumentRow
            {
                Id = d.Id,
                Symbol = d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                FromFiscalDevice = d.PochodziZUrzadzeniaFiskalnego,
                Currency = d.Waluta == null ? null : d.Waluta.Symbol,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                KsefNumber = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                AmountToPay = d.KwotaDoZaplaty,
                SettlementId = d.Rozrachunek == null ? (int?)null : d.Rozrachunek.Id,
                Installments = d.Rozrachunek == null ? 0 : d.Rozrachunek.Pozycje.Count(),
                ElectronicDocuments = d.DokumentyElektroniczne.Count(),
            })
            .FirstOrDefault();
        if (row == null) return null;

        var paymentRows = ReadPaymentRows(sfera, id);
        var payments = paymentRows.Select(p => new Rules.Payment(
                p.Id, p.Kind, p.MethodId, p.MethodName, p.Amount, p.DueDate, p.DueDays, Finance(sfera, p)))
            .ToList();

        var links = ReadLinks(documents.SelectMany(d => d.Rozrachunek.Pozycje))
            .Concat(ReadLinks(documents.SelectMany(d => d.PlatnosciDokumentow).SelectMany(p => p.PrzeplywFinansowy.Rozrachunek.Pozycje)))
            .Concat(ReadLinks(documents.SelectMany(d => d.PlatnosciDokumentow).SelectMany(p => p.Rozrachunek.Pozycje)))
            .GroupBy(l => l.EntryId)
            .Select(g => g.First())
            .ToList();

        var facts = new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, row.Canceled, row.FromFiscalDevice, row.Currency, OrganizationUnits.Symbol(row.Branch),
            string.IsNullOrWhiteSpace(row.KsefNumber) ? null : row.KsefNumber, KsefStatus(sfera, id), row.AmountToPay,
            row.SettlementId, row.Installments, payments, links, row.ElectronicDocuments);
        return (facts, paymentRows.Select(Map).OrderBy(p => p.DueDate ?? DateTime.MinValue).ToList());
    }

    /// <summary>The document's payments (<c>PlatnoscDokumentu</c>) with the ids of what an immediate payment created.</summary>
    private static List<PaymentRow> ReadPaymentRows(Uchwyt sfera, int id) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .SelectMany(d => d.PlatnosciDokumentow)
            .Select(p => new PaymentRow
            {
                Id = p.Id,
                Kind = p.RodzajPlatnosci,
                MethodId = p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id,
                MethodName = p.FormaPlatnosci == null ? null : p.FormaPlatnosci.Nazwa,
                Amount = p.KwotaDokumentu,
                AmountInPaymentCurrency = p.KwotaPlatnosci,
                Percent = p.Procent,
                DueDate = p.Termin,
                DueDays = p.TerminDni,
                Date = p.Data,
                SettlementKind = p.RodzajZaplaty,
                FlowId = p.PrzeplywFinansowy == null ? (int?)null : p.PrzeplywFinansowy.Id,
                FlowAmount = p.PrzeplywFinansowy == null ? (decimal?)null : p.PrzeplywFinansowy.Kwota,
                FlowDate = p.PrzeplywFinansowy == null ? (DateTime?)null : p.PrzeplywFinansowy.Data,
                FlowIncome = p.PrzeplywFinansowy == null ? (bool?)null : p.PrzeplywFinansowy.Wplyw,
                FlowSourcePaymentId = p.PrzeplywFinansowy == null || p.PrzeplywFinansowy.PlatnoscDokumentu == null
                    ? (int?)null
                    : p.PrzeplywFinansowy.PlatnoscDokumentu.Id,
                FlowSettlementId = p.PrzeplywFinansowy == null || p.PrzeplywFinansowy.Rozrachunek == null
                    ? (int?)null
                    : p.PrzeplywFinansowy.Rozrachunek.Id,
                // Nexo's own refusal (PlatnoscNatychmiastowaBase.CzyEdycjaDozwolona): another payment draws a prepayment from it.
                FlowUsedAsPrepayment = p.PrzeplywFinansowy != null && p.PrzeplywFinansowy.Rozrachunek != null
                    && p.PrzeplywFinansowy.Rozrachunek.Pozycje.Any(h => h.PlatnosciDokumentu.Any(x => x.Id != p.Id)),
                SettlementRecordId = p.Rozrachunek == null ? (int?)null : p.Rozrachunek.Id,
                SettlementRecordAmount = p.Rozrachunek == null ? (decimal?)null : p.Rozrachunek.Kwota,
                SettlementRecordDate = p.Rozrachunek == null ? (DateTime?)null : p.Rozrachunek.DataPowstania,
                SettlementRecordUsedAsPrepayment = p.Rozrachunek != null
                    && p.Rozrachunek.Pozycje.Any(h => h.PlatnosciDokumentu.Any(x => x.Id != p.Id)),
            })
            .ToList();

    /// <summary>
    /// The finance document of a payment: its cash or bank operation (one SQL query each, by id), else its settlement
    /// record, else null.
    /// </summary>
    private static Rules.FinanceDocument? Finance(Uchwyt sfera, PaymentRow p)
    {
        if (p.FlowId is int flowId)
        {
            var cash = sfera.OperacjeKasowe().Dane.Wszystkie()
                .Where(o => o.Id == flowId)
                .Select(o => new { o.Numer, Register = o.Stanowisko == null ? null : o.Stanowisko.Symbol })
                .FirstOrDefault();
            var bank = cash != null
                ? null
                : sfera.OperacjeBankowe().Dane.Wszystkie()
                    .Where(o => o.Id == flowId)
                    .Select(o => new { Account = o.Rachunek == null ? null : o.Rachunek.Nazwa, OnStatement = o.PozycjaWyciagu != null })
                    .FirstOrDefault();
            var income = p.FlowIncome == true;
            var kind = cash != null
                ? income ? Rules.FinanceKind.CashReceipt : Rules.FinanceKind.CashDisbursement
                : bank != null
                    ? income ? Rules.FinanceKind.BankReceipt : Rules.FinanceKind.BankDisbursement
                    : Rules.FinanceKind.Other;
            return new Rules.FinanceDocument(
                kind, flowId, cash?.Numer, p.FlowAmount ?? 0m, p.FlowDate, cash?.Register, bank?.Account,
                p.FlowSourcePaymentId, p.FlowSettlementId, bank?.OnStatement == true, p.FlowUsedAsPrepayment);
        }

        if (p.SettlementRecordId is int settlementId)
        {
            return new Rules.FinanceDocument(
                Rules.FinanceKind.SettlementOnly, settlementId, null, p.SettlementRecordAmount ?? 0m, p.SettlementRecordDate, null, null,
                null, settlementId, false, p.SettlementRecordUsedAsPrepayment);
        }

        return null;
    }

    /// <summary>
    /// Every settlement entry (<c>PozycjaRozliczenia</c>) of <paramref name="instalments"/>, with the settlements on the
    /// other side of its <c>Rozliczenie</c>.
    /// </summary>
    private static List<Rules.Link> ReadLinks(IQueryable<PozycjaHarmonogramuRozrachunku> instalments) =>
        instalments
            .SelectMany(h => h.Rozliczenia)
            .SelectMany(own => own.Rozliczenie.Pozycje, (own, other) => new LinkRow
            {
                SettlementId = own.PozycjaHarmonogramuRozrachunku.Rozrachunek.Id,
                OwnEntryId = own.Id,
                RozliczenieId = own.Rozliczenie.Id,
                Kind = own.Rozliczenie.RodzajRozliczenia,
                Amount = own.Kwota,
                OtherEntryId = other.Id,
                OtherSettlementId = other.PozycjaHarmonogramuRozrachunku.Rozrachunek.Id,
            })
            .ToList()
            .GroupBy(r => r.OwnEntryId)
            .Select(g => new Rules.Link(
                g.First().SettlementId,
                g.Key,
                g.First().RozliczenieId,
                g.First().Kind,
                g.First().Amount,
                g.Where(r => r.OtherEntryId != r.OwnEntryId).Select(r => r.OtherSettlementId).Distinct().OrderBy(x => x).ToList()))
            .ToList();

    /// <summary>The document's settlement as <c>GET /api/documents/{id}</c> shows it, read in SQL; null when it has none.</summary>
    private static DocumentSettlementDto? ReadSettlement(Uchwyt sfera, int id)
    {
        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id && d.Rozrachunek != null)
            .Select(d => new SettlementRow
            {
                Id = d.Rozrachunek.Id,
                Type = d.Rozrachunek.Typ,
                Amount = d.Rozrachunek.Kwota,
                Remaining = d.Rozrachunek.KwotaPozostala,
                Unsettled = d.Rozrachunek.KwotaNierozliczona,
                Currency = d.Rozrachunek.Waluta == null ? null : d.Rozrachunek.Waluta.Symbol,
                DueDate = d.Rozrachunek.TerminPlatnosci,
                LastSettlementDate = d.Rozrachunek.DataOstatniegoRozliczenia,
            })
            .FirstOrDefault();
        if (row == null) return null;

        var daysOverdue = row.DueDate.HasValue && row.DueDate.Value.Date < DateTime.Today && row.Remaining > 0
            ? (int)(DateTime.Today - row.DueDate.Value.Date).TotalDays
            : 0;
        return new DocumentSettlementDto
        {
            Id = row.Id,
            Type = row.Type == 1 ? "Receivable" : row.Type == 2 ? "Payable" : null,
            Amount = row.Amount,
            RemainingAmount = row.Remaining,
            UnsettledAmount = row.Unsettled,
            SettledAmount = row.Amount - row.Remaining,
            Currency = row.Currency,
            DueDate = row.DueDate,
            LastSettlementDate = row.LastSettlementDate,
            IsSettled = row.Remaining <= 0,
            IsOverdue = daysOverdue > 0,
            DaysOverdue = daysOverdue,
        };
    }

    /// <summary>Whether Nexo still holds the cash or bank operation after the save (one SQL query).</summary>
    private static bool? FinanceExists(Uchwyt sfera, Rules.FinanceDocument finance) => finance.Kind switch
    {
        Rules.FinanceKind.CashReceipt or Rules.FinanceKind.CashDisbursement =>
            sfera.OperacjeKasowe().Dane.Wszystkie().Any(o => o.Id == finance.Id),
        Rules.FinanceKind.BankReceipt or Rules.FinanceKind.BankDisbursement =>
            sfera.OperacjeBankowe().Dane.Wszystkie().Any(o => o.Id == finance.Id),
        _ => null,
    };

    /// <summary>
    /// The KSeF status name of the entity the shared context holds, or null when Nexo does not give one. It may be older than
    /// the database; <see cref="KsefNow"/> asks again.
    /// </summary>
    private static string? KsefStatus(Uchwyt sfera, int id)
    {
        var entity = SdkMember.Read(() => sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id), null);
        return entity == null ? null : KsefStatus(entity);
    }

    /// <summary><c>KSeFExtensions.StatusKSeF</c>; null when it is not a KSeF document type or not readable.</summary>
    private static string? KsefStatus(Dokument document) =>
        SdkMember.Read<string?>(() => KSeFExtensions.StatusKSeF(document).ToString(), null);

    /// <summary>
    /// <paramref name="facts"/> with the KSeF state as it is once Nexo opened the document: the number and the count of
    /// e-invoices read in SQL, the status on Nexo's copy (as <see cref="DocumentRemovalWriter"/> does).
    /// </summary>
    private static Rules.DocumentFacts KsefNow(Uchwyt sfera, Rules.DocumentFacts facts, Dokument copy)
    {
        var id = facts.Id;
        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new
            {
                Number = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                ElectronicDocuments = d.DokumentyElektroniczne.Count(),
            })
            .First();
        return facts with
        {
            KsefNumber = string.IsNullOrWhiteSpace(row.Number) ? null : row.Number,
            KsefStatus = KsefStatus(copy),
            ElectronicDocuments = row.ElectronicDocuments,
        };
    }

    /// <summary>The business object of the document by its symbol, typed, with its payments; null when absent.</summary>
    private static Opened? Open(Uchwyt sfera, string symbol, int id)
    {
        switch (symbol)
        {
            case "FS":
            {
                var all = sfera.DokumentySprzedazy();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document.Platnosci, document.Dane);
            }
            case "KFS":
            {
                var all = sfera.KorektyDokumentowSprzedazy();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document.Platnosci, document.Dane);
            }
            case "FZ":
            {
                var all = sfera.DokumentyZakupu();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document.Platnosci, document.Dane);
            }
            case "KFZ":
            {
                var all = sfera.KorektyDokumentowZakupu();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document.Platnosci, document.Dane);
            }
            default:
                throw new InvalidOperationException($"symbol {symbol} is not changed by this endpoint");
        }
    }

    private static DocumentPaymentTermsDto Result(
        Rules.DocumentFacts facts,
        bool dryRun,
        bool changed,
        List<DocumentPaymentDto> before,
        List<DocumentPaymentDto> after,
        DocumentSettlementDto? settlement,
        RemovedFinanceDocumentDto? removed = null,
        Rules.FinanceDocument? created = null) => new()
    {
        DocumentId = facts.Id,
        Symbol = facts.Symbol,
        Number = facts.Number,
        DryRun = dryRun,
        Changed = changed,
        PaymentsBefore = before,
        Payments = after,
        Settlement = settlement,
        RemovedFinanceDocument = removed,
        CreatedFinanceDocument = created == null
            ? null
            : new CreatedFinanceDocumentDto
            {
                Kind = created.Kind.ToString(),
                Id = created.Id,
                Number = created.Number,
                Amount = created.Amount,
                Date = created.Date,
                CashRegister = created.CashRegister,
                BankAccount = created.BankAccount,
            },
        RemainingAmount = settlement?.RemainingAmount,
        Warnings = ImmediateRules.Warnings(created),
    };

    private static RemovedFinanceDocumentDto? Removed(Rules.FinanceDocument? finance) => finance == null
        ? null
        : new RemovedFinanceDocumentDto
        {
            Kind = finance.Kind.ToString(),
            Id = finance.Id,
            Number = finance.Number,
            Amount = finance.Amount,
            Date = finance.Date,
            CashRegister = finance.CashRegister,
            BankAccount = finance.BankAccount,
        };

    private static DocumentPaymentDto Map(PaymentRow p) => new()
    {
        Id = p.Id,
        Kind = Rules.KindName(p.Kind),
        PaymentMethod = p.MethodName,
        PaymentMethodId = p.MethodId,
        Amount = p.Amount,
        AmountInPaymentCurrency = p.AmountInPaymentCurrency,
        Percent = p.Percent,
        DueDate = p.DueDate,
        DueDays = p.DueDays,
        Date = p.Date,
        SettlementKind = SettlementKindName(p.SettlementKind),
    };

    /// <summary>An unsaved payment as Nexo holds it in memory (no id yet).</summary>
    private static DocumentPaymentDto Map(PlatnoscDokumentu p, string? formName, int formId) => new()
    {
        Kind = Rules.KindName(p.RodzajPlatnosci),
        PaymentMethod = formName,
        PaymentMethodId = formId,
        Amount = p.KwotaDokumentu,
        AmountInPaymentCurrency = p.KwotaPlatnosci,
        Percent = p.Procent,
        DueDate = p.Termin,
        DueDays = p.TerminDni,
        Date = p.Data,
        SettlementKind = SettlementKindName(p.RodzajZaplaty),
    };

    private static string? SettlementKindName(byte? kind) => kind switch { 0 => "Cash", 1 => "Transfer", _ => null };

    private static Outcome Refused(string message, List<string> errors)
    {
        var refused = new Outcome { Status = Status.Refused, Message = message };
        refused.Errors.AddRange(errors);
        return refused;
    }

    private static string Money(decimal amount) => amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A document's business object, its payments and its data; disposing it unsaved discards every change.</summary>
    private sealed class Opened(IObiektBiznesowy businessObject, IPlatnosciNaDokumencie payments, Dokument data) : IDisposable
    {
        public IObiektBiznesowy BusinessObject { get; } = businessObject;
        public IPlatnosciNaDokumencie Payments { get; } = payments;
        public Dokument Data { get; } = data;

        public void Dispose() => BusinessObject.Dispose();
    }

    private sealed class DocumentRow
    {
        public int Id { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public bool Canceled { get; set; }
        public bool FromFiscalDevice { get; set; }
        public string? Currency { get; set; }
        public string? Branch { get; set; }
        public string? KsefNumber { get; set; }
        public decimal AmountToPay { get; set; }
        public int? SettlementId { get; set; }
        public int Installments { get; set; }
        public int ElectronicDocuments { get; set; }
    }

    private sealed class AccountingRow
    {
        public int Corrections { get; set; }
        public byte? Booking { get; set; }
        public byte? Sent { get; set; }
    }

    private sealed class PaymentRow
    {
        public int Id { get; set; }
        public byte Kind { get; set; }
        public int? MethodId { get; set; }
        public string? MethodName { get; set; }
        public decimal Amount { get; set; }
        public decimal? AmountInPaymentCurrency { get; set; }
        public decimal? Percent { get; set; }
        public DateTime? DueDate { get; set; }
        public int? DueDays { get; set; }
        public DateTime? Date { get; set; }
        public byte? SettlementKind { get; set; }
        public int? FlowId { get; set; }
        public decimal? FlowAmount { get; set; }
        public DateTime? FlowDate { get; set; }
        public bool? FlowIncome { get; set; }
        public int? FlowSourcePaymentId { get; set; }
        public int? FlowSettlementId { get; set; }
        public bool FlowUsedAsPrepayment { get; set; }
        public int? SettlementRecordId { get; set; }
        public decimal? SettlementRecordAmount { get; set; }
        public DateTime? SettlementRecordDate { get; set; }
        public bool SettlementRecordUsedAsPrepayment { get; set; }
    }

    private sealed class LinkRow
    {
        public int SettlementId { get; set; }
        public int OwnEntryId { get; set; }
        public int RozliczenieId { get; set; }
        public int Kind { get; set; }
        public decimal Amount { get; set; }
        public int OtherEntryId { get; set; }
        public int OtherSettlementId { get; set; }
    }

    private sealed class SettlementRow
    {
        public int Id { get; set; }
        public byte Type { get; set; }
        public decimal Amount { get; set; }
        public decimal Remaining { get; set; }
        public decimal Unsettled { get; set; }
        public string? Currency { get; set; }
        public DateTime? DueDate { get; set; }
        public DateTime? LastSettlementDate { get; set; }
    }
}
