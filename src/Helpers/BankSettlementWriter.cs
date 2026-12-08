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
/// the documents the request names against it before the one <c>Zapisz()</c>. Every check runs before anything is
/// saved; any refusal saves nothing.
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
/// so a requested title is set after the last one.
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

        /// <summary>The saved operation.</summary>
        public int? OperationId { get; init; }

        /// <summary>The operations that already carry the request's <c>externalReference</c> (nothing saved).</summary>
        public IReadOnlyList<int> ExistingOperationIds { get; init; } = Array.Empty<int>();

        /// <summary>A dry run's settlements.</summary>
        public List<PlannedSettlement> Planned { get; } = new();

        /// <summary>A dry run: the operation as Nexo held it before it was discarded (no id), with <see cref="Planned"/>.</summary>
        public PaymentDto? Preview { get; init; }

        public bool Conflict => ExistingOperationIds.Count > 0;
        public bool Success => !Conflict && (DryRun || OperationId.HasValue) && Errors.Count == 0;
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
        var contractor = ResolveContractor(sfera, request, errors);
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
                    errors.Add($"documentId {line.DocumentId}: not found.");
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

        var settled = new List<(int DocumentId, decimal Amount, decimal? RemainingAfter)>();
        if (lines.Count > 0 && errors.Count == 0)
        {
            Settle(sfera, operacja, lines, settled, errors, tag, logger);
        }

        // After the settlements: each one rewrote the title from the settled documents.
        if (!string.IsNullOrWhiteSpace(request.Title)) dane.Tytul = request.Title;

        if (errors.Count > 0)
        {
            return Refused(tag, errors);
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
            var checkedOnly = new Outcome
            {
                DryRun = true,
                Message = $"Dry run: the {tag} passes every check; nothing was saved",
                Preview = Preview(dane, income, planned),
            };
            checkedOnly.Planned.AddRange(planned);
            return checkedOnly;
        }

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
        return new Outcome { OperationId = dane.Id, Message = $"Bank operation {tag} created successfully" };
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

    private static void Settle(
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
            return;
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
                errors.Add($"documentId {documentId}: Nexo refused the settlement: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// The document's open balance after <paramref name="rozliczenie"/>, read from the copy of its settlement that Nexo
    /// settled in the operation's unit of work (the instalment's <c>KwotaPozostala</c> updates the header's through
    /// <c>RozrachunekBO.KwotaPozostalaOfPozycjaHarmonogramuRozrachunkuChanged</c>). The caller's entity keeps the balance
    /// from before.
    /// </summary>
    private static decimal? RemainingAfter(Rozliczenie rozliczenie, int settlementId) =>
        SdkMember.Read<decimal?>(
            () => rozliczenie.Pozycje
                .Select(p => p.PozycjaHarmonogramuRozrachunku?.Rozrachunek)
                .FirstOrDefault(r => r != null && r.Id == settlementId)?.KwotaPozostala,
            null);

    /// <summary>
    /// One SQL query for the documents to settle: what <see cref="BankSettlementRules.CheckDocument"/> needs, read from the
    /// database: entities the shared context loaded earlier keep the values they had then, e.g. before a later save.
    /// </summary>
    private static Dictionary<int, BankSettlementRules.DocumentFacts> ReadFacts(Uchwyt sfera, List<int> ids) =>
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
            })
            .ToList()
            .ToDictionary(
                r => r.Id,
                r => new BankSettlementRules.DocumentFacts(
                    r.Id, r.Symbol, r.Number, r.Canceled, r.SettlementId, r.SettlementType, r.PayerId, r.PayerName,
                    r.Remaining, r.Installments, r.Currency, OrganizationUnits.Symbol(r.Branch)));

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

    /// <summary>The contractor by id, or the single one with the NIP (raw or without separators).</summary>
    private static Podmiot? ResolveContractor(Uchwyt sfera, CreatePaymentRequest request, List<string> errors)
    {
        var podmioty = sfera.Podmioty().Dane.Wszystkie();
        if (request.ContractorId is int contractorId)
        {
            var byId = podmioty.FirstOrDefault(p => p.Id == contractorId);
            if (byId == null) errors.Add($"contractorId: contractor {contractorId} not found.");
            return byId;
        }

        if (string.IsNullOrWhiteSpace(request.ContractorNIP)) return null;

        var raw = request.ContractorNIP.Trim();
        var compact = new string(raw.Where(char.IsLetterOrDigit).ToArray());
        var matches = podmioty.Where(p => p.NIP == raw || p.NIP == compact).OrderBy(p => p.Id).Take(3).ToList();
        if (matches.Count == 1) return matches[0];

        errors.Add(matches.Count == 0
            ? $"contractorNIP: no contractor with NIP {raw}."
            : $"contractorNIP: NIP {raw} belongs to several contractors ({string.Join(", ", matches.Select(p => p.Id))}); send contractorId.");
        return null;
    }

    /// <summary>The unsaved operation as Nexo holds it in memory: what <c>POST</c> would create, without an id.</summary>
    private static PaymentDto Preview(OperacjaBankowa dane, bool income, List<PlannedSettlement> planned)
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
            Currency = SdkMember.Read(() => dane.Waluta?.Symbol, null),
            BankAccountId = account?.Id,
            BankAccountSymbol = account == null ? null : SdkMember.Text(() => account.Nazwa),
            BankAccountName = account == null ? null : SdkMember.Text(() => account.Nazwa),
            BankAccountNumber = account == null ? null : SdkMember.Text(() => account.Numer),
            Title = SdkMember.Text(() => dane.Tytul),
            ExternalReference = string.IsNullOrEmpty(dane.TNR) ? null : dane.TNR,
            SettledDocuments = planned.Select(p => new SettledDocumentDto
            {
                DocumentId = p.DocumentId,
                DocumentNumber = p.Number,
                DocumentSymbol = p.Symbol,
                SettledAmount = p.Amount,
                RemainingAmount = p.RemainingAfter,
            }).ToList(),
        };
    }

    private static Outcome Refused(string tag, List<string> errors)
    {
        var refused = new Outcome { Message = $"The {tag} was not saved" };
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
    }
}
