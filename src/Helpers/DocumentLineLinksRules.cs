using InsERT.Moria.Dokumenty.Logistyka;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The pure part of <c>GET /api/documents/{id}/line-links</c>: the request checks, the realization kinds, the branch
/// redaction of linked documents, the rows that came back twice, and the shaping of the rows
/// <see cref="DocumentLineLinks"/> reads in SQL into the response. No SDK call; unit-tested.
/// </summary>
/// <remarks>
/// <para>
/// A linked document outside the API key's branches (<see cref="Readable"/>) keeps its link, document type
/// symbol, <c>purchaseInvoice</c>, <c>cancelled</c> and quantities, but not its id, number or line id
/// (<see cref="DocumentLineRefDto.Accessible"/> false). Leaving the link out would answer "not invoiced" for a PZ invoiced
/// in another branch, and a migration would try to invoice it again; naming it would show a limited key another branch's
/// document. The ids that lead to such a document go with it: a realization's <c>lineBaseQuantity</c>, a delivery taken's
/// <c>receiptId</c>, <c>receiptDate</c>, <c>lotId</c> and <c>lotNumber</c> when its <c>sourceLine</c> is hidden, a
/// return's <c>receiptId</c> and <c>returnOfIssueId</c> when its <c>returnLine</c> is hidden (the return's own delivery
/// leads to the returning document through <c>lot-trace</c>). The document asked for is checked first and answered as a
/// missing one when the key may not see it (<see cref="RequestBranch.NotAccessible"/>). A document without a unit
/// (<c>MiejsceWprowadzeniaId</c> null) belongs to no branch and is read whole by every key, as on
/// <c>GET /api/documents/{id}</c> (<see cref="DocumentReadScope.Readable"/>); one whose unit has no symbol is not.
/// </para>
/// <para>
/// A purchase invoice is known by its document type, not its symbol (<see cref="IsPurchaseInvoice"/>): FZ, KFZ and any
/// other symbol Nexo gives a purchase document or its correction (e.g. a VAT RR invoice). A cancelled one
/// (<c>cancelled: true</c>) does not invoice: in SDK 62.0.0.9537 saving a purchase invoice in the cancelled status deletes
/// its realization records (<c>DokumentZakupuBO.ChangesSaving</c> → <c>DokumentPart.UsunRealizacjeDlaUniewaznionego</c>
/// → <c>KoordynatorRealizacji.UsunRealizacje</c>, IL; the record is deleted, <c>Istnieje</c> is not cleared), except the
/// link between an automatic warehouse line and its own invoice line, so an automatic PZ keeps <c>sourceLine</c> pointing
/// at the cancelled invoice. Not checked on data: a link to a cancelled document is unknown, to be checked by hand.
/// </para>
/// <para>
/// <c>RealizacjaPozycji.Ilosc</c> is not what a record covers: on an FZ filled from PZ nothing in the SDK sets it, at the
/// save either (<c>StrategiaRealizacjiPrzyjeciaDoDZ.ObsluzDodawanieOverride</c> skips the base method that does, IL, #118;
/// production, 9.12.2026: 0), so it may be 0. A line is realized, a PZ line invoiced, by a record that is active and
/// of kind realization (<c>Istnieje</c> and <c>TypRealizacjiPozycji.Realizacja</c>, the test Nexo's own SQL uses, gate B
/// of #118); what it covers is the other line's <c>IloscWJednostceBazowej</c> (a consolidated FZ line covers the sum of
/// its PZ lines). The automatic PZ of an FZ may have no record at all: its line names the FZ line in
/// <c>PozycjaZrodlowa</c> (<c>sourceLine</c>).
/// </para>
/// <para>
/// Three single references of the SDK model are the far end of a key the database documents no unique constraint for:
/// <c>PozycjaAutomatyczna</c> (<c>PozycjeDokumentu.PozycjaZrodlowa_Id</c>), <c>PozycjaKorekty.PozycjaKorygowana</c>
/// (<c>PozycjeDokumentu.PozycjaKorygujaca_Id</c>) and <c>Przyjecie.PozycjaDokumentu</c>
/// (<c>PozycjeDokumentu.Przyjecie_Id</c>). A second row there comes back from SQL as a second row: <see cref="Ambiguities"/>
/// names it and the page is refused, never one picked.
/// </para>
/// </remarks>
public static class DocumentLineLinksRules
{
    /// <summary>Lines per page when the request names none.</summary>
    public const int DefaultPageSize = 100;

    /// <summary>Largest page: every query of a page names its line ids in one <c>IN</c> list.</summary>
    public const int MaxPageSize = 500;

    /// <summary>The document asked for, read in SQL.</summary>
    public sealed record DocumentFacts(int Id, string? Symbol, string? Number, string? Branch, int LineCount, bool? Cancelled = null);

    /// <summary>
    /// A line of a document, with that document's type symbol, number, branch, whether it is cancelled
    /// (<c>StatusDokumentu.Uniewazniony</c>) and its document type (<c>Konfiguracja.TypDokumentu</c>, enum
    /// <c>TypDokumentu</c>); any part may be unknown. <paramref name="HasUnit"/>: the document has a unit
    /// (<c>MiejsceWprowadzeniaId</c> set); true unless read as null, so an unknown unit stays closed.
    /// </summary>
    public sealed record LineRef(
        int? LineId,
        int? DocumentId,
        string? Symbol,
        string? Number,
        string? Branch,
        bool? Cancelled = null,
        int? DocumentType = null,
        bool HasUnit = true);

    /// <summary>
    /// One line of the page. <paramref name="Receives"/>, <paramref name="Issues"/>, <paramref name="Returns"/>: the line
    /// has a stock receipt (<c>Przyjecie</c>), a stock issue (<c>Wydanie</c>) or returns (<c>Zwroty</c>), so the
    /// stock queries run only when some line of the page needs them.
    /// </summary>
    public sealed record LineFacts(
        int Id,
        int LineNumber,
        int? ProductId,
        string? ProductSymbol,
        string? ProductName,
        decimal Quantity,
        decimal BaseQuantity,
        string? Unit,
        LineRef? Source,
        LineRef? Automatic,
        bool Receives = false,
        bool Issues = false,
        bool Returns = false);

    /// <summary>
    /// A realization record (<c>RealizacjaPozycji</c>) of <paramref name="LineId"/> and the other line in it;
    /// <paramref name="OtherBaseQuantity"/>: that line's <c>IloscWJednostceBazowej</c>.
    /// </summary>
    public sealed record RealizationFacts(int LineId, LineRef Other, decimal Quantity, bool Exists, byte Type, decimal? OtherBaseQuantity = null);

    /// <summary>A correction line (<c>WszystkiePozycjeKorekt</c>) of <paramref name="LineId"/>.</summary>
    public sealed record CorrectionFacts(int LineId, LineRef Correction, decimal QuantityDifference);

    /// <summary>A correction line of the page (<c>PozycjaKorekty</c>) and the lines it corrects.</summary>
    public sealed record CorrectedFacts(int LineId, LineRef? Original, LineRef? Previous, decimal QuantityBefore, decimal QuantityDifference);

    /// <summary>
    /// A delivery (<c>Przychod</c>) <paramref name="LineId"/> brought in; <paramref name="Taken"/>: Σ its <c>Rozchody</c>;
    /// <paramref name="ReturnLine"/>: for a return, the line that returned the goods (<c>Zwrot.PozycjaDokumentu</c>).
    /// </summary>
    public sealed record DeliveryInFacts(
        int LineId,
        int ReceiptId,
        int? LotId,
        string? LotNumber,
        DateTime Date,
        string? Warehouse,
        decimal Quantity,
        decimal Taken,
        bool IsReturn,
        int? ReturnOfIssueId,
        LineRef? ReturnLine = null);

    /// <summary>A part of <paramref name="LineId"/>'s stock issue (<c>Rozchod</c>) and the delivery and lot it took.</summary>
    public sealed record DeliveryTakenFacts(
        int LineId,
        int IssueId,
        DateTime Date,
        decimal Quantity,
        int? ReceiptId,
        DateTime? ReceiptDate,
        int? LotId,
        string? LotNumber,
        bool FromReturn,
        LineRef? SourceLine);

    /// <summary>Everything read for one page.</summary>
    public sealed record PageFacts(
        DocumentFacts Document,
        IReadOnlyList<LineFacts> Lines,
        IReadOnlyList<RealizationFacts> Realizes,
        IReadOnlyList<RealizationFacts> RealizedBy,
        IReadOnlyList<CorrectionFacts> Corrections,
        IReadOnlyList<CorrectedFacts> Corrected,
        IReadOnlyList<DeliveryInFacts> DeliveriesIn,
        IReadOnlyList<DeliveryTakenFacts> DeliveriesTaken);

    /// <summary>The request's errors (400), before Nexo is asked anything; empty when it may go on.</summary>
    public static List<string> CheckRequest(int? lineId, int page, int pageSize)
    {
        var errors = new List<string>();
        if (lineId is <= 0)
        {
            errors.Add("lineId must be a positive line id (PozycjaDokumentu.Id)");
        }

        if (page < 1)
        {
            errors.Add("page must be at least 1");
        }

        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            errors.Add($"pageSize must be between 1 and {MaxPageSize}");
        }
        else if (page >= 1 && (long)(page - 1) * pageSize > int.MaxValue)
        {
            // The lines skipped must fit SQL's OFFSET (int); no document has that many lines.
            errors.Add("page is past any document's last line");
        }

        return errors;
    }

    /// <summary>The 404 for a <c>lineId</c> that is not a line of the document.</summary>
    public static string LineNotOnDocument(int lineId, int documentId) =>
        $"lineId {lineId} is not a line of document {documentId}.";

    /// <summary>
    /// The realization kind (<c>RealizacjaPozycji.TypRealizacjiPozycji</c>, enum <c>TypRealizacjiPozycji</c>, SDK 62) as a
    /// stable name; a value the SDK does not define is <c>unknown-N</c>.
    /// </summary>
    public static string RealizationKind(byte type) => type switch
    {
        (byte)TypRealizacjiPozycji.Realizacja => "realization",
        (byte)TypRealizacjiPozycji.LuznePowiazanie => "loose-link",
        (byte)TypRealizacjiPozycji.WydanieZamowionejZaliczka => "advance-order-issue",
        (byte)TypRealizacjiPozycji.SkladnikKompletu => "kit-component",
        (byte)TypRealizacjiPozycji.RealizacjaLubSkladnikKompletu => "realization-or-kit-component",
        (byte)TypRealizacjiPozycji.RozliczenieRozbieznosci => "discrepancy-settlement",
        (byte)TypRealizacjiPozycji.DolnyLancuchZaliczek => "advance-invoice-chain",
        _ => $"unknown-{type}",
    };

    /// <summary>
    /// A row's linked line through an optional reference: null when the row has no line there (no line id and no
    /// document id).
    /// </summary>
    public static LineRef? Ref(
        int? lineId, int? documentId, string? symbol, string? number, string? branch, bool? cancelled = null, int? documentType = null,
        bool hasUnit = true) =>
        lineId is null && documentId is null ? null : Link(lineId, documentId, symbol, number, branch, cancelled, documentType, hasUnit);

    /// <summary>The other line of a row that always has one: a realization record's, a correction line.</summary>
    public static LineRef Link(
        int? lineId, int? documentId, string? symbol, string? number, string? branch, bool? cancelled = null, int? documentType = null,
        bool hasUnit = true) =>
        new(lineId, documentId, SdkText(symbol), SdkText(number), OrganizationUnits.Symbol(branch), cancelled, documentType, hasUnit);

    /// <summary>
    /// Whether a key granted <paramref name="grantedBranches"/> (empty: no limit) sees <paramref name="line"/>'s document
    /// whole: <see cref="DocumentReadScope.Readable"/> (a granted branch, or no unit at all).
    /// </summary>
    public static bool Readable(LineRef line, IReadOnlyCollection<string> grantedBranches) =>
        DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(line.HasUnit, line.Branch));

    /// <summary>
    /// Whether a document type (<c>Konfiguracja.TypDokumentu</c>, one value per document) is a purchase invoice or its
    /// correction: <c>TypDokumentu.DokumentZakupu</c> or <c>KorektaDokumentuZakupu</c>, whatever its symbol. Null when the
    /// type is unknown.
    /// </summary>
    public static bool? IsPurchaseInvoice(int? documentType) =>
        documentType is int type
            ? type == (int)TypDokumentu.DokumentZakupu || type == (int)TypDokumentu.KorektaDokumentuZakupu
            : null;

    /// <summary>
    /// The reference as answered to a key granted <paramref name="grantedBranches"/> (empty: no limit): whole in a granted
    /// branch, else only the document type symbol, <c>purchaseInvoice</c> and <c>cancelled</c>, <c>accessible: false</c>.
    /// </summary>
    public static T Redact<T>(T target, LineRef line, IReadOnlyCollection<string> grantedBranches)
        where T : DocumentLineRefDto
    {
        target.Symbol = line.Symbol;
        target.PurchaseInvoice = IsPurchaseInvoice(line.DocumentType);
        target.Cancelled = line.Cancelled;
        if (Readable(line, grantedBranches))
        {
            target.DocumentId = line.DocumentId;
            target.Number = line.Number;
            target.LineId = line.LineId;
            target.Accessible = true;
        }
        else
        {
            target.DocumentId = null;
            target.Number = null;
            target.LineId = null;
            target.Accessible = false;
        }

        return target;
    }

    /// <summary>
    /// Rows read more than once where the SDK model has a single reference (see the remarks): a line with several
    /// automatic lines, a correction line several lines name as their correction, an issue whose lot's stock receipt
    /// belongs to several lines. Empty when there are none; else the page must not be answered. Each names the page's
    /// line and the competing lines; one in a branch the key was not granted is only counted.
    /// </summary>
    public static List<string> Ambiguities(PageFacts facts, IReadOnlyCollection<string> grantedBranches)
    {
        var problems = new List<string>();
        foreach (var line in facts.Lines.GroupBy(l => l.Id).Where(g => g.Count() > 1).OrderBy(g => g.Key))
        {
            problems.Add($"line {line.Key} has {line.Count()} automatic lines (PozycjaAutomatyczna): "
                + Competing(line.Select(l => l.Automatic), grantedBranches));
        }

        foreach (var correction in facts.Corrected.GroupBy(c => c.LineId).Where(g => g.Count() > 1).OrderBy(g => g.Key))
        {
            problems.Add($"correction line {correction.Key} has {correction.Count()} previous forms (PozycjaKorygowana): "
                + Competing(correction.Select(c => c.Previous), grantedBranches));
        }

        foreach (var issue in facts.DeliveriesTaken
            .GroupBy(d => (d.LineId, d.IssueId))
            .Where(g => g.Count() > 1)
            .OrderBy(g => g.Key.LineId)
            .ThenBy(g => g.Key.IssueId))
        {
            problems.Add($"issue {issue.Key.IssueId} of line {issue.Key.LineId} took a lot whose stock receipt has "
                + $"{issue.Count()} lines (Przyjecie.PozycjaDokumentu): " + Competing(issue.Select(d => d.SourceLine), grantedBranches));
        }

        return problems;
    }

    /// <summary>The 500 for a page <see cref="Ambiguities"/> refused.</summary>
    public static string Ambiguous(int documentId, IEnumerable<string> problems) =>
        $"Document {documentId}: Nexo holds more than one row where one is expected, and the bridge does not pick one: "
        + string.Join("; ", problems) + ".";

    /// <summary>
    /// The response for one page, the lines in line-number order, each with its links, sorted, and redacted. The page
    /// must have passed <see cref="Ambiguities"/>.
    /// </summary>
    public static DocumentLineLinksDto Build(
        PageFacts facts,
        int? lineId,
        int page,
        int pageSize,
        IReadOnlyCollection<string> grantedBranches)
    {
        var realizes = facts.Realizes.ToLookup(r => r.LineId);
        var realizedBy = facts.RealizedBy.ToLookup(r => r.LineId);
        var corrections = facts.Corrections.ToLookup(c => c.LineId);
        var corrected = facts.Corrected.ToDictionary(c => c.LineId);
        var deliveriesIn = facts.DeliveriesIn.ToLookup(d => d.LineId);
        var deliveriesTaken = facts.DeliveriesTaken.ToLookup(d => d.LineId);

        return new DocumentLineLinksDto
        {
            DocumentId = facts.Document.Id,
            Number = SdkText(facts.Document.Number),
            Symbol = SdkText(facts.Document.Symbol),
            BranchSymbol = OrganizationUnits.Symbol(facts.Document.Branch),
            Cancelled = facts.Document.Cancelled,
            LineId = lineId,
            Page = page,
            PageSize = pageSize,
            TotalLines = facts.Document.LineCount,
            HasNextPage = (long)page * pageSize < facts.Document.LineCount,
            Lines = facts.Lines
                .OrderBy(l => l.LineNumber)
                .ThenBy(l => l.Id)
                .Select(l => new DocumentLineLinksLineDto
                {
                    LineId = l.Id,
                    LineNumber = l.LineNumber,
                    ProductId = l.ProductId,
                    ProductSymbol = SdkText(l.ProductSymbol),
                    ProductName = SdkText(l.ProductName),
                    Quantity = l.Quantity,
                    Unit = SdkText(l.Unit),
                    BaseQuantity = l.BaseQuantity,
                    Realizes = Realizations(realizes[l.Id], grantedBranches),
                    RealizedBy = Realizations(realizedBy[l.Id], grantedBranches),
                    SourceLine = l.Source == null ? null : Redact(new DocumentLineRefDto(), l.Source, grantedBranches),
                    AutomaticLine = l.Automatic == null ? null : Redact(new DocumentLineRefDto(), l.Automatic, grantedBranches),
                    Corrects = corrected.TryGetValue(l.Id, out var c) ? Corrected(c, grantedBranches) : null,
                    Corrections = corrections[l.Id]
                        .OrderBy(x => x.Correction.DocumentId ?? int.MaxValue)
                        .ThenBy(x => x.Correction.LineId ?? int.MaxValue)
                        .Select(x => Redact(new DocumentLineCorrectionDto { QuantityDifference = x.QuantityDifference }, x.Correction, grantedBranches))
                        .ToList(),

                    // One delivery read twice, through the lot and as the line's own return, is one delivery.
                    DeliveriesIn = deliveriesIn[l.Id]
                        .GroupBy(d => d.ReceiptId)
                        .Select(g => g.First())
                        .OrderBy(d => d.Date)
                        .ThenBy(d => d.ReceiptId)
                        .Select(d => DeliveryIn(d, grantedBranches))
                        .ToList(),
                    DeliveriesTaken = deliveriesTaken[l.Id]
                        .OrderBy(d => d.Date)
                        .ThenBy(d => d.IssueId)
                        .Select(d => DeliveryTaken(d, grantedBranches))
                        .ToList(),
                })
                .ToList(),
        };
    }

    /// <summary>
    /// A delivery brought in; <c>remaining</c> = quantity − taken, as <c>lot-trace</c>. A return names the line that
    /// returned the goods unless it is this line; its <c>receiptId</c> (the return's own delivery, which leads to that
    /// document) and <c>returnOfIssueId</c> go when that line's document is hidden.
    /// </summary>
    public static DocumentLineDeliveryInDto DeliveryIn(DeliveryInFacts d, IReadOnlyCollection<string> grantedBranches)
    {
        var returnLine = d.ReturnLine == null || d.ReturnLine.LineId == d.LineId
            ? null
            : Redact(new DocumentLineRefDto(), d.ReturnLine, grantedBranches);
        var hidden = returnLine is { Accessible: false };
        return new DocumentLineDeliveryInDto
        {
            ReceiptId = hidden ? null : d.ReceiptId,
            LotId = d.LotId,
            LotNumber = SdkText(d.LotNumber),
            Date = d.Date,
            WarehouseSymbol = SdkText(d.Warehouse),
            Quantity = d.Quantity,
            Taken = d.Taken,
            Remaining = d.Quantity - d.Taken,
            IsReturn = d.IsReturn,
            ReturnOfIssueId = hidden ? null : d.ReturnOfIssueId,
            ReturnLine = returnLine,
        };
    }

    /// <summary>
    /// A part of an issue and the delivery it took; the delivery's and lot's ids go when the receipt line's document is
    /// hidden. The quantity is gross: goods returned later are a delivery of their own.
    /// </summary>
    private static DocumentLineDeliveryTakenDto DeliveryTaken(DeliveryTakenFacts d, IReadOnlyCollection<string> grantedBranches)
    {
        var source = d.SourceLine == null ? null : Redact(new DocumentLineRefDto(), d.SourceLine, grantedBranches);
        var named = source is not { Accessible: false };
        return new DocumentLineDeliveryTakenDto
        {
            IssueId = d.IssueId,
            Date = d.Date,
            Quantity = d.Quantity,
            ReceiptId = named ? d.ReceiptId : null,
            ReceiptDate = named ? d.ReceiptDate : null,
            LotId = named ? d.LotId : null,
            LotNumber = named ? SdkText(d.LotNumber) : null,
            FromReturn = d.FromReturn,
            SourceLine = source,
        };
    }

    private static List<DocumentLineRealizationDto> Realizations(IEnumerable<RealizationFacts> records, IReadOnlyCollection<string> grantedBranches) =>
        records
            .OrderBy(r => r.Other.DocumentId ?? int.MaxValue)
            .ThenBy(r => r.Other.LineId ?? int.MaxValue)
            .Select(r =>
            {
                var link = Redact(new DocumentLineRealizationDto
                {
                    Quantity = r.Quantity,
                    Kind = RealizationKind(r.Type),
                    Active = r.Exists,
                }, r.Other, grantedBranches);
                link.LineBaseQuantity = link.Accessible ? r.OtherBaseQuantity : null;
                return link;
            })
            .ToList();

    private static DocumentLineCorrectedDto Corrected(CorrectedFacts c, IReadOnlyCollection<string> grantedBranches) => new()
    {
        OriginalLine = c.Original == null ? null : Redact(new DocumentLineRefDto(), c.Original, grantedBranches),
        PreviousLine = c.Previous == null ? null : Redact(new DocumentLineRefDto(), c.Previous, grantedBranches),
        QuantityBefore = c.QuantityBefore,
        QuantityDifference = c.QuantityDifference,
    };

    /// <summary>The competing lines of an ambiguity: named in a granted branch, else only counted.</summary>
    private static string Competing(IEnumerable<LineRef?> lines, IReadOnlyCollection<string> grantedBranches)
    {
        var known = lines.Where(l => l != null).Select(l => l!).ToList();
        var named = known
            .Where(l => Readable(l, grantedBranches))
            .Select(l => $"line {l.LineId} of document {l.DocumentId}")
            .ToList();
        var hidden = known.Count - named.Count;
        if (hidden > 0)
        {
            named.Add($"{hidden} in a branch this API key was not granted");
        }

        return named.Count == 0 ? "none named" : string.Join(", ", named);
    }

    private static string? SdkText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
