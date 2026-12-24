namespace NexoSferaApi.Models.Dto;

/// <summary>Outcome of <c>PUT /api/documents/{id}/dates</c>.</summary>
public class DocumentDatesDto
{
    public int DocumentId { get; set; }
    public string? Symbol { get; set; }

    /// <summary>The number before the change.</summary>
    public string? NumberBefore { get; set; }

    /// <summary>
    /// The number after the change: read back after a save; with <c>validateOnly</c> the number Nexo reserved for the
    /// corrected date in memory and gave back (another document saved meanwhile can take it).
    /// </summary>
    public string? Number { get; set; }

    /// <summary>true when the change renumbers the invoice.</summary>
    public bool NumberChanges { get; set; }

    /// <summary>The date the series follows: "entryDate" or "issueDate"; null when the bridge could not tell.</summary>
    public string? NumberingDate { get; set; }

    /// <summary>true: checked only, nothing saved.</summary>
    public bool ValidateOnly { get; set; }

    /// <summary>false when the invoice already had every requested value: nothing was changed.</summary>
    public bool Changed { get; set; }

    /// <summary>true once <c>Zapisz()</c> succeeded.</summary>
    public bool Saved { get; set; }

    /// <summary>Number and dates before the change, as read from Nexo.</summary>
    public DocumentDatesSnapshotDto Before { get; set; } = new();

    /// <summary>
    /// Number and dates after the change: read back in SQL after a save; with <c>validateOnly</c> (or a refusal after the
    /// change) as Nexo held them in memory before they were discarded.
    /// </summary>
    public DocumentDatesSnapshotDto After { get; set; } = new();

    /// <summary>Every field that differs, requested or made by Nexo (<c>requested: false</c>).</summary>
    public List<DocumentFieldChangeDto> Changes { get; set; } = new();

    /// <summary>VAT register period (JPK_V7) before and after; the bridge states it and decides nothing.</summary>
    public VatPeriodImpactDto Vat { get; set; } = new();

    /// <summary>
    /// Free numbers in the series of the corrected date that keep the series chronological
    /// (<c>IZrodloNumerow.DostepneNumery</c>), at most 20 ranges; filled when the change renumbers the invoice.
    /// </summary>
    public List<AvailableNumberRangeDto> ChronologicalNumbers { get; set; } = new();

    /// <summary>
    /// The supplier's other purchase invoices with the same supplier invoice number (<c>NumerZewnetrzny</c>, case and
    /// whitespace ignored, any year), only those in branches the API key was granted. When the change moves the issue or
    /// receipt year, an active one refuses with 409 unless <c>expectedDuplicateIds</c> lists them exactly; one in another
    /// branch refuses too and is never listed. Otherwise they are warnings.
    /// </summary>
    public List<SupplierInvoiceDto> DuplicateInvoices { get; set; } = new();

    /// <summary>
    /// Documents Nexo links to the invoice (realized PZ, automatic warehouse documents), for reference; one in a branch the
    /// API key was not granted with its symbol and relation only (<see cref="DocumentPartyLinkDto.Accessible"/>).
    /// </summary>
    public List<DocumentDatesLinkDto> LinkedDocuments { get; set; } = new();

    /// <summary>The invoice's accounting status (<c>DokumentDoKsiegowania</c>).</summary>
    public DocumentBookingDto? Booking { get; set; }

    /// <summary>Nexo's period lock dates (<c>BlokadaOkresowObrachunkowych</c>): Subiekt's and the accounting one.</summary>
    public DocumentPeriodLockDto? PeriodLock { get; set; }

    /// <summary>The trade transaction (<c>TransakcjaHandlowa</c> symbol and name).</summary>
    public string? Transaction { get; set; }

    /// <summary>
    /// Nexo's own messages on the changed invoice that do not stop the save (info and warnings of the business object,
    /// e.g. "Zaktualizowano rezerwacje numeru po zmianie kontekstu..." or a chronology warning).
    /// </summary>
    public List<string> NexoMessages { get; set; } = new();

    /// <summary>After a save: each requested value Nexo did not keep. Non-empty means 500, "saved, but not as requested".</summary>
    public List<string> NotKept { get; set; } = new();

    /// <summary>Things the client should know that did not stop the change.</summary>
    public List<string> Warnings { get; set; } = new();
}

/// <summary>The number and dates of an invoice at one moment.</summary>
public class DocumentDatesSnapshotDto
{
    public string? Number { get; set; }

    /// <summary><c>DataWydaniaWystawienia</c>.</summary>
    public DateTime? IssueDate { get; set; }

    /// <summary><c>DataWprowadzenia</c> (the receipt date of an FZ).</summary>
    public DateTime? EntryDate { get; set; }

    /// <summary><c>DokumentHandlowy.DataSprzedazy</c>.</summary>
    public DateTime? SaleDate { get; set; }

    /// <summary><c>DokumentHandlowy.DataMagazynowa</c>.</summary>
    public DateTime? WarehouseDate { get; set; }

    /// <summary><c>PlatnoscDokumentu.Termin</c> of the single payment.</summary>
    public DateTime? DueDate { get; set; }

    /// <summary><c>PlatnoscDokumentu.TerminDni</c> of the single payment.</summary>
    public int? DueDays { get; set; }

    /// <summary><c>Dokument.VatPodlegaOdliczeniu</c>: Nexo re-evaluates it when a purchase document's issue date changes.</summary>
    public bool? VatDeductible { get; set; }

    /// <summary><c>Dokument.WymagaPodzielonejPlatnosci</c> (split payment): re-evaluated with the issue date as well.</summary>
    public bool? SplitPaymentRequired { get; set; }

    /// <summary><c>PrzyczynaZwolnieniaVAT.Nazwa</c>: Nexo re-evaluates the VAT exemption reason with the issue date too.</summary>
    public string? VatExemptionReason { get; set; }

    /// <summary>
    /// The settlement's due date (<c>Rozrachunek.TerminPlatnosci</c>). Before the save: as Nexo holds it, or null when the
    /// payment's due date changes (Nexo rebuilds the settlement only on save). After the save: read back.
    /// </summary>
    public DateTime? SettlementDueDate { get; set; }

    /// <summary>
    /// true before the save when the payment's due date changes: <see cref="SettlementDueDate"/> is still the old value,
    /// and Nexo rebuilds the settlement from the payment on save. The payable does not lose its due date.
    /// </summary>
    public bool SettlementDueDateRebuiltOnSave { get; set; }
}

/// <summary>One field that differs between before and after.</summary>
public class DocumentFieldChangeDto
{
    /// <summary>
    /// Request field name (issueDate, entryDate, saleDate, dueDate, number), or a field only Nexo changes: warehouseDate,
    /// vatDeductible, splitPayment.
    /// </summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>The Nexo member.</summary>
    public string NexoField { get; set; } = string.Empty;

    public string? Before { get; set; }
    public string? After { get; set; }

    /// <summary>false: Nexo changed it as a consequence of the request.</summary>
    public bool Requested { get; set; }
}

/// <summary>The VAT register period of the invoice before and after the change.</summary>
public class VatPeriodImpactDto
{
    /// <summary>"2924-11".</summary>
    public string? PeriodBefore { get; set; }

    /// <summary>"2024-11".</summary>
    public string? PeriodAfter { get; set; }

    /// <summary>true when the invoice moves to another VAT period.</summary>
    public bool PeriodMoves { get; set; }

    /// <summary>The receipt date changes (JPK_V7 DataWplywu).</summary>
    public bool EntryDateChanges { get; set; }

    /// <summary>The issue date changes (JPK_V7 DataZakupu).</summary>
    public bool IssueDateChanges { get; set; }

    /// <summary>What the periods are based on.</summary>
    public string Basis { get; set; } = string.Empty;

    /// <summary>What the change means for filed JPK_V7, for the accountant.</summary>
    public List<string> Notes { get; set; } = new();
}

/// <summary>A range of free chronological numbers (<c>PrzedzialDostepnychNumerow</c>).</summary>
public class AvailableNumberRangeDto
{
    public int From { get; set; }
    public int To { get; set; }

    /// <summary>The earliest date a document with a number of this range may have to keep the series chronological.</summary>
    public DateTime? FirstDate { get; set; }

    /// <summary>The latest such date.</summary>
    public DateTime? LastDate { get; set; }
}

/// <summary>The accounting state of a document (<c>DokumentDoKsiegowania</c>).</summary>
public class DocumentBookingDto
{
    /// <summary><c>StatusKsiegowy</c>: 0 Brak, 1 Nieopisany, 2 Opisany, 3 W przygotowaniu, 4 Zatwierdzony, 5 Zaksięgowany, 6 Nie podlega.</summary>
    public byte? Status { get; set; }

    /// <summary><c>TypWynikowegoDokumentuKsiegowego</c>: 0 none, 1 ledger, 2 KPiR, 4 EP, 8 VAT register entry (flags).</summary>
    public byte? ResultType { get; set; }

    /// <summary><c>StatusWysylki</c>: 0 local, 1 not sent, 2 sent to the accounting office.</summary>
    public byte? SendStatus { get; set; }
}

/// <summary>Nexo's period lock (<c>BlokadaOkresowObrachunkowych</c>).</summary>
public class DocumentPeriodLockDto
{
    /// <summary><c>DoSubiekt</c>: Subiekt documents dated on or before it are locked.</summary>
    public DateTime? Subiekt { get; set; }

    /// <summary><c>Do</c>: the accounting lock.</summary>
    public DateTime? Accounting { get; set; }

    /// <summary>
    /// The date Subiekt's lock follows for this document type (<c>RodzajDatyDlaBlokadyOkresu</c>): "entryDate" (data
    /// otrzymania) or "issueDate" (data wystawienia oryginału); null when it could not be read. Only that date is checked.
    /// </summary>
    public string? FollowsDate { get; set; }

    /// <summary>true when the lock or its date setting could not be read.</summary>
    public bool Unreadable { get; set; }
}

/// <summary>Another purchase invoice of the supplier with the same supplier invoice number.</summary>
public class SupplierInvoiceDto
{
    public int Id { get; set; }
    public string? Number { get; set; }
    public string? ExternalNumber { get; set; }
    public bool Canceled { get; set; }
}

/// <summary>A document linked to the invoice, with its date.</summary>
public class DocumentDatesLinkDto : DocumentPartyLinkDto
{
    /// <summary>The issue date; null when <see cref="DocumentPartyLinkDto.Accessible"/> is false.</summary>
    public DateTime? Date { get; set; }
}
