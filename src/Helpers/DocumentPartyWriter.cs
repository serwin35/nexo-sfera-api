using System.Linq.Expressions;
using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.KontrolaSkarbowa;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Moria.Wspolne;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.DocumentPartyRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Moves one party role of a saved FS, WZ, FZ or PZ to another card of the same taxpayer, typed through the document's
/// business object and Nexo's own party service (<c>PodmiotyDokumentu</c>), in one <c>Zapisz()</c>. Every check runs
/// before the save; any refusal saves nothing.
/// </summary>
/// <remarks>
/// <para>
/// Members, SDK 62.0.0.9537: <c>DokumentySprzedazy()</c>, <c>WydaniaZewnetrzne()</c>, <c>DokumentyZakupu()</c>,
/// <c>PrzyjeciaZewnetrzne()</c> → <c>Znajdz(entity)</c> → <c>IDokumentSprzedazy</c>, <c>IWydanieZewnetrzne</c>,
/// <c>IDokumentZakupu</c>, <c>IPrzyjecieZewnetrzne</c> (each its own copy until <c>Zapisz()</c>);
/// <c>PodmiotyDokumentu.SprobujUstawicNabywceWedlugId</c>, <c>SprobujUstawicOdbiorceWedlugId</c>,
/// <c>SprobujUstawicPlatnikaWedlugId</c>, <c>SprobujUstawicSprzedawceWedlugId</c>, <c>SprobujUstawicDostawceWedlugId</c>
/// → <c>LogicznyWynikOperacji</c> (<c>Wynik</c>, <c>Komunikat</c>); <c>DokumentPodmiotExtensions.PodmiotNabywca</c>,
/// <c>PodmiotOdbiorca</c>, <c>PodmiotPlatnik</c>, <c>PodmiotSprzedawca</c>, <c>PodmiotDostawca</c>,
/// <c>PodmiotFinansowy</c>; <c>KSeFExtensions.StatusKSeF</c>, <c>FormaFakturyNienatychmiastowa</c>;
/// <c>JednolitePlikiKontrolne()</c>; <c>IObiektBiznesowy.MoznaZapisac</c>, <c>Bledy</c>, <c>Zapisz()</c>.
/// </para>
/// <para>
/// Order: SQL facts and every refusal (branch, symbol and role, cancelled, KSeF and e-invoices, settlements and what they
/// are tied to, payments, booking, period lock, corrections, linked documents, target card, same NIP), then the document
/// is opened, its links are checked again and Nexo's reading of every role must match the facts. Nexo sets the role; the
/// bridge then refuses when the requested role is not the target, another role moved anywhere but from the previous card
/// to the target, the printed NIP changed, or the amounts, VAT, JPK, exchange rates, transaction, lines or payments
/// moved. After the save the roles, the printed contractor data, the totals and each settlement's contractor and
/// repayment account are read back in SQL.
/// </para>
/// <para>
/// The one exception to the same NIP (<see cref="Rules.SupplierFromOwnCompany"/>, chosen by <see cref="Rules.KindOf"/>):
/// the supplier of a PZ that names the own company (Nexo's <c>PodmiotMojaFirma</c> cards, read in SQL, or a card with
/// their NIP) moves to the real supplier, a card of another taxpayer with a valid NIP. Then the seller must follow, the
/// buyer and recipient (<c>MojaFirma</c>) must stay, and the printed data must move from the own company's NIP to the
/// target's, before the save and in the read-back. A PZ's stock (lots, receipts, every issue and reservation taken from
/// them) is read before every change, again right before the save, and after it: every record must be the same; an issue or
/// reservation another document took in between is a warning (<see cref="Rules.StockChanges"/>). The exception is one way:
/// the new supplier is not the own company, so the endpoint moves it neither back nor on to another taxpayer
/// (<see cref="Rules.OneWay"/>).
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class DocumentPartyWriter
{
    /// <summary>How the change ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>Changed and saved, checked (<c>validateOnly</c>), or already as requested.</summary>
        Ok,
        NotFound,

        /// <summary>Refused, nothing saved (400).</summary>
        Refused,

        /// <summary>The document's number or the role's card is not the expected one (409), nothing saved.</summary>
        NotAsExpected,

        /// <summary><c>Zapisz()</c> threw: the outcome is unknown to the bridge (500).</summary>
        SaveFailed,

        /// <summary>
        /// Saved, but Nexo did not keep the change as planned or reading it back failed; or, on a replay, the document
        /// already names the card but is not consistent (500).
        /// </summary>
        NotKept,
    }

    /// <summary>Result of <see cref="Change"/>.</summary>
    public sealed class Outcome
    {
        public Status Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();
        public DocumentPartyDto? Result { get; init; }
    }

    /// <summary>
    /// <c>saved</c> as the response states it: true once <c>Zapisz()</c> succeeded (also when the read-back finds the
    /// change not kept), false when nothing was saved (400, 404, 409, <c>validateOnly</c>, a replay), null (absent) when
    /// <c>Zapisz()</c> threw and the outcome is unknown.
    /// </summary>
    public static bool? SavedOf(Outcome outcome) =>
        outcome.Status == Status.SaveFailed ? null : outcome.Result?.Saved ?? false;

    /// <summary>The settlement fields read in SQL, with what else the settlement is tied to.</summary>
    private static readonly Expression<Func<Rozrachunek, SettlementRow>> SettlementProjection = r => new SettlementRow
    {
        Id = r.Id,
        Amount = r.Kwota,
        Remaining = r.KwotaPozostala,
        Entries = r.Pozycje.SelectMany(h => h.Rozliczenia).Count(),
        ContractorId = r.Podmiot == null ? (int?)null : r.Podmiot.Id,
        RepaymentAccount = r.RachunekBankowySplaty == null ? (int?)null : r.RachunekBankowySplaty.Id,
        RepaymentAccountOwner = r.RachunekBankowySplaty == null || r.RachunekBankowySplaty.Wlasciciel == null
            ? (int?)null
            : r.RachunekBankowySplaty.Wlasciciel.Id,
        RepaymentAccountCompact = r.RachunekBankowySplaty == null ? null : r.RachunekBankowySplaty.NumerBezSeparatorow,
        RepaymentAccountNumber = r.RachunekBankowySplaty == null ? null : r.RachunekBankowySplaty.Numer,
        RepaymentMethod = r.DomyslnySposobRozliczania,
        Kind = r.Podtyp == null ? (byte?)null : r.Podtyp.Typ,
        BankOrder = r.DyspozycjaBankowa != null,
        CollectionDocument = r.DokumentWindykacyjny != null,
        Assignment = r.Cesja != null || r.RozrachunekCesyjny != null || r.SplataCesyjna != null,
        AccountingNote = r.NotaKsiegowa != null,
        CompensationProposal = r.KwotaPropozycjiKompensaty != 0m,
        VatRegisterEntry = r.BazowyZapisWEwidencjiVAT != null,
        KpirEntry = r.ZapisWKPiR != null,
        EpEntry = r.ZapisWEP != null,
        ZpikEntry = r.ZapisWZPiK != null,
        OssEntry = r.ZapisWEwidencjiVATOSS != null,
        AccountingLines = r.PozycjeDokumentowKsiegowych.Count(),
    };

    /// <summary>
    /// Checks and changes the role of document <paramref name="id"/>; saves unless <c>validateOnly</c>. The request has
    /// passed <see cref="Rules.CheckRequest"/>. <paramref name="grantedBranches"/>: the API key's branches
    /// (<see cref="RequestBranch.Granted"/>); empty: no limit.
    /// </summary>
    public static Outcome Change(
        Uchwyt sfera,
        int id,
        DocumentPartyRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var role = Rules.NormalizeRole(request.Role) ?? throw new ArgumentException("role was not checked", nameof(request));
        var target = request.ContractorId ?? throw new ArgumentException("contractorId was not checked", nameof(request));

        var header = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { d.Symbol, Number = d.NumerWewnetrzny.PelnaSygnatura, Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol })
            .FirstOrDefault();

        // A document outside the key's branches is answered exactly as a missing one, before anything else is said of it.
        if (header == null || !RequestBranch.Grants(grantedBranches, OrganizationUnits.Symbol(header.Branch)))
        {
            return NotAccessible(id);
        }

        var result = new DocumentPartyDto
        {
            DocumentId = id,
            Symbol = header.Symbol,
            Number = header.Number,
            Role = role,
            ContractorId = target,
            ValidateOnly = request.ValidateOnly,
        };
        if (Rules.CheckRole(id, header.Symbol, header.Number, role) is { } roleError)
        {
            return Refused($"{Rules.Name(id, header.Symbol, header.Number)} was not changed", new List<string> { roleError }, result);
        }

        var symbol = header.Symbol!;
        var read = ReadFacts(sfera, id, symbol);
        if (read == null)
        {
            return Refused($"{Rules.Name(id, header.Symbol, header.Number)} was not changed",
                new List<string> { $"{Rules.Name(id, header.Symbol, header.Number)}: Nexo does not list it among {symbol} documents." }, result);
        }

        var facts = read.Facts;
        var name = Rules.Name(facts);
        var before = Rules.Effective(symbol, facts.Parties);
        var current = before[role];
        var cards = Contractors(sfera, before.Values.Append(target).Append(request.ExpectedContractorId));

        result.Number = facts.Number;
        result.PreviousContractorId = current;
        result.Before = Map(symbol, facts.Parties, cards);
        result.MainPartyBefore = read.MainParty;
        result.Settlements = facts.Settlements
            .Select(s => new DocumentPartySettlementDto { Id = s.Id, ContractorIdBefore = s.ContractorId, RepaymentAccountIdBefore = s.RepaymentAccount })
            .ToList();
        result.LinkedDocuments = facts.Linked
            .Select(l => Rules.Link(l, grantedBranches))
            .ToList();

        // The number first: a request sent to the wrong id answers 409, even when that document names the card already.
        var wrongNumber = Rules.CheckExpectedNumber(facts, request);
        if (wrongNumber.Count > 0)
        {
            return NotAsExpected(name, wrongNumber, result);
        }

        if (Rules.IsAlreadyApplied(current, target))
        {
            var expectedCard = request.ExpectedContractorId is int expected ? cards.GetValueOrDefault(expected) : null;
            var printedNip = Rules.PrintedNipOnReplay(symbol, role, expectedCard, cards.GetValueOrDefault(target));
            return Replayed(sfera, symbol, role, target, printedNip, request, grantedBranches, facts, read, result, name, logger, id);
        }

        var conflicts = Rules.CheckExpected(facts, request, role, current);
        if (conflicts.Count > 0)
        {
            return NotAsExpected(name, conflicts, result);
        }

        var errors = Rules.CheckDocument(facts, role, grantedBranches);
        var targetCard = cards.GetValueOrDefault(target);
        errors.AddRange(Rules.CheckTarget(targetCard, target));
        var previousCard = current is int previous ? cards.GetValueOrDefault(previous) : null;

        // The own company is Nexo's own (PodmiotMojaFirma), read only where a role may move from it: never an id or a NIP
        // written here.
        var ownCompany = Rules.FromOwnCompanyRoles.TryGetValue(symbol, out var ownCompanyRoles) && ownCompanyRoles.Contains(role)
            ? ReadOwnCompany(sfera, logger)
            : null;
        var kind = Rules.SameTaxpayer;
        if (targetCard != null)
        {
            kind = Rules.KindOf(symbol, role, previousCard, targetCard, ownCompany);
            result.ChangeKind = kind;
            if (kind == Rules.SupplierFromOwnCompany)
            {
                errors.AddRange(Rules.CheckSupplierFromOwnCompany(facts, previousCard!, targetCard, ownCompany!));
            }
            else
            {
                var sameTaxpayer = Rules.CheckSameTaxpayer(symbol, role, current, previousCard, targetCard);
                errors.AddRange(sameTaxpayer);
                if (sameTaxpayer.Count > 0 && Rules.OwnCompanyUnreadable(symbol, role, ownCompany) is { } unreadable)
                {
                    errors.Add(unreadable);
                }
            }
        }

        // A PZ's lots, their receipts and the issues taken from them: compared after the save, and shown before it.
        List<Rules.StockRecord>? stockBefore = null;
        if (Rules.ChecksStock(symbol))
        {
            stockBefore = ReadStock(sfera, id, logger);
            if (stockBefore == null)
            {
                errors.Add($"{name}: its lots, receipts and the issues taken from them could not be read, so it cannot be shown " +
                           "that the change leaves them as they are; nothing was changed.");
            }
            else
            {
                result.StockBefore = MapStock(stockBefore, grantedBranches);
            }
        }

        if (errors.Count > 0)
        {
            return Refused($"{name} was not changed", errors, result);
        }

        var change = new ChangeContext(kind, previousCard, targetCard!, ownCompany == null ? Array.Empty<string>() : Rules.OwnCompanyNips(ownCompany),
            stockBefore, grantedBranches);
        if (kind == Rules.SupplierFromOwnCompany)
        {
            result.Warnings.Add($"{name}: its supplier moves from the own company's card {Rules.Label(previousCard!)} (a placeholder) " +
                                $"to {Rules.Label(targetCard!)}, NIP {targetCard!.Nip}, another taxpayer.");
            result.Warnings.Add(Rules.OneWay(name));
        }

        result.Warnings.AddRange(Rules.Warnings(facts));

        Opened? opened;
        try
        {
            opened = Open(sfera, symbol, role, id);
        }
        catch (Exception ex)
        {
            // Znajdz locks the document; another user editing it, or Nexo's own edit rules, refuse here.
            logger.LogWarning(ex, "[DocumentParty] Nexo did not open document {Id} for editing", id);
            return Refused($"{name} was not changed", new List<string> { $"{name}: Nexo did not open it for editing: " +
                SdkRejection.Text(ex, logger, $"[DocumentParty] Opening document {id} for editing") }, result);
        }

        if (opened == null)
        {
            return NotAccessible(id);
        }

        Applied applied;
        try
        {
            applied = Apply(sfera, opened, request, symbol, role, target, current, read, cards, change, result, name, logger);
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
            "[DocumentParty] Document {Id} ({Number}): {Role} {Before} -> {Target}; followed: {Followed}",
            id, facts.Number, role, current, target, string.Join(", ", result.FollowedRoles));
        return Saved(sfera, id, symbol, role, target, current, applied, read, cards, change, result, name, logger);
    }

    /// <summary>
    /// The role already names the card (a replay after a save): nothing is changed, but the document must still be
    /// consistent, as after a save (<paramref name="printedNip"/>: <see cref="Rules.PrintedNipOnReplay"/>). The stock of a
    /// PZ before the change is not known here, so the stock now is returned with a warning that it was not compared.
    /// </summary>
    private static Outcome Replayed(
        Uchwyt sfera,
        string symbol,
        string role,
        int target,
        string? printedNip,
        DocumentPartyRequest request,
        IReadOnlyCollection<string> grantedBranches,
        Rules.DocumentFacts facts,
        FactsRead read,
        DocumentPartyDto result,
        string name,
        ILogger logger,
        int id)
    {
        result.Changed = false;
        result.After = result.Before;
        result.MainPartyAfter = result.MainPartyBefore;
        result.RemainingReferences = Rules.RemainingReferences(request.ExpectedContractorId, facts.Parties, facts.Settlements);
        if (Rules.ChecksStock(symbol))
        {
            var stock = ReadStock(sfera, id, logger);
            if (stock != null)
            {
                result.StockAfter = MapStock(stock, grantedBranches);
            }

            result.Warnings.Add(Rules.ReplayStockWarning(name, stock != null));
        }

        if (request.ExpectedContractorId == null)
        {
            // Only a check may leave it out; without it an old printed NIP cannot be told from one that was not kept.
            if (Rules.ReplayNipWarning(name, read.Printed.Nip, printedNip) is { } nipWarning)
            {
                result.Warnings.Add(nipWarning);
            }

            printedNip = null;
        }

        result.NotKept = Rules.NotKeptOnReplay(symbol, facts.Parties, read.Printed.ContractorId, facts.Settlements,
            read.Printed.Nip, printedNip);
        if (result.NotKept.Count > 0)
        {
            if (printedNip != null)
            {
                result.NotKept.Add(Rules.OneWay(name));
            }

            logger.LogError("[DocumentParty] Document {Id} names contractor {Target} as its {Role} but is not consistent: {NotKept}",
                id, target, role, string.Join(" | ", result.NotKept));
            var notKept = new Outcome
            {
                Status = Status.NotKept,
                Message = $"The {role} of {name} is already contractor {target}, but the document is not consistent; check it in Nexo",
                Result = result,
            };
            notKept.Errors.AddRange(result.NotKept);
            return notKept;
        }

        return new Outcome { Status = Status.Ok, Message = $"The {role} of {name} is already contractor {target}; nothing was changed" +
                (Rules.ChecksStock(symbol) ? "; its stock was not compared (see warnings)" : string.Empty), Result = result };
    }

    /// <summary>
    /// Sets the role on Nexo's copy, checks the copy and saves it unless <c>validateOnly</c>. <see cref="Applied.Answer"/>
    /// is null only when the document was saved.
    /// </summary>
    private static Applied Apply(
        Uchwyt sfera,
        Opened opened,
        DocumentPartyRequest request,
        string symbol,
        string role,
        int target,
        int? current,
        FactsRead read,
        Dictionary<int, Rules.Contractor> cards,
        ChangeContext change,
        DocumentPartyDto result,
        string name,
        ILogger logger)
    {
        var facts = read.Facts;
        var roles = Rules.Roles(symbol);
        var before = Rules.Effective(symbol, facts.Parties);
        var errors = new List<string>();
        var data = opened.Data;
        if (!DocumentDatesRules.SameNumber(SdkMember.Text(() => data.NumerWewnetrzny.PelnaSygnatura), facts.Number))
        {
            return Applied.Refusal(Refused($"{name} was not changed",
                new List<string> { $"{name}: it changed while it was being checked; read it again." }, result));
        }

        // The links again, on the copy Nexo will save: a link made after the SQL read still refuses.
        errors.AddRange(CopyLinks(data, name, logger));

        // Nexo's own reading of every role must be the one the facts gave: the document did not change in between, and
        // the role table matches Nexo.
        var nexoBefore = NexoRoles(data, roles, errors, logger);
        errors.AddRange(Rules.CheckRoles(name, roles, before, nexoBefore, "the database"));
        if (errors.Count > 0)
        {
            return Applied.Refusal(Refused($"{name} was not changed", errors, result));
        }

        Rules.Content contentBefore;
        try
        {
            contentBefore = Content(data);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Applied.Refusal(Refused($"{name} was not changed",
                new List<string> { $"{name}: its amounts, VAT, lines or payments could not be read (" +
                    ServerError.Logged(logger, ex, $"[DocumentParty] Reading the content of document {facts.Id}") + "); nothing was changed." }, result));
        }

        LogicznyWynikOperacji set;
        try
        {
            set = opened.Set(target);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Applied.Refusal(Refused($"{name} was not changed",
                new List<string> { $"{name}: Nexo refused contractor {target} as its {role}: " +
                    SdkRejection.Text(ex, logger, $"[DocumentParty] Setting contractor {target} on document {facts.Id}") }, result));
        }

        if (!set.Wynik)
        {
            return Applied.Refusal(Refused($"{name} was not changed",
                new List<string> { $"{name}: Nexo refused contractor {target} as its {role}: {set.Komunikat ?? "no reason given"}" }, result));
        }

        // Nexo clears RachunekBankowyKlienta when the main card leaves an FS or FZ (DokumentPart.PodmiotOfDokumentUnset,
        // WeryfikacjaPodatnikowHelpers.DokumentObslugujeRachunekBankowy [IL]): the same number is put back from the new card
        // before the content is compared.
        var accountErrors = KeepCustomerBankAccount(data, contentBefore.CustomerBankAccount, name, result.Warnings, logger);
        errors.AddRange(accountErrors);

        var planned = NexoRoles(data, roles, errors, logger);
        var plannedFields = Fields(data);
        errors.AddRange(Rules.CheckRoles(name, roles, Rules.Effective(symbol, plannedFields), planned, "its fields"));

        var plan = Rules.CheckPlanned(name, role, current, target, roles, nexoBefore, planned);
        errors.AddRange(plan.Errors);
        result.FollowedRoles = plan.Followed;
        result.Warnings.AddRange(plan.Warnings);
        if (change.Kind == Rules.SupplierFromOwnCompany)
        {
            errors.AddRange(Rules.CheckOwnCompanyPlan(name, target, nexoBefore, planned));
        }

        try
        {
            var contentAfter = Content(data);
            if (accountErrors.Count > 0)
            {
                // Already refused above, with the account to add.
                contentAfter = contentAfter with { CustomerBankAccount = contentBefore.CustomerBankAccount };
            }

            errors.AddRange(Rules.ContentChanges(name, contentBefore, contentAfter));
            result.Warnings.AddRange(Rules.SideEffects(name, contentBefore, contentAfter));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add($"{name}: its amounts, VAT, lines or payments could not be read after the change (" +
                ServerError.Logged(logger, ex, $"[DocumentParty] Reading the content of document {facts.Id} after the change") + "); nothing was saved.");
        }

        try
        {
            var printed = PrintedOf(data);
            foreach (var check in new[]
                     {
                         change.Kind == Rules.SupplierFromOwnCompany
                             ? Rules.CheckPrintedSupplierFromOwnCompany(name, read.Printed, printed, change.OwnCompanyNips, change.Target)
                             : Rules.CheckPrinted(name, read.Printed, printed),
                         Rules.CheckPrinted(name, read.RecipientPrinted, RecipientPrintedOf(data), Rules.RecipientPrinted),
                         Rules.CheckPrinted(name, read.PayerPrinted, PayerPrintedOf(data), Rules.PayerPrinted),
                     })
            {
                errors.AddRange(check.Errors);
                result.Warnings.AddRange(check.Warnings);
            }

            result.MainPartyAfter = HistoryOf(data, printed);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add($"{name}: the contractor data it would print could not be read after the change (" +
                ServerError.Logged(logger, ex, $"[DocumentParty] Reading the printed contractor of document {facts.Id}") + "); nothing was saved.");
        }

        foreach (var (id2, card) in Contractors(sfera, planned.Values.Where(v => v.HasValue && !cards.ContainsKey(v.Value))))
        {
            cards[id2] = card;
        }

        result.After = Map(symbol, plannedFields, cards);
        result.Changed = true;

        // A settlement must follow the document's financial party (PlatnoscDokumentuPart.UstawPodmiot); every settlement
        // read back after the save is compared with it, and the bridge's own table must agree with Nexo here.
        var financialParty = SdkMember.Read<int?>(() => DokumentPodmiotExtensions.PodmiotFinansowy(data)?.Id, null);
        if (facts.Settlements.Count > 0)
        {
            if (financialParty == null)
            {
                errors.Add($"{name}: Nexo does not name its financial party (PodmiotFinansowy), so its settlement's contractor " +
                           "cannot be checked after the save; nothing was saved.");
            }
            else if (financialParty != Rules.FinancialParty(symbol, plannedFields))
            {
                errors.Add($"{name}: Nexo names contractor {financialParty} as its financial party (PodmiotFinansowy), the " +
                           $"bridge expects {Rules.FinancialParty(symbol, plannedFields)?.ToString() ?? "none"}; nothing was saved.");
            }
            else
            {
                // A liability repaid by bank loses an account of another card when it moves (RozrachunekBO [IL]).
                errors.AddRange(Rules.CheckRepaymentAccounts(name, facts.Settlements, financialParty.Value));
            }
        }

        if (errors.Count == 0)
        {
            var canSave = SdkMember.Read<bool?>(() => opened.BusinessObject.MoznaZapisac, null);
            if (canSave == null)
            {
                errors.Add($"{name}: Nexo's MoznaZapisac could not be read, so it is not known whether Nexo accepts the change; " +
                           "nothing was saved.");
                errors.AddRange(SdkErrors.Of(opened.BusinessObject));
            }
            else if (canSave == false)
            {
                var messages = SdkErrors.Of(opened.BusinessObject);
                errors.AddRange(messages.Count > 0 ? messages : new List<string> { $"{name}: Nexo says it cannot be saved without naming a reason." });
            }
            else
            {
                // Nexo's info and warnings (e.g. the payer that followed the buyer), read from the entities: Bledy is empty now.
                result.NexoMessages.AddRange(SdkErrors.Notes(opened.BusinessObject));
            }
        }

        if (errors.Count > 0)
        {
            return Applied.Refusal(Refused($"{name} was not changed", errors, result));
        }

        if (request.ValidateOnly)
        {
            return Applied.Refusal(new Outcome
            {
                Status = Status.Ok,
                Message = $"Validate only: {name} passes every check; nothing was saved",
                Result = result,
            });
        }

        // Read again right before the save: a WZ entered in Subiekt since the first read is not a change of this save.
        var stockBefore = change.StockBefore;
        if (stockBefore != null)
        {
            stockBefore = ReadStock(sfera, facts.Id, logger);
            if (stockBefore == null)
            {
                return Applied.Refusal(Refused($"{name} was not changed",
                    new List<string> { $"{name}: its lots, receipts and the issues taken from them could not be read again right before " +
                        "the save; nothing was saved." }, result));
            }

            result.StockBefore = MapStock(stockBefore, change.GrantedBranches);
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
                ServerError.Logged(logger, ex, $"[DocumentParty] Zapisz() threw for document {facts.Id} ({role} {current} -> {target})"));
            return Applied.Refusal(failed);
        }

        if (!saved)
        {
            var reasons = SdkErrors.Of(opened.BusinessObject);
            if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
            return Applied.Refusal(Refused($"Nexo refused to save {name}; nothing was saved", reasons, result));
        }

        return new Applied(null, planned, financialParty, stockBefore);
    }

    /// <summary>
    /// Reads the saved document back in SQL and compares it with Nexo's plan. Anything that fails here still answers that
    /// the document was saved.
    /// </summary>
    private static Outcome Saved(
        Uchwyt sfera,
        int id,
        string symbol,
        string role,
        int target,
        int? current,
        Applied applied,
        FactsRead read,
        Dictionary<int, Rules.Contractor> cards,
        ChangeContext change,
        DocumentPartyDto result,
        string name,
        ILogger logger)
    {
        try
        {
            var row = ReadPartyRow(sfera, id) ?? throw new InvalidOperationException("the document is gone");
            var saved = new Rules.SavedState(Fields(row), row.MainHistoryContractorId, row.Net, row.Gross, ReadSettlements(sfera, id))
            {
                CustomerBankAccount = AccountKey(row.CustomerAccountId, row.CustomerAccountCompact, row.CustomerAccountNumber),
                MainHistoryNip = row.MainHistoryNip,
            };
            result.MainPartyAfter = History(row);

            foreach (var (id2, card) in Contractors(sfera, Rules.Effective(symbol, saved.Parties).Values.Where(v => v.HasValue && !cards.ContainsKey(v.Value))))
            {
                cards[id2] = card;
            }

            result.After = Map(symbol, saved.Parties, cards);
            foreach (var settlement in result.Settlements)
            {
                var after = saved.Settlements.FirstOrDefault(s => s.Id == settlement.Id);
                settlement.ContractorIdAfter = after?.ContractorId;
                settlement.RepaymentAccountIdAfter = after?.RepaymentAccount;
            }

            result.RemainingReferences = Rules.RemainingReferences(current, saved.Parties, saved.Settlements);
            result.NotKept = Rules.NotKept(symbol, role, target, applied.Planned, saved, applied.FinancialParty, read.Net, read.Gross, read.Facts.Settlements,
                read.CustomerBankAccount, change.Kind == Rules.SupplierFromOwnCompany ? change.Target.Nip : null);

            // The stock of a PZ: every lot, receipt and issue taken from it as before, so each WZ still takes what it took.
            if (applied.StockBefore != null)
            {
                var stockAfter = ReadStock(sfera, id, logger)
                                 ?? throw new InvalidOperationException("its lots, receipts and issues could not be read back");
                result.StockAfter = MapStock(stockAfter, change.GrantedBranches);
                var stock = Rules.StockChanges(applied.StockBefore, stockAfter, change.GrantedBranches);
                result.NotKept.AddRange(stock.Changed);
                result.Warnings.AddRange(stock.TakenMeanwhile);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var failed = new Outcome { Status = Status.NotKept, Message = $"{name} was saved, but reading it back failed", Result = result };
            failed.Errors.Add(DocumentDatesRules.ReadBackFailed(id, ServerError.Logged(logger, ex, $"[DocumentParty] Reading document {id} back")));
            if (change.Kind == Rules.SupplierFromOwnCompany)
            {
                failed.Errors.Add(Rules.OneWay(name));
            }

            return failed;
        }

        if (result.NotKept.Count > 0)
        {
            if (change.Kind == Rules.SupplierFromOwnCompany)
            {
                result.NotKept.Add(Rules.OneWay(name));
            }

            logger.LogError("[DocumentParty] Document {Id} saved but not kept: {NotKept}", id, string.Join(" | ", result.NotKept));
            var notKept = new Outcome
            {
                Status = Status.NotKept,
                Message = $"{name} was saved, but Nexo did not keep the change as planned; check it in Nexo",
                Result = result,
            };
            notKept.Errors.AddRange(result.NotKept);
            return notKept;
        }

        return new Outcome
        {
            Status = Status.Ok,
            Message = $"{name}: {role} changed from contractor {current} to contractor {target}",
            Result = result,
        };
    }

    /// <summary>
    /// The document's facts, read in SQL (projections: entities the shared context loaded earlier keep the values they had
    /// then). Null when the typed manager of <paramref name="symbol"/> does not list it.
    /// </summary>
    private static FactsRead? ReadFacts(Uchwyt sfera, int id, string symbol)
    {
        var row = ReadPartyRow(sfera, id);
        var typed = ReadTypedFacts(sfera, symbol, id);
        if (row == null || typed == null)
        {
            return null;
        }

        var payments = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .SelectMany(d => d.PlatnosciDokumentow)
            .Select(p => new PaymentRow { Id = p.Id, Kind = p.RodzajPlatnosci, Amount = p.KwotaDokumentu, HasCashFlow = p.PrzeplywFinansowy != null })
            .ToList()
            .OrderBy(p => p.Id)
            .Select(p => new Rules.Payment(p.Id, p.Kind, p.Amount, p.HasCashFlow))
            .ToList();

        var links = ReadLinks(sfera, id);
        var entity = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        var ksefStatus = entity == null ? null : SdkMember.Read<string?>(() => KSeFExtensions.StatusKSeF(entity).ToString(), null);
        var offline = row.InvoiceForm is byte form && SdkMember.Read(() => KSeFExtensions.FormaFakturyNienatychmiastowa(form), true);
        var periodLock = PeriodLock.Read(sfera, entity);

        var dates = new List<Rules.DatedField>
        {
            new(nameof(Dokument.DataWprowadzenia), row.EntryDate),
            new(nameof(Dokument.DataWydaniaWystawienia), row.IssueDate),
        };
        if (typed.SaleDate.HasValue)
        {
            dates.Add(new Rules.DatedField(nameof(DokumentHandlowy.DataSprzedazy), typed.SaleDate));
        }

        var vatFiles = ReadVatFiles(sfera, symbol, dates);
        var facts = new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, OrganizationUnits.Symbol(row.Branch), row.Canceled, Fields(row),
            string.IsNullOrWhiteSpace(row.KsefNumber) ? null : row.KsefNumber, ksefStatus, row.ElectronicDocuments,
            ReadSettlements(sfera, id), payments, typed.Corrections, links?.Documents ?? new List<Rules.LinkedDocument>(),
            typed.BookingStatus, typed.BookingSendStatus, dates, periodLock.Subiekt, periodLock.Accounting, periodLock.Unreadable)
        {
            DeletedElectronicDocuments = row.DeletedElectronicDocuments,
            ElectronicDocumentLink = row.ElectronicDocumentLink,
            ManualElectronicDocument = row.ManualElectronicDocument,
            OfflineInvoiceForm = offline,
            LinksUnreadable = links == null,
            LinkCount = links?.Count ?? 0,
            VatFiles = vatFiles ?? new List<string>(),
            VatFilesUnreadable = vatFiles == null,
        };
        return new FactsRead(facts, History(row), Printed(row), RecipientPrinted(row), PayerPrinted(row), row.Net, row.Gross)
        {
            CustomerBankAccount = AccountKey(row.CustomerAccountId, row.CustomerAccountCompact, row.CustomerAccountNumber),
        };
    }

    /// <summary>The party fields, printed contractor data, totals and KSeF facts of the document, read in SQL.</summary>
    private static PartyRow? ReadPartyRow(Uchwyt sfera, int id) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new PartyRow
            {
                Id = d.Id,
                Symbol = d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                Main = d.Podmiot == null ? (int?)null : d.Podmiot.Id,
                Recipient = d.Odbiorca == null ? (int?)null : d.Odbiorca.Id,
                Other = d.NabywcaSprzedawca == null ? (int?)null : d.NabywcaSprzedawca.Id,
                OtherRole = d.RolaInnegoPodmiotu,
                Supplier = d.Dostawca == null ? (int?)null : d.Dostawca.Id,
                OwnCompany = d.MojaFirma == null ? (int?)null : d.MojaFirma.Id,
                Payer = d.Platnik == null || d.Platnik.PodmiotDlaKtoregoHistoria == null ? (int?)null : d.Platnik.PodmiotDlaKtoregoHistoria.Id,
                MainHistoryId = d.PodmiotWybrany == null ? (int?)null : d.PodmiotWybrany.Id,
                MainHistoryContractorId = d.PodmiotWybrany == null || d.PodmiotWybrany.PodmiotDlaKtoregoHistoria == null
                    ? (int?)null
                    : d.PodmiotWybrany.PodmiotDlaKtoregoHistoria.Id,
                MainHistoryName = d.PodmiotWybrany == null ? null : d.PodmiotWybrany.Nazwa,
                MainHistoryNip = d.PodmiotWybrany == null ? null : d.PodmiotWybrany.NIP,
                MainAddress = d.AdresKontrahenta == null ? null : d.AdresKontrahenta.LiniaCalosc,
                RecipientHistoryId = d.OdbiorcaWybrany == null ? (int?)null : d.OdbiorcaWybrany.Id,
                RecipientHistoryContractorId = d.OdbiorcaWybrany == null || d.OdbiorcaWybrany.PodmiotDlaKtoregoHistoria == null
                    ? (int?)null
                    : d.OdbiorcaWybrany.PodmiotDlaKtoregoHistoria.Id,
                RecipientHistoryName = d.OdbiorcaWybrany == null ? null : d.OdbiorcaWybrany.Nazwa,
                RecipientHistoryNip = d.OdbiorcaWybrany == null ? null : d.OdbiorcaWybrany.NIP,
                RecipientAddress = d.AdresOdbiorcy == null ? null : d.AdresOdbiorcy.LiniaCalosc,
                PayerHistoryId = d.Platnik == null ? (int?)null : d.Platnik.Id,
                PayerHistoryName = d.Platnik == null ? null : d.Platnik.Nazwa,
                PayerHistoryNip = d.Platnik == null ? null : d.Platnik.NIP,
                PayerAddress = d.AdresPlatnika == null ? null : d.AdresPlatnika.LiniaCalosc,
                CustomerAccountId = d.RachunekBankowyKlienta == null ? (int?)null : d.RachunekBankowyKlienta.Id,
                CustomerAccountCompact = d.RachunekBankowyKlienta == null ? null : d.RachunekBankowyKlienta.NumerBezSeparatorow,
                CustomerAccountNumber = d.RachunekBankowyKlienta == null ? null : d.RachunekBankowyKlienta.Numer,
                KsefNumber = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                ElectronicDocuments = d.DokumentyElektroniczne.Count(),
                DeletedElectronicDocuments = d.DaneUsunietychDokumentowElektronicznych.Count(),
                ElectronicDocumentLink = d.PowiazanieZDokumentemElektronicznym != null,
                ManualElectronicDocument = d.ReczniePowiazanyDokumentElektroniczny != null,
                InvoiceForm = d.FormaFaktury,
                EntryDate = d.DataWprowadzenia,
                IssueDate = d.DataWydaniaWystawienia,
                Net = d.Wartosc.NettoPoRabacie,
                Gross = d.Wartosc.BruttoPoRabacie,
            })
            .FirstOrDefault();

    /// <summary>Corrections, accounting status and sale date, read through the typed manager of the symbol.</summary>
    internal static TypedRow? ReadTypedFacts(Uchwyt sfera, string symbol, int id) => symbol switch
    {
        "FS" => sfera.DokumentySprzedazy().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new TypedRow
            {
                Corrections = d.KorektyDokumentuSprzedazy.Count() + d.KorektyZbiorcze.Count(),
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                BookingSendStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
                SaleDate = (DateTime?)d.DataSprzedazy,
            })
            .FirstOrDefault(),
        "FZ" => sfera.DokumentyZakupu().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new TypedRow
            {
                Corrections = d.KorektyDokumentuZakupu.Count() + d.KorektyZbiorcze.Count(),
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                BookingSendStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
                SaleDate = (DateTime?)d.DataSprzedazy,
            })
            .FirstOrDefault(),
        "WZ" => sfera.WydaniaZewnetrzne().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new TypedRow
            {
                Corrections = d.DokumentyKWZ.Count(),
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                BookingSendStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
            })
            .FirstOrDefault(),
        "PZ" => sfera.PrzyjeciaZewnetrzne().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new TypedRow
            {
                Corrections = d.DokumentyKPZ.Count(),
                BookingStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusKsiegowy,
                BookingSendStatus = d.DokumentDoKsiegowania == null ? (byte?)null : d.DokumentDoKsiegowania.StatusWysylki,
            })
            .FirstOrDefault(),
        _ => null,
    };

    /// <summary>
    /// Every document linked to <paramref name="id"/>, read in SQL: the document it was made with
    /// (<c>DokumentPowiazany</c>), documents made with it, <c>DokumentyPowiazane</c>, realization both ways, associations
    /// both ways, and what Nexo cascades over on cancel and delete: the automatic WZ/PZ/KWZ/KPZ of a trade document
    /// (<c>DokumentHandlowy.AutomatyczneWZ</c>, <c>…PZ</c>, <c>…KWZ</c>, <c>…KPZ</c>) and the trade document of an automatic
    /// WZ/PZ (<c>DokumentWZ.DokumentZrodlowy</c>, <c>DokumentPZ.DokumentZrodlowy</c>), its RW and DS documents
    /// (<c>Dokument.DokumentyRW</c>, <c>DokumentyDS</c>), the line it adds cost to
    /// (<c>PozycjaDlaKtorejDokumentZwiekszaKoszt</c>), the documents that add cost to its lines
    /// (<c>PozycjaDokumentu.DokumentyZwiekszajaceKoszty</c>, e.g. a carrier's invoice on a PZ line), correction notes (<c>DokumentHandlowy.NotyKorygujace</c>) and the
    /// sale pickup (<c>OdbiorSprzedazy</c>). <see cref="Links.Count"/> counts them independently of the listing (notes and
    /// the pickup are counted, not listed). Null when any of it cannot be read.
    /// </summary>
    internal static Links? ReadLinks(Uchwyt sfera, int id)
    {
        try
        {
            var documents = sfera.Dokumenty().Dane.Wszystkie();
            var counts = documents
                .Where(d => d.Id == id)
                .Select(d => new LinkCounts
                {
                    LinkedTo = d.DokumentPowiazany == null ? 0 : 1,
                    Related = d.DokumentyPowiazane.Count(),
                    Realizes = d.DokumentyRealizowane.Count(),
                    RealizedBy = d.DokumentyRealizujace.Count(),
                    Associates = d.SkojarzeniaWKtorychGlowny.Count(),
                    AssociatedBy = d.SkojarzeniaWKtorychSkojarzony.Count(),
                    WarehouseDocuments = d.DokumentyRW.Count() + d.DokumentyDS.Count(),
                    CostLine = d.PozycjaDlaKtorejDokumentZwiekszaKoszt == null ? 0 : 1,
                    SalePickup = d.OdbiorSprzedazy == null ? 0 : 1,
                })
                .FirstOrDefault() ?? throw new InvalidOperationException("the document is gone");
            var linkedFrom = documents.Count(d => d.DokumentPowiazany != null && d.DokumentPowiazany.Id == id);

            // Members of the subtypes: zero when the document is not a trade document, WZ or PZ.
            var trade = documents.OfType<DokumentHandlowy>().Where(d => d.Id == id);
            var automatic = trade
                .Select(d => d.AutomatyczneWZ.Count() + d.AutomatycznePZ.Count() + d.AutomatyczneKWZ.Count() + d.AutomatyczneKPZ.Count())
                .FirstOrDefault();
            var correctionNotes = trade.Select(d => d.NotyKorygujace.Count()).FirstOrDefault();
            var tradeSource = documents.OfType<DokumentWZ>().Count(d => d.Id == id && d.DokumentZrodlowy != null)
                              + documents.OfType<DokumentPZ>().Count(d => d.Id == id && d.DokumentZrodlowy != null);

            var addedCosts = documents.Where(d => d.Id == id).SelectMany(d => d.Pozycje).SelectMany(p => p.DokumentyZwiekszajaceKoszty);

            var listed = LinkRows(documents.Where(d => d.Id == id && d.DokumentPowiazany != null).Select(d => d.DokumentPowiazany), Rules.LinkedTo)
                .Concat(LinkRows(documents.Where(d => d.DokumentPowiazany != null && d.DokumentPowiazany.Id == id), Rules.LinkedFrom))
                .Concat(LinkRows(documents.Where(d => d.Id == id).SelectMany(d => d.DokumentyPowiazane), DocumentLinks.Related))
                .Concat(LinkRows(documents.Where(d => d.Id == id).SelectMany(d => d.DokumentyRealizowane), DocumentLinks.Realizes))
                .Concat(LinkRows(documents.Where(d => d.Id == id).SelectMany(d => d.DokumentyRealizujace), DocumentLinks.RealizedBy))
                .Concat(LinkRows(documents.Where(d => d.Id == id).SelectMany(d => d.SkojarzeniaWKtorychGlowny)
                    .Where(s => s.SkojarzonyDokument != null).Select(s => s.SkojarzonyDokument), DocumentLinks.Associates))
                .Concat(LinkRows(documents.Where(d => d.Id == id).SelectMany(d => d.SkojarzeniaWKtorychSkojarzony)
                    .Where(s => s.GlownyDokument != null).Select(s => s.GlownyDokument), DocumentLinks.AssociatedBy))
                .Concat(LinkRows(trade.SelectMany(d => d.AutomatyczneWZ), Rules.Automatic))
                .Concat(LinkRows(trade.SelectMany(d => d.AutomatycznePZ), Rules.Automatic))
                .Concat(LinkRows(trade.SelectMany(d => d.AutomatyczneKWZ), Rules.Automatic))
                .Concat(LinkRows(trade.SelectMany(d => d.AutomatyczneKPZ), Rules.Automatic))
                .Concat(LinkRows(documents.OfType<DokumentWZ>().Where(d => d.Id == id && d.DokumentZrodlowy != null).Select(d => d.DokumentZrodlowy), Rules.AutomaticOf))
                .Concat(LinkRows(documents.OfType<DokumentPZ>().Where(d => d.Id == id && d.DokumentZrodlowy != null).Select(d => d.DokumentZrodlowy), Rules.AutomaticOf))
                .Concat(LinkRows(documents.Where(d => d.Id == id).SelectMany(d => d.DokumentyRW), Rules.WarehouseDocument))
                .Concat(LinkRows(documents.Where(d => d.Id == id).SelectMany(d => d.DokumentyDS), Rules.WarehouseDocument))
                .Concat(LinkRows(documents.Where(d => d.Id == id && d.PozycjaDlaKtorejDokumentZwiekszaKoszt != null)
                    .Select(d => d.PozycjaDlaKtorejDokumentZwiekszaKoszt.Dokument), Rules.AddsCostTo))
                .Concat(LinkRows(addedCosts, Rules.CostAddedBy))
                .GroupBy(l => (l.Id, l.Relation))
                .Select(g => g.First())
                .OrderBy(l => l.Relation, StringComparer.Ordinal)
                .ThenBy(l => l.Id)
                .ToList();
            var count = counts.LinkedTo + counts.Related + counts.Realizes + counts.RealizedBy + counts.Associates + counts.AssociatedBy + linkedFrom
                        + counts.WarehouseDocuments + counts.CostLine + counts.SalePickup + automatic + correctionNotes + tradeSource
                        + addedCosts.Count();
            return new Links(listed, count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static List<Rules.LinkedDocument> LinkRows(IQueryable<Dokument> linked, string relation) =>
        linked
            .Select(d => new LinkRow
            {
                Id = d.Id,
                Symbol = d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                HasUnit = d.MiejsceWprowadzeniaId != null,
                Branch = d.MiejsceWprowadzenia.Symbol,
            })
            .ToList()
            .Select(r => new Rules.LinkedDocument(r.Id, r.Symbol, r.Number, relation) { Unit = DocumentUnit.Of(r.HasUnit, r.Branch) })
            .ToList();

    /// <summary>Links on Nexo's opened copy, the same kinds <see cref="ReadLinks"/> counts; any, or a failure to read them, refuses.</summary>
    internal static List<string> CopyLinks(Dokument data, string name, ILogger logger)
    {
        try
        {
            var count = (data.DokumentPowiazany != null ? 1 : 0)
                        + data.DokumentyPowiazane.Count
                        + data.DokumentyRealizowane.Count
                        + data.DokumentyRealizujace.Count
                        + data.SkojarzeniaWKtorychGlowny.Count
                        + data.SkojarzeniaWKtorychSkojarzony.Count
                        + data.DokumentyRW.Count
                        + data.DokumentyDS.Count
                        + (data.PozycjaDlaKtorejDokumentZwiekszaKoszt != null ? 1 : 0)
                        + data.Pozycje.Sum(p => p.DokumentyZwiekszajaceKoszty.Count)
                        + (data.OdbiorSprzedazy != null ? 1 : 0);
            count += data switch
            {
                DokumentHandlowy trade => trade.AutomatyczneWZ.Count + trade.AutomatycznePZ.Count + trade.AutomatyczneKWZ.Count
                                          + trade.AutomatyczneKPZ.Count + trade.NotyKorygujace.Count,
                DokumentWZ issue => issue.DokumentZrodlowy != null ? 1 : 0,
                DokumentPZ receipt => receipt.DokumentZrodlowy != null ? 1 : 0,
                _ => 0,
            };
            return count == 0
                ? new List<string>()
                : new List<string> { $"{name}: Nexo's copy of it has {count} linked document(s); nothing was saved." };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new List<string> { $"{name}: its linked documents could not be read on Nexo's copy (" +
                ServerError.Logged(logger, ex, $"[DocumentParty] Reading the linked documents of {name}") + "); nothing was saved." };
        }
    }

    /// <summary>
    /// Exported or sent JPK_V7M/V7K files whose period covers a date of an FS or FZ (none for WZ and PZ). Null when they
    /// cannot be read.
    /// </summary>
    internal static List<string>? ReadVatFiles(Uchwyt sfera, string symbol, IReadOnlyList<Rules.DatedField> dates)
    {
        var days = dates.Where(d => d.Date.HasValue).Select(d => d.Date!.Value.Date).ToList();
        if (symbol is not ("FS" or "FZ") || days.Count == 0)
        {
            return new List<string>();
        }

        var first = days.Min();
        var last = days.Max().AddDays(1);
        var monthly = (byte)RodzajJPK.V7M;
        var quarterly = (byte)RodzajJPK.V7K;
        var exported = (byte)StatusEksportuJPK.Wyeksportowany;
        try
        {
            return sfera.JednolitePlikiKontrolne().Dane.Wszystkie()
                .Where(j => (j.Rodzaj == monthly || j.Rodzaj == quarterly)
                            && (j.StatusEksportu == exported || j.StatusWysylki != null)
                            && j.DataOd < last && j.DataDo >= first)
                .Select(j => new { j.Id, j.Rodzaj, j.DataOd, j.DataDo, Sent = j.StatusWysylki != null })
                .ToList()
                .Where(j => days.Any(day => day >= j.DataOd.Date && day <= j.DataDo.Date))
                .OrderBy(j => j.DataOd)
                .Select(j => $"JPK_{(j.Rodzaj == monthly ? "V7M" : "V7K")} {DocumentDatesRules.Day(j.DataOd)}–" +
                             $"{DocumentDatesRules.Day(j.DataDo)} (id {j.Id}, {(j.Sent ? "sent" : "exported")})")
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// The document's own settlement and its payments' settlements, each once, with the contractor it names, its
    /// repayment account and what else it is tied to.
    /// </summary>
    internal static List<Rules.Settlement> ReadSettlements(Uchwyt sfera, int id)
    {
        var documents = sfera.Dokumenty().Dane.Wszystkie();
        var own = documents
            .Where(d => d.Id == id && d.Rozrachunek != null)
            .Select(d => d.Rozrachunek)
            .Select(SettlementProjection)
            .ToList();
        var ofPayments = documents
            .Where(d => d.Id == id)
            .SelectMany(d => d.PlatnosciDokumentow)
            .Where(p => p.Rozrachunek != null)
            .Select(p => p.Rozrachunek)
            .Select(SettlementProjection)
            .ToList();
        return own.Concat(ofPayments)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .OrderBy(s => s.Id)
            .Select(s => new Rules.Settlement(s.Id, s.Amount, s.Remaining, s.Entries, s.ContractorId)
            {
                Attachments = Attachments(s),
                RepaymentAccount = s.RepaymentAccount,
                RepaymentAccountOwner = s.RepaymentAccountOwner,
                RepaymentAccountNumber = string.IsNullOrWhiteSpace(s.RepaymentAccountCompact) ? s.RepaymentAccountNumber : s.RepaymentAccountCompact,
                RepaymentMethod = s.RepaymentMethod,
                Kind = s.Kind,
            })
            .ToList();
    }

    private static List<string> Attachments(SettlementRow s)
    {
        var tied = new List<string>();
        if (s.BankOrder) tied.Add("a bank order (DyspozycjaBankowa)");
        if (s.CollectionDocument) tied.Add("a collection document (DokumentWindykacyjny)");
        if (s.Assignment) tied.Add("an assignment (Cesja, RozrachunekCesyjny or SplataCesyjna)");
        if (s.AccountingNote) tied.Add("an accounting note (NotaKsiegowa)");
        if (s.CompensationProposal) tied.Add("a compensation proposal (KwotaPropozycjiKompensaty)");
        if (s.VatRegisterEntry) tied.Add("a VAT register entry (BazowyZapisWEwidencjiVAT)");
        if (s.KpirEntry) tied.Add("a KPiR entry (ZapisWKPiR)");
        if (s.EpEntry) tied.Add("an EP entry (ZapisWEP)");
        if (s.ZpikEntry) tied.Add("a ZPiK entry (ZapisWZPiK)");
        if (s.OssEntry) tied.Add("a VAT OSS entry (ZapisWEwidencjiVATOSS)");
        if (s.AccountingLines > 0) tied.Add($"{s.AccountingLines} accounting document line(s) (PozycjeDokumentowKsiegowych)");
        return tied;
    }

    /// <summary>The cards <paramref name="ids"/> name, read in SQL.</summary>
    private static Dictionary<int, Rules.Contractor> Contractors(Uchwyt sfera, IEnumerable<int?> ids)
    {
        var wanted = ids.OfType<int>().Distinct().ToList();
        if (wanted.Count == 0)
        {
            return new Dictionary<int, Rules.Contractor>();
        }

        return sfera.Podmioty().Dane.Wszystkie()
            .Where(p => wanted.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                Symbol = p.Sygnatura.PelnaSygnatura,
                p.NazwaSkrocona,
                p.NIP,
                p.Aktywny,
                p.Jednorazowy,
                p.Nieokreslony,
            })
            .ToList()
            .ToDictionary(p => p.Id, p => new Rules.Contractor(p.Id, p.Symbol, p.NazwaSkrocona, p.NIP, p.Aktywny, p.Jednorazowy, p.Nieokreslony));
    }

    /// <summary>
    /// Nexo's own company cards (<c>PodmiotMojaFirma</c>, the query shape <c>BankSettlementWriter</c> and Nexo's own
    /// <c>OperacjaBankowaBO</c> use), read in SQL; null when they cannot be read, so that no card is taken for the own company.
    /// </summary>
    private static List<Rules.Contractor>? ReadOwnCompany(Uchwyt sfera, ILogger logger)
    {
        try
        {
            return sfera.Podmioty().Dane.Wszystkie()
                .OfType<PodmiotMojaFirma>()
                .Select(p => new
                {
                    p.Id,
                    Symbol = p.Sygnatura.PelnaSygnatura,
                    p.NazwaSkrocona,
                    p.NIP,
                    p.Aktywny,
                    p.Jednorazowy,
                    p.Nieokreslony,
                })
                .ToList()
                .Select(p => new Rules.Contractor(p.Id, p.Symbol, p.NazwaSkrocona, p.NIP, p.Aktywny, p.Jednorazowy, p.Nieokreslony))
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[DocumentParty] Reading the own company cards (PodmiotMojaFirma) failed");
            return null;
        }
    }

    /// <summary>
    /// The stock of the document's receiving lines, read in SQL in the shapes <c>GET {id}/line-links</c> uses: the lots
    /// (<c>Przyjecie.Partie</c>), the receipts into them (<c>Partia.Przychody</c>), and every <c>Rozchod</c> taken from
    /// them, through the receipts (<c>Przychod.Rozchody</c>) and the lots (<c>Partia.Rozchody</c>), each once, with the
    /// document that issued it. Null when any of it cannot be read.
    /// </summary>
    internal static List<Rules.StockRecord>? ReadStock(Uchwyt sfera, int id, ILogger logger)
    {
        try
        {
            var lines = sfera.Dokumenty().Dane.Wszystkie()
                .Where(d => d.Id == id)
                .SelectMany(d => d.Pozycje)
                .Where(p => p.Przyjecie != null);
            var lots = lines
                .SelectMany(p => p.Przyjecie.Partie.Select(lot => new { LineId = p.Id, lot.Id, lot.Ilosc }))
                .ToList()
                .Select(l => new Rules.StockRecord(Rules.StockLot, l.Id, l.LineId, l.Id, null, l.Ilosc, null, null, null, null, null));
            var receipts = lines
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Przychody.Select(r => new
                {
                    LineId = p.Id,
                    LotId = lot.Id,
                    r.Id,
                    r.Ilosc,
                    r.Data,
                    Warehouse = r.Magazyn.Symbol,
                })))
                .ToList()
                .Select(r => new Rules.StockRecord(Rules.StockReceipt, r.Id, r.LineId, r.LotId, r.Id, r.Ilosc, r.Data, r.Warehouse, null, null, null));
            var takenFromReceipts = lines
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Przychody.SelectMany(r => r.Rozchody.Select(x => new StockTakenRow
                {
                    LineId = p.Id,
                    LotId = (int?)x.Partia.Id,
                    ReceiptId = (int?)x.PrzychodZrodlowy.Id,
                    Id = x.Id,
                    Quantity = x.Ilosc,
                    Date = x.Data,
                    Warehouse = x.Magazyn.Symbol,
                    Cost = x.KosztMagazynowy,
                    DocumentId = (int?)x.Wydanie.PozycjaDokumentu.Dokument.Id,
                    DocumentNumber = x.Wydanie.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                    DocumentBranch = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzenia.Symbol,
                    DocumentHasUnit = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzeniaId != null,
                    Issued = x.Wydanie != null,
                }))))
                .ToList();
            var takenFromLots = lines
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Rozchody.Select(x => new StockTakenRow
                {
                    LineId = p.Id,
                    LotId = (int?)x.Partia.Id,
                    ReceiptId = (int?)x.PrzychodZrodlowy.Id,
                    Id = x.Id,
                    Quantity = x.Ilosc,
                    Date = x.Data,
                    Warehouse = x.Magazyn.Symbol,
                    Cost = x.KosztMagazynowy,
                    DocumentId = (int?)x.Wydanie.PozycjaDokumentu.Dokument.Id,
                    DocumentNumber = x.Wydanie.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                    DocumentBranch = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzenia.Symbol,
                    DocumentHasUnit = x.Wydanie.PozycjaDokumentu.Dokument.MiejsceWprowadzeniaId != null,
                    Issued = x.Wydanie != null,
                })))
                .ToList();
            var taken = takenFromReceipts.Concat(takenFromLots)
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .Select(x => new Rules.StockRecord(x.Issued ? Rules.StockIssue : Rules.StockReservation, x.Id, x.LineId, x.LotId, x.ReceiptId,
                    x.Quantity, x.Date, x.Warehouse, x.Issued ? x.DocumentId : null, x.Issued ? x.DocumentNumber : null, x.Cost)
                {
                    IssuingUnit = x.Issued && x.DocumentId != null ? DocumentUnit.Of(x.DocumentHasUnit, x.DocumentBranch) : null,
                });
            return lots.Concat(receipts).Concat(taken)
                .OrderBy(r => r.LineId)
                .ThenBy(r => r.Kind, StringComparer.Ordinal)
                .ThenBy(r => r.Id)
                .ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[DocumentParty] Reading the stock of document {Id} failed", id);
            return null;
        }
    }

    /// <summary>
    /// The stock records as answered to the API key: an issuing document in a branch it was not granted loses its id,
    /// number and the issue's cost (<see cref="Rules.RedactStock"/>), as in <c>GET {id}/line-links</c>.
    /// </summary>
    private static List<DocumentPartyStockDto> MapStock(IEnumerable<Rules.StockRecord> records, IReadOnlyCollection<string> grantedBranches) =>
        records.Select(record => Rules.RedactStock(record, grantedBranches)).Select(r => new DocumentPartyStockDto
            {
                Kind = r.Kind,
                Id = r.Id,
                LineId = r.LineId,
                LotId = r.LotId,
                ReceiptId = r.ReceiptId,
                Quantity = r.Quantity,
                Date = r.Date,
                WarehouseSymbol = r.Warehouse,
                DocumentId = r.DocumentId,
                DocumentNumber = r.DocumentNumber,
                Cost = r.Cost,
                DocumentAccessible = r.Withheld ? false : r.DocumentId != null ? true : null,
            })
            .ToList();

    /// <summary>
    /// Every role as Nexo itself reads it on its copy of the document (<c>DokumentPodmiotExtensions</c>). A role Nexo
    /// cannot read is a refusal in <paramref name="errors"/>.
    /// </summary>
    private static Dictionary<string, int?> NexoRoles(Dokument data, IReadOnlyList<string> roles, List<string> errors, ILogger logger)
    {
        var read = new Dictionary<string, int?>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            try
            {
                read[role] = role switch
                {
                    Rules.Seller => DokumentPodmiotExtensions.PodmiotSprzedawca(data)?.Id,
                    Rules.Buyer => DokumentPodmiotExtensions.PodmiotNabywca(data)?.Id,
                    Rules.Recipient => DokumentPodmiotExtensions.PodmiotOdbiorca(data)?.Id,
                    Rules.Supplier => DokumentPodmiotExtensions.PodmiotDostawca(data)?.Id,
                    Rules.Payer => DokumentPodmiotExtensions.PodmiotPlatnik(data)?.Id,
                    _ => throw new InvalidOperationException($"unknown role {role}"),
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                errors.Add($"{role}: Nexo could not read it (" +
                    ServerError.Logged(logger, ex, $"[DocumentParty] Reading the {role} of the document") + "); nothing was saved.");
            }
        }

        return read;
    }

    /// <summary>The party fields of Nexo's copy of the document.</summary>
    private static Rules.PartyFields Fields(Dokument data) => new(
        data.Podmiot?.Id,
        data.Odbiorca?.Id,
        data.NabywcaSprzedawca?.Id,
        data.RolaInnegoPodmiotu,
        data.Dostawca?.Id,
        data.MojaFirma?.Id,
        data.Platnik?.PodmiotDlaKtoregoHistoria?.Id);

    private static Rules.PartyFields Fields(PartyRow row) =>
        new(row.Main, row.Recipient, row.Other, row.OtherRole, row.Supplier, row.OwnCompany, row.Payer);

    /// <summary>What a party change must not move, from Nexo's copy of the document.</summary>
    private static Rules.Content Content(Dokument data) => new(
        data.Wartosc.NettoPoRabacie,
        data.Wartosc.BruttoPoRabacie,
        data.KwotaDoZaplaty,
        data.Waluta?.Symbol,
        data.OperacjePrzeliczaniaPozycji,
        data.TransakcjaHandlowa?.Symbol,
        data.PoziomCen?.Id,
        data.VatPodlegaOdliczeniu,
        data.WymagaPodzielonejPlatnosci,
        data.FormaFaktury,
        data.SposobDostawy?.Id,
        data.Pozycje
            .OrderBy(p => p.Id)
            .Select(p => new Rules.Line(p.Id, p.Ilosc, p.Cena.NettoPoRabacie, p.Cena.BruttoPoRabacie, p.Wartosc.NettoPoRabacie,
                p.Wartosc.BruttoPoRabacie, p.StawkaVat?.Symbol))
            .ToList(),
        data.PlatnosciDokumentow
            .OrderBy(p => p.Id)
            .Select(p => new Rules.PaymentTerms(p.Id, p.RodzajPlatnosci, p.KwotaDokumentu, p.Termin) { FormId = p.FormaPlatnosci?.Id })
            .ToList())
    {
        TaxIdKind = data.IdentyfikatorPodatkowyKlienta,
        JpkProcedures = data.ProceduryJpkVat,
        JpkDocumentType = data.TypDokumentuJpkVat,
        VatExemptionReason = data.PrzyczynaZwolnieniaVAT?.Id,
        DocumentExchangeRate = data.KursWalutyDokumentu?.Kurs,
        VatExchangeRate = data.KursWalutyVat?.Kurs,
        VatCalculation = data.WyliczenieVAT,
        Intrastat = data.PodlegaDeklaracjiIntrastat,
        CustomerBankAccount = AccountKey(data.RachunekBankowyKlienta),
    };

    /// <summary>
    /// The comparison key of an account's number (<see cref="Rules.AccountKey"/>); an account without a number is named by
    /// its id, so clearing it is still a change.
    /// </summary>
    private static string? AccountKey(RachunekBankowy? account) =>
        account == null ? null : AccountKey(account.Id, account.NumerBezSeparatorow, account.Numer);

    private static string? AccountKey(int? id, string? compact, string? number) => id == null
        ? null
        : Rules.AccountKey(string.IsNullOrWhiteSpace(compact) ? number : compact) ?? $"(account {id} without a number)";

    /// <summary>
    /// Puts the document's contractor bank account back when Nexo cleared it with the old main card
    /// (<see cref="Rules.KeepCustomerAccount"/>): the new card's active account with the same number, taken from the card
    /// on Nexo's copy so that it belongs to the copy's context. Without one, a refusal that names the account to add.
    /// Nothing to do when there was no account, or one is still set (the content guard compares the numbers).
    /// </summary>
    private static List<string> KeepCustomerBankAccount(
        Dokument data, string? accountBefore, string name, List<string> warnings, ILogger logger)
    {
        try
        {
            if (accountBefore == null || data.RachunekBankowyKlienta != null)
            {
                return new List<string>();
            }

            var card = data.Podmiot;
            var accounts = card?.Rachunki.Where(r => r != null).ToList() ?? new List<RachunekBankowy>();
            var choice = Rules.KeepCustomerAccount(name, accountBefore, stillSet: false, card?.Id,
                accounts.Select(r => new Rules.BankAccount(r.Id, r.Aktywny, AccountKey(r))));
            if (choice.Error != null)
            {
                return new List<string> { choice.Error };
            }

            if (choice.AccountId is int accountId)
            {
                data.RachunekBankowyKlienta = accounts.First(r => r.Id == accountId);
                warnings.Add(choice.Warning!);
            }

            return new List<string>();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new List<string>
            {
                $"{name}: its contractor bank account (RachunekBankowyKlienta) could not be kept (" +
                    SdkRejection.Text(ex, logger, $"[DocumentParty] Keeping the contractor bank account of {name}") + "); nothing was saved.",
            };
        }
    }

    /// <summary>What Nexo's copy would print for the main contractor.</summary>
    private static Rules.Printed PrintedOf(Dokument data) => new(
        data.PodmiotWybrany?.PodmiotDlaKtoregoHistoria?.Id,
        data.PodmiotWybrany?.Nazwa,
        data.PodmiotWybrany?.NIP,
        data.AdresKontrahenta?.LiniaCalosc);

    /// <summary>What Nexo's copy would print for the recipient (<c>OdbiorcaWybrany</c>, <c>AdresOdbiorcy</c>); null when none.</summary>
    private static Rules.Printed? RecipientPrintedOf(Dokument data) => data.OdbiorcaWybrany == null
        ? null
        : new(data.OdbiorcaWybrany.PodmiotDlaKtoregoHistoria?.Id, data.OdbiorcaWybrany.Nazwa, data.OdbiorcaWybrany.NIP,
            data.AdresOdbiorcy?.LiniaCalosc);

    /// <summary>What Nexo's copy would print for the payer (<c>Platnik</c>, <c>AdresPlatnika</c>); null when none.</summary>
    private static Rules.Printed? PayerPrintedOf(Dokument data) => data.Platnik == null
        ? null
        : new(data.Platnik.PodmiotDlaKtoregoHistoria?.Id, data.Platnik.Nazwa, data.Platnik.NIP, data.AdresPlatnika?.LiniaCalosc);

    private static Rules.Printed Printed(PartyRow row) =>
        new(row.MainHistoryContractorId, row.MainHistoryName, row.MainHistoryNip, row.MainAddress);

    private static Rules.Printed? RecipientPrinted(PartyRow row) => row.RecipientHistoryId == null
        ? null
        : new(row.RecipientHistoryContractorId, row.RecipientHistoryName, row.RecipientHistoryNip, row.RecipientAddress);

    private static Rules.Printed? PayerPrinted(PartyRow row) => row.PayerHistoryId == null
        ? null
        : new(row.Payer, row.PayerHistoryName, row.PayerHistoryNip, row.PayerAddress);

    private static DocumentPartyHistoryDto? HistoryOf(Dokument data, Rules.Printed printed) => data.PodmiotWybrany == null
        ? null
        : new DocumentPartyHistoryDto
        {
            HistoryId = data.PodmiotWybrany.Id,
            ContractorId = printed.ContractorId,
            Name = printed.Name,
            Nip = printed.Nip,
            Address = printed.Address,
        };

    private static DocumentPartyHistoryDto? History(PartyRow row) => row.MainHistoryId == null
        ? null
        : new DocumentPartyHistoryDto
        {
            HistoryId = row.MainHistoryId,
            ContractorId = row.MainHistoryContractorId,
            Name = row.MainHistoryName,
            Nip = row.MainHistoryNip,
            Address = row.MainAddress,
        };

    private static List<DocumentPartyRoleDto> Map(string symbol, Rules.PartyFields fields, IReadOnlyDictionary<int, Rules.Contractor> cards) =>
        Rules.Roles(symbol)
            .Select(role =>
            {
                var party = Rules.Party(symbol, role, fields);
                var card = party.ContractorId is int id ? cards.GetValueOrDefault(id) : null;
                return new DocumentPartyRoleDto
                {
                    Role = role,
                    ContractorId = party.ContractorId,
                    Source = party.Source,
                    Symbol = card?.Symbol,
                    Name = card?.Name,
                    Nip = card?.Nip,
                };
            })
            .ToList();

    /// <summary>
    /// Opens the document's business object by its symbol, with the party service setter of <paramref name="role"/>;
    /// null when absent. The role was checked by <see cref="Rules.CheckRole"/>.
    /// </summary>
    private static Opened? Open(Uchwyt sfera, string symbol, string role, int id)
    {
        switch (symbol)
        {
            case "FS":
            {
                Func<IObslugaPodmiotowDokumentuSprzedazy, int, LogicznyWynikOperacji> set = role switch
                {
                    Rules.Buyer => (parties, contractor) => parties.SprobujUstawicNabywceWedlugId(contractor),
                    Rules.Recipient => (parties, contractor) => parties.SprobujUstawicOdbiorceWedlugId(contractor),
                    Rules.Payer => (parties, contractor) => parties.SprobujUstawicPlatnikaWedlugId(contractor),
                    _ => throw Unsupported(symbol, role),
                };
                var all = sfera.DokumentySprzedazy();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document, document.Dane, contractor => set(document.PodmiotyDokumentu, contractor));
            }
            case "WZ":
            {
                Func<IObslugaPodmiotowWydaniaZewnetrznego, int, LogicznyWynikOperacji> set = role switch
                {
                    Rules.Recipient => (parties, contractor) => parties.SprobujUstawicOdbiorceWedlugId(contractor),
                    Rules.Buyer => (parties, contractor) => parties.SprobujUstawicNabywceWedlugId(contractor),
                    Rules.Payer => (parties, contractor) => parties.SprobujUstawicPlatnikaWedlugId(contractor),
                    _ => throw Unsupported(symbol, role),
                };
                var all = sfera.WydaniaZewnetrzne();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document, document.Dane, contractor => set(document.PodmiotyDokumentu, contractor));
            }
            case "FZ":
            {
                if (role != Rules.Seller) throw Unsupported(symbol, role);
                var all = sfera.DokumentyZakupu();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document, document.Dane, contractor => document.PodmiotyDokumentu.SprobujUstawicSprzedawceWedlugId(contractor));
            }
            case "PZ":
            {
                if (role != Rules.Supplier) throw Unsupported(symbol, role);
                var all = sfera.PrzyjeciaZewnetrzne();
                var entity = all.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
                if (entity == null) return null;
                var document = all.Znajdz(entity);
                return new Opened(document, document, document.Dane, contractor => document.PodmiotyDokumentu.SprobujUstawicDostawceWedlugId(contractor));
            }
            default:
                throw Unsupported(symbol, role);
        }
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
            logger.LogWarning(ex, "[DocumentParty] Discarding the business object of document {Id} failed", id);
        }
    }

    private static InvalidOperationException Unsupported(string symbol, string role) =>
        new($"the {role} of a {symbol} is not changed by this endpoint");

    private static Outcome NotAccessible(int id) =>
        new() { Status = Status.NotFound, Message = RequestBranch.NotAccessible("documentId", id) };

    private static Outcome NotAsExpected(string name, List<string> conflicts, DocumentPartyDto result)
    {
        var outcome = new Outcome { Status = Status.NotAsExpected, Message = $"{name} is not as expected; nothing was changed", Result = result };
        outcome.Errors.AddRange(conflicts);
        return outcome;
    }

    private static Outcome Refused(string message, List<string> errors, DocumentPartyDto? result)
    {
        var refused = new Outcome { Status = Status.Refused, Message = message, Result = result };
        refused.Errors.AddRange(errors);
        return refused;
    }

    /// <summary>An opened business object, its data, and the setter of the requested role; disposing discards the copy.</summary>
    private sealed class Opened(IDisposable owner, IObiektBiznesowy businessObject, Dokument data, Func<int, LogicznyWynikOperacji> set)
        : IDisposable
    {
        public IObiektBiznesowy BusinessObject { get; } = businessObject;
        public Dokument Data { get; } = data;
        public Func<int, LogicznyWynikOperacji> Set { get; } = set;

        public void Dispose() => owner.Dispose();
    }

    /// <summary>What <see cref="Apply"/> ended with: an answer, or (null) the save, with Nexo's plan and a PZ's stock right before it.</summary>
    private sealed record Applied(
        Outcome? Answer,
        IReadOnlyDictionary<string, int?> Planned,
        int? FinancialParty,
        IReadOnlyList<Rules.StockRecord>? StockBefore)
    {
        public static Applied Refusal(Outcome answer) => new(answer, new Dictionary<string, int?>(), null, null);
    }

    private sealed record FactsRead(
        Rules.DocumentFacts Facts,
        DocumentPartyHistoryDto? MainParty,
        Rules.Printed Printed,
        Rules.Printed? RecipientPrinted,
        Rules.Printed? PayerPrinted,
        decimal Net,
        decimal Gross)
    {
        /// <summary>The contractor bank account's key before the change (<see cref="Rules.Content.CustomerBankAccount"/>).</summary>
        public string? CustomerBankAccount { get; init; }
    }

    internal sealed record Links(List<Rules.LinkedDocument> Documents, int Count);

    /// <summary>
    /// The rule the change follows (<see cref="Rules.KindOf"/>), the cards it moves between, the own company's NIPs, and a
    /// PZ's stock before the change (null for other documents).
    /// </summary>
    private sealed record ChangeContext(
        string Kind,
        Rules.Contractor? Previous,
        Rules.Contractor Target,
        IReadOnlyList<string> OwnCompanyNips,
        IReadOnlyList<Rules.StockRecord>? StockBefore,
        IReadOnlyCollection<string> GrantedBranches);

    private sealed class StockTakenRow
    {
        public int LineId { get; set; }
        public int? LotId { get; set; }
        public int? ReceiptId { get; set; }
        public int Id { get; set; }
        public decimal Quantity { get; set; }
        public DateTime Date { get; set; }
        public string? Warehouse { get; set; }
        public decimal Cost { get; set; }
        public bool Issued { get; set; }
        public int? DocumentId { get; set; }
        public string? DocumentNumber { get; set; }
        public string? DocumentBranch { get; set; }
        public bool DocumentHasUnit { get; set; }
    }

    private sealed class PartyRow
    {
        public int Id { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public string? Branch { get; set; }
        public bool Canceled { get; set; }
        public int? Main { get; set; }
        public int? Recipient { get; set; }
        public int? Other { get; set; }
        public byte? OtherRole { get; set; }
        public int? Supplier { get; set; }
        public int? OwnCompany { get; set; }
        public int? Payer { get; set; }
        public int? MainHistoryId { get; set; }
        public int? MainHistoryContractorId { get; set; }
        public string? MainHistoryName { get; set; }
        public string? MainHistoryNip { get; set; }
        public string? MainAddress { get; set; }
        public int? RecipientHistoryId { get; set; }
        public int? RecipientHistoryContractorId { get; set; }
        public string? RecipientHistoryName { get; set; }
        public string? RecipientHistoryNip { get; set; }
        public string? RecipientAddress { get; set; }
        public int? PayerHistoryId { get; set; }
        public string? PayerHistoryName { get; set; }
        public string? PayerHistoryNip { get; set; }
        public string? PayerAddress { get; set; }
        public int? CustomerAccountId { get; set; }
        public string? CustomerAccountCompact { get; set; }
        public string? CustomerAccountNumber { get; set; }
        public string? KsefNumber { get; set; }
        public int ElectronicDocuments { get; set; }
        public int DeletedElectronicDocuments { get; set; }
        public bool ElectronicDocumentLink { get; set; }
        public bool ManualElectronicDocument { get; set; }
        public byte? InvoiceForm { get; set; }
        public DateTime EntryDate { get; set; }
        public DateTime? IssueDate { get; set; }
        public decimal Net { get; set; }
        public decimal Gross { get; set; }
    }

    internal sealed class TypedRow
    {
        public int Corrections { get; set; }
        public byte? BookingStatus { get; set; }
        public byte? BookingSendStatus { get; set; }
        public DateTime? SaleDate { get; set; }
    }

    private sealed class LinkCounts
    {
        public int LinkedTo { get; set; }
        public int Related { get; set; }
        public int Realizes { get; set; }
        public int RealizedBy { get; set; }
        public int Associates { get; set; }
        public int AssociatedBy { get; set; }
        public int WarehouseDocuments { get; set; }
        public int CostLine { get; set; }
        public int SalePickup { get; set; }
    }

    private sealed class LinkRow
    {
        public int Id { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public bool HasUnit { get; set; }
        public string? Branch { get; set; }
    }

    private sealed class SettlementRow
    {
        public int Id { get; set; }
        public decimal Amount { get; set; }
        public decimal Remaining { get; set; }
        public int Entries { get; set; }
        public int? ContractorId { get; set; }
        public int? RepaymentAccount { get; set; }
        public int? RepaymentAccountOwner { get; set; }
        public string? RepaymentAccountCompact { get; set; }
        public string? RepaymentAccountNumber { get; set; }
        public byte RepaymentMethod { get; set; }
        public byte? Kind { get; set; }
        public bool BankOrder { get; set; }
        public bool CollectionDocument { get; set; }
        public bool Assignment { get; set; }
        public bool AccountingNote { get; set; }
        public bool CompensationProposal { get; set; }
        public bool VatRegisterEntry { get; set; }
        public bool KpirEntry { get; set; }
        public bool EpEntry { get; set; }
        public bool ZpikEntry { get; set; }
        public bool OssEntry { get; set; }
        public int AccountingLines { get; set; }
    }

    private sealed class PaymentRow
    {
        public int Id { get; set; }
        public byte Kind { get; set; }
        public decimal Amount { get; set; }
        public bool HasCashFlow { get; set; }
    }
}
