using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using RealizationRules = NexoSferaApi.Helpers.AssemblyRealizationRules;
using Rules = NexoSferaApi.Helpers.AssemblyProductionRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// An assembly order (ZPM) realized on save into an RW and a PW, like <see cref="AssemblyRealization"/>, but with the
/// caller's own components when the request lists them.
/// </summary>
/// <remarks>
/// <para>
/// <c>IPozycjeSkladniki</c> has no call that removes a component, and the order's own <c>Usun()</c> deletes the whole order.
/// Subiekt's assembly window removes a component line from <c>Dokument.Pozycje</c> and calls <c>Przelicz()</c>
/// (<c>PozycjeZPMEditingGridModel.UsunPozycje</c>, 63.0.0.9652), and so does this. The business object then renumbers the
/// lines and drops the line's RW position. Nexo asks for the operator's right to change component quantities.
/// </para>
/// <para>
/// The kit quantity is set before the components are added: a later change would not rescale a component whose quantity is
/// locked on the kit card (<c>SkladnikKompletu.BlokujIlosc</c>), while <c>Dodaj</c> always multiplies by the kits.
/// </para>
/// <para>
/// The RW is made of the component lines of the document, the PW of those of the kit line, so both must hold the same ones.
/// </para>
/// </remarks>
public static class AssemblyProduction
{
    private const string IssueSymbol = "RW";
    private const string ReceiptSymbol = "PW";

    public static AssemblyProductionDto Create(Uchwyt sfera, AssemblyProductionOrder request, ILogger logger)
    {
        var result = new AssemblyProductionDto
        {
            Apply = request.Apply,
            KitId = request.KitId,
            Quantity = request.Quantity,
            WarehouseSymbol = request.WarehouseSymbol,
            Composition = request.Components == null ? Rules.FromCard : Rules.FromList,
        };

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
            return result;
        }

        result.KitSymbol = kit!.Symbol;
        result.Status = Describe(status);

        var orders = sfera.ZleceniaProdukcyjneMontowania();
        using var order = orders.Utworz();
        var header = order.Dane;
        result.StatusBefore = Describe(header.StatusDokumentu);

        Place(header, warehouse!);
        if (!Attempt(result, logger, "Choosing the kit", () => order.Montuj(kit)))
        {
            return result;  // disposed unsaved, here and below
        }

        var kitLine = header.PozycjaKomplet;
        if (kitLine == null)
        {
            result.Refusals.Add($"Nexo made no kit line for {kit.Symbol}.");
            return result;
        }

        // Montuj fills the order from the kit card; whatever it set, the warehouse is the request's.
        Place(header, warehouse!);
        kitLine.Ilosc = request.Quantity;
        result.CardComponents = ComponentLines(kitLine);

        if ((request.Components != null && !Attempt(result, logger, "Replacing the components", () => Replace(order, components)))
            || !Attempt(result, logger, "Setting the status", () => header.StatusDokumentu = status))
        {
            return result;
        }

        order.Przelicz();
        result.Components = ComponentLines(kitLine);
        result.Refusals.AddRange(OrderErrors(kitLine, kit.Symbol, request));

        var ofKit = kitLine.PozycjeSkladnik.ToList();
        var ofDocument = header.Pozycje.OfType<PozycjaSkladnik>().ToList();
        if (ofKit.Count != ofDocument.Count || ofDocument.Except(ofKit, ReferenceEqualityComparer.Instance).Any())
        {
            result.Refusals.Add($"The order holds {ofDocument.Count} component lines, its kit line {ofKit.Count}: they are not the same ones.");
        }

        var businessObject = (IObiektBiznesowy)order;
        result.CanSave = businessObject.MoznaZapisac;
        result.NexoMessages = SdkErrors.Notes(businessObject);
        if (result.CanSave == false)
        {
            result.Refusals.AddRange(SdkErrors.Of(businessObject));
        }

        if (!request.Apply || result.Refusals.Count > 0 || result.CanSave == false)
        {
            return result;
        }

        // An exception here leaves the outcome unknown; the controller says so.
        var reported = order.Zapisz();
        var orderId = SdkMember.Read(() => header.Id, 0);
        result.Saved = orderId > 0 && orders.Dane.Wszystkie().Any(d => d.Id == orderId);
        if (!result.Saved)
        {
            result.Refusals.AddRange(SdkErrors.Of(businessObject));
            result.Refusals.Add($"Zapisz() returned {reported}, and the order is not in the database.");
            return result;
        }

        // The order is saved: a failed read must not hide its id.
        result.Order = new AssemblyProductionDocumentDto { Id = orderId };
        result.State = RealizationRules.State(orderSaved: true, hasIssue: true, hasReceipt: true, readBackErrors: 1);
        try
        {
            ReadBack(sfera, result, orderId, request);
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

        return result;
    }

    /// <summary>The product card and its unit for each requested component; what is missing goes to <paramref name="refusals"/>.</summary>
    private static List<(Asortyment Product, decimal QuantityPerKit, JednostkaMiaryAsortymentu Unit)> Find(
        Uchwyt sfera, IEnumerable<AssemblyProductionComponent> components, List<string> refusals)
    {
        var found = new List<(Asortyment, decimal, JednostkaMiaryAsortymentu)>();
        foreach (var component in components)
        {
            var product = sfera.Asortymenty().Dane.Wszystkie().FirstOrDefault(a => a.Id == component.ProductId);
            if (product == null)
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

    private static void Replace(IZlecenieProdukcyjneMontowania order,
        IEnumerable<(Asortyment Product, decimal QuantityPerKit, JednostkaMiaryAsortymentu Unit)> components)
    {
        foreach (var line in order.Dane.Pozycje.OfType<PozycjaSkladnik>().ToList())
        {
            order.Dane.Pozycje.Remove(line);
        }

        foreach (var (product, quantityPerKit, unit) in components)
        {
            order.PozycjeSkladniki.Dodaj(product, quantityPerKit, unit);
        }
    }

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
    private static List<string> OrderErrors(PozycjaKomplet kitLine, string kitSymbol, AssemblyProductionOrder request)
    {
        var errors = new List<string>();
        var kitId = kitLine.AsortymentAktualny?.Id;
        if (kitId != request.KitId || kitLine.Ilosc != request.Quantity)
        {
            errors.Add($"The order assembles {kitLine.Ilosc} x product {kitId}, not {request.Quantity} x {request.KitId}.");
        }

        if (request.Components != null)
        {
            errors.AddRange(Rules.CompositionErrors(request.Components, kitLine.PozycjeSkladnik.Select(Held).ToList(), kitLine.Ilosc));
        }
        else if (RealizationRules.KitRefusal(kitSymbol, definitionComponents: null, kitLine.PozycjeSkladnik.Count) is string empty)
        {
            errors.Add(empty);
        }

        return errors;
    }

    /// <summary>
    /// After a save: the order, its RW and its PW as the database holds them, the RW against the order's components, the PW
    /// against the kit, and the cost of the PW against that of the RW.
    /// </summary>
    private static void ReadBack(Uchwyt sfera, AssemblyProductionDto result, int orderId, AssemblyProductionOrder request)
    {
        // A projection is a fresh query: what the database holds, not what the order object still has in memory.
        var links = sfera.ZleceniaProdukcyjneMontowania().Dane.Wszystkie()
            .Where(d => d.Id == orderId)
            .Select(d => new { IssueId = (int?)d.DokumentRozchodujacy.Id, ReceiptId = (int?)d.DokumentPrzychodujacyPW.Id })
            .First();
        var saved = sfera.ZleceniaProdukcyjneMontowania().Dane.Wszystkie().First(d => d.Id == orderId);
        var kitLine = saved.PozycjaKomplet;
        var components = kitLine.PozycjeSkladnik.OrderBy(line => line.LP).ToList();
        result.Order = Document(saved, ComponentLines(kitLine));
        result.Differences.AddRange(OrderErrors(kitLine, result.KitSymbol!, request));

        if (links.IssueId is int issueId)
        {
            var issue = sfera.RozchodyWewnetrzne().Dane.Wszystkie().FirstOrDefault(d => d.Id == issueId);
            result.Issue = issue == null ? null : Document(issue, Lines(issue));
            var planned = components
                .Where(line => line.AsortymentAktualny.Rodzaj.StanyMagazynowe)
                .Select(line => new RealizationRules.Line(line.AsortymentAktualny.Symbol,
                    RealizationRules.TotalInBaseUnit(line.Ilosc, line.IloscWJednostceBazowej, line.IloscSumaryczna)));
            result.Differences.AddRange(LineErrors(IssueSymbol, issueId, issue, planned));
        }

        if (links.ReceiptId is int receiptId)
        {
            var receipt = sfera.PrzychodyWewnetrzne().Dane.Wszystkie().FirstOrDefault(d => d.Id == receiptId);
            result.Receipt = receipt == null ? null : Document(receipt, Lines(receipt));
            result.Differences.AddRange(LineErrors(ReceiptSymbol, receiptId, receipt,
                new[] { new RealizationRules.Line(kitLine.AsortymentAktualny.Symbol, kitLine.IloscWJednostceBazowej) }));
        }

        if (result.Issue != null && result.Receipt != null
            && Rules.CostError(result.Issue.WarehouseCost, result.Receipt.WarehouseCost) is string cost)
        {
            result.Differences.Add(cost);
        }

        result.State = RealizationRules.State(true, links.IssueId != null, links.ReceiptId != null, result.Differences.Count);
    }

    private static List<string> LineErrors(string symbol, int id, Dokument? document, IEnumerable<RealizationRules.Line> planned) =>
        document == null
            ? new List<string> { $"The order links document {id}, which is not a readable {symbol}." }
            : RealizationRules.LineErrors(symbol, planned,
                document.Pozycje.Select(line => new RealizationRules.Line(line.AsortymentAktualny.Symbol, line.IloscWJednostceBazowej)));

    private static AssemblyProductionDocumentDto Document(Dokument document, List<AssemblyProductionLineDto> lines) => new()
    {
        Id = document.Id,
        Number = SdkMember.Text(() => document.NumerWewnetrzny.PelnaSygnatura),
        Symbol = document.Symbol,
        Status = Describe(document.StatusDokumentu),
        WarehouseCost = lines.Sum(line => line.WarehouseCost ?? 0m),
        NetValue = lines.Sum(line => line.NetValue ?? 0m),
        Lines = lines,
    };

    private static List<AssemblyProductionLineDto> Lines(Dokument document) =>
        document.Pozycje.OrderBy(line => line.LP).Select(Line).ToList();

    private static List<AssemblyProductionLineDto> ComponentLines(PozycjaKomplet kitLine) => kitLine.PozycjeSkladnik
        .OrderBy(line => line.LP)
        .Select(component =>
        {
            var line = Line(component);
            line.QuantityPerKit = component.Ilosc;
            line.Quantity = component.IloscSumaryczna;
            line.NetValue = SdkMember.Read<decimal?>(() => component.WartoscSumaryczna.NettoPoRabacie, null);
            return line;
        })
        .ToList();

    private static AssemblyProductionLineDto Line(PozycjaDokumentu line) => new()
    {
        ProductId = SdkMember.Read<int?>(() => line.AsortymentAktualny.Id, null),
        Symbol = SdkMember.Text(() => line.AsortymentAktualny.Symbol),
        Unit = ProductReader.UnitSymbol(line.JednostkaMiaryAs),
        Quantity = line.Ilosc,
        WarehouseCost = SdkMember.Read<decimal?>(() => line.KosztMagazynowy, null),
        NetValue = SdkMember.Read<decimal?>(() => line.Wartosc.NettoPoRabacie, null),
    };

    private static Rules.HeldComponent Held(PozycjaSkladnik line) => new(
        line.AsortymentAktualny?.Id ?? 0, ProductReader.UnitSymbol(line.JednostkaMiaryAs), line.Ilosc, line.IloscSumaryczna,
        line.JednostkaMiaryAs?.Precyzja);

    private static string? Describe(StatusDokumentu? status) => status == null ? null : $"{status.Id} {status.Nazwa}";
}
