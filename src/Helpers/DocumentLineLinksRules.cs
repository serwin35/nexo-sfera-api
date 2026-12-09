using InsERT.Moria.Dokumenty.Logistyka;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The pure part of <c>GET /api/documents/{id}/line-links</c>: the request checks, the realization kinds, the branch
/// redaction of linked documents, and the shaping of the rows <see cref="DocumentLineLinks"/> reads in SQL into the
/// response. No SDK call; unit-tested.
/// </summary>
/// <remarks>
/// <para>
/// A linked document outside the API key's branches (<see cref="RequestBranch.Grants"/>) keeps its link, document type
/// symbol and quantities, but not its id, number or line id (<see cref="DocumentLineRefDto.Accessible"/> false). Leaving
/// the link out would answer "not invoiced" for a PZ invoiced in another branch, and a migration would try to invoice it
/// again; naming it would show a limited key another branch's document. The document asked for is checked first and
/// answered as a missing one when the key may not see it (<see cref="RequestBranch.NotAccessible"/>).
/// </para>
/// <para>
/// <c>RealizacjaPozycji.Ilosc</c> is filled by Nexo when the realizing document is saved (production, 9.12.2026: 0 on an
/// FZ filled from PZ before <c>Zapisz()</c>). This endpoint reads saved rows only, so the quantity is the saved one.
/// </para>
/// </remarks>
public static class DocumentLineLinksRules
{
    /// <summary>Lines per page when the request names none.</summary>
    public const int DefaultPageSize = 100;

    /// <summary>Largest page: every query of a page names its line ids in one <c>IN</c> list.</summary>
    public const int MaxPageSize = 500;

    /// <summary>The document asked for, read in SQL.</summary>
    public sealed record DocumentFacts(int Id, string? Symbol, string? Number, string? Branch, int LineCount);

    /// <summary>A line of a document, with that document's type, number and branch; any part may be unknown.</summary>
    public sealed record LineRef(int? LineId, int? DocumentId, string? Symbol, string? Number, string? Branch);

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

    /// <summary>A realization record (<c>RealizacjaPozycji</c>) of <paramref name="LineId"/> and the other line in it.</summary>
    public sealed record RealizationFacts(int LineId, LineRef Other, decimal Quantity, bool Exists, byte Type);

    /// <summary>A correction line (<c>WszystkiePozycjeKorekt</c>) of <paramref name="LineId"/>.</summary>
    public sealed record CorrectionFacts(int LineId, LineRef Correction, decimal QuantityDifference);

    /// <summary>A correction line of the page (<c>PozycjaKorekty</c>) and the lines it corrects.</summary>
    public sealed record CorrectedFacts(int LineId, LineRef? Original, LineRef? Previous, decimal QuantityBefore, decimal QuantityDifference);

    /// <summary>A delivery (<c>Przychod</c>) <paramref name="LineId"/> brought in; <paramref name="Taken"/>: Σ its <c>Rozchody</c>.</summary>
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
        int? ReturnOfIssueId);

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
    /// A row's linked line as Nexo holds it: null when the row has no line there (no line id and no document id).
    /// </summary>
    public static LineRef? Ref(int? lineId, int? documentId, string? symbol, string? number, string? branch) =>
        lineId is null && documentId is null
            ? null
            : new LineRef(lineId, documentId, SdkText(symbol), SdkText(number), OrganizationUnits.Symbol(branch));

    /// <summary>
    /// The reference as answered to a key granted <paramref name="grantedBranches"/> (empty: no limit): whole in a granted
    /// branch, else only the document type symbol, <c>accessible: false</c>.
    /// </summary>
    public static T Redact<T>(T target, LineRef line, IReadOnlyCollection<string> grantedBranches)
        where T : DocumentLineRefDto
    {
        target.Symbol = line.Symbol;
        if (RequestBranch.Grants(grantedBranches, line.Branch))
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

    /// <summary>The response for one page: the lines in the order read, each with its links, sorted, and redacted.</summary>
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
        var corrected = facts.Corrected.GroupBy(c => c.LineId).ToDictionary(g => g.Key, g => g.First());
        var deliveriesIn = facts.DeliveriesIn.ToLookup(d => d.LineId);
        var deliveriesTaken = facts.DeliveriesTaken.ToLookup(d => d.LineId);

        return new DocumentLineLinksDto
        {
            DocumentId = facts.Document.Id,
            Number = SdkText(facts.Document.Number),
            Symbol = SdkText(facts.Document.Symbol),
            BranchSymbol = OrganizationUnits.Symbol(facts.Document.Branch),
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
                    DeliveriesIn = deliveriesIn[l.Id]
                        .GroupBy(d => d.ReceiptId)
                        .Select(g => g.First())
                        .OrderBy(d => d.Date)
                        .ThenBy(d => d.ReceiptId)
                        .Select(DeliveryIn)
                        .ToList(),
                    DeliveriesTaken = deliveriesTaken[l.Id]
                        .GroupBy(d => d.IssueId)
                        .Select(g => g.First())
                        .OrderBy(d => d.Date)
                        .ThenBy(d => d.IssueId)
                        .Select(d => new DocumentLineDeliveryTakenDto
                        {
                            IssueId = d.IssueId,
                            Date = d.Date,
                            Quantity = d.Quantity,
                            ReceiptId = d.ReceiptId,
                            ReceiptDate = d.ReceiptDate,
                            LotId = d.LotId,
                            LotNumber = SdkText(d.LotNumber),
                            FromReturn = d.FromReturn,
                            SourceLine = d.SourceLine == null ? null : Redact(new DocumentLineRefDto(), d.SourceLine, grantedBranches),
                        })
                        .ToList(),
                })
                .ToList(),
        };
    }

    /// <summary>A delivery brought in; <c>remaining</c> = quantity − taken, as <c>lot-trace</c>.</summary>
    public static DocumentLineDeliveryInDto DeliveryIn(DeliveryInFacts d) => new()
    {
        ReceiptId = d.ReceiptId,
        LotId = d.LotId,
        LotNumber = SdkText(d.LotNumber),
        Date = d.Date,
        WarehouseSymbol = SdkText(d.Warehouse),
        Quantity = d.Quantity,
        Taken = d.Taken,
        Remaining = d.Quantity - d.Taken,
        IsReturn = d.IsReturn,
        ReturnOfIssueId = d.ReturnOfIssueId,
    };

    private static List<DocumentLineRealizationDto> Realizations(IEnumerable<RealizationFacts> records, IReadOnlyCollection<string> grantedBranches) =>
        records
            .OrderBy(r => r.Other.DocumentId ?? int.MaxValue)
            .ThenBy(r => r.Other.LineId ?? int.MaxValue)
            .Select(r => Redact(new DocumentLineRealizationDto
            {
                Quantity = r.Quantity,
                Kind = RealizationKind(r.Type),
                Active = r.Exists,
            }, r.Other, grantedBranches))
            .ToList();

    private static DocumentLineCorrectedDto Corrected(CorrectedFacts c, IReadOnlyCollection<string> grantedBranches) => new()
    {
        OriginalLine = c.Original == null ? null : Redact(new DocumentLineRefDto(), c.Original, grantedBranches),
        PreviousLine = c.Previous == null ? null : Redact(new DocumentLineRefDto(), c.Previous, grantedBranches),
        QuantityBefore = c.QuantityBefore,
        QuantityDifference = c.QuantityDifference,
    };

    private static string? SdkText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
