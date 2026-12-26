namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Lightweight document DTO for list views (minimal fields for performance)
/// Matches v1 API list view with essential business fields
/// </summary>
public class DocumentListItemDto
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string? Number { get; set; }

    /// <summary>
    /// The manual extension of the number ("IT" in FS 2025/03/1/IT; <c>NumerWewnetrzny.RozszerzenieNumeru</c>); null
    /// without one. Same as <see cref="DocumentDto.NumberExtension"/>.
    /// </summary>
    public string? NumberExtension { get; set; }

    /// <summary>
    /// Id of the organisational unit the document belongs to (<c>Dokument.MiejsceWprowadzeniaId</c>): the head office or
    /// a branch, as listed by <c>GET /api/organization/branches</c>. Null when Nexo has none or it cannot be read.
    /// </summary>
    public int? BranchId { get; set; }

    /// <summary>
    /// Symbol of that unit ("IT", or the head office's symbol); null when <see cref="BranchId"/> is null or the unit is
    /// not among the head office and the branches.
    /// </summary>
    public string? BranchSymbol { get; set; }

    public string? ExternalNumber { get; set; }
    public string? ReferenceNumber { get; set; }
    public string? Title { get; set; }
    public DateTime? IssueDate { get; set; }
    public DateTime? SaleDate { get; set; }
    public DateTime? DueDate { get; set; }
    public int? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerNIP { get; set; }
    public string? WarehouseSymbol { get; set; }
    public decimal TotalNet { get; set; }
    public decimal TotalGross { get; set; }
    public decimal AmountToPay { get; set; }
    public decimal? PaidAmount { get; set; }
    public string? Currency { get; set; }
    public int? StatusId { get; set; }
    public string? StatusSymbol { get; set; }
    public bool? IsPaid { get; set; }
    public bool? IsOverdue { get; set; }

    /// <summary>True when the document status is an invalidation status (StatusDokumentu.Uniewazniony); null if unknown.</summary>
    public bool? IsCanceled { get; set; }

    /// <summary>Creation time of the document (Naglowek.Utworzono, with offset).</summary>
    public DateTimeOffset? CreatedAt { get; set; }

    /// <summary>Last change of the document itself (Naglowek.Zmieniono, with offset). Use with modifiedSince for delta sync.</summary>
    public DateTimeOffset? ModifiedAt { get; set; }

    /// <summary>
    /// Last change of the document's settlement (Rozrachunek.Naglowek.Zmieniono): payments change the settlement, not the
    /// document, so this moves when an invoice is (partly) paid. Null for documents without a settlement.
    /// </summary>
    public DateTimeOffset? SettlementModifiedAt { get; set; }

    /// <summary>
    /// Relation type when returned in associations context (related, realization, correction)
    /// </summary>
    public string? RelationType { get; set; }
}

/// <summary>
/// Full document DTO with all available fields (for detail view)
/// Matches v1 API detail view with extended fields from InsERT SDK
/// </summary>
public class DocumentDto
{
    // Identity
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string? FullNumber { get; set; }

    /// <summary>
    /// The manual extension of the number ("IT" in FS 2025/03/1/IT; <c>NumerWewnetrzny.RozszerzenieNumeru</c>); null
    /// without one. Numbers are counted per extension.
    /// </summary>
    public string? NumberExtension { get; set; }

    /// <summary>
    /// Id of the organisational unit the document belongs to (<c>Dokument.MiejsceWprowadzenia</c>): the head office or a
    /// branch, as listed by <c>GET /api/organization/branches</c>. Null when Nexo has none or it cannot be read.
    /// </summary>
    public int? BranchId { get; set; }

    /// <summary>Symbol of that unit ("IT", or the head office's symbol); null when unknown.</summary>
    public string? BranchSymbol { get; set; }

    public string? ExternalNumber { get; set; }
    public string? ReferenceNumber { get; set; }
    public string? Title { get; set; }

    // Type and status
    public DocumentType Type { get; set; }
    public int? StatusId { get; set; }
    public string? Status { get; set; }
    public string? StatusSymbol { get; set; }
    public string? ConfigurationId { get; set; }
    public string? ConfigurationSymbol { get; set; }

    // Dates
    public DateTime? EntryDate { get; set; }
    public DateTime? IssueDate { get; set; }
    public DateTime? SaleDate { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime? Deadline { get; set; }
    public DateTime? DeliveryDate { get; set; }
    public DateTime? ReceiptDate { get; set; }

    // Customer/Supplier
    public int? CustomerId { get; set; }
    public int? SelectedCustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerNIP { get; set; }
    public CustomerDto? Customer { get; set; }

    // Recipient (different from customer - for delivery purposes)
    public int? RecipientId { get; set; }
    public string? RecipientName { get; set; }

    // Warehouse
    public int? WarehouseId { get; set; }
    public string? WarehouseSymbol { get; set; }
    public string? WarehouseName { get; set; }

    // Amounts - Goods
    public decimal GoodsAmountNet { get; set; }
    public decimal GoodsAmountGross { get; set; }

    // Amounts - Services
    public decimal ServicesAmountNet { get; set; }
    public decimal ServicesAmountGross { get; set; }

    // Amounts - Total
    public decimal TotalNet { get; set; }
    public decimal TotalVat { get; set; }
    public decimal TotalGross { get; set; }
    public decimal AmountToPay { get; set; }

    // Costs (for profit/margin calculation)
    public decimal GoodsCost { get; set; }
    public decimal GoodsCostBook { get; set; }
    public decimal GoodsCostWarehouse { get; set; }
    public decimal ServicesCost { get; set; }
    public decimal AdditionalCost { get; set; }

    // Currency
    public string Currency { get; set; } = "PLN";
    public decimal? ExchangeRate { get; set; }
    public DateTime? ExchangeRateDate { get; set; }

    // Payment
    public string? PaymentMethod { get; set; }
    public int? PaymentMethodId { get; set; }
    public DateTime? PaymentDate { get; set; }
    public int? PaymentDays { get; set; }
    public decimal? PaidAmount { get; set; }
    public decimal? RemainingAmount { get; set; }

    // Payment breakdown
    public PaymentBreakdownDto? PaymentBreakdown { get; set; }

    // Split payment (Mechanizm Podzielonej Platnosci)
    public bool? SplitPayment { get; set; }

    // KSeF (Krajowy System e-Faktur) - E-invoicing
    public KsefStatusDto? KsefStatus { get; set; }

    // Personnel
    public string? IssuedBy { get; set; }
    public string? ReceivedBy { get; set; }
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }

    // Delivery address
    public AddressDto? DeliveryAddress { get; set; }

    // Intrastat (EU trade statistics)
    public bool? SubjectToIntrastat { get; set; }
    public DateTime? IntrastatDate { get; set; }

    // JPK (Jednolity Plik Kontrolny) - Polish tax reporting
    public string? JpkProductGroup { get; set; }
    public string? JpkProcedure { get; set; }

    // Notes
    public string? Notes { get; set; }
    public string? InternalNotes { get; set; }

    // Form of the invoice, Dokument.FormaFaktury: "Papierowa", "KSEF", "KSEFOffline", "KSEFAwaryjna"; null when
    // unavailable. The KSeF status name (KSeFExtensions.StatusKSeF) is in ksefStatus.status.
    public string? InvoiceForm { get; set; }

    // Items
    public List<DocumentItemDto> Items { get; set; } = new();

    // Related documents
    public List<RelatedDocumentDto>? RelatedDocuments { get; set; }

    /// <summary>
    /// Document corrected by this one (SDK: Dokument.DokumentKorygowany). Set only for invoice corrections (Symbol KFS,
    /// KFZ); null for every other symbol. A correction whose corrected document is unknown has the object with null fields.
    /// </summary>
    public DocumentCorrectionRefDto? Correction { get; set; }

    /// <summary>
    /// Receipts (PA) only, in <c>GET /api/documents/{id}</c>: whether the receipt still needs a sales invoice "do paragonu"
    /// under Subiekt 63's rule (<see cref="Helpers.ReceiptInvoicingRules"/>): <c>notRequired</c>, <c>required</c>,
    /// <c>invoiced</c>. Null for every other document, on the other reads, and for a receipt whose state could not be read
    /// (the response <c>message</c> says so).
    /// </summary>
    public string? ReceiptInvoicing { get; set; }

    /// <summary>
    /// The sales invoice issued "do paragonu" (<c>DokumentDS_DokumentPochodny_Id</c>) when <see cref="ReceiptInvoicing"/>
    /// is <c>invoiced</c>; null otherwise, and when that invoice is in a branch the API key was not granted.
    /// </summary>
    public InvoiceForReceiptDto? InvoiceForReceipt { get; set; }

    // Timestamps
    /// <summary>Naglowek.Utworzono (local time).</summary>
    public DateTime? CreatedAt { get; set; }
    /// <summary>Naglowek.Zmieniono (local time): last change of the document itself.</summary>
    public DateTime? ModifiedAt { get; set; }
    /// <summary>Rozrachunek.Naglowek.Zmieniono (with offset): last change of the settlement, e.g. a payment.</summary>
    public DateTimeOffset? SettlementModifiedAt { get; set; }

    // Flags
    public bool? IsPrinted { get; set; }
    public bool? IsSent { get; set; }
    public bool? IsConfirmed { get; set; }
    /// <summary>True when the document status is an invalidation status (StatusDokumentu.Uniewazniony).</summary>
    public bool? IsCanceled { get; set; }

    // Payment state (verified against SDK 61.x: Dokument.PlatnosciDokumentow + Dokument.Rozrachunek)
    /// <summary>True when the linked settlement is fully settled (or, without a settlement, when AmountToPay is 0).</summary>
    public bool? IsPaid { get; set; }
    /// <summary>True when something remains to pay and the due date has passed.</summary>
    public bool? IsOverdue { get; set; }
    /// <summary>Settlement (rozrachunek) created by the document - the authoritative paid/unpaid state. Null when the document creates no settlement.</summary>
    public DocumentSettlementDto? Settlement { get; set; }
    /// <summary>Payments declared on the document (SDK: PlatnosciDokumentow): form, kind, amount, due date.</summary>
    public List<DocumentPaymentDto> Payments { get; set; } = new();
}

/// <summary>
/// Payment breakdown by method
/// </summary>
public class PaymentBreakdownDto
{
    public decimal Cash { get; set; }
    public decimal Card { get; set; }
    public decimal BankTransfer { get; set; }
    public decimal Prepayment { get; set; }
    public decimal QuickPayment { get; set; }
    public decimal OwnVoucher { get; set; }
    public decimal ExternalVoucher { get; set; }
    public decimal Other { get; set; }
}

/// <summary>
/// KSeF (National e-Invoice System) status
/// </summary>
public class KsefStatusDto
{
    /// <summary>
    /// The KSeF status of the document (<c>KSeFExtensions.StatusKSeF</c>), e.g. <c>DoWyslania</c>,
    /// <c>NiePodlegaWysylce</c>, <c>PrzyjetoWKsef</c>.
    /// </summary>
    public string? Status { get; set; }

    /// <summary>The number KSeF gave the invoice (<see cref="Helpers.DocumentKsefNumber"/>), sales and purchase; null without one.</summary>
    public string? KsefNumber { get; set; }
    public DateTime? SendDate { get; set; }
    public DateTime? AcceptanceDate { get; set; }
    public string? ErrorMessage { get; set; }
    public bool? IsRequired { get; set; }

    /// <summary>
    /// Seller NIP from e-invoice (SDK 60.0.0: DokumentElektroniczny.NIPSprzedawcy)
    /// </summary>
    public string? SellerNIP { get; set; }
}

/// <summary>
/// Reference from a correction to the document it corrects (same fields as <see cref="CorrectionDto"/>).
/// </summary>
public class DocumentCorrectionRefDto
{
    /// <summary>Id of the corrected document (SDK: DokumentKorygowany.Id); for a correction of a correction, the previous correction.</summary>
    public int? OriginalDocumentId { get; set; }
    /// <summary>Full number of the corrected document (SDK: DokumentKorygowany.NumerWewnetrzny.PelnaSygnatura).</summary>
    public string? OriginalDocumentNumber { get; set; }
}

/// <summary>
/// Related document reference
/// </summary>
public class RelatedDocumentDto
{
    public int Id { get; set; }
    public string? Number { get; set; }
    public string? Symbol { get; set; }
    public string? RelationType { get; set; }
    public DateTime? Date { get; set; }
}

/// <summary>
/// Document line item DTO with full fields
/// </summary>
public class DocumentItemDto
{
    public int Id { get; set; }
    public int LineNumber { get; set; }

    // Product reference
    public int? ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? ProductName { get; set; }

    // Item details
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    // Quantity and unit
    public decimal Quantity { get; set; }
    /// <summary>Unit the line is expressed in (SDK: PozycjaDokumentu.JednostkaMiaryAs.JednostkaMiary.Symbol).</summary>
    public string Unit { get; set; } = "szt.";
    public string? UnitSymbol { get; set; }
    public string? UnitName { get; set; }
    public int? UnitId { get; set; }
    /// <summary>Quantity converted to the product's base (stock) unit (SDK: PozycjaDokumentu.IloscWJednostceBazowej).</summary>
    public decimal? QuantityInBaseUnit { get; set; }
    /// <summary>Symbol of the product's base (stock) unit.</summary>
    public string? BaseUnit { get; set; }

    // Prices
    public decimal PriceNet { get; set; }
    public decimal PriceGross { get; set; }
    public decimal? OriginalPriceNet { get; set; }

    // Discount
    public decimal? Discount { get; set; }
    public decimal? DiscountPercent { get; set; }
    public decimal? DiscountValue { get; set; }

    // VAT
    public string VatRate { get; set; } = "23%";
    public int? VatRateId { get; set; }
    public decimal? VatPercent { get; set; }

    // Values
    public decimal ValueNet { get; set; }
    public decimal ValueVat { get; set; }
    public decimal ValueGross { get; set; }

    // Cost
    public decimal? Cost { get; set; }
    public decimal? CostValue { get; set; }
    public decimal? Margin { get; set; }
    public decimal? MarginPercent { get; set; }
}

public enum DocumentType
{
    // Dokumenty sprzedazy
    SalesInvoice = 1,           // Faktura sprzedazy
    SalesInvoiceCorrection = 2, // Korekta faktury sprzedazy
    ProformaInvoice = 3,        // Faktura proforma
    Receipt = 4,                // Paragon

    // Dokumenty zakupu
    PurchaseInvoice = 10,           // Faktura zakupu
    PurchaseInvoiceCorrection = 11, // Korekta faktury zakupu

    // Zamowienia
    CustomerOrder = 20,     // Zamowienie od klienta (ZK)
    SupplierOrder = 21,     // Zamowienie do dostawcy (ZD)

    // Dokumenty magazynowe
    WarehouseRelease = 30,  // Wydanie zewnetrzne (WZ)
    WarehouseReceipt = 31,  // Przyjecie zewnetrzne (PZ)
    InternalRelease = 32,   // Rozchod wewnetrzny (RW)
    InternalReceipt = 33,   // Przychod wewnetrzny (PW)
    Transfer = 34           // Przesuniecie miedzymagazynowe (MM)
}

/// <summary>
/// Settlement (rozrachunek) linked to a document. SDK: Dokument.Rozrachunek (InsERT.Moria.ModelDanych.Rozrachunek).
/// </summary>
public class DocumentSettlementDto
{
    public int Id { get; set; }
    /// <summary>"Receivable" (należność) or "Payable" (zobowiązanie). SDK: Rozrachunek.Typ (1/2).</summary>
    public string? Type { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Amount still to be paid (SDK: KwotaPozostala).</summary>
    public decimal RemainingAmount { get; set; }
    /// <summary>Amount with no settlement at all, including preliminary ones (SDK: KwotaNierozliczona).</summary>
    public decimal UnsettledAmount { get; set; }
    public decimal SettledAmount { get; set; }
    public string? Currency { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime? LastSettlementDate { get; set; }
    public bool IsSettled { get; set; }
    public bool IsOverdue { get; set; }
    public int DaysOverdue { get; set; }
}

/// <summary>
/// Item of <c>GET /api/documents/settlements</c>: a document and the state of its settlement (Dokument.Rozrachunek,
/// at most one per document). Settlement fields are null when <see cref="HasSettlement"/> is false.
/// </summary>
public class DocumentSettlementStateDto
{
    public int DocumentId { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string? Number { get; set; }
    public string? ExternalNumber { get; set; }
    public DateTime? IssueDate { get; set; }
    public int? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerNIP { get; set; }

    /// <summary>Gross value of the document (Wartosc.BruttoPoRabacie) and the amount due at issue time (KwotaDoZaplaty).</summary>
    public decimal TotalGross { get; set; }
    public decimal AmountToPay { get; set; }
    public string? DocumentCurrency { get; set; }
    public bool? IsCanceled { get; set; }

    public bool HasSettlement { get; set; }
    public int? SettlementId { get; set; }
    /// <summary>"Receivable" (należność) or "Payable" (zobowiązanie). SDK: Rozrachunek.Typ.</summary>
    public string? Type { get; set; }
    /// <summary>Settlement amount (Kwota), in <see cref="Currency"/>.</summary>
    public decimal? Amount { get; set; }
    /// <summary>Amount still to be paid, counting preliminary settlement sessions (KwotaPozostala).</summary>
    public decimal? RemainingAmount { get; set; }
    /// <summary>Amount not settled, without preliminary sessions (KwotaNierozliczona).</summary>
    public decimal? UnsettledAmount { get; set; }
    /// <summary>Amount - RemainingAmount.</summary>
    public decimal? PaidAmount { get; set; }
    public string? Currency { get; set; }
    /// <summary>Due date of the settlement (Rozrachunek.TerminPlatnosci).</summary>
    public DateTime? DueDate { get; set; }
    /// <summary>Earliest due date among the open instalments (Rozrachunek.Pozycje), null when nothing remains.</summary>
    public DateTime? NextDueDate { get; set; }
    /// <summary>Remaining amount of the instalments that are past their due date.</summary>
    public decimal? OverdueAmount { get; set; }
    /// <summary>Days since the earliest open instalment became due (0 when nothing is overdue).</summary>
    public int? DaysOverdue { get; set; }
    /// <summary>Number of instalments of the settlement (payment schedule positions).</summary>
    public int? InstallmentCount { get; set; }
    public DateTime? LastSettlementDate { get; set; }
    public bool? IsSettled { get; set; }
    public bool? IsOverdue { get; set; }
    /// <summary>Rozrachunek.Naglowek.Zmieniono: last change of the settlement, e.g. a payment.</summary>
    public DateTimeOffset? SettlementModifiedAt { get; set; }
}

/// <summary>
/// Payment declared on a document. SDK: PlatnoscDokumentu (Dokument.PlatnosciDokumentow).
/// </summary>
public class DocumentPaymentDto
{
    public int Id { get; set; }
    /// <summary>"Prepayment" | "Immediate" | "Deferred". SDK: RodzajPlatnosci (1/2/3).</summary>
    public string? Kind { get; set; }
    public string? PaymentMethod { get; set; }
    public int? PaymentMethodId { get; set; }
    /// <summary>Amount in the document currency (SDK: KwotaDokumentu).</summary>
    public decimal Amount { get; set; }
    /// <summary>Amount in the payment currency (SDK: KwotaPlatnosci).</summary>
    public decimal? AmountInPaymentCurrency { get; set; }
    public decimal? Percent { get; set; }
    /// <summary>Due date (SDK: Termin) and the term in days (SDK: TerminDni).</summary>
    public DateTime? DueDate { get; set; }
    public int? DueDays { get; set; }
    /// <summary>Payment date when different from the document date (SDK: Data).</summary>
    public DateTime? Date { get; set; }
    /// <summary>"Cash" | "Transfer". SDK: RodzajZaplaty (0/1).</summary>
    public string? SettlementKind { get; set; }
}

/// <summary>
/// What the document write endpoints of this bridge apply (<c>GET /api/documents/capabilities</c>).
/// </summary>
public class DocumentCapabilitiesDto
{
    /// <summary>
    /// Endpoints, relative to <c>/api/documents</c>, that apply <c>documentNumber</c> (a number stated outright).
    /// </summary>
    public IReadOnlyList<string> ExplicitDocumentNumber { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Document symbols and the party roles <c>PUT /api/documents/{id}/party</c> moves to another contractor card, e.g.
    /// <c>FS: [buyer, recipient, payer]</c>; the first role is the document's main contractor (<c>Dokument.Podmiot</c>).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> DocumentPartyRoles { get; set; } =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The body fields <c>PUT /api/documents/{id}/party</c> applies.</summary>
    public IReadOnlyList<string> DocumentPartyFields { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Document symbols and the party roles <c>PUT /api/documents/{id}/party</c> also moves from the own company's card (a
    /// placeholder: Nexo's <c>PodmiotMojaFirma</c>, or a card with its NIP) to a card of another taxpayer, e.g.
    /// <c>PZ: [supplier]</c>. A bridge without the entry moves a role only between cards with the same NIP.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> DocumentPartyFromOwnCompany { get; set; } =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>
    /// The document symbols <c>POST /api/documents/{id}/cancel</c> (<c>cancel</c>) and <c>DELETE /api/documents/{id}</c>
    /// (<c>delete</c>) take, e.g. <c>cancel: [FZ, PZ, WZ]</c>. Absent while the bridge has them off
    /// (<c>DocumentRemoval:Enabled</c> not true): then both answer 404, as on a bridge without them.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? DocumentRemoval { get; set; }

    /// <summary>The body fields both endpoints apply (<c>statusId</c> only on cancel); absent while they are off.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DocumentRemovalFields { get; set; }

    /// <summary>
    /// Endpoints, relative to <c>/api/documents</c>, that apply <c>invoiceForm</c> (paper / KSeF form of an invoice).
    /// </summary>
    public IReadOnlyList<string> InvoiceForm { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints, relative to <c>/api/documents</c>, that apply <c>calculatePricesFromGross</c> through
    /// <c>OperacjePrzeliczaniaPozycji.Brutto_ID</c> and refuse to save when Nexo does not keep it.
    /// </summary>
    public IReadOnlyList<string> GrossCalculation { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints, relative to <c>/api/documents</c>, whose sales invoices issue their goods (WZ) on save, including the
    /// historical ones, and <c>{id}/issue-stock</c>, which issues or checks a saved invoice.
    /// </summary>
    public IReadOnlyList<string> StockIssue { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints, relative to <c>/api/documents</c>, that create the document in the API key's branch
    /// (<c>DefaultBranch</c>) and refuse it, with nothing saved, when Nexo would put it in another branch.
    /// </summary>
    public IReadOnlyList<string> TenantBranch { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints, relative to <c>/api/documents</c>, that apply <c>documentNumberExtension</c> (the manual extension of a
    /// stated number, "IT" in FS 2025/03/1/IT).
    /// </summary>
    public IReadOnlyList<string> DocumentNumberExtension { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints that apply <c>branchSymbol</c> (the branch to create the document in, one the API key may name), as
    /// paths: unlike the lists above they span <c>/api/documents</c> and <c>/api/warehouse-documents</c>.
    /// </summary>
    public IReadOnlyList<string> RequestBranch { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints, as paths, that settle documents with the payment they create (<c>settlements</c>,
    /// <c>externalReference</c>, <c>dryRun</c>): a BP pays receivables, a BW payables, of FS, KFS, FZ and KFZ.
    /// </summary>
    public IReadOnlyList<string> BankSettlement { get; set; } = Array.Empty<string>();

    /// <summary>Optional request fields of <see cref="BankSettlement"/>: <c>allowUnsettledRemainder</c>, <c>vatAmount</c>.</summary>
    public IReadOnlyList<string> BankSettlementOptions { get; set; } = Array.Empty<string>();

    /// <summary>
    /// The endpoint, as a path template, that settles an existing bank operation (for example one imported from a
    /// statement) with documents: <c>/api/payments/bank/{id}/settlements</c>.
    /// </summary>
    public IReadOnlyList<string> BankOperationSettlement { get; set; } = Array.Empty<string>();

    /// <summary>
    /// The endpoints, as paths, that write transfers between a main bank account and its VAT account and read the VAT
    /// account: <c>/api/payments/bank/vat-transfers</c>, <c>/api/payments/bank/vat-account</c>.
    /// </summary>
    public IReadOnlyList<string> BankVatTransfers { get; set; } = Array.Empty<string>();

    /// <summary>
    /// The endpoint that settles two documents against each other, <c>/api/payments/settlements</c>, and the pairs it
    /// takes in <see cref="DocumentSettlementKinds"/>.
    /// </summary>
    public IReadOnlyList<string> DocumentSettlement { get; set; } = Array.Empty<string>();

    /// <summary><c>compensation</c> (FS/KFS with FZ/KFZ, a Nexo <c>Kompensata</c>) and <c>correction</c> (FS with KFS, FZ with KFZ).</summary>
    public IReadOnlyList<string> DocumentSettlementKinds { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Optional fields of <see cref="DocumentSettlement"/>: <c>receivables</c> and <c>payables</c>, one compensation of
    /// several documents of one contractor. A bridge without them takes one pair only.
    /// </summary>
    public IReadOnlyList<string> DocumentSettlementOptions { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Document symbols whose payment <c>PUT /api/documents/{id}/payment-terms</c> replaces with one deferred payment.
    /// </summary>
    public IReadOnlyList<string> DocumentPaymentTerms { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Document symbols the same endpoint gives one immediate payment (<c>paymentDate</c>). A bridge without the entry
    /// refuses the field.
    /// </summary>
    public IReadOnlyList<string> DocumentImmediatePayment { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints (relative to <c>/api/documents</c>) that add the payment the request asks for (form, kind, due date or
    /// term) instead of Nexo's default, and refuse one Nexo does not allow: <c>sales-invoice</c>, <c>receipt</c>.
    /// </summary>
    public IReadOnlyList<string> RequestedPayment { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Customer operations that write <c>allowTradeCredit</c> (merchant credit, <c>Podmiot.ZezwalajNaKredytKupiecki</c>):
    /// <c>create</c> (<c>POST /api/customers</c>) and <c>update</c> (<c>PUT /api/customers/{id}</c>).
    /// </summary>
    public IReadOnlyList<string> CustomerTradeCredit { get; set; } = Array.Empty<string>();

    /// <summary>Fields <c>PUT /api/customers/{id}</c> writes (JSON names).</summary>
    public IReadOnlyList<string> CustomerUpdateFields { get; set; } = Array.Empty<string>();

    /// <summary>
    /// True: <c>PUT /api/customers/{id}</c> honours <c>validateOnly</c> (checks everything, asks Nexo, saves nothing) and
    /// refuses JSON properties it does not have. A bridge without it drops both and saves.
    /// </summary>
    public bool CustomerUpdateValidateOnly { get; set; }

    /// <summary>
    /// Operations that compare NIPs normalised (letters and digits only, case and "PL" before ten digits ignored) and never
    /// take one of several cards silently: <c>by-nip</c>, <c>create</c>, <c>update</c>, <c>customer-order</c>,
    /// <c>bank-payment</c>.
    /// </summary>
    public IReadOnlyList<string> CustomerNipNormalized { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Endpoints (relative to <c>/api/documents</c>) that create a purchase invoice (FZ) realizing saved external receipts
    /// (PZ): <c>purchase-invoice/from-receipts</c>.
    /// </summary>
    public IReadOnlyList<string> PurchaseInvoiceFromReceipts { get; set; } = Array.Empty<string>();

    /// <summary>The optional fields <c>purchase-invoice/from-receipts</c> applies.</summary>
    public IReadOnlyList<string> PurchaseInvoiceFromReceiptsOptions { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Document symbols whose issue, receipt, purchase and due dates <c>PUT /api/documents/{id}/dates</c> corrects, with
    /// Nexo renumbering the document into the period of the corrected date: <c>FZ</c>.
    /// </summary>
    public IReadOnlyList<string> DocumentDates { get; set; } = Array.Empty<string>();

    /// <summary>The body fields <c>PUT /api/documents/{id}/dates</c> applies.</summary>
    public IReadOnlyList<string> DocumentDatesFields { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Typed purchase correction endpoints (line plan, read-back, <c>validateOnly</c>), as paths:
    /// <c>/api/documents/purchase-invoice-correction</c> (KFZ) and <c>/api/warehouse-documents/pz-correction</c> (KPZ).
    /// </summary>
    public IReadOnlyList<string> PurchaseCorrection { get; set; } = Array.Empty<string>();

    /// <summary>The body fields the purchase correction endpoints apply.</summary>
    public IReadOnlyList<string> PurchaseCorrectionFields { get; set; } = Array.Empty<string>();

    /// <summary>
    /// The body fields <c>PATCH /api/documents/{id}</c> writes, all or nothing; any other field is refused (400). A bridge
    /// without the entry logs a field it cannot write and saves the rest ("with some warnings").
    /// </summary>
    public IReadOnlyList<string> DocumentUpdateFields { get; set; } = Array.Empty<string>();

    /// <summary>
    /// The body fields <c>PATCH /api/warehouse-documents/{id}</c> writes, all or nothing. A bridge without the entry refuses
    /// every warehouse document update.
    /// </summary>
    public IReadOnlyList<string> WarehouseDocumentUpdateFields { get; set; } = Array.Empty<string>();

    /// <summary>
    /// The document symbols whose saved lines <c>PUT /api/warehouse-documents/{id}/receipt-lines</c> changes in one save
    /// (PZ). A bridge without the entry has no such endpoint.
    /// </summary>
    public IReadOnlyList<string> ReceiptLineEdit { get; set; } = Array.Empty<string>();

    /// <summary>The <c>op</c> values of <c>receipt-lines</c>: change, add, remove.</summary>
    public IReadOnlyList<string> ReceiptLineEditOperations { get; set; } = Array.Empty<string>();

    /// <summary>The body fields of <c>receipt-lines</c>; any other field is refused by name.</summary>
    public IReadOnlyList<string> ReceiptLineEditFields { get; set; } = Array.Empty<string>();

    /// <summary>
    /// The <c>by-number</c> endpoints, as paths, that compare the full number exactly (letter case aside) and answer 409
    /// when several documents carry it. A bridge without the entry may return a document whose number only contains the
    /// one asked for.
    /// </summary>
    public IReadOnlyList<string> NumberLookup { get; set; } = Array.Empty<string>();

    /// <summary>
    /// True: <c>GET /api/documents/receipts-to-invoice</c> lists the receipts with the buyer's NIP that need a sales
    /// invoice "do paragonu" (Subiekt 63's rule, from 1 January 2027), and <c>GET /api/documents/{id}</c> of a receipt
    /// carries <c>receiptInvoicing</c> and <c>invoiceForReceipt</c>. A bridge without it has no list: the path reaches
    /// <c>GET /api/documents/{id}</c>, which refuses it.
    /// </summary>
    public bool ReceiptInvoicing { get; set; }
}

/// <summary>Outcome of POST /api/documents/{id}/recalculate-from-gross.</summary>
public class GrossRecalculationDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
    public string? Symbol { get; set; }
    public bool NotFound { get; set; }
    public bool Applied { get; set; }
    public bool Saved { get; set; }
    public bool? CanSave { get; set; }
    public GrossRecalculationTotalsDto? Before { get; set; }
    public GrossRecalculationTotalsDto? After { get; set; }
    public List<GrossRecalculationLineDto> Lines { get; set; } = new();
    public List<string> Refusals { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

public class GrossRecalculationTotalsDto
{
    public decimal TotalNet { get; set; }
    public decimal TotalGross { get; set; }
    public decimal AmountToPay { get; set; }
    public bool FromGross { get; set; }
    public List<decimal> Payments { get; set; } = new();
}

public class GrossRecalculationLineDto
{
    public int Lp { get; set; }
    public string? Symbol { get; set; }
    public decimal Quantity { get; set; }
    public string? VatRateBefore { get; set; }
    public string? VatRateAfter { get; set; }
    public decimal UnitGrossBefore { get; set; }
    public decimal UnitGrossAfter { get; set; }
    public decimal NetBefore { get; set; }
    public decimal NetAfter { get; set; }
    public decimal GrossBefore { get; set; }
    public decimal GrossAfter { get; set; }
}

/// <summary>Outcome of POST /api/documents/{id}/issue-stock.</summary>
public class StockIssueDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
    public string? Symbol { get; set; }
    public DateTime? IssueDate { get; set; }
    public bool NotFound { get; set; }
    /// <summary>True when the invoice already issued its goods (a linked WZ or a warehouse cost).</summary>
    public bool AlreadyIssued { get; set; }

    /// <summary>True when no line is a stock-tracked product (services only): there is nothing to issue.</summary>
    public bool NothingToIssue { get; set; }

    public bool? CanSave { get; set; }
    public bool Saved { get; set; }
    public bool Issued { get; set; }
    public List<string> StockLines { get; set; } = new();
    public string? StatusBefore { get; set; }
    public string? StatusAfter { get; set; }
    public decimal WarehouseCostBefore { get; set; }
    public decimal WarehouseCostAfter { get; set; }
    public List<string> IssuingDocumentsBefore { get; set; } = new();
    public List<string> IssuingDocumentsAfter { get; set; } = new();
    /// <summary>Day the WZ is dated: the request's <c>warehouseDate</c>, else the invoice date.</summary>
    public DateTime? WarehouseDate { get; set; }
    /// <summary>Cards short of free stock on that day; any shortage refuses the issue before a save.</summary>
    public List<string> Shortages { get; set; } = new();
    public List<string?> Statuses { get; set; } = new();
    public List<string> Refusals { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>Outcome of POST /api/documents/{id}/reservations.</summary>
public class ReservationChangeDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
    public string? Action { get; set; }
    public bool NotFound { get; set; }
    public bool? CanSave { get; set; }
    public bool Saved { get; set; }

    /// <summary>
    /// <c>lines</c>: line by line (<c>ZwolnijRezerwacje</c>, <c>ZwiekszRezerwacjeDoMaksimum</c>); <c>status</c>: the
    /// customer order's status, so Nexo changes its reservation type and every line with it.
    /// </summary>
    public string? Method { get; set; }

    /// <summary>The document's status before, "id name".</summary>
    public string? StatusBefore { get; set; }

    /// <summary>
    /// "id name": after a save, the status read back from the database; on a dry run of method <c>status</c>, the status
    /// Nexo's copy took.
    /// </summary>
    public string? StatusAfter { get; set; }

    /// <summary>Statuses the request may name in <c>statusId</c> when the bridge cannot pick one.</summary>
    public List<string> StatusCandidates { get; set; } = new();

    /// <summary>The lines changed (method <c>lines</c>) or the whole order (method <c>status</c>).</summary>
    public List<string> Lines { get; set; } = new();

    /// <summary>What every line holds before, read from the database.</summary>
    public List<ReservationLineDto> LinesBefore { get; set; } = new();

    /// <summary>
    /// What every line of Nexo's copy holds after the change, before a save (dry run too). The save can dispose lines
    /// again (<see cref="LinesAfter"/> is what the database keeps).
    /// </summary>
    public List<ReservationLineDto> LinesOnCopy { get; set; } = new();

    /// <summary>After a save: what every line holds, read back from the database.</summary>
    public List<ReservationLineDto> LinesAfter { get; set; } = new();

    /// <summary>Reserved quantity counters of the document's products before and, after a save, read back.</summary>
    public List<ReservationCountersDto> CountersBefore { get; set; } = new();
    public List<ReservationCountersDto> CountersAfter { get; set; } = new();

    /// <summary>
    /// After a release was saved: released lines that still hold a reservation, and products whose counters dropped by less
    /// than those lines held (the release did not hold).
    /// </summary>
    public List<string> NotReleased { get; set; } = new();

    /// <summary><c>Zapisz()</c> threw: the outcome is unknown, read the document before trying again.</summary>
    public bool SaveFailed { get; set; }

    public List<string> Refusals { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>Open reserved quantities of one document line, in the stock unit.</summary>
public class ReservationLineDto
{
    public int LineId { get; set; }
    public int LineNumber { get; set; }
    public int? ProductId { get; set; }
    public string? ProductSymbol { get; set; }

    /// <summary><c>Rezerwacja</c> with <c>Ilosciowa = 0</c>: a reservation of deliveries.</summary>
    public decimal Delivery { get; set; }

    /// <summary><c>Rezerwacja</c> with <c>Ilosciowa = 1</c>: a reservation of stock.</summary>
    public decimal Stock { get; set; }

    /// <summary><c>RezerwacjaDopelniajaca</c>: the quantity part of a partial reservation.</summary>
    public decimal Supplementary { get; set; }
}

/// <summary>Reserved quantity counters of one product, summed over its warehouses (<c>StanyMagazynowe</c>).</summary>
public class ReservationCountersDto
{
    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }

    /// <summary><c>IloscZarezerwowanaIlosciowo</c>.</summary>
    public decimal ReservedByQuantity { get; set; }

    /// <summary><c>IloscZarezerwowanaDostawowo</c>.</summary>
    public decimal ReservedByDelivery { get; set; }
}

/// <summary>Outcome of POST /api/warehouse-documents/{id}/receipt-date.</summary>
/// <summary>POST /api/warehouse-documents/{id}/line-product: one PZ line moved to another product card.</summary>
public class ReceiptLineProductDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
    public bool NotFound { get; set; }
    public int LineId { get; set; }
    public string? ProductBefore { get; set; }
    public string? ProductAfter { get; set; }
    public decimal Quantity { get; set; }
    public decimal PriceNet { get; set; }
    public decimal TotalNetBefore { get; set; }
    public decimal TotalNetAfter { get; set; }
    public decimal TotalGrossBefore { get; set; }
    public decimal TotalGrossAfter { get; set; }
    /// <summary>Every line before and after the change: id, product, quantity x net price = net / gross value.</summary>
    public List<string> LinesBefore { get; set; } = new();
    public List<string> LinesAfter { get; set; } = new();
    public bool? CanSave { get; set; }
    public bool Saved { get; set; }
    /// <summary>After a save: the new line's id.</summary>
    public int? NewLineId { get; set; }
    /// <summary>After a save: distinct days the PZ's goods entered stock (<c>Przychody.Data</c>).</summary>
    public List<DateTime> StockDates { get; set; } = new();
    public List<string> Refusals { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

public class ReceiptDateDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
    public string? Symbol { get; set; }
    public bool NotFound { get; set; }
    /// <summary>The requested day.</summary>
    public DateTime Date { get; set; }
    public DateTime? IssueDateBefore { get; set; }
    public DateTime? IssueDateAfter { get; set; }
    /// <summary>Entry date (<c>DataWprowadzenia</c>), left as it is.</summary>
    public DateTime? EntryDate { get; set; }
    /// <summary>Distinct days the PZ's goods entered stock (<c>Przychody.Data</c>); the header may only take that day.</summary>
    public List<DateTime> StockDates { get; set; } = new();
    public bool? CanSave { get; set; }
    public bool Saved { get; set; }
    public List<string> Refusals { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>Answer of <c>POST /api/warehouse-documents/{id}/line-price</c>: one PW line before and after the change.</summary>
public class ReceiptLinePriceDto
{
    public int Id { get; set; }
    public string? FullNumber { get; set; }
    public string? Symbol { get; set; }
    public bool NotFound { get; set; }
    public int LineId { get; set; }
    public string? ProductSymbol { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>"price" (<c>priceNet</c>) or "value" (<c>valueNet</c>): the member the request set.</summary>
    public string? Changed { get; set; }
    /// <summary>The requested net price or net value.</summary>
    public decimal? Requested { get; set; }
    public decimal PriceNetBefore { get; set; }
    public decimal ValueNetBefore { get; set; }
    /// <summary>The line's net price after the change, as Nexo computed it (not saved unless <c>saved</c>).</summary>
    public decimal? PriceNetAfter { get; set; }
    /// <summary>The line's net value after the change, as Nexo computed it.</summary>
    public decimal? ValueNetAfter { get; set; }
    /// <summary>Nexo's figure differs from the requested one: it rounded it to the document's precision.</summary>
    public bool RoundedByNexo { get; set; }
    /// <summary>Decimals of the document's currency (<c>Waluta.Precyzja</c>): line values are rounded to it.</summary>
    public int? CurrencyDecimals { get; set; }
    /// <summary>
    /// Price decimals of the currency (<c>Waluta.PrecyzjaCeny</c>). A line price is rounded to it when the document's
    /// configuration says so (<c>PrecyzjaCenyNaDokumencie</c>), else to <see cref="CurrencyDecimals"/>.
    /// </summary>
    public int? CurrencyPriceDecimals { get; set; }
    public decimal TotalNetBefore { get; set; }
    public decimal TotalNetAfter { get; set; }
    public decimal TotalGrossBefore { get; set; }
    public decimal TotalGrossAfter { get; set; }
    /// <summary>Every line before and after the change: id, product, quantity x net price = net / gross value.</summary>
    public List<string> LinesBefore { get; set; } = new();
    public List<string> LinesAfter { get; set; } = new();
    /// <summary>Issues that took from this line's receipt (its lot); their warehouse cost stays until a cost correction.</summary>
    public List<ReceiptLineIssueDto> Issues { get; set; } = new();
    /// <summary>When something was issued from the line: the cost correction it needs. This endpoint never runs it.</summary>
    public CostCorrectionHintDto? CostCorrection { get; set; }
    public bool? CanSave { get; set; }
    /// <summary>Nexo's own info and warnings for the change, read from the entities when it can be saved.</summary>
    public List<string> NexoMessages { get; set; } = new();
    public bool Saved { get; set; }
    public List<string> Refusals { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>One issue (<c>Rozchody</c> row) that took from a receipt line's lot.</summary>
public class ReceiptLineIssueDto
{
    public int IssueId { get; set; }
    public DateTime Date { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>
    /// The issue's warehouse cost now (<c>Rozchod.KosztMagazynowy</c>); null, withheld with the document, when the issuing
    /// document is outside the API key's branches.
    /// </summary>
    public decimal? WarehouseCost { get; set; }
    public int? DocumentId { get; set; }
    /// <summary>Full number of the issuing document; null for a document outside the API key's branches.</summary>
    public string? DocumentNumber { get; set; }
    /// <summary>
    /// true: the issuing document is shown; false: it is in a branch the API key was not granted, so its id, number and the
    /// issue's cost are withheld; null: no issuing document.
    /// </summary>
    public bool? DocumentAccessible { get; set; }
}

/// <summary>The <c>POST /api/inventory/cost-correction</c> request the changed receipt needs, dry run first.</summary>
public class CostCorrectionHintDto
{
    public string? Warehouse { get; set; }
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }
    public string? Note { get; set; }
}
