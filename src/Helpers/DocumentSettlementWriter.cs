using System.Globalization;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Rozrachunki;
using InsERT.Moria.Sfera;
using InsERT.Moria.Waluty;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Settles existing documents against each other (<c>POST /api/payments/settlements</c>): one pair
/// (<see cref="BankSettlementRules.CheckPair"/>), or one compensation of several documents
/// (<see cref="BankSettlementRules.CheckCompensation"/>). Every check runs before anything is created; any refusal saves
/// nothing.
/// </summary>
/// <remarks>
/// <para>
/// An FS or KFS with an FZ or KFZ of the same contractor, or any number of them, is a compensation, Nexo's own numbered
/// document, built as Subiekt's "Rozlicz kompensatą" builds it (<c>KompensatyCommandsHandler.RozliczKompensata</c>):
/// <c>sfera.Kompensaty().Utworz()</c> (<c>IKompensata</c>, entity <c>Kompensata</c>), <c>Podmiot</c>, the two sides'
/// currencies <c>WalutaNaleznosci</c> and <c>WalutaZobowiazan</c> (the documents' <c>Rozrachunek.Waluta</c>, as the UI
/// passes them; set only when empty), then <c>DodajPozycjeKompensaty(PozycjaHarmonogramuRozrachunku, decimal)</c> per
/// document (payables first; a proposal, <c>StatusKompensaty.Propozycja</c>, reserving <c>KwotaPropozycjiKompensaty</c>),
/// then <c>DataWystawienia</c>, <c>Opis</c> and <c>Zrealizuj(DateTime)</c>: status <c>Zrealizowana</c>,
/// <c>DataRealizacji</c>, a settlement session dated so, and for each position its own opposite settlement
/// (<c>StworzPrzeciwnyRozrachunek</c>) settled against the document's with <c>RodzajRozliczenia.Kompensata</c>.
/// The currencies come before the positions, unlike in the Subiekt window, because adding a position sets its
/// <c>Kwota</c> and <c>KompensataBO.KwotaOfPozycjaKompensatyChanged</c> → <c>AktualizujWartoscOrazWaluteKompensaty</c>
/// then derives <c>Walutowosc</c> and <c>WalutaWartosci</c> from them; the window leaves that to the save
/// (<c>ChangesSaving</c>), which a dry run never reaches. The bridge never assigns <c>WalutaWartosci</c>,
/// <c>Walutowosc</c>, <c>Wartosc*</c> or <c>Status</c>: their <c>Setting</c>/<c>Changing</c> handlers refuse any caller
/// but <c>KompensataBO</c> itself (<c>RecznaZmianaPolaZabroniona</c>, "Nie można edytować tego pola.").
/// <c>NewInitializing</c> sets the issuer (<c>Wystawil</c>), the numbering and the place of issue. Nexo refuses a
/// position of another contractor (<c>PodmiotKompensowanegoRozrachunkuNiezgodnyZPodmiotemKompensatyBlad</c>),
/// unbalanced sides (<c>BilansowanieKompensatyBlad</c>) and an issue date before a settlement arose
/// (<c>DataWystawieniaWczesniejszaNizRozrachunkiKompensatyBlad</c>).
/// </para>
/// <para>
/// A dry run runs every step but <c>Zapisz()</c>, then Nexo's whole validation (<c>IObiektBiznesowy.MoznaZapisac</c>:
/// <c>ValidateEntireDomain</c>, the compensation and what it changed). What <c>KompensataBO.ChangesSaving</c> checks runs
/// only on a real save: the user's rights to save (<c>SprawdzUprawnieniaPrzyZapisie</c>; <c>Zrealizuj</c> checks its own),
/// the numbering (<c>ObsluzNumeracje</c>), split-payment settlements (<c>WalidujRozrachunkiPlatnosciPodzielonej</c>), the
/// booking document and, when Nexo is set to warn, accounting settlements with non-accounting ones
/// (<c>WalidujRozliczeniaKsiegoweZNieksiegowymi</c>). Its other checks the bridge makes itself before Nexo: the issue date
/// against the positions, one contractor, one currency, balanced sides. A refusal on save saves nothing either. Every
/// refusal names the step Nexo refused (<see cref="BankSettlementRules.RefusedAt"/>).
/// </para>
/// <para>
/// An FS with a KFS, or an FZ with a KFZ, has no document of its own in Nexo: the correction's settlement
/// (<c>IRozrachunki.Znajdz</c> → <c>IRozrachunek</c>) is settled against the other's with
/// <c>IRozliczenie.Rozlicz(Rozrachunek, decimal)</c>, one a receivable and the other a payable (a KFS that lowers its
/// invoice is a payable). Nexo dates it with the later of the two settlements' <c>DataPowstania</c>
/// (<c>SesjaRozliczeniowaBO</c>) and leaves <c>RodzajRozliczenia</c> undefined, as settling in Subiekt's settlement window
/// does; <c>KorektaDokumentuSubiekta</c> is what Nexo writes itself when it settles a correction on save
/// (<c>KoordynatorPlatnosci.RozliczDokumentyPierwotne</c>).
/// </para>
/// <para>
/// <c>externalReference</c> goes to <c>Kompensata.Opis</c>, or to the session's <c>SesjaRozliczeniowa.Opis</c>; one
/// already used by either is refused (<see cref="BankSettlementWriter.FindSettlementReference"/>). Must run on the SDK
/// thread.
/// </para>
/// </remarks>
public static class DocumentSettlementWriter
{
    /// <summary>Result of <see cref="Settle"/>.</summary>
    public sealed class Outcome
    {
        public bool DryRun { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<string> Errors { get; } = new();

        /// <summary>Where the request's <c>externalReference</c> is already used (nothing saved).</summary>
        public IReadOnlyList<string> UsedReference { get; init; } = Array.Empty<string>();

        /// <summary>The settlement: saved (the balances are read back after the save) or, in a dry run, planned.</summary>
        public DocumentPairSettlementDto? Result { get; init; }

        public bool Conflict => UsedReference.Count > 0;
        public bool Success => !Conflict && Result != null && Errors.Count == 0;
    }

    /// <summary>One document of a compensation: what Nexo holds for it, its settlement and the amount offset on it.</summary>
    private sealed record Position(BankSettlementRules.DocumentFacts Facts, Rozrachunek Settlement, decimal Amount);

    /// <summary>
    /// Checks and settles; saves unless <see cref="SettleDocumentsRequest.DryRun"/>. The request has passed
    /// <see cref="BankSettlementRules.CheckDocumentsRequest"/>.
    /// </summary>
    public static Outcome Settle(
        Uchwyt sfera,
        SettleDocumentsRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var reference = request.ExternalReference;
        if (reference != null)
        {
            var used = BankSettlementWriter.FindSettlementReference(sfera, reference);
            if (used.Count > 0)
            {
                // Where it is used names compensations, payments and documents of any branch: a key limited to some
                // branches learns only that it is used.
                if (!CompanyWide(sfera, grantedBranches, logger))
                {
                    used = new List<string> { "another settlement" };
                }

                return new Outcome
                {
                    UsedReference = used,
                    Message = $"externalReference '{reference}' is already used ({string.Join("; ", used)}); nothing saved",
                };
            }
        }

        return BankSettlementRules.IsCompensationOfLines(request)
            ? SettleLines(sfera, request, grantedBranches, logger)
            : SettlePair(sfera, request, grantedBranches, logger);
    }

    private static Outcome SettlePair(
        Uchwyt sfera,
        SettleDocumentsRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var firstId = request.DocumentId!.Value;
        var secondId = request.AgainstDocumentId!.Value;
        var amount = request.Amount!.Value;
        var facts = BankSettlementWriter.ReadFacts(sfera, new List<int> { firstId, secondId });
        var errors = new List<string>();
        if (!facts.TryGetValue(firstId, out var first)) errors.Add(BankSettlementRules.NotAccessible("documentId", firstId));
        if (!facts.TryGetValue(secondId, out var second)) errors.Add(BankSettlementRules.NotAccessible("againstDocumentId", secondId));
        if (errors.Count > 0) return Refused(errors);

        var (pairErrors, kind) = BankSettlementRules.CheckPair(first!, second!, amount, request.Date, grantedBranches);
        if (pairErrors.Count > 0) return Refused(pairErrors);

        // The settlements from the shared context are only read or handed to Nexo, which loads each again by id into the
        // business object's own unit of work (KoordynatorRozrachunku.WczytajRozrachunek) and changes that copy.
        var settlements = Settlements(sfera, new[] { firstId, secondId });
        var firstSettlement = settlements.TryGetValue(firstId, out var a) ? a : null;
        var secondSettlement = settlements.TryGetValue(secondId, out var b) ? b : null;
        if (firstSettlement == null || secondSettlement == null)
        {
            return Refused(new List<string> { "Nexo returned no settlement (rozrachunek) for one of the documents; nothing saved." });
        }

        if (kind != BankSettlementRules.Compensation)
        {
            return SettleCorrection(sfera, request, first!, second!, firstSettlement, secondSettlement, logger);
        }

        if (BankSettlementRules.CheckSystemCurrency(first!.Currency, SystemCurrency(sfera, logger)) is { } wrongCurrency)
        {
            return Refused(new List<string> { $"{BankSettlementRules.Name(first)}, {BankSettlementRules.Name(second!)}: {wrongCurrency}" });
        }

        // The pair in the request's order; which one is the receivable comes from Nexo (CheckPair saw one of each).
        var firstPosition = new Position(first, firstSettlement, amount);
        var secondPosition = new Position(second!, secondSettlement, amount);
        var firstReceivable = first.SettlementType == BankSettlementRules.Receivable;
        return Compensate(
            sfera,
            new[] { firstReceivable ? firstPosition : secondPosition },
            new[] { firstReceivable ? secondPosition : firstPosition },
            new[] { firstPosition, secondPosition },
            amount,
            request,
            logger);
    }

    private static Outcome SettleLines(
        Uchwyt sfera,
        SettleDocumentsRequest request,
        IReadOnlyCollection<string> grantedBranches,
        ILogger logger)
    {
        var receivableLines = request.Receivables!;
        var payableLines = request.Payables!;
        var ids = receivableLines.Concat(payableLines).Select(l => l.DocumentId!.Value).ToList();
        var facts = BankSettlementWriter.ReadFacts(sfera, ids);

        var errors = new List<string>();
        List<BankSettlementRules.CompensationLine> Lines(List<CompensationLineRequest> lines, string field)
        {
            var found = new List<BankSettlementRules.CompensationLine>();
            for (var i = 0; i < lines.Count; i++)
            {
                var id = lines[i].DocumentId!.Value;
                if (facts.TryGetValue(id, out var document)) found.Add(new(document, lines[i].Amount!.Value, $"{field}[{i}]"));
                else errors.Add(BankSettlementRules.NotAccessible($"{field}[{i}].documentId", id));
            }

            return found;
        }

        var receivables = Lines(receivableLines, "receivables");
        var payables = Lines(payableLines, "payables");
        if (errors.Count > 0) return Refused(errors);

        var checks = BankSettlementRules.CheckCompensation(
            receivables, payables, request.Date!.Value, grantedBranches, SystemCurrency(sfera, logger));
        if (checks.Count > 0) return Refused(checks);

        var settlements = Settlements(sfera, ids);
        var missing = ids.Where(id => !settlements.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            return Refused(new List<string> { $"Nexo returned no settlement (rozrachunek) for documents {string.Join(", ", missing)}; nothing saved." });
        }

        Position ToPosition(BankSettlementRules.CompensationLine line) =>
            new(line.Document, settlements[line.Document.Id], line.Amount);
        var receivablePositions = receivables.Select(ToPosition).ToList();
        var payablePositions = payables.Select(ToPosition).ToList();
        return Compensate(
            sfera,
            receivablePositions,
            payablePositions,
            receivablePositions.Concat(payablePositions).ToList(),
            receivables.Sum(l => l.Amount),
            request,
            logger);
    }

    /// <summary>
    /// The documents' settlements (<c>Dokument.Rozrachunek</c>) from the shared context, by document id. They are only
    /// read or handed to Nexo, which loads each again by id into the business object's own unit of work
    /// (<c>KoordynatorRozrachunku.WczytajRozrachunek</c>) and changes that copy.
    /// </summary>
    private static Dictionary<int, Rozrachunek> Settlements(Uchwyt sfera, IReadOnlyCollection<int> documentIds)
    {
        var ids = documentIds.Distinct().ToList();
        return sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => ids.Contains(d.Id))
            .ToList()
            .Where(d => d.Rozrachunek != null)
            .ToDictionary(d => d.Id, d => d.Rozrachunek);
    }

    /// <summary>
    /// Whether the API key acts for the whole company: no branch limit, or every unit Nexo lists granted
    /// (<see cref="RequestBranch.CoversCompany"/>). False when the units cannot be read.
    /// </summary>
    private static bool CompanyWide(Uchwyt sfera, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        if (grantedBranches.Count == 0) return true;
        try
        {
            var units = OrganizationUnits.ReadAll(sfera).Select(u => u.Symbol).ToList();
            return RequestBranch.CoversCompany(grantedBranches, units, out _);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[Settlement] Could not read the company's branches; the reference's use is not detailed");
            return false;
        }
    }

    /// <summary>
    /// The system currency's symbol (<c>IParametryWalut.WalutaSystemowa</c>, resolved as InsERT's own SDK example
    /// <c>DodatkowyRachunekBankowyDlaVat</c> does), or null when Nexo does not give it; Nexo's own check then decides.
    /// </summary>
    private static string? SystemCurrency(Uchwyt sfera, ILogger logger)
    {
        try
        {
            return sfera.PodajObiektTypu<IParametryWalut>().WalutaSystemowa?.Symbol;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[Compensation] Could not read the system currency; Nexo checks the compensation's currency itself");
            return null;
        }
    }

    /// <summary>
    /// Sets a side currency of a new compensation only when Nexo holds none (<see cref="BankSettlementRules.PlanCurrency"/>):
    /// the refusal when it holds another, else null.
    /// </summary>
    private static string? SetCurrency(string field, Waluta? held, Waluta wanted, Action<Waluta> set)
    {
        switch (BankSettlementRules.PlanCurrency(held == null ? null : held.Symbol ?? string.Empty, wanted.Symbol))
        {
            case BankSettlementRules.CurrencyAction.Set:
                set(wanted);
                return null;
            case BankSettlementRules.CurrencyAction.Keep:
                return null;
            default:
                return BankSettlementRules.CurrencyClash(field, held?.Symbol, wanted.Symbol);
        }
    }

    /// <summary>
    /// Whether <paramref name="ex"/> is Nexo refusing a step: a business rule (<see cref="InvalidOperationException"/>, as
    /// <c>RecznaZmianaPolaZabroniona</c>), a bad argument, or a missing right (<c>CheckpointException</c>, from
    /// <c>BusinessObject.Checkpoint</c>, as in <c>Zrealizuj</c>). Anything else is the bridge's error (500).
    /// </summary>
    private static bool IsRefusal(Exception ex) =>
        ex is InvalidOperationException or ArgumentException or InsERT.Mox.Security.CheckpointException;

    /// <summary>
    /// One compensation: the <paramref name="receivables"/> offset against the <paramref name="payables"/> of one
    /// contractor and one currency, checked before. <paramref name="listed"/>: every position in the response's order;
    /// <paramref name="amount"/>: each side's sum.
    /// </summary>
    private static Outcome Compensate(
        Uchwyt sfera,
        IReadOnlyList<Position> receivables,
        IReadOnlyList<Position> payables,
        IReadOnlyList<Position> listed,
        decimal amount,
        SettleDocumentsRequest request,
        ILogger logger)
    {
        var date = request.Date!.Value.Date;
        var payerId = receivables[0].Facts.PayerId;
        var payer = sfera.Podmioty().Dane.Wszystkie().FirstOrDefault(p => p.Id == payerId);
        if (payer == null)
        {
            return Refused(new List<string> { $"contractor {payerId}: not found." });
        }

        var receivableCurrency = receivables[0].Settlement.Waluta;
        var payableCurrency = payables[0].Settlement.Waluta;
        if (receivableCurrency == null || payableCurrency == null)
        {
            return Refused(new List<string> { "Nexo returned no currency (Rozrachunek.Waluta) for the documents' settlements; nothing saved." });
        }

        var documentIds = string.Join(", ", listed.Select(p => p.Facts.Id));
        using IKompensata kompensata = sfera.Kompensaty().Utworz();
        Kompensata dane = kompensata.Dane;

        // Each step is named in a refusal: "Nexo refused the compensation at WalutaNaleznosci: …".
        var step = "Podmiot";
        try
        {
            dane.Podmiot = payer;

            // Before the positions: adding one derives Walutowosc and WalutaWartosci from these (see the remarks).
            step = "WalutaNaleznosci";
            if (SetCurrency(step, dane.WalutaNaleznosci, receivableCurrency, c => dane.WalutaNaleznosci = c) is { } heldReceivable)
            {
                return Refused(new List<string> { heldReceivable });
            }

            step = "WalutaZobowiazan";
            if (SetCurrency(step, dane.WalutaZobowiazan, payableCurrency, c => dane.WalutaZobowiazan = c) is { } heldPayable)
            {
                return Refused(new List<string> { heldPayable });
            }

            foreach (var position in payables.Concat(receivables))
            {
                step = BankSettlementRules.PositionStep(position.Facts.Id);
                kompensata.DodajPozycjeKompensaty(position.Settlement.Pozycje.Single(), position.Amount);
            }

            step = "DataWystawienia";
            dane.DataWystawienia = date;
            if (request.ExternalReference != null)
            {
                step = "Opis";
                dane.Opis = request.ExternalReference;
            }

            step = "Zrealizuj";
            kompensata.Zrealizuj(date);

            if (request.DryRun)
            {
                // Nexo's whole validation short of a save (ValidateEntireDomain); Bledy alone holds what the steps raised.
                step = "MoznaZapisac";
                _ = kompensata.MoznaZapisac;
            }
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            logger.LogWarning(ex, "[Compensation] Nexo refused documents {Ids} at {Step}", documentIds, step);
            return Refused(new List<string> { BankSettlementRules.RefusedAt("compensation", step, ex.Message) });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Compensation] Error at {Step} for documents {Ids}", step, documentIds);
            throw;
        }

        if (request.DryRun)
        {
            // Nexo derives WalutaWartosci on adding a position and again on save, before Mox validates; still empty here,
            // its "not set" is no refusal (BankSettlementRules.CompensationSaveOnlyMembers). A real save skips this check:
            // Zapisz runs ChangesSaving, then the same validation, and refuses with Nexo's errors.
            IReadOnlyCollection<string> saveOnly = Array.Empty<string>();
            if (dane.WalutaWartosci == null)
            {
                saveOnly = BankSettlementRules.CompensationSaveOnlyMembers;
                logger.LogWarning("[Compensation] WalutaWartosci is still empty for documents {Ids}; Nexo sets it on save", documentIds);
            }

            var (pending, notes) = SdkErrors.BySeverity(kompensata, saveOnly);
            if (pending.Count > 0)
            {
                var refused = new Outcome { Message = "Nexo reports errors on the compensation at MoznaZapisac; nothing was saved" };
                refused.Errors.AddRange(pending);
                return refused;
            }

            LogNotes(logger, "Compensation", documentIds, notes);
        }

        var result = new DocumentPairSettlementDto
        {
            Kind = BankSettlementRules.Compensation,
            Amount = amount,
            Date = date,
            ExternalReference = request.ExternalReference,
        };

        // DodajPozycjeKompensaty keeps the position it was given on PozycjaKompensaty and changes Nexo's own copy
        // (KoordynatorRozrachunku.DodajKompensate), so the balance after is computed, not read from that entity.
        foreach (var position in listed)
        {
            result.Documents.Add(Planned(position.Facts, position.Amount, position.Facts.Remaining - position.Amount));
        }

        if (request.DryRun)
        {
            result.Date = null;
            return new Outcome
            {
                DryRun = true,
                Message = "Dry run: the compensation passes every check; nothing was saved",
                Result = result,
            };
        }

        bool saved;
        try
        {
            saved = kompensata.Zapisz();
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            logger.LogWarning(ex, "[Compensation] Nexo refused documents {Ids} at Zapisz", documentIds);
            return Refused(new List<string> { BankSettlementRules.RefusedAt("compensation", "Zapisz", ex.Message) });
        }

        if (!saved)
        {
            return NotSaved(kompensata, "compensation at Zapisz");
        }

        result.CompensationId = dane.Id;
        result.CompensationNumber = SdkMember.Text(() => dane.Sygnatura?.PelnaSygnatura);
        logger.LogInformation("[Compensation] Created compensation {Id} of documents {Ids}, {Amount} each side",
            dane.Id, documentIds, amount.ToString("0.00", CultureInfo.InvariantCulture));
        return new Outcome { Message = $"Compensation {result.CompensationNumber ?? dane.Id.ToString(CultureInfo.InvariantCulture)} created", Result = result };
    }

    private static Outcome SettleCorrection(
        Uchwyt sfera,
        SettleDocumentsRequest request,
        BankSettlementRules.DocumentFacts first,
        BankSettlementRules.DocumentFacts second,
        Rozrachunek firstSettlement,
        Rozrachunek secondSettlement,
        ILogger logger)
    {
        var amount = request.Amount!.Value;
        // The correction's settlement is the one opened; the invoice's is settled against it.
        var correctionFirst = first.Symbol is { } symbol && symbol.StartsWith("K", StringComparison.OrdinalIgnoreCase);
        var (opened, other) = correctionFirst ? (firstSettlement, secondSettlement) : (secondSettlement, firstSettlement);
        var errors = new List<string>();

        var openedId = opened.Id;
        using IRozrachunek rozrachunek = sfera.PodajObiektTypu<IRozrachunki>().Znajdz(r => r.Id == openedId);
        if (rozrachunek == null)
        {
            return Refused(new List<string> { $"settlement {openedId}: Nexo could not open it." });
        }

        Rozliczenie rozliczenie;
        try
        {
            rozliczenie = rozrachunek.Rozlicz(other, amount);
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            logger.LogWarning(ex, "[Correction] Nexo refused to settle documents {First} and {Second} at Rozlicz", first.Id, second.Id);
            errors.Add(BankSettlementRules.RefusedAt("settlement", "Rozlicz", ex.Message));
            return Refused(errors);
        }

        if (request.ExternalReference != null)
        {
            var session = rozrachunek.SesjaRozliczeniowa;
            if (session == null) return Refused(new List<string> { "externalReference: Nexo opened no settlement session to hold it." });
            session.Dane.Opis = request.ExternalReference;
        }

        var (pending, notes) = SdkErrors.BySeverity(rozrachunek);
        if (pending.Count > 0)
        {
            var refused = new Outcome { Message = "Nexo reports errors on the settlement; nothing was saved" };
            refused.Errors.AddRange(pending);
            return refused;
        }

        LogNotes(logger, "Correction", $"{first.Id}, {second.Id}", notes);

        var openedRemaining = SdkMember.Read<decimal?>(() => rozrachunek.Dane.KwotaPozostala, null);
        var otherRemaining = BankSettlementWriter.RemainingAfter(rozliczenie, other.Id);
        var result = new DocumentPairSettlementDto
        {
            Kind = BankSettlementRules.Correction,
            Amount = amount,
            ExternalReference = request.ExternalReference,
            Documents =
            {
                Planned(first, amount, correctionFirst ? openedRemaining : otherRemaining),
                Planned(second, amount, correctionFirst ? otherRemaining : openedRemaining),
            },
        };

        if (request.DryRun)
        {
            return new Outcome
            {
                DryRun = true,
                Message = "Dry run: the settlement passes every check; nothing was saved",
                Result = result,
            };
        }

        if (!rozrachunek.Zapisz())
        {
            return NotSaved(rozrachunek, "settlement");
        }

        result.Date = SdkMember.Read<DateTime?>(() => rozliczenie.DataRozliczenia, null);
        logger.LogInformation("[Correction] Settled documents {First} and {Second}, {Amount}",
            first.Id, second.Id, amount.ToString("0.00", CultureInfo.InvariantCulture));
        return new Outcome { Message = "Documents settled against each other", Result = result };
    }

    private static SettledDocumentDto Planned(BankSettlementRules.DocumentFacts document, decimal amount, decimal? remaining) => new()
    {
        DocumentId = document.Id,
        DocumentNumber = document.Number,
        DocumentSymbol = document.Symbol,
        SettledAmount = amount,
        RemainingAmount = remaining,
    };

    private static Outcome NotSaved(InsERT.Mox.ObiektyBiznesowe.IObiektBiznesowy businessObject, string what)
    {
        var refused = new Outcome { Message = $"Nexo refused the {what}; nothing saved" };
        refused.Errors.AddRange(SdkErrors.Of(businessObject));
        if (refused.Errors.Count == 0)
        {
            refused.Errors.Add("Nexo refused the save without naming a reason");
        }

        return refused;
    }

    /// <summary>Nexo's warnings and info before a save (<see cref="SdkErrors.BySeverity"/>): no refusal, logged.</summary>
    private static void LogNotes(ILogger logger, string tag, string documentIds, List<string> notes)
    {
        if (notes.Count == 0) return;
        logger.LogInformation("[{Tag}] Nexo notes for documents {Ids} (warnings or info, no refusal): {Notes}",
            tag, documentIds, string.Join(" | ", notes));
    }

    private static Outcome Refused(List<string> errors)
    {
        var refused = new Outcome { Message = "The documents were not settled; nothing saved" };
        refused.Errors.AddRange(errors);
        return refused;
    }
}
