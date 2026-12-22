using System.Globalization;
using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.ReservationRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Releases or restores the reservations of a saved reserving document (<c>POST /api/documents/{id}/reservations</c>).
/// </summary>
/// <remarks>
/// <para>
/// A customer order (ZK) with a reservation type is released whole by a status without reservation, as "Bez rezerwacji"
/// in Subiekt: Nexo's own handler drops the reservation and the supplementary reservation of every line, and the save
/// does not reserve them again (<see cref="ReservationRules"/>). A ZK whose status reserves nothing is restored by a
/// reserving status (<c>statusId</c>, e.g. the release's <c>statusBefore</c>). Any other document, or a ZK whose status
/// reserves nothing but whose lines are still held, is changed line by line through <c>IDokumentRezerwujacy</c>
/// (<c>ZwolnijRezerwacje</c>, <c>ZwiekszRezerwacjeDoMaksimum</c>, which takes what is free now).
/// </para>
/// <para>
/// What every line holds (delivery, stock, supplementary) and the products' reserved quantity counters are read from
/// the database before and, after a save, again. A release whose lines still hold a reservation after the save comes
/// back in <c>notReleased</c>. Dry run unless <c>apply</c>: the business object is disposed unsaved.
/// </para>
/// </remarks>
public static class DocumentReservations
{
    public static ReservationChangeDto Change(
        Uchwyt sfera, int id, ReservationChangeRequest request, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        var action = request.Action?.Trim() ?? string.Empty;
        var result = new ReservationChangeDto { Id = id, Action = action };
        var release = string.Equals(action, Rules.Release, StringComparison.OrdinalIgnoreCase);
        var restore = string.Equals(action, Rules.Restore, StringComparison.OrdinalIgnoreCase);
        if (!release && !restore)
        {
            result.Refusals.Add($"action must be '{Rules.Release}' or '{Rules.Restore}'.");
            return result;
        }

        var documents = sfera.PodajObiektTypu<IDokumenty>();
        var entity = documents.Dane.Wszystkie().FirstOrDefault(d => d.Id == id);
        if (entity == null || !RequestBranch.Grants(grantedBranches, DocumentBranch.Read(entity).Symbol))
        {
            result.NotFound = true;
            result.Refusals.Add(RequestBranch.NotAccessible("Document", id));
            return result;
        }

        var name = SdkMember.Text(() => entity.NumerWewnetrzny.PelnaSygnatura) ?? $"{entity.Symbol} {id}";
        result.FullNumber = name;
        var wanted = request.Symbols?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var before = ReservationReader.LineHolds(sfera, id);
        result.LinesBefore = before.Select(Map).ToList();
        var productIds = before.Where(b => b.ProductId != null).Select(b => b.ProductId!.Value).Distinct().ToList();
        var countersBefore = ReservationReader.Counters(sfera, productIds);
        result.CountersBefore = Map(countersBefore);

        var header = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { d.StatusDokumentuId, d.SkutekMagazynowy })
            .FirstOrDefault();
        var statuses = ReadStatuses(sfera);
        var current = statuses.FirstOrDefault(s => s.Id == header?.StatusDokumentuId);
        result.StatusBefore = current == null ? header?.StatusDokumentuId.ToString(CultureInfo.InvariantCulture) : $"{current.Id} {current.Name}";
        var isOrder = entity is DokumentZK;
        var facts = new Rules.DocumentFacts(
            isOrder,
            isOrder ? sfera.ZamowieniaOdKlientow().Dane.Wszystkie().Where(d => d.Id == id).Select(d => d.TypRezerwacji).FirstOrDefault() : null,
            header?.SkutekMagazynowy,
            current,
            before.Sum(b => b.Hold.Total));
        var ask = new Rules.Ask(wanted.Count > 0, request.StatusId != null);

        var (method, refusal) = release ? Rules.ReleaseMethod(name, facts, ask) : Rules.RestoreMethod(name, facts, ask);
        if (refusal != null)
        {
            result.Refusals.Add(refusal);
            return result;
        }

        result.Method = method == Rules.Method.Status ? "status" : "lines";
        Rules.Status? target = null;
        if (method == Rules.Method.Status)
        {
            var documentType = SdkMember.Read<int?>(() => entity.Konfiguracja.TypDokumentu, null);
            var choice = Rules.ChooseStatus(name, documentType, statuses, request.StatusId, reserving: restore);
            result.StatusCandidates = choice.Candidates.Select(s => $"{s.Id} {s.Name}").ToList();
            if (choice.Error != null)
            {
                result.Refusals.Add(choice.Error);
                return result;
            }

            target = choice.Chosen!;
        }
        else if (release && Rules.SupplementaryComesBack(name, facts.StockEffect, before.Select(b => b.Hold), wanted) is { } comesBack)
        {
            result.Refusals.Add(comesBack);
            return result;
        }

        object? businessObject;
        try
        {
            businessObject = documents.Znajdz(entity);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[reservations] Nexo did not open {Name} for editing", name);
            result.Refusals.Add($"{name}: Nexo did not open it for editing: " +
                SdkRejection.Text(ex, logger, $"[reservations] Opening {name} for editing"));
            return result;
        }

        using var disposable = businessObject as IDisposable;
        if (businessObject is not IObiektBiznesowy saveable || SdkMember.Read<Dokument?>(() => ((dynamic)businessObject).Dane as Dokument, null) is not { } copy)
        {
            result.Refusals.Add($"{name}: Nexo did not open it for editing (no business object or no document).");
            return result;
        }

        var changedLineIds = new List<int>();
        if (target != null)
        {
            SetStatus(sfera, saveable, (DokumentZK)copy, header?.StatusDokumentuId, target, name, result, logger);
            changedLineIds.AddRange(before.Select(b => b.Hold.LineId));
        }
        else
        {
            ChangeLines(businessObject, copy, wanted, release, name, result, changedLineIds, logger);
        }

        if (result.Lines.Count == 0 && result.Refusals.Count == 0)
        {
            result.Refusals.Add("No line to change.");
        }

        result.LinesOnCopy = LinesOnCopy(copy);
        result.CanSave = SdkMember.Read<bool?>(() => saveable.MoznaZapisac, null);
        if (result.CanSave == false)
        {
            result.Errors.AddRange(SdkErrors.Of(saveable));
            if (request.Apply && result.Refusals.Count == 0)
            {
                result.Refusals.Add($"{name}: Nexo refuses the change (MoznaZapisac is false); see errors.");
            }
        }

        if (result.Refusals.Count > 0 || !request.Apply)
        {
            return result;  // disposed unsaved: nothing changes
        }

        try
        {
            result.Saved = saveable.Zapisz();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The outcome is unknown: the caller gets statusBefore and linesBefore to read the document and to restore it.
            logger.LogError(ex, "[reservations] {Name}: Zapisz() threw", name);
            result.SaveFailed = true;
            result.Errors.Add($"Zapisz() threw: {SdkRejection.Text(ex, logger, $"[reservations] Saving {name}")}");
            return result;
        }

        if (!result.Saved)
        {
            result.Errors.AddRange(SdkErrors.Of(saveable));
            return result;
        }

        ReadBack(sfera, id, productIds, release, changedLineIds, before, countersBefore, result);
        return result;
    }

    /// <summary>
    /// Sets <paramref name="target"/> on Nexo's copy of the order; Nexo's handlers change its reservation type and every
    /// line's reservations. A refusal goes to <paramref name="result"/>.
    /// </summary>
    private static void SetStatus(
        Uchwyt sfera, IObiektBiznesowy businessObject, DokumentZK copy, int? statusRead, Rules.Status target, string name,
        ReservationChangeDto result, ILogger logger)
    {
        // On the opened copy: the status this save would replace, not the one the query saw before.
        var copyStatus = SdkMember.Read<int?>(() => copy.StatusDokumentuId, null);
        if (copyStatus == null || copyStatus != statusRead)
        {
            result.Refusals.Add($"{name}: Nexo's copy holds status {copyStatus?.ToString() ?? "(unreadable)"}, the database " +
                                $"status {statusRead?.ToString() ?? "(none)"}; it changed meanwhile. Nothing was saved.");
            return;
        }

        var status = sfera.StatusyDokumentow().Dane.Wszystkie().FirstOrDefault(s => s.Id == target.Id);
        if (status == null)
        {
            result.Refusals.Add($"{name}: status {target.Id} is gone; nothing was saved.");
            return;
        }

        var typeBefore = SdkMember.Read<byte?>(() => copy.TypRezerwacji, null);
        try
        {
            // Nexo's own handlers run here (StatusDokumentuOfDokumentZKSet → TypRezerwacjiOfDokumentZKChanged →
            // ZmienTypRezerwacji): every line's reservation and supplementary reservation follow the new type.
            copy.StatusDokumentu = status;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[reservations] Nexo refused status {Status} for {Name}", target.Id, name);
            result.Refusals.Add($"{name}: Nexo refused status {target.Id} {target.Name}: " +
                SdkRejection.Text(ex, logger, $"[reservations] Setting status {target.Id} on {name}"));
            result.Refusals.AddRange(SdkErrors.Of(businessObject));
            return;
        }

        var typeAfter = SdkMember.Read<byte?>(() => copy.TypRezerwacji, null);
        var statusOnCopy = SdkMember.Read<int?>(() => copy.StatusDokumentuId, null);
        if (statusOnCopy != target.Id || typeAfter != target.ReservationType)
        {
            result.Refusals.Add($"{name}: after status {target.Id} was set Nexo's copy holds status " +
                                $"{statusOnCopy?.ToString() ?? "(unreadable)"} and reservation type {Rules.ReservationTypeName(typeAfter)}; " +
                                $"expected {Rules.ReservationTypeName(target.ReservationType)}. Nothing was saved.");
            return;
        }

        result.StatusAfter = $"{target.Id} {target.Name}";
        result.Lines.Add($"whole order: status {result.StatusBefore} → {target.Id} {target.Name}, reservation type " +
                         $"{Rules.ReservationTypeName(typeBefore)} → {Rules.ReservationTypeName(typeAfter)}");
    }

    /// <summary>Releases or restores the chosen lines one by one; refusals go to <paramref name="result"/>.</summary>
    private static void ChangeLines(
        object businessObject, Dokument copy, IReadOnlySet<string> wanted, bool release, string name,
        ReservationChangeDto result, List<int> changedLineIds, ILogger logger)
    {
        if (businessObject is not IDokumentRezerwujacy reserving)
        {
            result.Refusals.Add($"{name} does not reserve stock (no IDokumentRezerwujacy).");
            return;
        }

        var positions = copy.Pozycje.OrderBy(p => p.LP).ToList();
        foreach (var position in positions)
        {
            var symbol = SdkMember.Text(() => position.AsortymentAktualny.Symbol);
            if (wanted.Count > 0 && (symbol == null || !wanted.Contains(symbol)))
            {
                continue;
            }

            try
            {
                if (release)
                {
                    reserving.ZwolnijRezerwacje(position);
                }
                else
                {
                    reserving.ZwiekszRezerwacjeDoMaksimum(position);
                }

                result.Lines.Add($"LP {position.LP} {symbol} x{position.Ilosc}");
                changedLineIds.Add(position.Id);
            }
            catch (Exception ex)
            {
                result.Refusals.Add($"LP {position.LP} {symbol}: " +
                    SdkRejection.Text(ex, logger, $"[reservations] {name}: changing line {position.LP}"));
            }
        }

        if (wanted.Count > 0)
        {
            var found = positions.Select(p => SdkMember.Text(() => p.AsortymentAktualny.Symbol)).Where(s => s != null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            result.Refusals.AddRange(wanted.Where(s => !found.Contains(s)).Select(s => $"{s}: no such line on the document."));
        }
    }

    /// <summary>
    /// After a save: lines, counters and status as the database holds them, and what a release left: released lines still
    /// held, and products whose counters dropped by less than the released lines held.
    /// </summary>
    private static void ReadBack(
        Uchwyt sfera, int id, IReadOnlyCollection<int> productIds, bool release, IReadOnlyCollection<int> changedLineIds,
        IReadOnlyList<(Rules.LineHold Hold, int? ProductId)> before, Dictionary<int, Rules.ProductCounters> countersBefore,
        ReservationChangeDto result)
    {
        var after = ReservationReader.LineHolds(sfera, id);
        result.LinesAfter = after.Select(Map).ToList();
        var countersAfter = ReservationReader.Counters(sfera, productIds);
        result.CountersAfter = Map(countersAfter);
        var status = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == id)
            .Select(d => new { d.StatusDokumentuId, StatusName = d.StatusDokumentu.Nazwa })
            .FirstOrDefault();
        result.StatusAfter = status == null ? null : $"{status.StatusDokumentuId} {status.StatusName}";
        if (!release)
        {
            return;
        }

        result.NotReleased = Rules.NotReleased(after.Select(a => a.Hold), changedLineIds);
        var releasedByProduct = before
            .Where(b => b.ProductId != null && changedLineIds.Contains(b.Hold.LineId))
            .GroupBy(b => b.ProductId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(b => b.Hold.Total));
        result.NotReleased.AddRange(Rules.CountersNotReleased(countersBefore, countersAfter, releasedByProduct));
    }

    /// <summary>
    /// What every line of Nexo's copy holds after the change, before any save: the effect of <c>ZwolnijRezerwacje</c>
    /// or of the status handlers in memory. A line that cannot be read is left out.
    /// </summary>
    private static List<ReservationLineDto> LinesOnCopy(Dokument copy)
    {
        var lines = new List<ReservationLineDto>();
        foreach (var position in SdkMember.Read<IEnumerable<PozycjaDokumentu>>(() => copy.Pozycje.OrderBy(p => p.LP).ToList(), Array.Empty<PozycjaDokumentu>()))
        {
            var main = SdkMember.Read(() => position.Rezerwacja, null);
            var supplementary = SdkMember.Read(() => position.RezerwacjaDopelniajaca, null);
            var mainOpen = main == null ? 0m : Rules.OpenQuantity(SdkMember.Read(() => main.Ilosc, 0m), SdkMember.Read(() => main.IloscZrealizowana, 0m));
            var isStock = main != null && SdkMember.Read(() => main.Ilosciowa, false);
            lines.Add(new ReservationLineDto
            {
                LineId = SdkMember.Read(() => position.Id, 0),
                LineNumber = SdkMember.Read(() => position.LP, 0),
                ProductId = SdkMember.Read<int?>(() => position.AsortymentAktualnyId, null),
                ProductSymbol = SdkMember.Text(() => position.AsortymentAktualny.Symbol),
                Delivery = isStock ? 0m : mainOpen,
                Stock = isStock ? mainOpen : 0m,
                Supplementary = supplementary == null
                    ? 0m
                    : Rules.OpenQuantity(SdkMember.Read(() => supplementary.Ilosc, 0m), SdkMember.Read(() => supplementary.IloscZrealizowana, 0m)),
            });
        }

        return lines;
    }

    /// <summary>Every document status with what the rules check, in one SQL projection.</summary>
    private static List<Rules.Status> ReadStatuses(Uchwyt sfera) =>
        sfera.StatusyDokumentow().Dane.Wszystkie()
            .Select(s => new { s.Id, s.Nazwa, s.TypyDokumentow, s.Uniewazniony, s.Zamkniety, s.TypRezerwacji, s.SkutekMagazynowyWydania })
            .ToList()
            .Select(s => new Rules.Status(s.Id, s.Nazwa, s.TypyDokumentow, s.Uniewazniony, s.Zamkniety, s.TypRezerwacji, s.SkutekMagazynowyWydania))
            .ToList();

    private static ReservationLineDto Map((Rules.LineHold Hold, int? ProductId) line) => new()
    {
        LineId = line.Hold.LineId,
        LineNumber = line.Hold.Lp,
        ProductId = line.ProductId,
        ProductSymbol = line.Hold.Symbol,
        Delivery = line.Hold.Delivery,
        Stock = line.Hold.Stock,
        Supplementary = line.Hold.Supplementary,
    };

    private static List<ReservationCountersDto> Map(Dictionary<int, Rules.ProductCounters> counters) =>
        counters.Values
            .OrderBy(c => c.Symbol, StringComparer.Ordinal)
            .Select(c => new ReservationCountersDto
            {
                ProductId = c.ProductId,
                ProductSymbol = c.Symbol,
                ReservedByQuantity = c.ReservedByQuantity,
                ReservedByDelivery = c.ReservedByDelivery,
            })
            .ToList();
}
