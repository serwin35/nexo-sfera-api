using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Moria.Wspolne;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.DocumentPartyRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Moves one party role of a saved FS, WZ, FZ or PZ to another contractor card, typed through the document's business
/// object and Nexo's own party service (<c>PodmiotyDokumentu</c>), in one <c>Zapisz()</c>. Every check runs before the
/// save; any refusal saves nothing.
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
/// <c>PodmiotFinansowy</c>; <c>IObiektBiznesowy.MoznaZapisac</c>, <c>Bledy</c>, <c>Zapisz()</c>.
/// </para>
/// <para>
/// Order: SQL facts and every refusal (branch, symbol and role, cancelled, KSeF, e-invoice, settlement, payments, booking,
/// period lock, corrections, linked documents, target card), then the document is opened and Nexo's reading of every role
/// must match the facts. Nexo sets the role; the bridge then refuses when the requested role is not the target, another
/// role moved anywhere but from the previous card to the target, or the amounts, VAT, transaction, lines or payments
/// moved. After the save the roles, the printed contractor data, the totals and each settlement's contractor are read
/// back in SQL.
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

        /// <summary>Saved, but Nexo did not keep the change as planned, or reading it back failed (500).</summary>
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
        var roles = Rules.Roles(symbol);
        var before = Rules.Effective(symbol, facts.Parties);
        var current = before[role];
        var cards = Contractors(sfera, before.Values.Append(target));

        result.Number = facts.Number;
        result.PreviousContractorId = current;
        result.Before = Map(symbol, facts.Parties, cards);
        result.MainPartyBefore = read.MainParty;
        result.Settlements = facts.Settlements
            .Select(s => new DocumentPartySettlementDto { Id = s.Id, ContractorIdBefore = s.ContractorId })
            .ToList();
        result.LinkedDocuments = facts.Linked
            .Select(l => new RelatedDocumentDto { Id = l.Id, Symbol = l.Symbol, Number = l.Number, RelationType = l.Relation })
            .ToList();

        if (Rules.IsAlreadyApplied(current, target))
        {
            result.Changed = false;
            result.After = result.Before;
            result.MainPartyAfter = result.MainPartyBefore;
            result.RemainingReferences = Rules.RemainingReferences(request.ExpectedContractorId, facts.Parties, facts.Settlements);
            return new Outcome { Status = Status.Ok, Message = $"The {role} of {name} is already contractor {target}; nothing was changed", Result = result };
        }

        var conflicts = Rules.CheckExpected(facts, request, role, current);
        if (conflicts.Count > 0)
        {
            var outcome = new Outcome { Status = Status.NotAsExpected, Message = $"{name} is not as expected; nothing was changed", Result = result };
            outcome.Errors.AddRange(conflicts);
            return outcome;
        }

        var errors = Rules.CheckDocument(facts, role, grantedBranches);
        errors.AddRange(Rules.CheckTarget(cards.GetValueOrDefault(target), target));
        if (errors.Count > 0)
        {
            return Refused($"{name} was not changed", errors, result);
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
            return Refused($"{name} was not changed", new List<string> { $"{name}: Nexo did not open it for editing: {ex.Message}" }, result);
        }

        if (opened == null)
        {
            return NotAccessible(id);
        }

        Dictionary<string, int?> planned;
        int? financialParty = null;
        using (opened)
        {
            var data = opened.Data;
            if (!DocumentDatesRules.SameNumber(SdkMember.Text(() => data.NumerWewnetrzny.PelnaSygnatura), facts.Number))
            {
                return Refused($"{name} was not changed",
                    new List<string> { $"{name}: it changed while it was being checked; read it again." }, result);
            }

            // Nexo's own reading of every role must be the one the facts gave: the document did not change in between, and
            // the role table matches Nexo.
            var nexoBefore = NexoRoles(data, roles, errors);
            errors.AddRange(Rules.CheckRoles(name, roles, before, nexoBefore, "the database"));
            if (errors.Count > 0)
            {
                return Refused($"{name} was not changed", errors, result);
            }

            Rules.Content contentBefore;
            try
            {
                contentBefore = Content(data);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Refused($"{name} was not changed",
                    new List<string> { $"{name}: its amounts, lines or payments could not be read ({ex.Message}); nothing was changed." }, result);
            }

            LogicznyWynikOperacji set;
            try
            {
                set = opened.Set(target);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Refused($"{name} was not changed",
                    new List<string> { $"{name}: Nexo refused contractor {target} as its {role}: {ex.Message}" }, result);
            }

            if (!set.Wynik)
            {
                return Refused($"{name} was not changed",
                    new List<string> { $"{name}: Nexo refused contractor {target} as its {role}: {set.Komunikat ?? "no reason given"}" }, result);
            }

            planned = NexoRoles(data, roles, errors);
            var plannedFields = Fields(data);
            errors.AddRange(Rules.CheckRoles(name, roles, Rules.Effective(symbol, plannedFields), planned, "its fields"));

            var plan = Rules.CheckPlanned(name, role, current, target, roles, nexoBefore, planned);
            errors.AddRange(plan.Errors);
            result.FollowedRoles = plan.Followed;
            result.Warnings.AddRange(plan.Warnings);

            try
            {
                var contentAfter = Content(data);
                errors.AddRange(Rules.ContentChanges(name, contentBefore, contentAfter));
                result.Warnings.AddRange(Rules.SideEffects(name, contentBefore, contentAfter));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                errors.Add($"{name}: its amounts, lines or payments could not be read after the change ({ex.Message}); nothing was saved.");
            }

            foreach (var (id2, card) in Contractors(sfera, planned.Values.Where(v => v.HasValue && !cards.ContainsKey(v.Value))))
            {
                cards[id2] = card;
            }

            result.After = Map(symbol, plannedFields, cards);
            result.Changed = true;

            // A settlement must follow the document's financial party (PlatnoscDokumentuPart.UstawPodmiot); every settlement
            // read back after the save is compared with it.
            financialParty = SdkMember.Read<int?>(() => DokumentPodmiotExtensions.PodmiotFinansowy(data)?.Id, null);
            if (financialParty == null && facts.Settlements.Count > 0)
            {
                errors.Add($"{name}: Nexo does not name its financial party (PodmiotFinansowy), so its settlement's contractor " +
                           "cannot be checked after the save; nothing was saved.");
            }

            if (errors.Count == 0)
            {
                var canSave = SdkMember.Read<bool?>(() => opened.BusinessObject.MoznaZapisac, null);
                var messages = SdkErrors.Of(opened.BusinessObject);
                if (canSave == false)
                {
                    errors.AddRange(messages.Count > 0 ? messages : new List<string> { $"{name}: Nexo says it cannot be saved without naming a reason." });
                }
                else
                {
                    // MoznaZapisac: what is left are Nexo's info and warnings (e.g. the payer that followed the buyer).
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
                    Message = $"Validate only: {name} passes every check; nothing was saved",
                    Result = result,
                };
            }

            bool saved;
            try
            {
                saved = opened.BusinessObject.Zapisz();
            }
            catch (Exception ex)
            {
                // Not retried: a fiscal write whose outcome is unknown.
                logger.LogError(ex, "[DocumentParty] Zapisz() threw for document {Id} ({Role} {Before} -> {Target})", id, role, current, target);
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
                var reasons = SdkErrors.Of(opened.BusinessObject);
                if (reasons.Count == 0) reasons.Add("Nexo refused the save without naming a reason.");
                return Refused($"Nexo refused to save {name}; nothing was saved", reasons, result);
            }
        }

        result.Saved = true;
        logger.LogInformation(
            "[DocumentParty] Document {Id} ({Number}): {Role} {Before} -> {Target}; followed: {Followed}",
            id, facts.Number, role, current, target, string.Join(", ", result.FollowedRoles));
        return Saved(sfera, id, symbol, role, target, current, planned, financialParty, read, cards, result, name, logger);
    }

    /// <summary>Reads the saved document back in SQL and compares it with Nexo's plan.</summary>
    private static Outcome Saved(
        Uchwyt sfera,
        int id,
        string symbol,
        string role,
        int target,
        int? current,
        IReadOnlyDictionary<string, int?> planned,
        int? financialParty,
        FactsRead read,
        Dictionary<int, Rules.Contractor> cards,
        DocumentPartyDto result,
        string name,
        ILogger logger)
    {
        Rules.SavedState saved;
        try
        {
            var row = ReadPartyRow(sfera, id) ?? throw new InvalidOperationException("the document is gone");
            saved = new Rules.SavedState(Fields(row), row.MainHistoryContractorId, row.Net, row.Gross, ReadSettlements(sfera, id));
            result.MainPartyAfter = History(row);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "[DocumentParty] Reading document {Id} back failed", id);
            var failed = new Outcome { Status = Status.NotKept, Message = $"{name} was saved, but reading it back failed", Result = result };
            failed.Errors.Add(DocumentDatesRules.ReadBackFailed(id, ex.Message));
            return failed;
        }

        foreach (var (id2, card) in Contractors(sfera, Rules.Effective(symbol, saved.Parties).Values.Where(v => v.HasValue && !cards.ContainsKey(v.Value))))
        {
            cards[id2] = card;
        }

        result.After = Map(symbol, saved.Parties, cards);
        foreach (var settlement in result.Settlements)
        {
            settlement.ContractorIdAfter = saved.Settlements.FirstOrDefault(s => s.Id == settlement.Id)?.ContractorId;
        }

        result.RemainingReferences = Rules.RemainingReferences(current, saved.Parties, saved.Settlements);
        result.NotKept = Rules.NotKept(symbol, role, target, planned, saved, financialParty, read.Net, read.Gross);
        if (result.NotKept.Count > 0)
        {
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

        var entity = sfera.Dokumenty().Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        var linked = entity == null
            ? new List<Rules.LinkedDocument>()
            : DocumentLinks.Read(entity)
                .Select(l => new Rules.LinkedDocument(l.Id, l.Symbol, l.Number, l.RelationType ?? DocumentLinks.Related))
                .ToList();
        var ksefStatus = entity == null ? null : SdkMember.Read<string?>(() => KSeFExtensions.StatusKSeF(entity).ToString(), null);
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

        var facts = new Rules.DocumentFacts(
            row.Id, row.Symbol, row.Number, OrganizationUnits.Symbol(row.Branch), row.Canceled, Fields(row),
            string.IsNullOrWhiteSpace(row.KsefNumber) ? null : row.KsefNumber, ksefStatus, row.ElectronicDocuments,
            ReadSettlements(sfera, id), payments, typed.Corrections, linked, typed.BookingStatus, typed.BookingSendStatus,
            dates, periodLock.Subiekt, periodLock.Accounting, periodLock.Unreadable);
        return new FactsRead(facts, History(row), row.Net, row.Gross);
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
                KsefNumber = d.NumerKSeFDokumentu == null ? null : d.NumerKSeFDokumentu.Numer,
                ElectronicDocuments = d.DokumentyElektroniczne.Count(),
                EntryDate = d.DataWprowadzenia,
                IssueDate = d.DataWydaniaWystawienia,
                Net = d.Wartosc.NettoPoRabacie,
                Gross = d.Wartosc.BruttoPoRabacie,
            })
            .FirstOrDefault();

    /// <summary>Corrections, accounting status and sale date, read through the typed manager of the symbol.</summary>
    private static TypedRow? ReadTypedFacts(Uchwyt sfera, string symbol, int id) => symbol switch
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

    /// <summary>The document's own settlement and its payments' settlements, each once, with the contractor it names.</summary>
    private static List<Rules.Settlement> ReadSettlements(Uchwyt sfera, int id)
    {
        var own = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id && d.Rozrachunek != null)
            .Select(d => new SettlementRow
            {
                Id = d.Rozrachunek.Id,
                Amount = d.Rozrachunek.Kwota,
                Remaining = d.Rozrachunek.KwotaPozostala,
                Entries = d.Rozrachunek.Pozycje.SelectMany(h => h.Rozliczenia).Count(),
                ContractorId = d.Rozrachunek.Podmiot == null ? (int?)null : d.Rozrachunek.Podmiot.Id,
            })
            .ToList();
        var ofPayments = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .SelectMany(d => d.PlatnosciDokumentow)
            .Where(p => p.Rozrachunek != null)
            .Select(p => new SettlementRow
            {
                Id = p.Rozrachunek.Id,
                Amount = p.Rozrachunek.Kwota,
                Remaining = p.Rozrachunek.KwotaPozostala,
                Entries = p.Rozrachunek.Pozycje.SelectMany(h => h.Rozliczenia).Count(),
                ContractorId = p.Rozrachunek.Podmiot == null ? (int?)null : p.Rozrachunek.Podmiot.Id,
            })
            .ToList();
        return own.Concat(ofPayments)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .OrderBy(s => s.Id)
            .Select(s => new Rules.Settlement(s.Id, s.Amount, s.Remaining, s.Entries, s.ContractorId))
            .ToList();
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
    /// Every role as Nexo itself reads it on its copy of the document (<c>DokumentPodmiotExtensions</c>). A role Nexo
    /// cannot read is a refusal in <paramref name="errors"/>.
    /// </summary>
    private static Dictionary<string, int?> NexoRoles(Dokument data, IReadOnlyList<string> roles, List<string> errors)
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
                errors.Add($"{role}: Nexo could not read it ({ex.Message}); nothing was saved.");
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
            .Select(p => new Rules.PaymentTerms(p.Id, p.RodzajPlatnosci, p.KwotaDokumentu, p.Termin))
            .ToList());

    private static DocumentPartyHistoryDto? History(PartyRow row) => row.MainHistoryId == null
        ? null
        : new DocumentPartyHistoryDto
        {
            HistoryId = row.MainHistoryId,
            ContractorId = row.MainHistoryContractorId,
            Name = row.MainHistoryName,
            Nip = row.MainHistoryNip,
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

    private static InvalidOperationException Unsupported(string symbol, string role) =>
        new($"the {role} of a {symbol} is not changed by this endpoint");

    private static Outcome NotAccessible(int id) =>
        new() { Status = Status.NotFound, Message = RequestBranch.NotAccessible("documentId", id) };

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

    private sealed record FactsRead(Rules.DocumentFacts Facts, DocumentPartyHistoryDto? MainParty, decimal Net, decimal Gross);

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
        public string? KsefNumber { get; set; }
        public int ElectronicDocuments { get; set; }
        public DateTime EntryDate { get; set; }
        public DateTime? IssueDate { get; set; }
        public decimal Net { get; set; }
        public decimal Gross { get; set; }
    }

    private sealed class TypedRow
    {
        public int Corrections { get; set; }
        public byte? BookingStatus { get; set; }
        public byte? BookingSendStatus { get; set; }
        public DateTime? SaleDate { get; set; }
    }

    private sealed class SettlementRow
    {
        public int Id { get; set; }
        public decimal Amount { get; set; }
        public decimal Remaining { get; set; }
        public int Entries { get; set; }
        public int? ContractorId { get; set; }
    }

    private sealed class PaymentRow
    {
        public int Id { get; set; }
        public byte Kind { get; set; }
        public decimal Amount { get; set; }
        public bool HasCashFlow { get; set; }
    }
}
