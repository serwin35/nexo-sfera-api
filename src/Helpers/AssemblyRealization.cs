using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.EgzekutorMagazynowy;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Mox.ObiektyBiznesowe;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using Rules = NexoSferaApi.Helpers.AssemblyRealizationRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// An assembly order (ZPM) of a kit, realized into an RW of its components and a PW of the kit on a stated day, through
/// the typed SDK (<c>Uchwyt.ZleceniaProdukcyjneMontowania()</c>, <c>IZlecenieProdukcyjneMontowania</c>).
/// </summary>
/// <remarks>
/// How Nexo realizes an order, from ZM MG/2024/11/1 (id 117570) that the owner entered in Subiekt on 5.12.2026: the order
/// is in status 35 "Przyjęty towar", <c>DokumentRozchodujacy</c> is RW MG/2024/11/8 (117572, the four components) and
/// <c>DokumentPrzychodujacyPW</c> is PW MG/2024/11/8 (117571, 10x DMSUMDP00107_01). All three have entry and issue date
/// 17.11.2024, the order's <c>DataRozchodu</c> and <c>DataPrzychodu</c> too, and the stock rows of the RW and the PW are
/// dated 17.11.2024. The SDK has no call that builds an RW or a PW from an order (no <c>WypelnijNaPodstawieZPM</c>);
/// its refusals <c>NiedozwolonaRalizacjaPWKompletuBezRWSkladnikowDlaZPMBlad</c> and
/// <c>PWNieMozePrzyjmowacSkladnikowDokumentuZPMBlad</c> are about such links. So the order is saved in a status that
/// creates automatic documents, as an invoice in status 15 makes its WZ (<see cref="InvoiceStockIssue"/>), and one save
/// makes the order, the RW and the PW.
/// <para>Dates: Nexo numbers by <c>DataWprowadzenia</c> and the order carries the days of its stock movements
/// (<c>DataRozchodu</c>, <c>DataPrzychodu</c>), so all four dates are set and read back before the save; after it the
/// RW's and PW's own dates and stock rows are read back too.</para>
/// </remarks>
public static class AssemblyRealization
{
    private const string IssueSymbol = "RW";
    private const string ReceiptSymbol = "PW";

    public static AssemblyRealizationDto Realize(Uchwyt sfera, RealizeAssemblyRequest request, DateTime today, ILogger logger)
    {
        var kitSymbol = request.KitSymbol?.Trim();
        var warehouseSymbol = request.WarehouseSymbol?.Trim();
        var result = new AssemblyRealizationDto
        {
            Apply = request.Apply,
            KitSymbol = kitSymbol,
            Quantity = request.Quantity,
            WarehouseSymbol = warehouseSymbol,
            IssueDate = request.IssueDate?.Date,
        };

        result.Refusals.AddRange(Rules.RequestRefusals(kitSymbol, request.Quantity, warehouseSymbol, request.IssueDate, today));
        if (result.Refusals.Count > 0)
        {
            return result;
        }

        var day = request.IssueDate!.Value.Date;
        var kit = sfera.Asortymenty().Dane.Wszystkie().FirstOrDefault(a => a.Symbol == kitSymbol);
        if (kit == null)
        {
            result.NotFound = true;
            result.Refusals.Add($"Product {kitSymbol} not found.");
            return result;
        }

        result.KitName = kit.Nazwa;
        var warehouse = sfera.Magazyny().Dane.Wszystkie().FirstOrDefault(m => m.Symbol == warehouseSymbol);
        if (warehouse == null)
        {
            result.NotFound = true;
            result.Refusals.Add($"Warehouse {warehouseSymbol} not found.");
            return result;
        }

        var statusId = request.StatusId ?? Rules.DefaultStatusId;
        var status = sfera.StatusyDokumentow().Dane.Wszystkie().FirstOrDefault(s => s.Id == statusId);
        if (status == null)
        {
            result.Refusals.Add($"Status {statusId} not found.");
            return result;
        }

        result.Status = Describe(status);
        var statusRefusal = Rules.StatusRefusal(status.Id, status.Nazwa, status.TworzDokumentyAutomatyczne,
            status.SkutekMagazynowyPrzyjecia, status.SkutekMagazynowyWydania);
        var definition = SdkMember.Read<int?>(() => kit.SkladnikiKompletu.Count, null);
        var notKit = Rules.KitRefusal(kit.Symbol, definition, filledComponents: null);
        if (statusRefusal != null || notKit != null)
        {
            result.Refusals.AddRange(new[] { statusRefusal, notKit }.Where(r => r != null).Select(r => r!));
            return result;
        }

        // Before Montuj, which adds the components of the card. When they cannot be read here, the check below refuses them.
        var freeBefore = StockAtDate.FreeBeforeLines(sfera.PodajObiektTypu<IMagazynier>(), StockAtDate.EndOfDay(day),
            SdkMember.Read(() => kit.SkladnikiKompletu.Select(part => part.Skladnik).ToList(), new List<Asortyment>()).Where(StockTracked),
            warehouse);

        var orders = sfera.ZleceniaProdukcyjneMontowania();
        using var order = orders.Utworz();
        var header = order.Dane;
        result.StatusBefore = Describe(header.StatusDokumentu);

        Place(header, warehouse, day);
        order.Montuj(kit);
        var kitLine = header.PozycjaKomplet;
        if (kitLine == null)
        {
            result.Refusals.Add($"Nexo made no kit line for {kit.Symbol}.");
            return result;  // disposed unsaved
        }

        // The components follow the kit quantity (NiePrzeliczajSkladnikowPoZmianieIlosciKompletu stays false).
        kitLine.Ilosc = request.Quantity;

        // Montuj fills the order from the kit card; whatever it set, the warehouse and the four dates are the request's.
        Place(header, warehouse, day);
        header.StatusDokumentu = status;
        if (!string.IsNullOrWhiteSpace(request.Notes))
        {
            header.Uwagi = request.Notes.Trim();
        }

        order.Przelicz();

        result.Kit = Line(kitLine);
        var components = kitLine.PozycjeSkladnik.ToList();
        var filled = Rules.KitRefusal(kit.Symbol, definition, components.Count);
        if (filled != null)
        {
            result.Refusals.Add(filled);
            return result;
        }

        foreach (var line in components)
        {
            var product = line.AsortymentAktualny;
            var stockTracked = StockTracked(product);
            result.Components.Add(new AssemblyRealizationComponentDto
            {
                Symbol = product.Symbol,
                Name = product.Nazwa,
                Unit = Unit(line),
                PerKit = line.Ilosc,
                Total = line.IloscSumaryczna,
                TotalInBaseUnit = Rules.TotalInBaseUnit(line.Ilosc, line.IloscWJednostceBazowej, line.IloscSumaryczna),
                UnitPrice = SdkMember.Read<decimal?>(() => line.Cena.NettoPoRabacie, null),
                StockTracked = stockTracked,
                FreeOnIssueDate = stockTracked && freeBefore.TryGetValue(product.Id, out var free) ? free : null,
            });
        }

        result.Refusals.AddRange(Rules.ComponentTotalErrors(
            result.Components.Select(c => (c.Symbol ?? "?", c.PerKit, c.Total)), kitLine.Ilosc));
        result.Refusals.AddRange(Rules.LineErrors("Order kit", new[] { new Rules.Line(kit.Symbol, request.Quantity) },
            new[] { new Rules.Line(kitLine.AsortymentAktualny.Symbol, kitLine.Ilosc) }));

        result.Shortages = Rules.Shortages(result.Components
            .Where(c => c.StockTracked)
            .Select(c => new Rules.ComponentNeed(c.Symbol ?? "?", c.TotalInBaseUnit, c.FreeOnIssueDate)), day);
        if (result.Shortages.Count > 0)
        {
            // Said before the save, because MoznaZapisac stays true for such an order (S-6 of COD-5653).
            result.Refusals.Add($"Not enough free stock on {Rules.Day(day)} for the RW of the components.");
        }

        result.Refusals.AddRange(OrderDateErrors(header, day));
        result.NumberPreview = SdkMember.Text(() => order.ZrodloNumerowRezerwujace.PodajPrzewidywanyNumer(header).ToString());
        var businessObject = (IObiektBiznesowy)order;
        result.CanSave = SdkMember.Read<bool?>(() => businessObject.MoznaZapisac, null);
        if (result.CanSave == false)
        {
            result.Errors.AddRange(SdkErrors.Of(businessObject));
        }

        if (!request.Apply || result.Refusals.Count > 0 || result.CanSave == false)
        {
            return result;  // disposed unsaved: nothing changes
        }

        bool saveReturned = false;
        try
        {
            saveReturned = order.Zapisz();
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Zapisz() threw: {SdkRejection.Text(ex, logger, "Saving the realized assembly order")}");
        }

        if (!saveReturned)
        {
            result.Errors.AddRange(SdkErrors.Of(businessObject));
        }

        // Saved means "in the database", whatever Zapisz said: the state below must name what stays.
        var orderId = SdkMember.Read(() => header.Id, 0);
        result.Saved = orderId > 0 && orders.Dane.Wszystkie().Any(d => d.Id == orderId);
        if (!saveReturned && result.Saved)
        {
            result.Errors.Add($"Zapisz() did not report success, yet order {orderId} is in the database.");
        }

        if (result.Saved)
        {
            ReadBack(sfera, result, orderId, kit.Symbol, warehouse, day);
        }

        return result;
    }

    /// <summary>A card whose kind cannot be read is checked like goods.</summary>
    private static bool StockTracked(Asortyment product) => SdkMember.Read<bool?>(() => product.Rodzaj.StanyMagazynowe, null) != false;

    /// <summary>The warehouse of the kit and of the components, and the four dates, on the order's data.</summary>
    private static void Place(DokumentZPM header, Magazyn warehouse, DateTime day)
    {
        header.Magazyn = warehouse;
        header.MagazynSkladnikow = warehouse;
        header.DataWprowadzenia = day;
        header.DataWydaniaWystawienia = day;
        header.DataRozchodu = day;
        header.DataPrzychodu = day;
    }

    private static List<string> OrderDateErrors(DokumentZPM header, DateTime day) => Rules.DateErrors("Order", day,
        ("DataWprowadzenia", header.DataWprowadzenia),
        ("DataWydaniaWystawienia", header.DataWydaniaWystawienia),
        ("DataRozchodu", header.DataRozchodu),
        ("DataPrzychodu", header.DataPrzychodu));

    /// <summary>
    /// After a save: the order as the database holds it, its RW and PW, their dates and stock rows, and their lines against
    /// the order. Fills <c>State</c>, <c>StayedSaved</c> and <c>Differences</c>.
    /// </summary>
    private static void ReadBack(Uchwyt sfera, AssemblyRealizationDto result, int orderId, string kitSymbol, Magazyn warehouse, DateTime day)
    {
        // A projection is a fresh query: what the database holds, not what the order object still has in memory.
        var links = sfera.ZleceniaProdukcyjneMontowania().Dane.Wszystkie()
            .Where(d => d.Id == orderId)
            .Select(d => new
            {
                IssueId = (int?)d.DokumentRozchodujacy.Id,
                ReceiptId = (int?)d.DokumentPrzychodujacyPW.Id,
                CorrectionId = (int?)d.DokumentPrzychodujacyKRW.Id,
            })
            .FirstOrDefault();
        var saved = sfera.ZleceniaProdukcyjneMontowania().Dane.Wszystkie().First(d => d.Id == orderId);
        var differences = new List<string>();

        var kitLine = saved.PozycjaKomplet;
        var components = kitLine?.PozycjeSkladnik.ToList() ?? new List<PozycjaSkladnik>();
        result.Order = new RealizedDocumentDto
        {
            Id = saved.Id,
            Number = Number(saved),
            Symbol = saved.Symbol,
            Status = Describe(saved.StatusDokumentu),
            WarehouseSymbol = SdkMember.Text(() => saved.Magazyn.Symbol),
            EntryDate = saved.DataWprowadzenia,
            IssueDate = saved.DataWydaniaWystawienia,
            IssueMovementDate = saved.DataRozchodu,
            ReceiptMovementDate = saved.DataPrzychodu,
            Lines = (kitLine == null ? Enumerable.Empty<PozycjaDokumentu>() : new PozycjaDokumentu[] { kitLine })
                .Concat(components)
                .Select(Line)
                .ToList(),
        };
        differences.AddRange(OrderDateErrors(saved, day));

        if (kitLine == null)
        {
            differences.Add("The saved order has no kit line.");
        }

        // The order is the plan the RW and the PW must match: its stock-tracked components and its kit, in base units.
        var plannedIssue = components
            .Where(c => StockTracked(c.AsortymentAktualny))
            .Select(c => new Rules.Line(c.AsortymentAktualny.Symbol, Rules.TotalInBaseUnit(c.Ilosc, c.IloscWJednostceBazowej, c.IloscSumaryczna)))
            .ToList();
        var plannedReceipt = kitLine == null
            ? new List<Rules.Line>()
            : new List<Rules.Line> { new(kitSymbol, kitLine.IloscWJednostceBazowej) };

        // By id from the RW and PW sets, else through the order's own link: a document of another kind still has to be
        // named as saved, and its symbol check below says it is not an RW / PW.
        DokumentMagazynowy? issue = links?.IssueId is int issueId
            ? sfera.RozchodyWewnetrzne().Dane.Wszystkie().FirstOrDefault(d => d.Id == issueId)
              ?? SdkMember.Read<DokumentMagazynowy?>(() => saved.DokumentRozchodujacy, null)
            : null;
        if (links?.IssueId != null && issue == null)
        {
            differences.Add($"The order links issue document {links.IssueId}, which could not be read.");
        }

        if (issue != null)
        {
            result.Issue = Document(issue, IssueStockDates(sfera, issue));
            differences.AddRange(DocumentErrors(result.Issue, IssueSymbol, day));
            differences.AddRange(Rules.LineErrors(IssueSymbol, plannedIssue, result.Issue.Lines.Select(PlannedLine)));
        }

        DokumentMagazynowy? receipt = links?.ReceiptId is int receiptId
            ? sfera.PrzychodyWewnetrzne().Dane.Wszystkie().FirstOrDefault(d => d.Id == receiptId)
              ?? SdkMember.Read<DokumentMagazynowy?>(() => saved.DokumentPrzychodujacyPW, null)
            : null;
        if (links?.ReceiptId != null && receipt == null)
        {
            differences.Add($"The order links receipt document {links.ReceiptId}, which could not be read.");
        }

        if (receipt != null)
        {
            result.Receipt = Document(receipt, ReceiptDate.StockDates(sfera, receipt));
            differences.AddRange(DocumentErrors(result.Receipt, ReceiptSymbol, day));
            differences.AddRange(Rules.LineErrors(ReceiptSymbol, plannedReceipt, result.Receipt.Lines.Select(PlannedLine)));
        }

        if (links?.CorrectionId != null)
        {
            differences.Add($"The order also links an RW correction (KRW) {links.CorrectionId}; an assembly makes none.");
        }

        if (!string.Equals(result.Order.WarehouseSymbol, warehouse.Symbol, StringComparison.OrdinalIgnoreCase))
        {
            differences.Add($"The order is in warehouse {result.Order.WarehouseSymbol}, not {warehouse.Symbol}.");
        }

        result.Differences = differences;
        result.State = Rules.State(true, links?.IssueId != null, links?.ReceiptId != null, differences.Count);

        // Every document the order links stays, read or not.
        var stayed = new List<string> { Saved(result.Order) };
        if (links?.IssueId is int linkedIssue)
        {
            stayed.Add(result.Issue != null ? Saved(result.Issue) : $"issue document id {linkedIssue} (not read)");
        }

        if (links?.ReceiptId is int linkedReceipt)
        {
            stayed.Add(result.Receipt != null ? Saved(result.Receipt) : $"receipt document id {linkedReceipt} (not read)");
        }

        if (links?.CorrectionId is int linkedCorrection)
        {
            stayed.Add($"KRW id {linkedCorrection}");
        }

        result.StayedSaved = stayed;
    }

    private static List<string> DocumentErrors(RealizedDocumentDto document, string symbol, DateTime day)
    {
        var name = document.Number ?? $"{symbol} {document.Id}";
        var errors = new List<string>();
        if (!string.Equals(document.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name} is {document.Symbol}, not {symbol}.");
        }

        errors.AddRange(Rules.DateErrors(name, day, ("DataWprowadzenia", document.EntryDate), ("DataWydaniaWystawienia", document.IssueDate)));
        errors.AddRange(Rules.StockDateErrors(name, day, document.StockDates));
        return errors;
    }

    /// <summary>Distinct days of the stock issues (<c>Rozchody</c>) made by the RW's lines, read only.</summary>
    private static List<DateTime> IssueStockDates(Uchwyt sfera, Dokument header)
    {
        var issueIds = header.Pozycje
            .Select(p => SdkMember.Read<int?>(() => p.Wydanie.Id, null))
            .Where(id => id != null)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        if (issueIds.Count == 0)
        {
            return new List<DateTime>();
        }

        var magazynier = sfera.PodajObiektTypu<IMagazynier>();
        return magazynier.Dane.Rozchody("Wydanie")
            .Where(r => issueIds.Contains(r.Wydanie.Id))
            .Select(r => r.Data)
            .ToList()
            .Select(at => at.Date)
            .Distinct()
            .OrderBy(at => at)
            .ToList();
    }

    private static RealizedDocumentDto Document(DokumentMagazynowy document, List<DateTime> stockDates) => new()
    {
        Id = document.Id,
        Number = Number(document),
        Symbol = document.Symbol,
        Status = Describe(document.StatusDokumentu),
        WarehouseSymbol = SdkMember.Text(() => document.Magazyn.Symbol),
        EntryDate = document.DataWprowadzenia,
        IssueDate = document.DataWydaniaWystawienia,
        StockDates = stockDates,
        Lines = document.Pozycje.OrderBy(p => p.LP).Select(Line).ToList(),
    };

    private static RealizedLineDto Line(PozycjaDokumentu line) => new()
    {
        Id = line.Id,
        Lp = line.LP,
        Symbol = SdkMember.Text(() => line.AsortymentAktualny.Symbol),
        Quantity = line.Ilosc,
        Unit = Unit(line),
        QuantityInBaseUnit = line.IloscWJednostceBazowej,
        UnitPrice = SdkMember.Read<decimal?>(() => line.Cena.NettoPoRabacie, null),
        Value = SdkMember.Read<decimal?>(() => line.Wartosc.NettoPoRabacie, null),
        WarehouseCost = SdkMember.Read<decimal?>(() => line.KosztMagazynowy, null),
    };

    private static Rules.Line PlannedLine(RealizedLineDto line) => new(line.Symbol ?? "?", line.QuantityInBaseUnit);

    private static string Saved(RealizedDocumentDto document) =>
        $"{document.Number} (id {document.Id}), dated {(document.IssueDate is DateTime at ? Rules.Day(at) : "-")}";

    private static string? Unit(PozycjaDokumentu line) => SdkMember.Text(() => line.JednostkaMiaryAs.JednostkaMiary.Symbol);

    private static string? Number(Dokument document) =>
        SdkMember.Text(() => document.NumerWewnetrzny.PelnaSygnatura) ?? document.Symbol;

    private static string? Describe(StatusDokumentu? status) => status == null
        ? null
        : $"{status.Id} {status.Nazwa} (auto {status.TworzDokumentyAutomatyczne}, receipt {status.SkutekMagazynowyPrzyjecia?.ToString() ?? "-"}, " +
          $"issue {status.SkutekMagazynowyWydania?.ToString() ?? "-"})";
}
