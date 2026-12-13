using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using Rules = NexoSferaApi.Helpers.DocumentLineLinksRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Reads <c>GET /api/documents/{id}/line-links</c>: per line of a saved document, what it realizes and what realizes it
/// (<c>RealizacjaPozycji</c>), its warehouse ↔ commercial pair, its corrections, and the deliveries it brought in or took
/// from. Typed LINQ over <c>sfera.Dokumenty().Dane</c>, run as SQL; nothing is opened as a business object and nothing is
/// written. Must run on the SDK thread.
/// </summary>
/// <remarks>
/// <para>
/// SDK 62.0.0.9537 members, each read through navigations (never through the getter-only <c>...Id</c> keys):
/// <list type="bullet">
/// <item><c>PozycjaDokumentu.PozycjeRealizowane</c> / <c>PozycjeRealizujace</c> (<c>ICollection&lt;RealizacjaPozycji&gt;</c>):
/// the records in which the line is the realizing one (EF association <c>RealizacjePozycjiRealizujacej</c>, other end
/// <c>RealizacjaPozycji.PozycjaRealizujaca</c>) and the realized one (<c>RealizacjePozycjiRealizowanej</c>,
/// <c>PozycjaRealizowana</c>) [IL]. <c>RealizacjaPozycji.Ilosc</c> is in the base unit and may be 0 (see
/// <see cref="Rules"/>), <c>Istnieje</c> says whether Nexo counts the record, <c>TypRealizacjiPozycji</c> is a byte of
/// enum <c>TypRealizacjiPozycji</c> [doc].</item>
/// <item><c>PozycjaZrodlowa</c> ↔ <c>PozycjaAutomatyczna</c>, one association (<c>PozycjaDokumentuPozycjaDokumentu</c>) [IL]:
/// an automatic warehouse line's commercial line, and back [doc].</item>
/// <item><c>WszystkiePozycjeKorekt</c> ↔ <c>PozycjaKorekty.PozycjaOryginalna</c> (association <c>OryginalnaPozycja</c>) [IL];
/// <c>PozycjaKorekty</c> derives from <c>PozycjaDokumentu</c>, <c>PozycjaKorygowana</c> is the previous form
/// [doc].</item>
/// <item>Stock: <c>Przyjecie.Partie[].Przychody</c> (a lot's receipts, returns of its goods included: <c>Przychod.Zwrot</c>
/// set, the returning line <c>Zwrot.PozycjaDokumentu</c>), <c>Zwroty[].Przychody</c>, <c>Wydanie.Rozchody[]</c> with
/// <c>PrzychodZrodlowy</c> and <c>Partia</c>, <c>Partia.Przyjecie.PozycjaDokumentu</c>; <c>Przychod.Rozchody</c> ↔
/// <c>Rozchod.PrzychodZrodlowy</c> (association <c>PrzychodRozchody</c>) [IL, doc].</item>
/// <item><c>Dokument.StatusDokumentu.Uniewazniony</c> for <c>cancelled</c> [meta, doc]; SDK 62 has no typed buffer
/// state on <c>Dokument</c> or <c>StatusDokumentu</c> [meta].</item>
/// </list>
/// </para>
/// <para>
/// Queries: one for the header and the line count, one for the page of lines, then one per kind of link for the whole
/// page (realizes, realized by, corrections of, corrected by), and one per kind of stock only when some line of the page
/// has it (deliveries in, returns in, deliveries taken): at most 9 round trips, whatever the number of lines. Each query
/// after the first two names the page's line ids in one <c>IN</c> list (at most <see cref="Rules.MaxPageSize"/>), and
/// sums (<c>Σ Rozchody.Ilosc</c>) are computed in SQL. No entity is materialized, so no lazy load can follow. The queries
/// are not one snapshot: a write between them shows in the later ones.
/// </para>
/// </remarks>
public static class DocumentLineLinks
{
    /// <summary>How a request ended; the controller maps it to the HTTP status.</summary>
    public enum Status
    {
        /// <summary>The page (200).</summary>
        Ok,

        /// <summary>No such document, or one outside the API key's branches (404, one message).</summary>
        NotFound,

        /// <summary><c>lineId</c> is not a line of the document (404).</summary>
        LineNotFound,

        /// <summary>
        /// Nexo holds more than one row where the SDK model has one (<see cref="Rules.Ambiguities"/>); 500, the message
        /// names them.
        /// </summary>
        Ambiguous,
    }

    /// <summary>Result of <see cref="Read"/>.</summary>
    public sealed record Outcome(Status Status, string? Message, DocumentLineLinksDto? Result);

    /// <summary>
    /// One page of the document's lines with their links. The request has passed <see cref="Rules.CheckRequest"/>.
    /// <paramref name="grantedBranches"/>: the API key's branches (<see cref="RequestBranch.Granted"/>); empty: no limit.
    /// </summary>
    public static Outcome Read(
        Uchwyt sfera,
        int documentId,
        int? lineId,
        int page,
        int pageSize,
        IReadOnlyCollection<string> grantedBranches)
    {
        var header = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == documentId)
            .Select(d => new
            {
                d.Id,
                d.Symbol,
                Number = d.NumerWewnetrzny.PelnaSygnatura,
                Branch = d.MiejsceWprowadzenia == null ? null : d.MiejsceWprowadzenia.Symbol,
                HasUnit = d.MiejsceWprowadzeniaId != null,
                Cancelled = (bool?)d.StatusDokumentu.Uniewazniony,
                LineCount = d.Pozycje.Count(p => lineId == null || p.Id == lineId),
            })
            .FirstOrDefault();

        // A document outside the key's branches is answered exactly as a missing one, before anything else is said of it;
        // one without a unit belongs to no branch and is read by every key (DocumentReadScope.Readable).
        if (header == null || !DocumentReadScope.Readable(grantedBranches, DocumentUnit.Of(header.HasUnit, header.Branch)))
        {
            return new Outcome(Status.NotFound, RequestBranch.NotAccessible("documentId", documentId), null);
        }

        if (lineId is int wanted && header.LineCount == 0)
        {
            return new Outcome(Status.LineNotFound, Rules.LineNotOnDocument(wanted, documentId), null);
        }

        var document = new Rules.DocumentFacts(header.Id, header.Symbol, header.Number, header.Branch, header.LineCount, header.Cancelled);
        var lines = ReadLines(sfera, documentId, lineId, page, pageSize);
        var ids = lines.Select(l => l.Id).Distinct().ToList();
        var facts = ids.Count == 0
            ? new Rules.PageFacts(
                document,
                lines,
                Array.Empty<Rules.RealizationFacts>(),
                Array.Empty<Rules.RealizationFacts>(),
                Array.Empty<Rules.CorrectionFacts>(),
                Array.Empty<Rules.CorrectedFacts>(),
                Array.Empty<Rules.DeliveryInFacts>(),
                Array.Empty<Rules.DeliveryTakenFacts>())
            : new Rules.PageFacts(
                document,
                lines,
                ReadRealizes(sfera, documentId, ids),
                ReadRealizedBy(sfera, documentId, ids),
                ReadCorrections(sfera, documentId, ids),
                ReadCorrected(sfera, documentId, ids),
                ReadDeliveriesIn(sfera, documentId, LinesWith(lines, l => l.Receives))
                    .Concat(ReadReturnsIn(sfera, documentId, LinesWith(lines, l => l.Returns)))
                    .ToList(),
                ReadDeliveriesTaken(sfera, documentId, LinesWith(lines, l => l.Issues)));

        var ambiguities = Rules.Ambiguities(facts, grantedBranches);
        if (ambiguities.Count > 0)
        {
            return new Outcome(Status.Ambiguous, Rules.Ambiguous(documentId, ambiguities), null);
        }

        return new Outcome(Status.Ok, null, Rules.Build(facts, lineId, page, pageSize, grantedBranches));
    }

    private static List<int> LinesWith(IEnumerable<Rules.LineFacts> lines, Func<Rules.LineFacts, bool> has) =>
        lines.Where(has).Select(l => l.Id).Distinct().ToList();

    /// <summary>The document's lines, as a query (no SQL runs until it is enumerated).</summary>
    private static IQueryable<PozycjaDokumentu> Lines(Uchwyt sfera, int documentId) =>
        sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == documentId)
            .SelectMany(d => d.Pozycje);

    /// <summary>The lines with the given ids, as a query.</summary>
    private static IQueryable<PozycjaDokumentu> Lines(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids)
    {
        var wanted = ids.ToList();
        return Lines(sfera, documentId).Where(p => wanted.Contains(p.Id));
    }

    /// <summary>
    /// The page of lines. <c>PozycjaAutomatyczna</c> is the far end of <c>PozycjaZrodlowa_Id</c>: a line two automatic
    /// lines name comes back twice, and <see cref="Rules.Ambiguities"/> refuses the page.
    /// </summary>
    private static List<Rules.LineFacts> ReadLines(Uchwyt sfera, int documentId, int? lineId, int page, int pageSize)
    {
        var lines = Lines(sfera, documentId);
        if (lineId is int only)
        {
            lines = lines.Where(p => p.Id == only);
        }

        return lines
            .OrderBy(p => p.LP)
            .ThenBy(p => p.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(p => new
            {
                p.Id,
                p.LP,
                ProductId = (int?)p.AsortymentAktualny.Id,
                ProductSymbol = p.AsortymentAktualny.Symbol,
                ProductName = p.AsortymentAktualny.Nazwa,
                p.Ilosc,
                p.IloscWJednostceBazowej,
                Unit = p.JednostkaMiaryAs.JednostkaMiary.Symbol,
                SourceLineId = (int?)p.PozycjaZrodlowa.Id,
                SourceDocumentId = (int?)p.PozycjaZrodlowa.Dokument.Id,
                SourceSymbol = p.PozycjaZrodlowa.Dokument.Symbol,
                SourceNumber = p.PozycjaZrodlowa.Dokument.NumerWewnetrzny.PelnaSygnatura,
                SourceBranch = p.PozycjaZrodlowa.Dokument.MiejsceWprowadzenia.Symbol,
                SourceHasUnit = p.PozycjaZrodlowa.Dokument.MiejsceWprowadzeniaId != null,
                SourceCancelled = (bool?)p.PozycjaZrodlowa.Dokument.StatusDokumentu.Uniewazniony,
                SourceDocumentType = (int?)p.PozycjaZrodlowa.Dokument.Konfiguracja.TypDokumentu,
                AutomaticLineId = (int?)p.PozycjaAutomatyczna.Id,
                AutomaticDocumentId = (int?)p.PozycjaAutomatyczna.Dokument.Id,
                AutomaticSymbol = p.PozycjaAutomatyczna.Dokument.Symbol,
                AutomaticNumber = p.PozycjaAutomatyczna.Dokument.NumerWewnetrzny.PelnaSygnatura,
                AutomaticBranch = p.PozycjaAutomatyczna.Dokument.MiejsceWprowadzenia.Symbol,
                AutomaticHasUnit = p.PozycjaAutomatyczna.Dokument.MiejsceWprowadzeniaId != null,
                AutomaticCancelled = (bool?)p.PozycjaAutomatyczna.Dokument.StatusDokumentu.Uniewazniony,
                AutomaticDocumentType = (int?)p.PozycjaAutomatyczna.Dokument.Konfiguracja.TypDokumentu,
                Receives = p.Przyjecie != null,
                Issues = p.Wydanie != null,
                Returns = p.Zwroty.Any(),
            })
            .ToList()
            .Select(p => new Rules.LineFacts(
                p.Id,
                p.LP,
                p.ProductId,
                p.ProductSymbol,
                p.ProductName,
                p.Ilosc,
                p.IloscWJednostceBazowej,
                p.Unit,
                Rules.Ref(p.SourceLineId, p.SourceDocumentId, p.SourceSymbol, p.SourceNumber, p.SourceBranch, p.SourceCancelled, p.SourceDocumentType, p.SourceHasUnit),
                Rules.Ref(p.AutomaticLineId, p.AutomaticDocumentId, p.AutomaticSymbol, p.AutomaticNumber, p.AutomaticBranch, p.AutomaticCancelled, p.AutomaticDocumentType, p.AutomaticHasUnit),
                p.Receives,
                p.Issues,
                p.Returns))
            .ToList();
    }

    /// <summary>Records in which a page line realizes another line (<c>PozycjeRealizowane</c>).</summary>
    private static List<Rules.RealizationFacts> ReadRealizes(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids) =>
        Lines(sfera, documentId, ids)
            .SelectMany(p => p.PozycjeRealizowane.Select(r => new
            {
                LineId = p.Id,
                OtherLineId = (int?)r.PozycjaRealizowana.Id,
                OtherDocumentId = (int?)r.PozycjaRealizowana.Dokument.Id,
                OtherSymbol = r.PozycjaRealizowana.Dokument.Symbol,
                OtherNumber = r.PozycjaRealizowana.Dokument.NumerWewnetrzny.PelnaSygnatura,
                OtherBranch = r.PozycjaRealizowana.Dokument.MiejsceWprowadzenia.Symbol,
                OtherHasUnit = r.PozycjaRealizowana.Dokument.MiejsceWprowadzeniaId != null,
                OtherCancelled = (bool?)r.PozycjaRealizowana.Dokument.StatusDokumentu.Uniewazniony,
                OtherDocumentType = (int?)r.PozycjaRealizowana.Dokument.Konfiguracja.TypDokumentu,
                OtherBaseQuantity = (decimal?)r.PozycjaRealizowana.IloscWJednostceBazowej,
                r.Ilosc,
                r.Istnieje,
                r.TypRealizacjiPozycji,
            }))
            .ToList()
            .Select(r => new Rules.RealizationFacts(
                r.LineId,
                Rules.Link(r.OtherLineId, r.OtherDocumentId, r.OtherSymbol, r.OtherNumber, r.OtherBranch, r.OtherCancelled, r.OtherDocumentType, r.OtherHasUnit),
                r.Ilosc,
                r.Istnieje,
                r.TypRealizacjiPozycji,
                r.OtherBaseQuantity))
            .ToList();

    /// <summary>Records in which another line realizes a page line (<c>PozycjeRealizujace</c>).</summary>
    private static List<Rules.RealizationFacts> ReadRealizedBy(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids) =>
        Lines(sfera, documentId, ids)
            .SelectMany(p => p.PozycjeRealizujace.Select(r => new
            {
                LineId = p.Id,
                OtherLineId = (int?)r.PozycjaRealizujaca.Id,
                OtherDocumentId = (int?)r.PozycjaRealizujaca.Dokument.Id,
                OtherSymbol = r.PozycjaRealizujaca.Dokument.Symbol,
                OtherNumber = r.PozycjaRealizujaca.Dokument.NumerWewnetrzny.PelnaSygnatura,
                OtherBranch = r.PozycjaRealizujaca.Dokument.MiejsceWprowadzenia.Symbol,
                OtherHasUnit = r.PozycjaRealizujaca.Dokument.MiejsceWprowadzeniaId != null,
                OtherCancelled = (bool?)r.PozycjaRealizujaca.Dokument.StatusDokumentu.Uniewazniony,
                OtherDocumentType = (int?)r.PozycjaRealizujaca.Dokument.Konfiguracja.TypDokumentu,
                OtherBaseQuantity = (decimal?)r.PozycjaRealizujaca.IloscWJednostceBazowej,
                r.Ilosc,
                r.Istnieje,
                r.TypRealizacjiPozycji,
            }))
            .ToList()
            .Select(r => new Rules.RealizationFacts(
                r.LineId,
                Rules.Link(r.OtherLineId, r.OtherDocumentId, r.OtherSymbol, r.OtherNumber, r.OtherBranch, r.OtherCancelled, r.OtherDocumentType, r.OtherHasUnit),
                r.Ilosc,
                r.Istnieje,
                r.TypRealizacjiPozycji,
                r.OtherBaseQuantity))
            .ToList();

    /// <summary>Correction lines of the page's lines (<c>WszystkiePozycjeKorekt</c>).</summary>
    private static List<Rules.CorrectionFacts> ReadCorrections(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids) =>
        Lines(sfera, documentId, ids)
            .SelectMany(p => p.WszystkiePozycjeKorekt.Select(k => new
            {
                LineId = p.Id,
                CorrectionLineId = k.Id,
                CorrectionDocumentId = (int?)k.Dokument.Id,
                k.Dokument.Symbol,
                Number = k.Dokument.NumerWewnetrzny.PelnaSygnatura,
                Branch = k.Dokument.MiejsceWprowadzenia.Symbol,
                HasUnit = k.Dokument.MiejsceWprowadzeniaId != null,
                Cancelled = (bool?)k.Dokument.StatusDokumentu.Uniewazniony,
                DocumentType = (int?)k.Dokument.Konfiguracja.TypDokumentu,
                k.IloscRoznicaWJednostceBazowej,
            }))
            .ToList()
            .Select(k => new Rules.CorrectionFacts(
                k.LineId,
                Rules.Link(k.CorrectionLineId, k.CorrectionDocumentId, k.Symbol, k.Number, k.Branch, k.Cancelled, k.DocumentType, k.HasUnit),
                k.IloscRoznicaWJednostceBazowej))
            .ToList();

    /// <summary>
    /// The page's correction lines (<c>PozycjaKorekty</c>) and the lines they correct. <c>PozycjaKorygowana</c> is the far
    /// end of <c>PozycjaKorygujaca_Id</c>: a correction two lines name comes back twice (<see cref="Rules.Ambiguities"/>).
    /// </summary>
    private static List<Rules.CorrectedFacts> ReadCorrected(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids) =>
        Lines(sfera, documentId, ids)
            .OfType<PozycjaKorekty>()
            .Select(k => new
            {
                k.Id,
                OriginalLineId = (int?)k.PozycjaOryginalna.Id,
                OriginalDocumentId = (int?)k.PozycjaOryginalna.Dokument.Id,
                OriginalSymbol = k.PozycjaOryginalna.Dokument.Symbol,
                OriginalNumber = k.PozycjaOryginalna.Dokument.NumerWewnetrzny.PelnaSygnatura,
                OriginalBranch = k.PozycjaOryginalna.Dokument.MiejsceWprowadzenia.Symbol,
                OriginalHasUnit = k.PozycjaOryginalna.Dokument.MiejsceWprowadzeniaId != null,
                OriginalCancelled = (bool?)k.PozycjaOryginalna.Dokument.StatusDokumentu.Uniewazniony,
                OriginalDocumentType = (int?)k.PozycjaOryginalna.Dokument.Konfiguracja.TypDokumentu,
                PreviousLineId = (int?)k.PozycjaKorygowana.Id,
                PreviousDocumentId = (int?)k.PozycjaKorygowana.Dokument.Id,
                PreviousSymbol = k.PozycjaKorygowana.Dokument.Symbol,
                PreviousNumber = k.PozycjaKorygowana.Dokument.NumerWewnetrzny.PelnaSygnatura,
                PreviousBranch = k.PozycjaKorygowana.Dokument.MiejsceWprowadzenia.Symbol,
                PreviousHasUnit = k.PozycjaKorygowana.Dokument.MiejsceWprowadzeniaId != null,
                PreviousCancelled = (bool?)k.PozycjaKorygowana.Dokument.StatusDokumentu.Uniewazniony,
                PreviousDocumentType = (int?)k.PozycjaKorygowana.Dokument.Konfiguracja.TypDokumentu,
                k.IloscOryginalnaWJednostceBazowej,
                k.IloscRoznicaWJednostceBazowej,
            })
            .ToList()
            .Select(k => new Rules.CorrectedFacts(
                k.Id,
                Rules.Ref(k.OriginalLineId, k.OriginalDocumentId, k.OriginalSymbol, k.OriginalNumber, k.OriginalBranch, k.OriginalCancelled, k.OriginalDocumentType, k.OriginalHasUnit),
                Rules.Ref(k.PreviousLineId, k.PreviousDocumentId, k.PreviousSymbol, k.PreviousNumber, k.PreviousBranch, k.PreviousCancelled, k.PreviousDocumentType, k.PreviousHasUnit),
                k.IloscOryginalnaWJednostceBazowej,
                k.IloscRoznicaWJednostceBazowej))
            .ToList();

    /// <summary>
    /// Every receipt of the lots the page's receiving lines brought in (<c>Przyjecie.Partie[].Przychody</c>): the lot's
    /// own and the returns of its goods (<c>Przychod.Zwrot</c> set), each return with the line that returned it.
    /// </summary>
    private static List<Rules.DeliveryInFacts> ReadDeliveriesIn(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids) =>
        ids.Count == 0
            ? new List<Rules.DeliveryInFacts>()
            : Lines(sfera, documentId, ids)
                .SelectMany(p => p.Przyjecie.Partie.SelectMany(lot => lot.Przychody.Select(r => new
                {
                    LineId = p.Id,
                    ReceiptId = r.Id,
                    LotId = lot.Id,
                    LotNumber = lot.Numer,
                    r.Data,
                    Warehouse = r.Magazyn.Symbol,
                    r.Ilosc,
                    Taken = r.Rozchody.Sum(x => (decimal?)x.Ilosc),
                    ReturnId = (int?)r.Zwrot.Id,
                    ReturnOfIssueId = (int?)r.RozchodZrodlowy.Id,
                    ReturnLineId = (int?)r.Zwrot.PozycjaDokumentu.Id,
                    ReturnDocumentId = (int?)r.Zwrot.PozycjaDokumentu.Dokument.Id,
                    ReturnSymbol = r.Zwrot.PozycjaDokumentu.Dokument.Symbol,
                    ReturnNumber = r.Zwrot.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                    ReturnBranch = r.Zwrot.PozycjaDokumentu.Dokument.MiejsceWprowadzenia.Symbol,
                    ReturnHasUnit = r.Zwrot.PozycjaDokumentu.Dokument.MiejsceWprowadzeniaId != null,
                    ReturnCancelled = (bool?)r.Zwrot.PozycjaDokumentu.Dokument.StatusDokumentu.Uniewazniony,
                    ReturnDocumentType = (int?)r.Zwrot.PozycjaDokumentu.Dokument.Konfiguracja.TypDokumentu,
                })))
                .ToList()
                .Select(r => new Rules.DeliveryInFacts(
                    r.LineId,
                    r.ReceiptId,
                    r.LotId,
                    r.LotNumber,
                    r.Data,
                    r.Warehouse,
                    r.Ilosc,
                    r.Taken ?? 0m,
                    r.ReturnId != null,
                    r.ReturnOfIssueId,
                    Rules.Ref(r.ReturnLineId, r.ReturnDocumentId, r.ReturnSymbol, r.ReturnNumber, r.ReturnBranch, r.ReturnCancelled, r.ReturnDocumentType, r.ReturnHasUnit)))
                .ToList();

    /// <summary>The deliveries the page's returning lines created (<c>Zwroty[].Przychody</c>).</summary>
    private static List<Rules.DeliveryInFacts> ReadReturnsIn(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids) =>
        ids.Count == 0
            ? new List<Rules.DeliveryInFacts>()
            : Lines(sfera, documentId, ids)
                .SelectMany(p => p.Zwroty.SelectMany(z => z.Przychody.Select(r => new
                {
                    LineId = p.Id,
                    ReceiptId = r.Id,
                    LotId = (int?)r.Partia.Id,
                    LotNumber = r.Partia.Numer,
                    r.Data,
                    Warehouse = r.Magazyn.Symbol,
                    r.Ilosc,
                    Taken = r.Rozchody.Sum(x => (decimal?)x.Ilosc),
                    ReturnOfIssueId = (int?)r.RozchodZrodlowy.Id,
                })))
                .ToList()
                .Select(r => new Rules.DeliveryInFacts(r.LineId, r.ReceiptId, r.LotId, r.LotNumber, r.Data, r.Warehouse, r.Ilosc, r.Taken ?? 0m, true, r.ReturnOfIssueId))
                .ToList();

    /// <summary>
    /// The parts of the page's stock issues (<c>Wydanie.Rozchody</c>), each with the delivery and lot it took and the
    /// receipt line that brought that lot in (<c>Partia.Przyjecie.PozycjaDokumentu</c>, the far end of
    /// <c>Przyjecie_Id</c>: a receipt two lines name comes back twice, <see cref="Rules.Ambiguities"/>).
    /// </summary>
    private static List<Rules.DeliveryTakenFacts> ReadDeliveriesTaken(Uchwyt sfera, int documentId, IReadOnlyCollection<int> ids) =>
        ids.Count == 0
            ? new List<Rules.DeliveryTakenFacts>()
            : Lines(sfera, documentId, ids)
                .SelectMany(p => p.Wydanie.Rozchody.Select(r => new
                {
                    LineId = p.Id,
                    IssueId = r.Id,
                    r.Data,
                    r.Ilosc,
                    ReceiptId = (int?)r.PrzychodZrodlowy.Id,
                    ReceiptDate = (DateTime?)r.PrzychodZrodlowy.Data,
                    FromReturn = r.PrzychodZrodlowy.Zwrot != null,
                    LotId = (int?)r.Partia.Id,
                    LotNumber = r.Partia.Numer,
                    SourceLineId = (int?)r.Partia.Przyjecie.PozycjaDokumentu.Id,
                    SourceDocumentId = (int?)r.Partia.Przyjecie.PozycjaDokumentu.Dokument.Id,
                    SourceSymbol = r.Partia.Przyjecie.PozycjaDokumentu.Dokument.Symbol,
                    SourceNumber = r.Partia.Przyjecie.PozycjaDokumentu.Dokument.NumerWewnetrzny.PelnaSygnatura,
                    SourceBranch = r.Partia.Przyjecie.PozycjaDokumentu.Dokument.MiejsceWprowadzenia.Symbol,
                    SourceHasUnit = r.Partia.Przyjecie.PozycjaDokumentu.Dokument.MiejsceWprowadzeniaId != null,
                    SourceCancelled = (bool?)r.Partia.Przyjecie.PozycjaDokumentu.Dokument.StatusDokumentu.Uniewazniony,
                    SourceDocumentType = (int?)r.Partia.Przyjecie.PozycjaDokumentu.Dokument.Konfiguracja.TypDokumentu,
                }))
                .ToList()
                .Select(r => new Rules.DeliveryTakenFacts(
                    r.LineId,
                    r.IssueId,
                    r.Data,
                    r.Ilosc,
                    r.ReceiptId,
                    r.ReceiptDate,
                    r.LotId,
                    r.LotNumber,
                    r.FromReturn,
                    Rules.Ref(r.SourceLineId, r.SourceDocumentId, r.SourceSymbol, r.SourceNumber, r.SourceBranch, r.SourceCancelled, r.SourceDocumentType, r.SourceHasUnit)))
                .ToList();
}
