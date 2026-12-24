using System.Globalization;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using RealizationRules = NexoSferaApi.Helpers.AssemblyRealizationRules;
using Rules = NexoSferaApi.Helpers.AssemblyProductionRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed reads of assembly orders (ZPM) with the RW and the PW made of them: by key, by kit, and by document id. The save in
/// <see cref="AssemblyProduction"/> reads its result back here too.
/// </summary>
/// <remarks>
/// <para>
/// A caller decides on these reads whether to issue material again. So a failed search or an unreadable member throws (the
/// controller answers 503), and nothing falls back to 0, null, or a shorter list: no <c>SafeGetAll</c>, no
/// <see cref="SdkMember"/>. Only <see cref="Held(DokumentZPM)"/> gives 0 for a missing kit line or product: that matches no request.
/// </para>
/// <para>
/// The same holds for documents outside the branches of the API key (<see cref="DocumentReadScope"/>). They are not shown,
/// but they are not passed over either: the answer is a conflict or <see cref="ReadStatus.Forbidden"/>, never "not found".
/// This is a deliberate exception to <see cref="RequestBranch.NotAccessible"/>: a hidden order answered as a missing one
/// would be assembled again.
/// </para>
/// <para>Must run on the SDK thread. <c>Dane.Wszystkie()</c> does not track entities, so each query reads the database.</para>
/// </remarks>
public static class AssemblyOrderReader
{
    public const string OrderSymbol = "ZM";
    public const string IssueSymbol = "RW";
    public const string ReceiptSymbol = "PW";

    public enum ReadStatus
    {
        Found,

        /// <summary>The search worked, and there is no such document (or kit).</summary>
        NotFound,

        /// <summary>The key or the id belongs to something else than the assembly order, RW or PW asked for.</summary>
        Conflict,

        /// <summary>Part of the answer lies in branches the API key was not granted.</summary>
        Forbidden,
    }

    public sealed record ReadResult<T>(ReadStatus Status, T? Data = null, string? Message = null) where T : class;

    /// <summary>The documents with a key: those the API key may see, and how many it may not.</summary>
    public sealed record KeyHolders(List<ShopSaleExistingDocumentDto> Visible, int Hidden, DokumentZPM? Order);

    /// <summary>What <c>GET by-reference</c> answers with: the order, or the documents that stand in its way.</summary>
    public sealed record KeyLookup(ReadStatus Status, AssemblyOrderDto? Order, List<ShopSaleExistingDocumentDto> Holders);

    /// <summary>
    /// The documents of every type with <paramref name="key"/> in any letter case. <see cref="KeyHolders.Order"/> is set when
    /// exactly one document has it and that one is an assembly order the API key may see.
    /// </summary>
    public static KeyHolders WithKey(Uchwyt sfera, string key, IReadOnlyCollection<string> grantedBranches)
    {
        var found = DocumentByReference.Find(sfera, key);
        var branches = DocumentReadScope.Branches(sfera, found.Select(document => document.Id), grantedBranches);
        var (visible, hidden) = DocumentReadScope.Visible(found, document => document.Id, branches, grantedBranches);
        return new KeyHolders(visible.Select(DocumentByReference.Summary).ToList(), hidden,
            found.Count == 1 && hidden == 0 ? found[0] as DokumentZPM : null);
    }

    public static KeyLookup ByKey(Uchwyt sfera, string key, IReadOnlyCollection<string> grantedBranches)
    {
        var holders = WithKey(sfera, key, grantedBranches);
        if (holders.Visible.Count == 0 && holders.Hidden == 0)
        {
            return new KeyLookup(ReadStatus.NotFound, null, holders.Visible);
        }

        if (holders.Order == null || !string.Equals(holders.Order.NumerReferencyjny, key, StringComparison.Ordinal))
        {
            return new KeyLookup(ReadStatus.Conflict, null, holders.Visible);
        }

        var order = new AssemblyOrderDto();
        Fill(sfera, order, holders.Order.Id);
        return new KeyLookup(ReadStatus.Found, order, holders.Visible);
    }

    /// <summary>The order as <see cref="Rules.IsReplay"/> compares it with a request.</summary>
    public static Rules.HeldOrder Held(DokumentZPM order)
    {
        var kitLine = order.PozycjaKomplet;
        return new Rules.HeldOrder(order.NumerReferencyjny, kitLine?.AsortymentAktualny?.Id, kitLine?.IloscWJednostceBazowej ?? 0m,
            kitLine?.PozycjeSkladnik.Select(Held).ToList() ?? new List<Rules.HeldComponent>());
    }

    /// <summary>
    /// A component line, saved or not. The product through the navigation: the foreign key of an unsaved line may not be set yet.
    /// </summary>
    public static Rules.HeldComponent Held(PozycjaSkladnik line) => new(
        line.AsortymentAktualny?.Id ?? 0, Unit(line), line.Ilosc, line.IloscSumaryczna, line.JednostkaMiaryAs?.Precyzja);

    /// <summary>
    /// Every assembly order of the kit dated <paramref name="from"/> or later, cancelled ones included. One query without a
    /// limit: the list is complete, or this throws or refuses. Both dates are the ones on the order: a backdated order has
    /// them in the past (<see cref="AssemblyRealization"/>), and Nexo keeps no time of entry to find it by.
    /// </summary>
    public static ReadResult<List<AssemblyOfKitDto>> OfKit(Uchwyt sfera, int kitId, DateTime from, IReadOnlyCollection<string> grantedBranches)
    {
        if (!sfera.Asortymenty().Dane.Wszystkie().Any(product => product.Id == kitId))
        {
            return new ReadResult<List<AssemblyOfKitDto>>(ReadStatus.NotFound, Message: $"Product {kitId} not found");
        }

        var rows = sfera.ZleceniaProdukcyjneMontowania().Dane.Wszystkie()
            .Where(order => order.PozycjaKomplet.AsortymentAktualnyId == kitId
                && (order.DataWprowadzenia >= from || order.DataWydaniaWystawienia >= from))
            .OrderBy(order => order.Id)
            .Select(order => new
            {
                order.Id,
                Number = order.NumerWewnetrzny.PelnaSygnatura,
                order.DataWydaniaWystawienia,
                Quantity = order.PozycjaKomplet.IloscWJednostceBazowej,
                order.NumerReferencyjny,
                IsCanceled = order.StatusDokumentu == null ? (bool?)null : order.StatusDokumentu.Uniewazniony,
                IssueId = (int?)order.DokumentRozchodujacy.Id,
                ReceiptId = (int?)order.DokumentPrzychodujacyPW.Id,
            })
            .ToList();
        if (Outside(sfera, rows.Select(row => row.Id), grantedBranches) is string refusal)
        {
            return new ReadResult<List<AssemblyOfKitDto>>(ReadStatus.Forbidden, Message: refusal);
        }

        return new ReadResult<List<AssemblyOfKitDto>>(ReadStatus.Found, rows
            .Select(row => new AssemblyOfKitDto
            {
                Id = row.Id,
                Number = row.Number,
                IssueDate = Day(row.DataWydaniaWystawienia),
                Quantity = row.Quantity,
                ReferenceKey = row.NumerReferencyjny,
                IsCanceled = row.IsCanceled,
                IssueId = row.IssueId,
                ReceiptId = row.ReceiptId,
            })
            .ToList());
    }

    /// <summary>
    /// Whether each document is still in Nexo and whether it is cancelled. An id of another kind of document is a conflict: its
    /// state would say nothing about the assembly.
    /// </summary>
    public static ReadResult<AssemblyDocumentsDto> States(Uchwyt sfera, int? orderId, int? issueId, int? receiptId,
        IReadOnlyCollection<string> grantedBranches)
    {
        var asked = new[] { (Id: orderId, Symbol: OrderSymbol), (Id: issueId, Symbol: IssueSymbol), (Id: receiptId, Symbol: ReceiptSymbol) };
        var ids = asked.Where(document => document.Id != null).Select(document => document.Id!.Value).Distinct().ToList();
        var found = sfera.Dokumenty().Dane.Wszystkie()
            .Where(document => ids.Contains(document.Id))
            .Select(document => new
            {
                document.Id,
                document.Symbol,
                Number = document.NumerWewnetrzny.PelnaSygnatura,
                IsCanceled = document.StatusDokumentu == null ? (bool?)null : document.StatusDokumentu.Uniewazniony,
            })
            .ToList()
            .ToDictionary(document => document.Id);
        if (Outside(sfera, found.Keys, grantedBranches) is string refusal)
        {
            return new ReadResult<AssemblyDocumentsDto>(ReadStatus.Forbidden, Message: refusal);
        }

        var others = asked
            .Where(document => document.Id is int id && found.TryGetValue(id, out var held)
                && !string.Equals(held.Symbol?.Trim(), document.Symbol, StringComparison.OrdinalIgnoreCase))
            .Select(document => $"Document {document.Id} is not a {document.Symbol}")
            .ToList();
        if (others.Count > 0)
        {
            return new ReadResult<AssemblyDocumentsDto>(ReadStatus.Conflict, Message: string.Join("; ", others));
        }

        AssemblyDocumentStateDto? State(int? asked) => asked is not int id
            ? null
            : found.TryGetValue(id, out var held)
                ? new AssemblyDocumentStateDto { Id = id, Exists = true, Number = held.Number, IsCanceled = held.IsCanceled }
                : new AssemblyDocumentStateDto { Id = id };

        return new ReadResult<AssemblyDocumentsDto>(ReadStatus.Found,
            new AssemblyDocumentsDto { Order = State(orderId), Issue = State(issueId), Receipt = State(receiptId) });
    }

    /// <summary>
    /// Fills <paramref name="target"/> with the order, its RW and its PW as the database holds them, and compares the RW with
    /// the order's components, the PW with the kit, and the cost of the PW with that of the RW. <paramref name="check"/> adds
    /// what differs from a request.
    /// </summary>
    public static void Fill(Uchwyt sfera, AssemblyOrderDto target, int orderId, Func<DokumentZPM, IEnumerable<string>>? check = null)
    {
        var orders = sfera.ZleceniaProdukcyjneMontowania().Dane.Wszystkie();
        var links = orders
            .Where(order => order.Id == orderId)
            .Select(order => new { IssueId = (int?)order.DokumentRozchodujacy.Id, ReceiptId = (int?)order.DokumentPrzychodujacyPW.Id })
            .First();
        var saved = orders.First(order => order.Id == orderId);
        var kitLine = saved.PozycjaKomplet;
        var components = kitLine.PozycjeSkladnik.OrderBy(line => line.LP).ToList();

        target.ReferenceKey = saved.NumerReferencyjny;
        target.KitId = kitLine.AsortymentAktualny?.Id;
        target.KitSymbol = kitLine.AsortymentAktualny?.Symbol;
        target.Quantity = kitLine.IloscWJednostceBazowej;
        target.WarehouseSymbol = saved.Magazyn?.Symbol;
        target.IssueDate = Day(saved.DataWydaniaWystawienia);
        target.IsCanceled = saved.StatusDokumentu?.Uniewazniony;
        target.Order = Document(saved, ComponentLines(kitLine));
        target.Differences.AddRange(check?.Invoke(saved) ?? Enumerable.Empty<string>());

        if (links.IssueId is int issueId)
        {
            var issue = sfera.RozchodyWewnetrzne().Dane.Wszystkie().FirstOrDefault(document => document.Id == issueId);
            target.Issue = issue == null ? null : Document(issue, Lines(issue));
            var planned = components
                .Where(line => line.AsortymentAktualny.Rodzaj.StanyMagazynowe)
                .Select(line => new RealizationRules.Line(line.AsortymentAktualny.Symbol, TotalInBaseUnit(line)));
            target.Differences.AddRange(LineErrors(IssueSymbol, issueId, issue, planned));
        }

        if (links.ReceiptId is int receiptId)
        {
            var receipt = sfera.PrzychodyWewnetrzne().Dane.Wszystkie().FirstOrDefault(document => document.Id == receiptId);
            target.Receipt = receipt == null ? null : Document(receipt, Lines(receipt));
            target.Differences.AddRange(LineErrors(ReceiptSymbol, receiptId, receipt,
                new[] { new RealizationRules.Line(kitLine.AsortymentAktualny!.Symbol, kitLine.IloscWJednostceBazowej) }));
        }

        if (target.Issue != null && target.Receipt != null
            && Rules.CostError(target.Issue.WarehouseCost, target.Receipt.WarehouseCost) is string cost)
        {
            target.Differences.Add(cost);
        }

        if (links.IssueId == null)
        {
            target.Differences.Add($"Order {orderId} has no {IssueSymbol}: no components were issued.");
        }

        if (links.ReceiptId == null)
        {
            target.Differences.Add($"Order {orderId} has no {ReceiptSymbol}: no kits were received.");
        }

        target.State = RealizationRules.State(true, links.IssueId != null, links.ReceiptId != null, target.Differences.Count);
    }

    public static decimal TotalInBaseUnit(PozycjaSkladnik line) =>
        RealizationRules.TotalInBaseUnit(line.Ilosc, line.IloscWJednostceBazowej, line.IloscSumaryczna);

    public static List<AssemblyProductionLineDto> ComponentLines(PozycjaKomplet kitLine) => kitLine.PozycjeSkladnik
        .OrderBy(line => line.LP)
        .Select(component =>
        {
            var line = Line(component);
            line.QuantityPerKit = component.Ilosc;
            line.Quantity = component.IloscSumaryczna;
            line.NetValue = component.WartoscSumaryczna.NettoPoRabacie;
            return line;
        })
        .ToList();

    public static string? Describe(StatusDokumentu? status) => status == null ? null : $"{status.Id} {status.Nazwa}";

    private static List<string> LineErrors(string symbol, int id, Dokument? document, IEnumerable<RealizationRules.Line> planned) =>
        document == null
            ? new List<string> { $"The order links document {id}, which is not a readable {symbol}." }
            : RealizationRules.LineErrors(symbol, planned,
                document.Pozycje.Select(line => new RealizationRules.Line(line.AsortymentAktualny.Symbol, line.IloscWJednostceBazowej)));

    private static AssemblyProductionDocumentDto Document(Dokument document, List<AssemblyProductionLineDto> lines) => new()
    {
        Id = document.Id,
        Number = document.NumerWewnetrzny?.PelnaSygnatura,
        Symbol = document.Symbol,
        Status = Describe(document.StatusDokumentu),
        IsCanceled = document.StatusDokumentu?.Uniewazniony,
        WarehouseCost = lines.Sum(line => line.WarehouseCost),
        NetValue = lines.Sum(line => line.NetValue),
        Lines = lines,
    };

    private static List<AssemblyProductionLineDto> Lines(Dokument document) =>
        document.Pozycje.OrderBy(line => line.LP).Select(Line).ToList();

    private static AssemblyProductionLineDto Line(PozycjaDokumentu line) => new()
    {
        ProductId = line.AsortymentAktualny?.Id,
        Symbol = line.AsortymentAktualny?.Symbol,
        Unit = Unit(line),
        Quantity = line.Ilosc,
        WarehouseCost = line.KosztMagazynowy,
        NetValue = line.Wartosc.NettoPoRabacie,
    };

    private static string? Unit(PozycjaDokumentu line) => line.JednostkaMiaryAs?.JednostkaMiary?.Symbol;

    private static string? Day(DateTime? value) => value?.ToString(StockAtDate.DateFormat, CultureInfo.InvariantCulture);

    /// <summary>Null when the API key may see every one of the documents, else why the answer would not be whole.</summary>
    private static string? Outside(Uchwyt sfera, IEnumerable<int> ids, IReadOnlyCollection<string> grantedBranches)
    {
        var all = ids.ToList();
        var hidden = DocumentReadScope.Visible(all, id => id, DocumentReadScope.Branches(sfera, all, grantedBranches), grantedBranches).Hidden;
        return hidden == 0
            ? null
            : $"{hidden} of the documents lie in branches this API key was not granted, so the answer would not be complete";
    }
}
