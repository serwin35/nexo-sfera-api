using System.Globalization;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Rozrachunki;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Settles two existing documents against each other (<c>POST /api/payments/settlements</c>). Every check
/// (<see cref="BankSettlementRules.CheckPair"/>) runs before anything is created; any refusal saves nothing.
/// </summary>
/// <remarks>
/// <para>
/// An FS or KFS with an FZ or KFZ of the same contractor is a compensation, Nexo's own numbered document:
/// <c>sfera.Kompensaty().Utworz()</c> (<c>IKompensata</c>, entity <c>Kompensata</c>), <c>Podmiot</c>,
/// <c>DataWystawienia</c>, <c>Opis</c>, then <c>DodajPozycjeKompensaty(PozycjaHarmonogramuRozrachunku, decimal)</c> per
/// document (a proposal, <c>StatusKompensaty.Propozycja</c>, reserving <c>KwotaPropozycjiKompensaty</c>) and
/// <c>Zrealizuj(DateTime)</c>: status <c>Zrealizowana</c>, <c>DataRealizacji</c>, a settlement session dated so, and for
/// each position its own opposite settlement (<c>StworzPrzeciwnyRozrachunek</c>) settled against the document's with
/// <c>RodzajRozliczenia.Kompensata</c>. <c>NewInitializing</c> sets the issuer (<c>Wystawil</c>), the numbering and
/// the place of issue. Nexo refuses a position of another contractor
/// (<c>PodmiotKompensowanegoRozrachunkuNiezgodnyZPodmiotemKompensatyBlad</c>), unbalanced sides
/// (<c>BilansowanieKompensatyBlad</c>) and an issue date before a settlement arose
/// (<c>DataWystawieniaWczesniejszaNizRozrachunkiKompensatyBlad</c>).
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
                return new Outcome
                {
                    UsedReference = used,
                    Message = $"externalReference '{reference}' is already used ({string.Join("; ", used)}); nothing saved",
                };
            }
        }

        var firstId = request.DocumentId!.Value;
        var secondId = request.AgainstDocumentId!.Value;
        var amount = request.Amount!.Value;
        var facts = BankSettlementWriter.ReadFacts(sfera, new List<int> { firstId, secondId });
        var errors = new List<string>();
        if (!facts.TryGetValue(firstId, out var first)) errors.Add($"documentId {firstId}: not found.");
        if (!facts.TryGetValue(secondId, out var second)) errors.Add($"againstDocumentId {secondId}: not found.");
        if (errors.Count > 0) return Refused(errors);

        var (pairErrors, kind) = BankSettlementRules.CheckPair(first!, second!, amount, request.Date, grantedBranches);
        if (pairErrors.Count > 0) return Refused(pairErrors);

        // The settlements from the shared context are only read or handed to Nexo, which loads each again by id into the
        // business object's own unit of work (KoordynatorRozrachunku.WczytajRozrachunek) and changes that copy.
        var documents = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == firstId || d.Id == secondId)
            .ToList()
            .ToDictionary(d => d.Id);
        var firstSettlement = documents.TryGetValue(firstId, out var a) ? a.Rozrachunek : null;
        var secondSettlement = documents.TryGetValue(secondId, out var b) ? b.Rozrachunek : null;
        if (firstSettlement == null || secondSettlement == null)
        {
            return Refused(new List<string> { "Nexo returned no settlement (rozrachunek) for one of the documents; nothing saved." });
        }

        return kind == BankSettlementRules.Compensation
            ? Compensate(sfera, request, first!, second!, firstSettlement, secondSettlement, logger)
            : SettleCorrection(sfera, request, first!, second!, firstSettlement, secondSettlement, logger);
    }

    private static Outcome Compensate(
        Uchwyt sfera,
        SettleDocumentsRequest request,
        BankSettlementRules.DocumentFacts first,
        BankSettlementRules.DocumentFacts second,
        Rozrachunek firstSettlement,
        Rozrachunek secondSettlement,
        ILogger logger)
    {
        var amount = request.Amount!.Value;
        var date = request.Date!.Value.Date;
        var payer = sfera.Podmioty().Dane.Wszystkie().FirstOrDefault(p => p.Id == first.PayerId);
        if (payer == null)
        {
            return Refused(new List<string> { $"contractor {first.PayerId}: not found." });
        }

        var errors = new List<string>();
        using IKompensata kompensata = sfera.Kompensaty().Utworz();
        Kompensata dane = kompensata.Dane;
        dane.Podmiot = payer;
        dane.DataWystawienia = date;
        if (request.ExternalReference != null) dane.Opis = request.ExternalReference;

        try
        {
            kompensata.DodajPozycjeKompensaty(firstSettlement.Pozycje.Single(), amount);
            kompensata.DodajPozycjeKompensaty(secondSettlement.Pozycje.Single(), amount);
            kompensata.Zrealizuj(date);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            logger.LogWarning(ex, "[Compensation] Nexo refused documents {First} and {Second}", first.Id, second.Id);
            errors.Add($"Nexo refused the compensation: {ex.Message}");
            return Refused(errors);
        }

        var pending = SdkErrors.Of(kompensata);
        if (pending.Count > 0)
        {
            var refused = new Outcome { Message = "Nexo reports errors on the compensation; nothing was saved" };
            refused.Errors.AddRange(pending);
            return refused;
        }

        var result = new DocumentPairSettlementDto
        {
            Kind = BankSettlementRules.Compensation,
            Amount = amount,
            Date = date,
            ExternalReference = request.ExternalReference,
            // DodajPozycjeKompensaty keeps the position it was given on PozycjaKompensaty and changes Nexo's own copy
            // (KoordynatorRozrachunku.DodajKompensate), so the balance after is computed, not read from that entity.
            Documents =
            {
                Planned(first, amount, first.Remaining - amount),
                Planned(second, amount, second.Remaining - amount),
            },
        };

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

        if (!kompensata.Zapisz())
        {
            return NotSaved(kompensata, "compensation");
        }

        result.CompensationId = dane.Id;
        result.CompensationNumber = SdkMember.Text(() => dane.Sygnatura?.PelnaSygnatura);
        logger.LogInformation("[Compensation] Created compensation {Id} of documents {First} and {Second}, {Amount}",
            dane.Id, first.Id, second.Id, amount.ToString("0.00", CultureInfo.InvariantCulture));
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
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            logger.LogWarning(ex, "[Correction] Nexo refused to settle documents {First} and {Second}", first.Id, second.Id);
            errors.Add($"Nexo refused the settlement: {ex.Message}");
            return Refused(errors);
        }

        if (request.ExternalReference != null)
        {
            var session = rozrachunek.SesjaRozliczeniowa;
            if (session == null) return Refused(new List<string> { "externalReference: Nexo opened no settlement session to hold it." });
            session.Dane.Opis = request.ExternalReference;
        }

        var pending = SdkErrors.Of(rozrachunek);
        if (pending.Count > 0)
        {
            var refused = new Outcome { Message = "Nexo reports errors on the settlement; nothing was saved" };
            refused.Errors.AddRange(pending);
            return refused;
        }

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

    private static Outcome Refused(List<string> errors)
    {
        var refused = new Outcome { Message = "The documents were not settled; nothing saved" };
        refused.Errors.AddRange(errors);
        return refused;
    }
}
