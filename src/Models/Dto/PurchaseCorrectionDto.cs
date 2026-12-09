namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Result of <c>POST /api/documents/purchase-invoice-correction</c> (KFZ) and <c>POST /api/warehouse-documents/pz-correction</c>
/// (KPZ): the correction as Nexo calculated it, line by line, checked, and saved unless <see cref="ValidateOnly"/>. A refusal
/// carries what was calculated up to it.
/// </summary>
public class PurchaseCorrectionDto
{
    /// <summary>"KFZ" or "KPZ".</summary>
    public string Kind { get; set; } = string.Empty;

    public bool ValidateOnly { get; set; }

    /// <summary>True only when <c>Zapisz()</c> saved the correction.</summary>
    public bool Saved { get; set; }

    /// <summary>The saved correction's id; null unless saved.</summary>
    public int? DocumentId { get; set; }

    /// <summary>
    /// The saved correction's number, or before the save the number Nexo predicts
    /// (<c>ZrodloNumerowRezerwujace.PodajPrzewidywanyNumer</c>, nothing reserved; <see cref="NumberIsPreview"/>).
    /// </summary>
    public string? Number { get; set; }

    public bool NumberIsPreview { get; set; }

    public int CorrectedDocumentId { get; set; }
    public string? CorrectedDocumentNumber { get; set; }
    public string? CorrectedDocumentSymbol { get; set; }
    public int? SupplierId { get; set; }
    public string? SupplierName { get; set; }
    public string? BranchSymbol { get; set; }
    public string? WarehouseSymbol { get; set; }

    public DateTime? IssueDate { get; set; }
    public DateTime? EntryDate { get; set; }

    /// <summary>KFZ: the day the correction moves stock (<c>DataMagazynowa</c>).</summary>
    public DateTime? WarehouseDate { get; set; }

    /// <summary>KFZ: the supplier's correcting invoice number (<c>NumerZewnetrzny</c>).</summary>
    public string? ExternalNumber { get; set; }

    /// <summary>
    /// KFZ: the date Nexo recognises the correction on (<c>DaneKorygowanegoDokumentu.DataUjeciaKorekty</c>) and its kind
    /// (<c>RodzajDatyUjeciaKorekty</c>: 1 the original invoice's date, 2 the correction's date, 3 another date), as Nexo set
    /// them; the bridge does not change them. The VAT period is the accountant's decision.
    /// </summary>
    public DateTime? RecognitionDate { get; set; }

    public byte? RecognitionDateKind { get; set; }

    public List<PurchaseCorrectionLineDto> Lines { get; set; } = new();

    /// <summary>The change per VAT rate, from the lines.</summary>
    public List<PurchaseCorrectionVatDto> Vat { get; set; } = new();

    /// <summary>Sums of the lines: before, after and the change (<c>WartoscRoznica</c>).</summary>
    public decimal NetBefore { get; set; }
    public decimal NetAfter { get; set; }
    public decimal NetChange { get; set; }
    public decimal VatChange { get; set; }
    public decimal GrossBefore { get; set; }
    public decimal GrossAfter { get; set; }
    public decimal GrossChange { get; set; }

    /// <summary>The correction header's <c>KwotaDoZaplaty</c> as Nexo holds it (its sign is Nexo's).</summary>
    public decimal? AmountToPay { get; set; }

    /// <summary>The checked change minus the expected change; null when none was expected.</summary>
    public decimal? ChangeDifference { get; set; }

    /// <summary>Stock checked for each product the correction takes out, at the end of the warehouse day.</summary>
    public List<PurchaseCorrectionStockDto> Stock { get; set; } = new();

    /// <summary>Goods Nexo reports missing for the correction (<c>IBraki.Lista</c>).</summary>
    public List<string> Shortages { get; set; } = new();

    /// <summary>The corrected document's booking status (<c>DokumentDoKsiegowania</c>); null: none.</summary>
    public DocumentBookingDto? Booking { get; set; }

    /// <summary>Nexo's period lock, as checked.</summary>
    public DocumentPeriodLockDto? PeriodLock { get; set; }

    /// <summary>Nexo's messages before the save (<c>Bledy</c>, info and warnings included).</summary>
    public List<string> NexoMessages { get; set; } = new();

    public List<string> Warnings { get; set; } = new();

    /// <summary>The correction's state after each step, for diagnosis.</summary>
    public List<string> Trace { get; set; } = new();
}

/// <summary>One line of a purchase correction: before (<c>…Oryginalna</c>) and after, as Nexo holds them.</summary>
public class PurchaseCorrectionLineDto
{
    /// <summary>The corrected position (<c>PozycjaKorekty.PozycjaOryginalna</c>); null for a new line.</summary>
    public int? OriginalPositionId { get; set; }

    /// <summary>A new line of a product swap: the position it replaces.</summary>
    public int? ReplacesPositionId { get; set; }

    public bool Requested { get; set; }
    public int? ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? Unit { get; set; }
    public string? VatRate { get; set; }
    public string? WarehouseSymbol { get; set; }
    public decimal QuantityBefore { get; set; }
    public decimal QuantityAfter { get; set; }
    public decimal QuantityChange { get; set; }
    public decimal PriceNetBefore { get; set; }
    public decimal PriceNetAfter { get; set; }
    public decimal NetBefore { get; set; }
    public decimal NetAfter { get; set; }
    public decimal NetChange { get; set; }
    public decimal VatChange { get; set; }
    public decimal GrossBefore { get; set; }
    public decimal GrossAfter { get; set; }
    public decimal GrossChange { get; set; }
}

/// <summary>The change of one VAT rate.</summary>
public class PurchaseCorrectionVatDto
{
    public string? Rate { get; set; }
    public decimal NetChange { get; set; }
    public decimal VatChange { get; set; }
    public decimal GrossChange { get; set; }
}

/// <summary>Free stock of one product the correction takes out (base unit).</summary>
public class PurchaseCorrectionStockDto
{
    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? WarehouseSymbol { get; set; }

    /// <summary>What the correction takes out, base unit (positive).</summary>
    public decimal TakenOut { get; set; }

    /// <summary><c>IMagazynier.IloscWolna</c> at the end of the warehouse day.</summary>
    public decimal FreeOnDay { get; set; }

    /// <summary><c>IMagazynier.IloscWolna</c> with no date (any day).</summary>
    public decimal FreeAnyDay { get; set; }
}
