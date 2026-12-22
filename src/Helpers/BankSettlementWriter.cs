using System.Globalization;
using InsERT.Moria.Bank;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Rozrachunki;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Creates a bank operation, BP (<c>Wplyw</c>) or BW, typed through <c>sfera.OperacjeBankowe().Utworz()</c>, and settles
/// the documents the request names against it before the one <c>Zapisz()</c> (<see cref="Create"/>); or settles an
/// existing one, for example imported from a statement, opened with <c>sfera.OperacjeBankowe().Znajdz</c>
/// (<see cref="SettleExisting"/>). Every check runs before anything is saved; any refusal saves nothing.
/// </summary>
/// <remarks>
/// <para>
/// Members, SDK 62.0.0.9537 (<c>OperacjaBankowa : PrzeplywFinansowy</c>): <c>Wplyw</c>, <c>Kwota</c> (positive both
/// ways: the SDK sample <c>RealizacjaBase.DodajPrzedplateBankowa</c>), <c>Rachunek</c>, <c>Kontrahent</c>, <c>Data</c>,
/// <c>DataEfektywna</c>, <c>Tytul</c>, <c>TNR</c>. There is no <c>Podmiot</c>, <c>Opis</c>, number or branch: the old
/// late-bound writer set <c>Podmiot</c> and <c>Opis</c>, a negative <c>Kwota</c> for BW, and took the first bank account
/// when the symbol (a member a bank account does not have) matched none.
/// </para>
/// <para>
/// Settling: <c>IOperacjaBankowa.Rozrachunek</c> (the operation's own settlement, <c>IRozrachunek</c>; created by
/// <c>Rozrachunkowa = true</c> when Nexo did not) → <c>IRozliczenie.Rozlicz(Rozrachunek, decimal)</c> per document, with
/// the document's <c>Dokument.Rozrachunek</c>. Nexo sets the settlement date to the later of the two settlements'
/// <c>DataPowstania</c> (<c>SesjaRozliczeniowaBO</c>), and the operation's follows <c>PrzeplywFinansowy.Data</c>
/// (<c>OperacjaBankowaBO.AktualizujRozrachunek</c>), so <c>Data</c> is the payment date. Each settlement rewrites
/// <c>Tytul</c> from the settled documents (<c>AspektTytulemNaPodstawieRozliczen</c> → <c>OperacjaBankowaBO.PoleTytulem</c>),
/// so a requested title is set after the last one, and an existing operation's title (from the statement) is put back.
/// </para>
/// <para>
/// An existing operation's settlement reference goes to the settlement session (<c>IRozrachunek.SesjaRozliczeniowa</c>,
/// the one <c>RozrachunekBO.Rozlicz</c> opens through <c>ZapewnijSesjeRozliczeniowa</c>), <c>SesjaRozliczeniowa.Opis</c>;
/// Nexo writes that description itself only for a bank order (<c>DyspozycjaBankowa</c>). <c>TNR</c> holds the bank's
/// transaction id of an imported operation and is never written there. A contractor set on an operation that had none
/// reaches its settlement through <c>OperacjaBankowaBO.AktualizujRozrachunek</c> → <c>IKoordynatorRozrachunku.AktualizujPodmiot</c>,
/// which Nexo skips for a payment form of a bank payment type; the writer refuses when the settlement's payer is not
/// the contractor afterwards.
/// </para>
/// <para>
/// Split payment (<c>JestPodzielonaPlatnoscia</c>; IL of SDK 63.0.0.9652): setting <c>Kontrahent</c> gives the operation the
/// contractor's default kind (<c>OperacjaBankowaBO.ZmienTypOperacji</c>), and <c>WalidujKwoteVAT</c> refuses a split payment
/// whose <c>KwotaVAT</c> is not above 0, before <c>Zapisz()</c> already. A new one holds 0, or on a BW min(amount, balance of
/// the VAT account) when that is positive (<c>AktualizujKwoteVAT</c>), so what Nexo put there is never taken for the
/// payment's VAT (<see cref="SetVatAmount"/>). <c>Zapisz()</c> then also creates two linked transfers between the account
/// and its VAT account (<c>UtworzPowiazanaOperacjeBankowaNaKwoteVATJesliTrzeba</c>), unless the company's bank parameters
/// turn them off (<c>TworzOperacjeBankowaNaWartoscVATDlaPP</c>), as for an operation entered in Subiekt; the bridge
/// leaves that to Nexo.
/// </para>
/// <para>Must run on the SDK thread.</para>
/// </remarks>
public static class BankSettlementWriter
{
    /// <summary>Most operations read for one reference; more than one is already a conflict.</summary>
    private const int ReferenceLimit = 10;

    /// <summary>A settlement of a dry run: the document, the amount and the open balance Nexo computed in memory.</summary>
    public sealed record PlannedSettlement(int DocumentId, string? Symbol, string? Number, decimal Amount, decimal? RemainingAfter);

    /// <summary>Result of <see cref="Create"/>.</summary>
    public sealed class Outcome
    {
        public bool DryRun { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();

        /// <summary>A refusal's stable code (<see cref="BankSettlementRules.VatAmountRequired"/>), when it has one.</summary>
        public string? Code { get; init; }

        /// <summary>The saved operation.</summary>
        public int? OperationId { get; init; }

        /// <summary>The operations that already carry the request's <c>externalReference</c> (nothing saved).</summary>
        public IReadOnlyList<int> ExistingOperationIds { get; init; } = Array.Empty<int>();

        /// <summary>A settlement's <c>externalReference</c> already used: where (nothing saved).</summary>
        public IReadOnlyList<string> UsedReference { get; init; } = Array.Empty<string>();

        /// <summary><see cref="SettleExisting"/>: there is no bank operation with the id.</summary>
        public bool NotFound { get; init; }

        /// <summary>A dry run's settlements.</summary>
        public List<PlannedSettlement> Planned { get; } = new();

        /// <summary>
        /// Saved or a dry run: Nexo's warnings and info on the operation and its settlements, read before the save
        /// (<see cref="SdkErrors.Notes"/>; SDK 63: the KSeF collective-identifier warnings). A dry run's
        /// <see cref="Preview"/> carries them too.
        /// </summary>
        public List<string> NexoMessages { get; } = new();

        /// <summary>A dry run: the operation as Nexo held it before it was discarded (no id), with <see cref="Planned"/>.</summary>
        public PaymentDto? Preview { get; init; }

        public bool Conflict => ExistingOperationIds.Count > 0 || UsedReference.Count > 0;
        public bool Success => !Conflict && !NotFound && (DryRun || OperationId.HasValue) && Errors.Count == 0;
    }

    /// <summary>
    /// Resolves, checks, creates and settles; saves unless <see cref="CreatePaymentRequest.DryRun"/>. The request has passed
    /// <see cref="BankSettlementRules.CheckRequest"/>. <paramref name="grantedBranches"/>: the API key's branches
    /// (<see cref="RequestBranch.Granted"/>); empty: no limit.
    /// </summary>
    public static Outcome Create(
        Uchwyt sfera,
        bool income,
        CreatePaymentRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var tag = BankSettlementRules.Tag(income);
        var reference = request.ExternalReference;
        if (reference != null)
        {
            // A failed search throws: it is never read as "no operation", or the payment would be saved twice.
            var existing = FindByReference(sfera, reference);
            if (existing.Count > 0)
            {
                return new Outcome
                {
                    ExistingOperationIds = existing,
                    Message = $"externalReference '{reference}' is already on bank operation {string.Join(", ", existing)}; nothing saved",
                };
            }
        }

        var errors = new List<string>();
        var account = ResolveAccount(sfera, request, errors);
        var contractor = ResolveContractor(sfera, request.ContractorId, request.ContractorNIP, errors);
        var lines = (request.Settlements ?? new List<PaymentSettlementRequest>())
            .Select(s => (DocumentId: s.DocumentId!.Value, Amount: s.Amount!.Value))
            .ToList();
        var ids = lines.Select(l => l.DocumentId).ToList();
        var facts = ids.Count == 0 ? new Dictionary<int, BankSettlementRules.DocumentFacts>() : ReadFacts(sfera, ids);
        var accountCurrency = account == null ? null : SdkMember.Read(() => account.Waluta?.Symbol, null);

        if (account != null && contractor != null)
        {
            foreach (var line in lines)
            {
                if (!facts.TryGetValue(line.DocumentId, out var document))
                {
                    errors.Add(BankSettlementRules.NotAccessible("documentId", line.DocumentId));
                    continue;
                }

                errors.AddRange(BankSettlementRules.CheckDocument(
                    document, line.Amount, income, contractor.Id, accountCurrency, grantedBranches));
            }
        }

        if (errors.Count > 0)
        {
            return Refused(tag, errors);
        }

        using IOperacjaBankowa operacja = sfera.OperacjeBankowe().Utworz();
        OperacjaBankowa dane = operacja.Dane;
        dane.Wplyw = income;
        if (account != null) dane.Rachunek = account;
        if (contractor != null) dane.Kontrahent = contractor;
        dane.Kwota = request.Amount;
        if (request.PaymentDate is DateTime paymentDate)
        {
            dane.Data = paymentDate.Date;
            dane.DataEfektywna = paymentDate.Date;
        }

        if (reference != null) dane.TNR = reference;

        var currency = SdkMember.Read(() => dane.Waluta?.Symbol, null);
        if (!string.IsNullOrWhiteSpace(request.Currency)
            && !string.Equals(currency, request.Currency.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"currency: the bank account is in {currency ?? "an unknown currency"}, the request says {request.Currency}.");
        }

        // After the contractor, the amount and the date, which Nexo derives the kind and its own VAT amount from; before the
        // settlements, which split the operation's VAT amount over the documents.
        var code = SetVatAmount(dane, request.VatAmount, errors);

        var settled = new List<(int DocumentId, decimal Amount, decimal? RemainingAfter)>();
        IRozrachunek? own = null;
        if (lines.Count > 0 && errors.Count == 0)
        {
            own = Settle(sfera, operacja, lines, settled, errors, tag, logger);
        }

        // After the settlements: each one rewrote the title from the settled documents.
        if (!string.IsNullOrWhiteSpace(request.Title)) dane.Tytul = request.Title;

        if (errors.Count > 0)
        {
            return Refused(tag, errors, code);
        }

        if (request.DryRun)
        {
            // What Nexo already holds against the operation; the checks it runs only in Zapisz() do not run here.
            var pending = SdkErrors.Of(operacja);
            if (pending.Count > 0)
            {
                var refused = new Outcome { Message = $"Dry run: Nexo reports errors on the {tag}; nothing was saved" };
                refused.Errors.AddRange(pending);
                return refused;
            }

            var planned = settled
                .Select(s => new PlannedSettlement(
                    s.DocumentId,
                    facts[s.DocumentId].Symbol,
                    facts[s.DocumentId].Number,
                    s.Amount,
                    s.RemainingAfter))
                .ToList();
            var preview = Preview(dane, income, planned, Unsettled(own, dane));
            preview.NexoMessages = SdkErrors.Notes(operacja);
            var checkedOnly = new Outcome
            {
                DryRun = true,
                Message = $"Dry run: the {tag} passes every check; nothing was saved",
                Preview = preview,
            };
            checkedOnly.Planned.AddRange(planned);
            checkedOnly.NexoMessages.AddRange(preview.NexoMessages);
            return checkedOnly;
        }

        var notes = SdkErrors.Notes(operacja);
        if (!operacja.Zapisz())
        {
            var refused = new Outcome { Message = $"Nexo refused the {tag}; nothing saved" };
            refused.Errors.AddRange(SdkErrors.Of(operacja));
            if (refused.Errors.Count == 0)
            {
                refused.Errors.Add("Nexo refused the save without naming a reason");
            }

            return refused;
        }

        logger.LogInformation("[{Tag}] Created bank operation {Id}, {Amount} settling {Count} document(s)",
            tag, dane.Id, request.Amount.ToString("0.00", CultureInfo.InvariantCulture), settled.Count);
        var created = new Outcome { OperationId = dane.Id, Message = $"Bank operation {tag} created successfully" };
        created.NexoMessages.AddRange(notes);
        return created;
    }

    /// <summary>
    /// Sets the request's VAT amount on a split payment. Adds an error, and returns the refusal's code when it has one, for
    /// a split payment without it, whatever Nexo put there itself, and for a VAT amount on any other operation.
    /// </summary>
    public static string? SetVatAmount(OperacjaBankowa operation, decimal? vatAmount, List<string> errors)
    {
        var tag = BankSettlementRules.Tag(operation.Wplyw);
        if (!operation.JestPodzielonaPlatnoscia())
        {
            if (vatAmount.HasValue)
            {
                errors.Add($"vatAmount: only for a split payment (podzielona płatność); Nexo does not make this {tag} one " +
                           "(the contractor's default kind of bank operation decides).");
            }

            return null;
        }

        if (vatAmount == null)
        {
            errors.Add($"vatAmount: required, Nexo makes this {tag} a split payment (podzielona płatność); send the VAT part " +
                       "of the amount.");
            return BankSettlementRules.VatAmountRequired;
        }

        operation.KwotaVAT = vatAmount;
        return null;
    }

    /// <summary>
    /// Settles the existing bank operation <paramref name="operationId"/> with the request's documents; saves unless
    /// <see cref="SettleBankOperationRequest.DryRun"/>. The request has passed
    /// <see cref="BankSettlementRules.CheckOperationRequest"/>. The operation's <c>TNR</c>, title and statement data stay
    /// as they are; a contractor is set only on an operation that has none.
    /// </summary>
    public static Outcome SettleExisting(
        Uchwyt sfera,
        int operationId,
        SettleBankOperationRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var operation = ReadOperation(sfera, operationId);
        if (operation == null)
        {
            return new Outcome { NotFound = true, Message = $"Bank operation with ID {operationId} not found" };
        }

        var tag = BankSettlementRules.Tag(operation.Income);
        var reference = request.ExternalReference;
        if (reference != null)
        {
            var used = FindSettlementReference(sfera, reference);
            if (used.Count > 0)
            {
                return new Outcome
                {
                    UsedReference = used,
                    Message = $"externalReference '{reference}' is already used ({string.Join("; ", used)}); nothing saved",
                };
            }
        }

        var errors = new List<string>();
        var contractor = ResolveContractor(sfera, request.ContractorId, request.ContractorNIP, errors);
        var named = request.ContractorId.HasValue || !string.IsNullOrWhiteSpace(request.ContractorNIP);
        var lines = request.Settlements!
            .Select(s => (DocumentId: s.DocumentId!.Value, Amount: s.Amount!.Value))
            .ToList();
        var facts = ReadFacts(sfera, lines.Select(l => l.DocumentId).ToList());

        int? contractorId = null;
        var assign = false;
        if (!named || contractor != null)
        {
            var checkedOperation = BankSettlementRules.CheckOperation(operation, lines.Sum(l => l.Amount), contractor?.Id);
            errors.AddRange(checkedOperation.Errors);
            contractorId = checkedOperation.ContractorId;
            assign = checkedOperation.Assign;
        }

        foreach (var line in lines)
        {
            if (!facts.TryGetValue(line.DocumentId, out var document))
            {
                errors.Add(BankSettlementRules.NotAccessible("documentId", line.DocumentId));
                continue;
            }

            if (contractorId is int payer)
            {
                errors.AddRange(BankSettlementRules.CheckDocument(
                    document, line.Amount, operation.Income, payer, operation.Currency, grantedBranches));
            }
        }

        if (errors.Count > 0)
        {
            return Refused(tag, errors);
        }

        using IOperacjaBankowa operacja = sfera.OperacjeBankowe().Znajdz(o => o.Id == operationId);
        if (operacja == null)
        {
            return new Outcome { NotFound = true, Message = $"Bank operation with ID {operationId} not found" };
        }

        OperacjaBankowa dane = operacja.Dane;
        // Before the settlement is opened: it wires AspektTytulemNaPodstawieRozliczen, and each settlement then rewrites
        // the title from the settled documents (TytulemStringBuilder.Build), replacing the statement's.
        var title = dane.Tytul;
        if (assign) dane.Kontrahent = contractor;

        var settled = new List<(int DocumentId, decimal Amount, decimal? RemainingAfter)>();
        var own = Settle(sfera, operacja, lines, settled, errors, tag, logger);
        if (!string.Equals(dane.Tytul, title, StringComparison.Ordinal)) dane.Tytul = title;

        if (own != null && assign)
        {
            var payerId = SdkMember.Read<int?>(() => own.Dane.Podmiot?.Id, null);
            if (payerId != contractor!.Id)
            {
                errors.Add($"contractor: Nexo did not carry contractor {contractor.Id} to the {tag}'s settlement " +
                           $"(its payer is {payerId?.ToString(CultureInfo.InvariantCulture) ?? "none"}); assign it in Subiekt and retry.");
            }
        }

        if (own != null && reference != null && errors.Count == 0)
        {
            var session = own.SesjaRozliczeniowa;
            if (session == null) errors.Add("externalReference: Nexo opened no settlement session to hold it.");
            else session.Dane.Opis = reference;
        }

        if (errors.Count > 0)
        {
            return Refused(tag, errors);
        }

        if (request.DryRun)
        {
            var pending = SdkErrors.Of(operacja);
            if (pending.Count > 0)
            {
                var refused = new Outcome { Message = $"Dry run: Nexo reports errors on the {tag}; nothing was saved" };
                refused.Errors.AddRange(pending);
                return refused;
            }

            var planned = settled
                .Select(s => new PlannedSettlement(
                    s.DocumentId, facts[s.DocumentId].Symbol, facts[s.DocumentId].Number, s.Amount, s.RemainingAfter))
                .ToList();
            // What Nexo holds now, read in SQL (nothing saved), with this request's settlements added.
            var preview = BankOperationReader.Get(sfera, operationId);
            if (preview != null)
            {
                preview.SettledDocuments.AddRange(planned.Select(Planned));
                preview.UnsettledAmount = Unsettled(own, dane);
                if (assign)
                {
                    preview.ContractorId = contractor!.Id;
                    preview.ContractorName = SdkMember.Text(() => contractor.NazwaSkrocona);
                    preview.ContractorNIP = SdkMember.Text(() => contractor.NIP);
                }
            }

            var notes = SdkErrors.Notes(operacja);
            if (preview != null) preview.NexoMessages = notes;

            var checkedOnly = new Outcome
            {
                DryRun = true,
                Message = $"Dry run: the settlement of {tag} {operationId} passes every check; nothing was saved",
                Preview = preview,
            };
            checkedOnly.Planned.AddRange(planned);
            checkedOnly.NexoMessages.AddRange(notes);
            return checkedOnly;
        }

        var saveNotes = SdkErrors.Notes(operacja);
        if (!operacja.Zapisz())
        {
            var refused = new Outcome { Message = $"Nexo refused the settlement of {tag} {operationId}; nothing saved" };
            refused.Errors.AddRange(SdkErrors.Of(operacja));
            if (refused.Errors.Count == 0)
            {
                refused.Errors.Add("Nexo refused the save without naming a reason");
            }

            return refused;
        }

        logger.LogInformation("[{Tag}] Settled bank operation {Id} with {Count} document(s), {Amount}",
            tag, operationId, settled.Count, settled.Sum(s => s.Amount).ToString("0.00", CultureInfo.InvariantCulture));
        var settledOutcome = new Outcome
        {
            OperationId = operationId,
            Message = $"Bank operation {tag} {operationId} settled with {settled.Count} document(s)",
        };
        settledOutcome.NexoMessages.AddRange(saveNotes);
        return settledOutcome;
    }

    /// <summary>
    /// Where a settlement reference is already used: a compensation (<c>Kompensata.Opis</c>) or a settlement session
    /// (<c>SesjaRozliczeniowa.Opis</c>) and the payments and documents it settled. Empty when nowhere. The collation may
    /// ignore case. Throws when the search fails, so a failed search is never read as "unused".
    /// </summary>
    internal static List<string> FindSettlementReference(Uchwyt sfera, string reference)
    {
        var used = sfera.Kompensaty().Dane.Wszystkie()
            .Where(k => k.Opis == reference)
            .OrderBy(k => k.Id)
            .Select(k => new { k.Id, Number = k.Sygnatura.PelnaSygnatura })
            .Take(ReferenceLimit)
            .ToList()
            .Select(k => $"compensation {k.Id} ({k.Number})")
            .ToList();

        var sessionIds = sfera.SesjeRozliczeniowe().Dane.Wszystkie()
            .Where(s => s.Opis == reference)
            .OrderBy(s => s.Id)
            .Select(s => s.Id)
            .Take(ReferenceLimit)
            .ToList();
        if (sessionIds.Count == 0) return used;

        var parties = sfera.SesjeRozliczeniowe().Dane.Wszystkie()
            .Where(s => sessionIds.Contains(s.Id))
            .SelectMany(s => s.Rozliczenia
                .SelectMany(r => r.Pozycje)
                .Select(p => new SessionPartyRow
                {
                    SessionId = s.Id,
                    PaymentId = p.PozycjaHarmonogramuRozrachunku.Rozrachunek.PrzeplywFinansowy == null
                        ? (int?)null
                        : p.PozycjaHarmonogramuRozrachunku.Rozrachunek.PrzeplywFinansowy.Id,
                    DocumentId = p.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument == null
                        ? (int?)null
                        : p.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument.Id,
                }))
            .ToList();

        foreach (var sessionId in sessionIds)
        {
            var mine = parties.Where(p => p.SessionId == sessionId).ToList();
            var payments = mine.Where(p => p.PaymentId.HasValue).Select(p => p.PaymentId!.Value).Distinct().OrderBy(i => i).ToList();
            var documents = mine.Where(p => p.DocumentId.HasValue).Select(p => p.DocumentId!.Value).Distinct().OrderBy(i => i).ToList();
            var described = new List<string>();
            if (payments.Count > 0) described.Add($"payment {string.Join(", ", payments)}");
            if (documents.Count > 0) described.Add($"documents {string.Join(", ", documents)}");
            used.Add(described.Count == 0
                ? $"settlement session {sessionId}"
                : $"settlement session {sessionId}: {string.Join("; ", described)}");
        }

        return used;
    }

    /// <summary>What <see cref="BankSettlementRules.CheckOperation"/> needs of an existing operation, read in SQL.</summary>
    private static BankSettlementRules.OperationFacts? ReadOperation(Uchwyt sfera, int id)
    {
        var row = sfera.OperacjeBankowe().Dane.Wszystkie()
            .Where(o => o.Id == id)
            .Select(o => new OperationRow
            {
                Id = o.Id,
                Income = o.Wplyw,
                Amount = o.Kwota,
                Currency = o.Waluta == null ? null : o.Waluta.Symbol,
                ContractorId = o.Kontrahent == null ? (int?)null : o.Kontrahent.Id,
                ContractorName = o.Kontrahent == null ? null : o.Kontrahent.NazwaSkrocona,
                Remaining = o.Rozrachunek == null ? (decimal?)null : o.Rozrachunek.KwotaPozostala,
                Installments = o.Rozrachunek == null ? 0 : o.Rozrachunek.Pozycje.Count(),
            })
            .FirstOrDefault();
        return row == null
            ? null
            : new BankSettlementRules.OperationFacts(
                row.Id, row.Income, row.Amount, row.Currency, row.ContractorId, row.ContractorName, row.Remaining,
                row.Installments);
    }

    /// <summary>
    /// The bank operations whose <c>TNR</c> is <paramref name="reference"/>, by id. The collation may ignore case, so a
    /// reference that differs only in case is a conflict too. Throws when the search fails.
    /// </summary>
    public static List<int> FindByReference(Uchwyt sfera, string reference) =>
        sfera.OperacjeBankowe().Dane.Wszystkie()
            .Where(o => o.TNR == reference)
            .OrderBy(o => o.Id)
            .Select(o => o.Id)
            .Take(ReferenceLimit)
            .ToList();

    /// <summary>Settles each line against the operation's own settlement; returns it (null when Nexo made none).</summary>
    private static IRozrachunek? Settle(
        Uchwyt sfera,
        IOperacjaBankowa operacja,
        List<(int DocumentId, decimal Amount)> lines,
        List<(int DocumentId, decimal Amount, decimal? RemainingAfter)> settled,
        List<string> errors,
        string tag,
        ILogger logger)
    {
        if (!operacja.Rozrachunkowa)
        {
            operacja.Rozrachunkowa = true;
        }

        IRozrachunek? own = operacja.Rozrachunek;
        if (own == null)
        {
            errors.Add($"Nexo created no settlement (rozrachunek) for the {tag}, so it cannot settle documents.");
            return null;
        }

        // These entities are only read. Rozlicz loads the document's settlement again by id into the operation's own
        // unit of work (KoordynatorSesjiRozliczeniowej.WczytajRozrachunek → UnitOfWorkUtils.FindObject →
        // IBusinessObject.Load) and settles that copy, so an unsaved operation (dry run, refusal) changes nothing outside
        // itself: disposing it disposes that unit of work and unlocks the copy (BusinessObject.DoDispose → Unlock).
        var ids = lines.Select(l => l.DocumentId).ToList();
        var documents = sfera.Dokumenty().Dane.Wszystkie().Where(d => ids.Contains(d.Id)).ToList().ToDictionary(d => d.Id);
        foreach (var (documentId, amount) in lines)
        {
            Rozrachunek? settlement = documents.TryGetValue(documentId, out var document) ? document.Rozrachunek : null;
            if (settlement == null)
            {
                errors.Add($"documentId {documentId}: Nexo holds no settlement (rozrachunek) for it.");
                continue;
            }

            try
            {
                Rozliczenie rozliczenie = own.Rozlicz(settlement, amount);
                settled.Add((documentId, amount, RemainingAfter(rozliczenie, settlement.Id)));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                // Rozlicz's own refusals (RozliczenieRozrachunekWieloratowy, RozliczenieRozrachunkowWRoznychWalutach, ...).
                logger.LogWarning(ex, "[{Tag}] Nexo refused to settle document {DocumentId}", tag, documentId);
                errors.Add($"documentId {documentId}: Nexo refused the settlement: {SdkRejection.Text(ex)}");
            }
        }

        return own;
    }

    /// <summary>What is left to settle on the operation in memory: its settlement's open balance, else its amount.</summary>
    private static decimal? Unsettled(IRozrachunek? own, OperacjaBankowa dane) =>
        own == null ? dane.Kwota : SdkMember.Read<decimal?>(() => own.Dane.KwotaPozostala, null);

    /// <summary>
    /// The document's open balance after <paramref name="rozliczenie"/>, read from the copy of its settlement that Nexo
    /// settled in the operation's unit of work (the instalment's <c>KwotaPozostala</c> updates the header's through
    /// <c>RozrachunekBO.KwotaPozostalaOfPozycjaHarmonogramuRozrachunkuChanged</c>). The caller's entity keeps the balance
    /// from before.
    /// </summary>
    internal static decimal? RemainingAfter(Rozliczenie rozliczenie, int settlementId) =>
        SdkMember.Read<decimal?>(
            () => rozliczenie.Pozycje
                .Select(p => p.PozycjaHarmonogramuRozrachunku?.Rozrachunek)
                .FirstOrDefault(r => r != null && r.Id == settlementId)?.KwotaPozostala,
            null);

    /// <summary>
    /// One SQL query for the documents to settle: what <see cref="BankSettlementRules.CheckDocument"/> needs, read from the
    /// database: entities the shared context loaded earlier keep the values they had then, e.g. before a later save.
    /// </summary>
    internal static Dictionary<int, BankSettlementRules.DocumentFacts> ReadFacts(Uchwyt sfera, List<int> ids) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => ids.Contains(d.Id))
            .Select(d => new FactsRow
            {
                Id = d.Id,
                Symbol = d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Canceled = d.StatusDokumentu != null && d.StatusDokumentu.Uniewazniony,
                SettlementId = d.Rozrachunek == null ? (int?)null : d.Rozrachunek.Id,
                SettlementType = d.Rozrachunek == null ? (byte?)null : d.Rozrachunek.Typ,
                PayerId = d.Rozrachunek == null || d.Rozrachunek.Podmiot == null ? (int?)null : d.Rozrachunek.Podmiot.Id,
                PayerName = d.Rozrachunek == null || d.Rozrachunek.Podmiot == null ? null : d.Rozrachunek.Podmiot.NazwaSkrocona,
                Remaining = d.Rozrachunek == null ? 0m : d.Rozrachunek.KwotaPozostala,
                Installments = d.Rozrachunek == null ? 0 : d.Rozrachunek.Pozycje.Count(),
                Currency = d.Rozrachunek == null || d.Rozrachunek.Waluta == null ? null : d.Rozrachunek.Waluta.Symbol,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                Arose = d.Rozrachunek == null ? (DateTime?)null : d.Rozrachunek.DataPowstania,
            })
            .ToList()
            .ToDictionary(
                r => r.Id,
                r => new BankSettlementRules.DocumentFacts(
                    r.Id, r.Symbol, r.Number, r.Canceled, r.SettlementId, r.SettlementType, r.PayerId, r.PayerName,
                    r.Remaining, r.Installments, r.Currency, OrganizationUnits.Symbol(r.Branch), r.Arose));

    /// <summary>
    /// The company's own bank account (<c>Wlasciciel</c> is <c>PodmiotMojaFirma</c>) by id, or by
    /// <c>bankAccountSymbol</c>: its name (<c>Nazwa</c>; a Nexo bank account has no symbol) or its number with or without
    /// separators. Several matches refuse; no account named leaves Nexo's default (<c>PodmiotMojaFirma.RachunekPodstawowy</c>,
    /// <c>OperacjaBankowaBO.NewInitializing</c>), which only an unsettled operation may use.
    /// </summary>
    private static RachunekBankowy? ResolveAccount(Uchwyt sfera, CreatePaymentRequest request, List<string> errors)
    {
        // The query shape Nexo uses itself (OperacjaBankowaBO.NewInitializing: Podmioty OfType<PodmiotMojaFirma>).
        var companyIds = sfera.Podmioty().Dane.Wszystkie().OfType<PodmiotMojaFirma>().Select(p => p.Id).ToList();
        var own = sfera.RachunkiBankowe().Dane.Wszystkie()
            .Where(r => r.Wlasciciel != null && companyIds.Contains(r.Wlasciciel.Id));
        RachunekBankowy? account;
        if (request.BankAccountId is int accountId)
        {
            account = own.FirstOrDefault(r => r.Id == accountId);
            if (account == null)
            {
                errors.Add($"bankAccountId: the company has no bank account {accountId}.");
                return null;
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.BankAccountSymbol))
        {
            var key = request.BankAccountSymbol.Trim();
            var digits = new string(key.Where(char.IsLetterOrDigit).ToArray());
            var byDigits = digits.Length > 0;
            var matches = own
                .Where(r => r.Nazwa == key || r.Numer == key || (byDigits && r.NumerBezSeparatorow == digits))
                .OrderBy(r => r.Id)
                .Take(3)
                .ToList();
            if (matches.Count != 1)
            {
                errors.Add(matches.Count == 0
                    ? $"bankAccountSymbol: the company has no bank account named or numbered '{key}'."
                    : $"bankAccountSymbol: '{key}' matches bank accounts {string.Join(", ", matches.Select(r => r.Id))}; send bankAccountId.");
                return null;
            }

            account = matches[0];
        }
        else
        {
            return null;
        }

        if (!account.Aktywny)
        {
            errors.Add($"bank account {account.Id} ({account.Nazwa}) is inactive.");
        }

        if (!account.DozwoloneReczneDodawanieOperacji)
        {
            errors.Add($"bank account {account.Id} ({account.Nazwa}) takes operations only from a statement import.");
        }

        return account;
    }

    /// <summary>
    /// The contractor by id, or the one with the NIP (<see cref="CustomerReader.ContractorByNip"/>: compared normalised; the
    /// only card, or the only active one of several); null when neither is sent.
    /// </summary>
    private static Podmiot? ResolveContractor(Uchwyt sfera, int? id, string? nip, List<string> errors)
    {
        var podmioty = sfera.Podmioty().Dane.Wszystkie();
        if (id is int contractorId)
        {
            var byId = podmioty.FirstOrDefault(p => p.Id == contractorId);
            if (byId == null) errors.Add($"contractorId: contractor {contractorId} not found.");
            return byId;
        }

        if (string.IsNullOrWhiteSpace(nip)) return null;

        return CustomerReader.ContractorByNip(sfera, nip, "contractorNIP", "contractorId", errors);
    }

    /// <summary>The unsaved operation as Nexo holds it in memory: what <c>POST</c> would create, without an id.</summary>
    private static PaymentDto Preview(OperacjaBankowa dane, bool income, List<PlannedSettlement> planned, decimal? unsettled)
    {
        var account = SdkMember.Read(() => dane.Rachunek, null);
        var contractor = SdkMember.Read(() => dane.Kontrahent, null);
        return new PaymentDto
        {
            Type = income ? PaymentType.BP : PaymentType.BW,
            PaymentDate = SdkMember.Read(() => dane.DataEfektywna ?? dane.Data, (DateTime?)null),
            ContractorId = contractor?.Id,
            ContractorName = contractor == null ? null : SdkMember.Text(() => contractor.NazwaSkrocona),
            ContractorNIP = contractor == null ? null : SdkMember.Text(() => contractor.NIP),
            Amount = dane.Kwota,
            VatAmount = dane.KwotaVAT,
            Currency = SdkMember.Read(() => dane.Waluta?.Symbol, null),
            BankAccountId = account?.Id,
            BankAccountSymbol = account == null ? null : SdkMember.Text(() => account.Nazwa),
            BankAccountName = account == null ? null : SdkMember.Text(() => account.Nazwa),
            BankAccountNumber = account == null ? null : SdkMember.Text(() => account.Numer),
            Title = SdkMember.Text(() => dane.Tytul),
            ExternalReference = string.IsNullOrEmpty(dane.TNR) ? null : dane.TNR,
            UnsettledAmount = unsettled,
            Source = BankOperationReader.SourceName(dane.ZrodloOperacji),
            SettledDocuments = planned.Select(Planned).ToList(),
        };
    }

    private static SettledDocumentDto Planned(PlannedSettlement planned) => new()
    {
        DocumentId = planned.DocumentId,
        DocumentNumber = planned.Number,
        DocumentSymbol = planned.Symbol,
        SettledAmount = planned.Amount,
        RemainingAmount = planned.RemainingAfter,
    };

    private static Outcome Refused(string tag, List<string> errors, string? code = null)
    {
        var refused = new Outcome { Message = $"The {tag} was not saved", Code = code };
        refused.Errors.AddRange(errors);
        return refused;
    }

    /// <summary>Raw values of one document to settle, read in SQL.</summary>
    private sealed class FactsRow
    {
        public int Id { get; set; }
        public string? Symbol { get; set; }
        public string? Number { get; set; }
        public bool Canceled { get; set; }
        public int? SettlementId { get; set; }
        public byte? SettlementType { get; set; }
        public int? PayerId { get; set; }
        public string? PayerName { get; set; }
        public decimal Remaining { get; set; }
        public int Installments { get; set; }
        public string? Currency { get; set; }
        public string? Branch { get; set; }
        public DateTime? Arose { get; set; }
    }

    /// <summary>Raw values of one existing bank operation, read in SQL.</summary>
    private sealed class OperationRow
    {
        public int Id { get; set; }
        public bool Income { get; set; }
        public decimal Amount { get; set; }
        public string? Currency { get; set; }
        public int? ContractorId { get; set; }
        public string? ContractorName { get; set; }
        public decimal? Remaining { get; set; }
        public int Installments { get; set; }
    }

    /// <summary>One party of a settlement session, read in SQL.</summary>
    private sealed class SessionPartyRow
    {
        public int SessionId { get; set; }
        public int? PaymentId { get; set; }
        public int? DocumentId { get; set; }
    }
}
