using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/documents/purchase-invoice-correction</c> (KFZ of a saved FZ) and
/// <c>POST /api/warehouse-documents/pz-correction</c> (KPZ of a saved PZ that no FZ realizes). Every line names a position
/// of the corrected document by id; fields this path cannot apply are refused by name, never ignored.
/// </summary>
public class PurchaseCorrectionRequest
{
    /// <summary>The corrected document (<c>Dokument.Id</c>): an FZ for a KFZ, a PZ for a KPZ. Required.</summary>
    public int? OriginalDocumentId { get; set; }

    /// <summary>
    /// The corrected document's current number (e.g. "FZ 2924/11/1", spaces and case ignored). Required to save, optional
    /// with <see cref="ValidateOnly"/>; a different number answers 409 and nothing is opened.
    /// </summary>
    public string? ExpectedNumber { get; set; }

    /// <summary>
    /// KFZ: the supplier's correcting invoice number (<c>NumerZewnetrzny</c>, up to 64 characters). Required. A KFZ of the
    /// same supplier with this number already in Nexo is refused. Refused on a KPZ.
    /// </summary>
    public string? ExternalNumber { get; set; }

    /// <summary>
    /// KFZ: the supplier's correction's KSeF number. A correction in KSeF is not entered by hand: it is refused (400) with
    /// where it is in Nexo (a document carrying the number, the KSeF buffer) and a pointer to Nexo's KSeF import, which
    /// keeps the KSeF number for JPK and does not make a second KFZ. One of this and <see cref="OutsideKsefReason"/> is
    /// required on a KFZ; refused on a KPZ.
    /// </summary>
    public string? KsefNumber { get; set; }

    /// <summary>
    /// KFZ: why the supplier's correction is not in KSeF, up to 500 characters: a foreign supplier; a correction issued
    /// before the supplier's KSeF obligation date (historical documents); a supplier exempt until 2027-01-01; a total KSeF
    /// failure (the accountant confirms the list). A domestic supplier under KSeF issues the correction in KSeF even when the
    /// corrected invoice was outside it. The KFZ is refused when Nexo's KSeF buffer holds an e-invoice of the supplier with
    /// the same number, or cannot be read; a supplier with a Polish NIP and a correction dated from 2026-04-01 is a warning.
    /// One of this and <see cref="KsefNumber"/> is required on a KFZ; refused on a KPZ.
    /// </summary>
    public string? OutsideKsefReason { get; set; }

    /// <summary>
    /// KFZ: the supplier's correcting invoice date (<c>DataWydaniaWystawienia</c>). KPZ: the correction's date. Required; not
    /// after today, not before the corrected document's date.
    /// </summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// KFZ: the date the correcting invoice was received (<c>DataWprowadzenia</c>; the KFZ number takes its month). Required;
    /// not before <see cref="IssueDate"/>, not after today. Refused on a KPZ, whose entry date is its issue date.
    /// </summary>
    public DateTime? ReceiptDate { get; set; }

    /// <summary>
    /// KFZ: the day the correction moves stock (<c>DataMagazynowa</c>, with <c>SynchronizacjaDatyMagazynowej = Brak</c>).
    /// Null: <see cref="ReceiptDate"/>. Not before the FZ's own warehouse date, not after today. Refused on a KPZ.
    /// </summary>
    public DateTime? WarehouseDate { get; set; }

    /// <summary>Remarks on the correction (<c>Uwagi</c>), up to 1000 characters.</summary>
    public string? Notes { get; set; }

    /// <summary>
    /// KFZ: the gross change the supplier's correction states (negative: the supplier owes us; e.g. -123.00). Required to
    /// save, optional with <see cref="ValidateOnly"/>. Compared within <see cref="Tolerance"/> with the change of Nexo's VAT
    /// table (<c>Dokument.TabeleVat</c>, what the VAT register takes), which must itself agree with the sum of the line
    /// differences to the grosz rounding. Refused on a KPZ.
    /// </summary>
    public decimal? ExpectedGrossChange { get; set; }

    /// <summary>
    /// KPZ: the net value change of the receipt (negative: goods or value taken out). Required to save, optional with
    /// <see cref="ValidateOnly"/>. Refused on a KFZ.
    /// </summary>
    public decimal? ExpectedNetChange { get; set; }

    /// <summary>Allowed difference against the expected change, 0.00 to 0.05 (grosz rounding). Null: 0.00.</summary>
    public decimal? Tolerance { get; set; }

    /// <summary>
    /// True: everything is checked and Nexo calculates the correction, nothing is saved and no number is taken. False
    /// (default) saves, and then needs <see cref="ExpectedNumber"/> and the expected change.
    /// </summary>
    public bool ValidateOnly { get; set; }

    /// <summary>The corrected positions and, for a product swap, the new lines. 1 to 200.</summary>
    public List<PurchaseCorrectionItemRequest>? Items { get; set; }

    /// <summary>Any other field: refused by name (the old request shape's fields with the reason).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}

/// <summary>
/// One line of a purchase correction. A corrected position names <see cref="OriginalPositionId"/>; a new line of a product
/// swap names the product and <see cref="ReplacesPositionId"/>.
/// </summary>
public class PurchaseCorrectionItemRequest
{
    /// <summary>A position of the corrected document (<c>PozycjaDokumentu.Id</c>). Not with <see cref="ReplacesPositionId"/>.</summary>
    public int? OriginalPositionId { get; set; }

    /// <summary>
    /// The quantity change in the line's unit (e.g. -2 takes two back; the quantity after is the current quantity plus the
    /// change and must not go below zero). Null or 0: quantity unchanged. A new line: its quantity, greater than 0.
    /// </summary>
    public decimal? QuantityCorrection { get; set; }

    /// <summary>
    /// The net unit price after the correction (as on the supplier's correction). Null: price unchanged. Refused on a line
    /// with a discount and on a document calculated from gross. A new line: required.
    /// </summary>
    public decimal? PriceNetCorrection { get; set; }

    /// <summary>A new line: the product (<c>Asortyment.Id</c>). Or <see cref="ProductSymbol"/>.</summary>
    public int? ProductId { get; set; }

    /// <summary>
    /// A corrected position: optional, must be the position's product. A new line: the product's symbol, or
    /// <see cref="ProductId"/>.
    /// </summary>
    public string? ProductSymbol { get; set; }

    /// <summary>
    /// A new line of a product swap ("korekta asortymentowa"): the position it replaces, which the same request must take to
    /// quantity 0. Same unit, VAT rate and warehouse as the replaced position.
    /// </summary>
    public int? ReplacesPositionId { get; set; }

    /// <summary>Any other field: refused by name.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
