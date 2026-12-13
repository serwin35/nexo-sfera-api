namespace NexoSferaApi.Models.Dto;

/// <summary>
/// <c>GET /api/documents/{id}/line-links</c>: per line of a saved document, the lines of other documents it realizes or is
/// realized by, its warehouse ↔ commercial pair, its corrections, and the deliveries (stock receipts) it brought in or
/// took from. Read only.
/// </summary>
/// <remarks>
/// Quantities of the links and of the stock are in the base (warehouse) unit, as Nexo keeps them
/// (<c>RealizacjaPozycji.Ilosc</c>, <c>Przychod.Ilosc</c>, <c>Rozchod.Ilosc</c>,
/// <c>PozycjaKorekty.IloscRoznicaWJednostceBazowej</c>); a line's own <see cref="DocumentLineLinksLineDto.Quantity"/> is in
/// the line's unit and <see cref="DocumentLineLinksLineDto.BaseQuantity"/> in the base unit.
/// </remarks>
public class DocumentLineLinksDto
{
    public int DocumentId { get; set; }

    /// <summary>Full number, <c>NumerWewnetrzny.PelnaSygnatura</c>.</summary>
    public string? Number { get; set; }

    /// <summary>Document type symbol: PZ, FZ, WZ, FS, KFZ, ...</summary>
    public string? Symbol { get; set; }

    /// <summary>The unit the document was entered in (<c>MiejsceWprowadzenia</c>).</summary>
    public string? BranchSymbol { get; set; }

    /// <summary>
    /// True when the document's status is an invalidation (<c>StatusDokumentu.Uniewazniony</c>). Whether a document is in
    /// the buffer is not given: SDK 62 has no typed member for it.
    /// </summary>
    public bool? Cancelled { get; set; }

    /// <summary>The <c>lineId</c> filter of the request; null: every line.</summary>
    public int? LineId { get; set; }

    public int Page { get; set; }
    public int PageSize { get; set; }

    /// <summary>Lines of the document (with <c>lineId</c>: 1).</summary>
    public int TotalLines { get; set; }

    public bool HasNextPage { get; set; }

    /// <summary>This page's lines, by line number (<c>LP</c>).</summary>
    public List<DocumentLineLinksLineDto> Lines { get; set; } = new();
}

/// <summary>One line of <see cref="DocumentLineLinksDto"/>.</summary>
public class DocumentLineLinksLineDto
{
    /// <summary><c>PozycjaDokumentu.Id</c>.</summary>
    public int LineId { get; set; }

    /// <summary><c>PozycjaDokumentu.LP</c>, 1-based.</summary>
    public int LineNumber { get; set; }

    /// <summary>The card on the line (<c>AsortymentAktualny</c>).</summary>
    public int? ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? ProductName { get; set; }

    /// <summary>
    /// Quantity in the line's unit (<c>Ilosc</c>, <see cref="Unit"/>). On a correction line (KPZ, KFZ, KWZ, ...) the
    /// quantity after the correction: it replaces the corrected line's, it is not added to it.
    /// </summary>
    public decimal Quantity { get; set; }

    /// <summary>Symbol of the line's unit (<c>JednostkaMiaryAs.JednostkaMiary.Symbol</c>).</summary>
    public string? Unit { get; set; }

    /// <summary>Quantity in the base (warehouse) unit (<c>IloscWJednostceBazowej</c>); after the correction on a correction line.</summary>
    public decimal BaseQuantity { get; set; }

    /// <summary>
    /// Lines of other documents this line realizes (<c>PozycjeRealizowane</c>): an FZ line names the PZ lines it invoices,
    /// an FS line the ZK or WZ lines it realizes.
    /// </summary>
    public List<DocumentLineRealizationDto> Realizes { get; set; } = new();

    /// <summary>
    /// Lines of other documents that realize this line (<c>PozycjeRealizujace</c>): a PZ line names the FZ lines that
    /// invoice it, a ZK line the FS/WZ lines that realize it. A PZ line is invoiced when a record here is
    /// <c>active</c> and of kind <c>realization</c>, or when its <see cref="SourceLine"/> has
    /// <see cref="DocumentLineRefDto.PurchaseInvoice"/> true (the automatic PZ of an FZ, which may have no record). A link
    /// to a cancelled document (<see cref="DocumentLineRefDto.Cancelled"/> true) is unknown: check it by hand.
    /// </summary>
    public List<DocumentLineRealizationDto> RealizedBy { get; set; } = new();

    /// <summary>
    /// For a line of an automatic warehouse document (WZ/PZ of an FS/FZ): the commercial line it belongs to
    /// (<c>PozycjaZrodlowa</c>); the FZ line of an automatic PZ invoices it. Null otherwise.
    /// </summary>
    public DocumentLineRefDto? SourceLine { get; set; }

    /// <summary>
    /// For a commercial line with an automatic warehouse document: that document's line (<c>PozycjaAutomatyczna</c>).
    /// Null otherwise.
    /// </summary>
    public DocumentLineRefDto? AutomaticLine { get; set; }

    /// <summary>For a correction line (<c>PozycjaKorekty</c>): what it corrects. Null for any other line.</summary>
    public DocumentLineCorrectedDto? Corrects { get; set; }

    /// <summary>
    /// Correction lines that correct this line (<c>WszystkiePozycjeKorekt</c>), every correction of the chain. Filled on
    /// the original line only: every correction names it as <c>PozycjaOryginalna</c>; a correction line's own chain is in
    /// <see cref="Corrects"/>.
    /// </summary>
    public List<DocumentLineCorrectionDto> Corrections { get; set; } = new();

    /// <summary>
    /// Deliveries this line brought in: every receipt of its lots (<c>Przyjecie.Partie[].Przychody</c>), returns of those
    /// goods included (<c>isReturn</c>, <c>returnLine</c>: a PZ line issued by a WZ and returned by a KWZ shows the stock
    /// back under the return), and, for a line that returns goods, the receipts of its returns (<c>Zwroty[].Przychody</c>).
    /// What is left of the line's lots is the sum of <c>remaining</c>. A KPZ that adds to a PZ line brings its delivery in
    /// on the correction line, not here.
    /// </summary>
    public List<DocumentLineDeliveryInDto> DeliveriesIn { get; set; } = new();

    /// <summary>
    /// Deliveries this line's stock issue took from (<c>Wydanie.Rozchody</c>), one row per <c>Rozchod</c>. Gross: goods
    /// returned later (a KWZ) are not netted here; they are a return delivery under the receipt line, and
    /// <c>GET /api/inventory/lot-trace</c> gives the lot's total.
    /// </summary>
    public List<DocumentLineDeliveryTakenDto> DeliveriesTaken { get; set; } = new();
}

/// <summary>
/// A line of another document. Outside the API key's branches (<see cref="Accessible"/> false) only that the link
/// exists, its document type symbol, <see cref="PurchaseInvoice"/>, <see cref="Cancelled"/> and its quantities are given:
/// no id, number or line, nor the ids that lead to it.
/// </summary>
public class DocumentLineRefDto
{
    public int? DocumentId { get; set; }
    public string? Number { get; set; }
    public string? Symbol { get; set; }
    public int? LineId { get; set; }

    /// <summary>
    /// True when that document is invalidated (<c>StatusDokumentu.Uniewazniony</c>); given also when
    /// <see cref="Accessible"/> is false, as it names nothing. Null when unknown.
    /// </summary>
    public bool? Cancelled { get; set; }

    /// <summary>
    /// True when that document is a purchase invoice or its correction by its document type (<c>Konfiguracja.TypDokumentu</c>
    /// in <c>TypDokumentu.Zakup</c>: <c>DokumentZakupu</c>, <c>KorektaDokumentuZakupu</c>), whatever its symbol (FZ, KFZ,
    /// a VAT RR invoice, ...). Given also when <see cref="Accessible"/> is false. Null when unknown.
    /// </summary>
    public bool? PurchaseInvoice { get; set; }

    /// <summary>False: the document is in a branch this API key was not granted; ids and number are withheld.</summary>
    public bool Accessible { get; set; } = true;
}

/// <summary>A realization link between two lines (<c>RealizacjaPozycji</c>).</summary>
public class DocumentLineRealizationDto : DocumentLineRefDto
{
    /// <summary>
    /// The record's quantity, base unit (<c>RealizacjaPozycji.Ilosc</c>). May be 0: on an FZ filled from PZ nothing in
    /// the SDK sets it (#118). Not what the record covers: read <see cref="LineBaseQuantity"/>.
    /// </summary>
    public decimal Quantity { get; set; }

    /// <summary>
    /// The other line's quantity, base unit (<c>IloscWJednostceBazowej</c>): what the record covers. A consolidated FZ
    /// line realizes several PZ lines and covers their sum. Null when <see cref="DocumentLineRefDto.Accessible"/> is false.
    /// </summary>
    public decimal? LineBaseQuantity { get; set; }

    /// <summary>
    /// <c>TypRealizacjiPozycji</c>: <c>realization</c>, <c>loose-link</c>, <c>advance-order-issue</c>, <c>kit-component</c>,
    /// <c>realization-or-kit-component</c>, <c>discrepancy-settlement</c>, <c>advance-invoice-chain</c>, or
    /// <c>unknown-N</c>.
    /// </summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// <c>RealizacjaPozycji.Istnieje</c>: false when Nexo no longer counts the link. A line is realized (a PZ line
    /// invoiced) by a record with <c>active</c> true and <see cref="Kind"/> <c>realization</c>.
    /// </summary>
    public bool Active { get; set; }
}

/// <summary>A correction line that corrects the line.</summary>
public class DocumentLineCorrectionDto : DocumentLineRefDto
{
    /// <summary>
    /// Change of the quantity by this correction, base unit (<c>IloscRoznicaWJednostceBazowej</c>, "różnica pomiędzy
    /// ilością przed i po korekcie"; its sign is not verified on data).
    /// </summary>
    public decimal QuantityDifference { get; set; }
}

/// <summary>What a correction line corrects.</summary>
public class DocumentLineCorrectedDto
{
    /// <summary>The line of the original document (DS, DZ, WZ, PZ, ...; <c>PozycjaOryginalna</c>).</summary>
    public DocumentLineRefDto? OriginalLine { get; set; }

    /// <summary>The line's previous form: the original line or the previous correction's line (<c>PozycjaKorygowana</c>).</summary>
    public DocumentLineRefDto? PreviousLine { get; set; }

    /// <summary>Quantity before this correction, base unit (<c>IloscOryginalnaWJednostceBazowej</c>).</summary>
    public decimal QuantityBefore { get; set; }

    /// <summary>Change of the quantity, base unit (<c>IloscRoznicaWJednostceBazowej</c>; its sign is not verified on data).</summary>
    public decimal QuantityDifference { get; set; }
}

/// <summary>A delivery (<c>Przychod</c>) a line brought in.</summary>
public class DocumentLineDeliveryInDto
{
    /// <summary>
    /// <c>Przychod.Id</c>: the id <c>GET /api/inventory/lot-trace</c> and <c>lot-swap</c> call <c>receiptId</c>. Null for a
    /// return whose <see cref="ReturnLine"/> is in a branch this API key was not granted (that delivery leads to it).
    /// </summary>
    public int? ReceiptId { get; set; }

    /// <summary>The lot (<c>Partia.Id</c>) and its number, if any.</summary>
    public int? LotId { get; set; }
    public string? LotNumber { get; set; }

    /// <summary>The day the delivery enters the warehouse (<c>Przychod.Data</c>).</summary>
    public DateTime Date { get; set; }

    public string? WarehouseSymbol { get; set; }

    /// <summary>Quantity received, base unit.</summary>
    public decimal Quantity { get; set; }

    /// <summary>Taken by every <c>Rozchod</c> against it: issues, reservations and dispositions.</summary>
    public decimal Taken { get; set; }

    /// <summary>
    /// <see cref="Quantity"/> − <see cref="Taken"/>, as <c>lot-trace</c> computes <c>remaining</c>. Not Nexo's
    /// <c>IloscWolna</c> on a day: issues dated later count too, and expiry is not considered.
    /// </summary>
    public decimal Remaining { get; set; }

    /// <summary>The delivery is a return of goods issued before (<c>Przychod.Zwrot</c>), not a new receipt.</summary>
    public bool IsReturn { get; set; }

    /// <summary>
    /// For a return: the issue (<c>Rozchod.Id</c>) it returns (<c>RozchodZrodlowy</c>). Null also when
    /// <see cref="ReturnLine"/> is in a branch this API key was not granted.
    /// </summary>
    public int? ReturnOfIssueId { get; set; }

    /// <summary>
    /// For a return listed under the receipt line of its lot: the line that returned the goods
    /// (<c>Zwrot.PozycjaDokumentu</c>, a KWZ line, ...). Null on that line itself and for a delivery that is not a return.
    /// </summary>
    public DocumentLineRefDto? ReturnLine { get; set; }
}

/// <summary>A part of a line's stock issue (<c>Rozchod</c>) and the delivery it took.</summary>
public class DocumentLineDeliveryTakenDto
{
    /// <summary><c>Rozchod.Id</c>: the <c>issueId</c> of <c>lot-trace</c> and <c>lot-swap</c>.</summary>
    public int IssueId { get; set; }

    /// <summary>The day of the issue (<c>Rozchod.Data</c>).</summary>
    public DateTime Date { get; set; }

    /// <summary>Quantity issued from that delivery, base unit; gross, goods returned later are not netted.</summary>
    public decimal Quantity { get; set; }

    /// <summary>
    /// The delivery taken (<c>PrzychodZrodlowy</c>, <c>Przychod.Id</c>) and its day. Null, with the lot, when
    /// <see cref="SourceLine"/> is in a branch this API key was not granted.
    /// </summary>
    public int? ReceiptId { get; set; }
    public DateTime? ReceiptDate { get; set; }

    /// <summary>The lot taken (<c>Rozchod.Partia</c>, the delivery's lot).</summary>
    public int? LotId { get; set; }
    public string? LotNumber { get; set; }

    /// <summary>The delivery taken is a return of goods (<c>Przychod.Zwrot</c>), not the lot's first receipt.</summary>
    public bool FromReturn { get; set; }

    /// <summary>The receipt line that brought the lot in (<c>Partia.Przyjecie.PozycjaDokumentu</c>): a PZ, PW, MMP line.</summary>
    public DocumentLineRefDto? SourceLine { get; set; }
}
