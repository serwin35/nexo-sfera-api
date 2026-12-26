using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using Reader = NexoSferaApi.Helpers.AssemblyOrderReader;
using RealizationRules = NexoSferaApi.Helpers.AssemblyRealizationRules;
using Rules = NexoSferaApi.Helpers.AssemblyProductionRules;

namespace NexoSferaApi.Helpers;

/// <summary>How <c>POST /api/assembly/production</c> ended.</summary>
public enum AssemblyProductionResult
{
    /// <summary>200: the order was built and checked, then discarded.</summary>
    DryRun,

    /// <summary>201: the order was saved; <see cref="AssemblyOrderDto.Differences"/> say whether as requested.</summary>
    Saved,

    /// <summary>200: the key was already on this order; nothing was created.</summary>
    Replayed,

    /// <summary>409: the key is on another document, or on several; nothing was created.</summary>
    Conflict,

    /// <summary>422: Nexo cannot assemble the kit as requested; nothing was saved and no number was used.</summary>
    Refused,

    /// <summary>503: the key could not be searched, so nothing was attempted.</summary>
    SearchFailed,

    /// <summary>500: Nexo reported a save, but the order is not in the database.</summary>
    Unknown,
}

public sealed record AssemblyProductionOutcome(
    AssemblyProductionResult Result, AssemblyProductionDto? Assembly = null, List<ShopSaleExistingDocumentDto>? Holders = null);

/// <summary>
/// An assembly order (ZPM) realized on save into an RW and a PW, like <see cref="AssemblyRealization"/>, but with the
/// caller's own components when the request lists them, and once per key (<c>Dokument.NumerReferencyjny</c>).
/// </summary>
/// <remarks>
/// <para>
/// Runs as one work item on the SDK thread (<c>ExecuteWithLockAsync(Func&lt;T&gt;)</c>, never the async overload, which lets
/// another request run between two steps). The key check and <c>Zapisz()</c> are therefore one step for every request of this
/// bridge, as in <see cref="ShopSaleCreator"/>. They are not one step for Subiekt. Nexo gives every new document a GUID as its
/// reference number and does not copy the order's key to the RW and the PW, so one assembly is one document with the key.
/// </para>
/// <para>
/// <c>IPozycjeSkladniki</c> has no call that removes a component, and the order's own <c>Usun()</c> deletes the whole order.
/// Subiekt's assembly window removes a component line from <c>Dokument.Pozycje</c> and calls <c>Przelicz()</c>
/// (<c>PozycjeZPMEditingGridModel.UsunPozycje</c>, 63.0.0.9652), and so does this. The business object then renumbers the
/// lines and drops the line's RW position. Nexo asks for the operator's right to change component quantities.
/// </para>
/// <para>
/// The kit quantity is set before the components are added: a later change would not rescale a component whose quantity is
/// locked on the kit card (<c>SkladnikKompletu.BlokujIlosc</c>), while <c>Dodaj</c> always multiplies by the kits. The kit line
/// is in the base unit of the card (<c>DodajKompletISkladniki</c>).
/// </para>
/// <para>
/// The RW is made of the component lines of the document, the PW of those of the kit line, so both must hold the same ones.
/// </para>
/// </remarks>
public static class AssemblyProduction
{
    /// <summary>
    /// Assembles the kit, or says why not. An exception means the outcome is unknown: <c>Zapisz()</c> may have been reached.
    /// Stock received until the end of <paramref name="today"/> (the host's calendar day) counts as free.
    /// <paramref name="grantedBranches"/>: the branches of the API key (<see cref="RequestBranch.Granted"/>), empty for no limit.
    /// </summary>
    public static AssemblyProductionOutcome Create(
        Uchwyt sfera, AssemblyProductionOrder request, DateTime today, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        var result = new AssemblyProductionDto
        {
            ReferenceKey = request.ReferenceKey,
            Apply = request.Apply,
            KitId = request.KitId,
            Quantity = request.Quantity,
            WarehouseSymbol = request.WarehouseSymbol,
            Composition = request.Components == null ? Rules.FromCard : Rules.FromList,
        };

        // Until this block ends nothing was attempted, so whatever fails in it is a failed search (503), not an unknown outcome.
        try
        {
            request = Rules.InMainUnits(request, UnitDictionary(sfera));
            var holders = Reader.WithKey(sfera, request.ReferenceKey, grantedBranches);
            if (holders.Order != null && Rules.IsReplay(request, Reader.Held(holders.Order)))
            {
                Reader.Fill(sfera, result, holders.Order.Id);
                result.Replayed = result.Saved = true;
                return new AssemblyProductionOutcome(AssemblyProductionResult.Replayed, result);
            }

            if (holders.Visible.Count > 0 || holders.Hidden > 0)
            {
                return new AssemblyProductionOutcome(AssemblyProductionResult.Conflict, Holders: holders.Visible);
            }
        }
        catch (Exception ex)
        {
            result.Refusals.Add(ServerError.Logged(logger, ex, $"[assembly production] {request.ReferenceKey}: searching documents by key; nothing was attempted"));
            return new AssemblyProductionOutcome(AssemblyProductionResult.SearchFailed, result);
        }

        return new AssemblyProductionOutcome(Assemble(sfera, result, request, today, grantedBranches, logger), result);
    }

    private static AssemblyProductionResult Assemble(Uchwyt sfera, AssemblyProductionDto result, AssemblyProductionOrder request,
        DateTime today, IReadOnlyCollection<string> grantedBranches, ILogger logger)
    {
        var kit = sfera.Asortymenty().Dane.Wszystkie().FirstOrDefault(a => a.Id == request.KitId);
        if (kit == null)
        {
            result.Refusals.Add($"Kit {request.KitId} not found.");
        }

        var warehouse = sfera.Magazyny().Dane.Wszystkie().FirstOrDefault(m => m.Symbol == request.WarehouseSymbol);
        if (warehouse == null)
        {
            result.Refusals.Add($"Warehouse {request.WarehouseSymbol} not found.");
        }

        var status = sfera.StatusyDokumentow().Dane.Wszystkie().FirstOrDefault(s => s.Id == RealizationRules.DefaultStatusId);
        var statusRefusal = status == null
            ? $"Status {RealizationRules.DefaultStatusId} not found."
            : RealizationRules.StatusRefusal(status.Id, status.Nazwa, status.TworzDokumentyAutomatyczne,
                status.SkutekMagazynowyPrzyjecia, status.SkutekMagazynowyWydania);
        if (statusRefusal != null)
        {
            result.Refusals.Add(statusRefusal);
        }

        var components = Find(sfera, request.Components ?? Array.Empty<AssemblyProductionComponent>(), result.Refusals);
        if (result.Refusals.Count > 0)
        {
            return AssemblyProductionResult.Refused;
        }

        result.KitSymbol = kit!.Symbol;
        result.Status = Reader.Describe(status);

        // Montuj adds the components of the card, and the listed ones follow, so the stock of either is read before it.
        var freeBefore = StockAtDate.FreeBeforeLines(sfera.PodajObiektTypu<IMagazynier>(), StockAtDate.EndOfDay(today),
            (request.Components == null ? kit.SkladnikiKompletu.Select(part => part.Skladnik) : components.Select(part => part.Product))
                .Where(product => product.Rodzaj.StanyMagazynowe),
            warehouse!);

        var orders = sfera.ZleceniaProdukcyjneMontowania();
        using var order = orders.Utworz();
        var header = order.Dane;
        result.StatusBefore = Reader.Describe(header.StatusDokumentu);
        header.NumerReferencyjny = request.ReferenceKey;
        if (request.Notes != null)
        {
            header.Uwagi = request.Notes;
        }

        Place(header, warehouse!);
        if (!Attempt(result, logger, "Choosing the kit", () => order.Montuj(kit)))
        {
            return AssemblyProductionResult.Refused;  // disposed unsaved, here and below
        }

        var kitLine = header.PozycjaKomplet;
        if (kitLine == null)
        {
            result.Refusals.Add($"Nexo made no kit line for {kit.Symbol}.");
            return AssemblyProductionResult.Refused;
        }

        // Montuj fills the order from the kit card; whatever it set, the warehouse is the request's.
        Place(header, warehouse!);
        kitLine.Ilosc = request.Quantity;
        result.CardComponents = Reader.ComponentLines(kitLine);

        if ((request.Components != null && !Replace(order, components, result, logger))
            || !Attempt(result, logger, "Setting the status", () => header.StatusDokumentu = status))
        {
            return AssemblyProductionResult.Refused;
        }

        order.Przelicz();
        result.Components = Reader.ComponentLines(kitLine);
        result.Refusals.AddRange(OrderErrors(header, kit.Symbol, request));

        // A key limited to branches could not read an order it made elsewhere: a repeated request would end in a conflict.
        if (!DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(header.MiejsceWprowadzenia != null, header.MiejsceWprowadzenia?.Symbol)))
        {
            result.Refusals.Add($"Nexo would enter the order in branch {header.MiejsceWprowadzenia?.Symbol}, which this API key was not granted.");
        }

        var ofKit = kitLine.PozycjeSkladnik.ToList();
        var ofDocument = header.Pozycje.OfType<PozycjaSkladnik>().ToList();
        if (ofKit.Count != ofDocument.Count || ofDocument.Except(ofKit, ReferenceEqualityComparer.Instance).Any())
        {
            result.Refusals.Add($"The order holds {ofDocument.Count} component lines, its kit line {ofKit.Count}: they are not the same ones.");
        }

        var needs = Needs(ofKit, freeBefore);
        result.Refusals.AddRange(Rules.UnreadStock(needs));
        result.Shortages = Rules.Shortages(needs);
        if (result.Shortages.Count > 0)
        {
            result.Refusals.Add($"Not enough free stock in {warehouse!.Symbol} for: "
                + $"{string.Join(", ", result.Shortages.Select(shortage => shortage.Symbol))}.");
        }

        var businessObject = (IObiektBiznesowy)order;
        result.CanSave = businessObject.MoznaZapisac;
        result.NexoMessages = SdkErrors.Notes(businessObject);
        if (result.CanSave == false)
        {
            var errors = SdkErrors.Of(businessObject);
            result.Refusals.AddRange(errors.Count > 0 ? errors : new List<string> { "Nexo cannot save the order and gives no reason." });
        }

        if (result.Refusals.Count > 0)
        {
            return AssemblyProductionResult.Refused;
        }

        if (!request.Apply)
        {
            return AssemblyProductionResult.DryRun;
        }

        // From here on an exception leaves the outcome unknown; so does an id that cannot be read.
        var reported = order.Zapisz();
        var orderId = header.Id;
        result.Saved = orderId > 0 && orders.Dane.Wszystkie().Any(d => d.Id == orderId);
        if (!result.Saved)
        {
            if (reported)
            {
                logger.LogError("[assembly production] {Key}: Zapisz() reported success, but order {Order} is not in the database", request.ReferenceKey, orderId);
                return AssemblyProductionResult.Unknown;
            }

            result.Refusals.AddRange(SdkErrors.Of(businessObject));
            result.Refusals.Add("Nexo refused to save the order.");
            return AssemblyProductionResult.Refused;
        }

        // The order is saved: a failed read must not hide its id.
        result.Order = new AssemblyProductionDocumentDto { Id = orderId };
        result.State = Rules.SavedNotRead;
        try
        {
            Reader.Fill(sfera, result, orderId, saved => OrderErrors(saved, kit.Symbol, request));
        }
        catch (Exception ex)
        {
            result.Differences.Add(ServerError.Logged(logger, ex, $"Reading assembly order {orderId} back"));
        }

        if (!reported)
        {
            result.Differences.Add($"Zapisz() did not report success, yet order {orderId} is in the database.");
            result.Differences.AddRange(SdkErrors.Of(businessObject));
        }

        return AssemblyProductionResult.Saved;
    }

    /// <summary>The unit dictionary with its aliases (<c>AliasJednostkiMiary</c>), in one query.</summary>
    private static List<Rules.UnitNames> UnitDictionary(Uchwyt sfera) => sfera.JednostkiMiar().Dane.Wszystkie()
        .Select(unit => new { unit.Symbol, Aliases = unit.Aliasy.Select(alias => alias.Alias) })
        .ToList()
        .Select(unit => new Rules.UnitNames(unit.Symbol, unit.Aliases.ToList()))
        .ToList();

    /// <summary>The product card and its unit for each requested component; what is missing goes to <paramref name="refusals"/>.</summary>
    private static List<(Asortyment Product, decimal QuantityPerKit, JednostkaMiaryAsortymentu Unit)> Find(
        Uchwyt sfera, IReadOnlyCollection<AssemblyProductionComponent> components, List<string> refusals)
    {
        var found = new List<(Asortyment, decimal, JednostkaMiaryAsortymentu)>();
        var ids = components.Select(component => component.ProductId).ToList();
        var products = sfera.Asortymenty().Dane.Wszystkie().Where(a => ids.Contains(a.Id)).ToList().ToDictionary(a => a.Id);
        foreach (var component in components)
        {
            if (!products.TryGetValue(component.ProductId, out var product))
            {
                refusals.Add($"Component {component.ProductId} not found.");
                continue;
            }

            var units = product.JednostkiMiar.ToList();
            var unit = units.FirstOrDefault(u => Rules.SameUnit(ProductReader.UnitSymbol(u), component.Unit));
            if (unit == null)
            {
                refusals.Add($"Component {component.ProductId} has no unit {component.Unit}, only {string.Join(", ", units.Select(ProductReader.UnitSymbol))}.");
                continue;
            }

            found.Add((product, component.QuantityPerKit, unit));
        }

        return found;
    }

    /// <summary>The listed components instead of those of the card, one step each, so that a refusal names its component.</summary>
    private static bool Replace(IZlecenieProdukcyjneMontowania order,
        IEnumerable<(Asortyment Product, decimal QuantityPerKit, JednostkaMiaryAsortymentu Unit)> components,
        AssemblyProductionDto result, ILogger logger)
    {
        foreach (var line in order.Dane.Pozycje.OfType<PozycjaSkladnik>().ToList())
        {
            var symbol = line.AsortymentAktualny?.Symbol;
            if (!Attempt(result, logger, $"Removing component {symbol} of the card", () => order.Dane.Pozycje.Remove(line)))
            {
                return false;
            }
        }

        return components.All(component => Attempt(result, logger, $"Adding component {component.Product.Symbol}",
            () => order.PozycjeSkladniki.Dodaj(component.Product, component.QuantityPerKit, component.Unit)));
    }

    /// <summary>
    /// What the RW takes of each stock-tracked component, and what was free of it in <paramref name="freeBefore"/>
    /// (<see cref="StockAtDate.FreeBeforeLines"/>).
    /// </summary>
    private static List<Rules.ComponentNeed> Needs(IEnumerable<PozycjaSkladnik> components, IReadOnlyDictionary<int, decimal> freeBefore) => components
        .Where(line => line.AsortymentAktualny.Rodzaj.StanyMagazynowe)
        .Select(line => new Rules.ComponentNeed(line.AsortymentAktualny.Id, line.AsortymentAktualny.Symbol,
            ProductReader.UnitSymbol(line.AsortymentAktualny.PodstawowaJednostkaMiaryAsortymentu), Reader.TotalInBaseUnit(line),
            freeBefore.TryGetValue(line.AsortymentAktualny.Id, out var free) ? free : null))
        .ToList();

    /// <summary>One step Nexo may refuse (a card that is not a kit, a missing right of the operator).</summary>
    private static bool Attempt(AssemblyProductionDto result, ILogger logger, string step, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            result.Refusals.Add($"{step}: {SdkRejection.Text(ex, logger, step)}");
            return false;
        }
    }

    private static void Place(DokumentZPM header, Magazyn warehouse)
    {
        header.Magazyn = warehouse;
        header.MagazynSkladnikow = warehouse;
    }

    /// <summary>What the order holds before a save, or after it as the database has it, against the request.</summary>
    private static List<string> OrderErrors(DokumentZPM order, string kitSymbol, AssemblyProductionOrder request)
    {
        var errors = new List<string>();
        if (!string.Equals(order.NumerReferencyjny, request.ReferenceKey, StringComparison.Ordinal))
        {
            errors.Add("The order does not carry the key of the request.");
        }

        var kitLine = order.PozycjaKomplet;
        var kitId = kitLine.AsortymentAktualny?.Id;
        if (kitId != request.KitId || kitLine.Ilosc != request.Quantity)
        {
            errors.Add($"The order assembles {kitLine.Ilosc} x product {kitId}, not {request.Quantity} x {request.KitId}.");
        }

        if (request.Components != null)
        {
            errors.AddRange(Rules.CompositionErrors(request.Components, kitLine.PozycjeSkladnik.Select(Reader.Held).ToList(), kitLine.Ilosc));
        }
        else if (RealizationRules.KitRefusal(kitSymbol, definitionComponents: null, kitLine.PozycjeSkladnik.Count) is string empty)
        {
            errors.Add(empty);
        }
        else
        {
            errors.AddRange(Rules.TotalErrors(kitLine.PozycjeSkladnik.Select(Reader.Held), kitLine.Ilosc));
        }

        return errors;
    }
}
