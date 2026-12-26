using System.Text.Json.Serialization;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Payment document DTO (KP, KW, BP, BW)
/// </summary>
public class PaymentDto
{
    public int Id { get; set; }
    public string? Number { get; set; }
    public string? FullNumber { get; set; }
    public PaymentType Type { get; set; }
    public DateTime? PaymentDate { get; set; }

    public int? ContractorId { get; set; }
    public string? ContractorName { get; set; }
    public string? ContractorNIP { get; set; }

    public decimal Amount { get; set; }
    public string? Currency { get; set; }

    /// <summary>
    /// Cash register info (for KP, KW)
    /// </summary>
    public string? CashRegisterSymbol { get; set; }
    public string? CashRegisterName { get; set; }

    /// <summary>
    /// Bank account info (for BP, BW). A Nexo bank account has no symbol: <see cref="BankAccountSymbol"/> is its name
    /// (<c>RachunekBankowy.Nazwa</c>), the value <c>bankAccountSymbol</c> accepts.
    /// </summary>
    public int? BankAccountId { get; set; }
    public string? BankAccountSymbol { get; set; }
    public string? BankAccountName { get; set; }
    public string? BankAccountNumber { get; set; }

    public string? Title { get; set; }
    public string? Notes { get; set; }
    public DateTime? CreatedAt { get; set; }

    /// <summary>
    /// BP, BW: the client's reference (<c>externalReference</c>), Nexo's <c>OperacjaBankowa.TNR</c>.
    /// </summary>
    public string? ExternalReference { get; set; }

    /// <summary>
    /// BP, BW: the VAT part of the amount of a split payment (<c>OperacjaBankowa.KwotaVAT</c>). Absent when Nexo holds none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? VatAmount { get; set; }

    /// <summary>
    /// BP, BW: which side of a VAT transfer the operation is (<c>OperacjaBankowa.TypTransferuVAT</c>):
    /// <c>main_account_side</c>, <c>vat_account_side</c> or <c>own_transfer</c>. It does not say the direction; that is the
    /// type (BP or BW) of the operation. Absent for any other operation.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VatTransferType { get; set; }

    /// <summary>
    /// BP, BW with <see cref="VatTransferType"/>: the bank operation on the other account. Absent when it is no longer in
    /// Nexo.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CounterpartOperationId { get; set; }

    /// <summary>
    /// BP, BW: the part of the amount not settled yet (the operation's own <c>Rozrachunek.KwotaPozostala</c>; the whole
    /// amount when Nexo holds no settlement for it). After a dry run: what would stay unsettled.
    /// </summary>
    public decimal? UnsettledAmount { get; set; }

    /// <summary>BP, BW: where the operation came from (<c>ZrodloOperacji</c>): manual, mt940, csv, online, custom.</summary>
    public string? Source { get; set; }

    /// <summary>BP, BW: Nexo's reconciliation status (<c>Status</c>: <c>StatusOperacjiBankowej.Uzgodniona</c>).</summary>
    public bool? Reconciled { get; set; }

    /// <summary>BP, BW from a statement: the contractor's name as the bank sent it (<c>NazwaKontrahentaZaimportowanego</c>).</summary>
    public string? ImportedContractorName { get; set; }

    /// <summary>BP, BW from a statement: the contractor's account number (<c>NumerRachunkuKontrahenta</c>).</summary>
    public string? CounterpartyAccountNumber { get; set; }

    /// <summary>
    /// What the payment settled, read from Nexo (BP, BW). After a dry run: what it would settle, nothing saved.
    /// </summary>
    public List<SettledDocumentDto> SettledDocuments { get; set; } = new();

    /// <summary>
    /// BP, BW the request wrote or settled (also a dry run): Nexo's warnings and info on the operation and the settlements
    /// it made, read before the save; they do not stop it. SDK 63 adds the KSeF collective-identifier warnings here
    /// (<c>RozliczeniaSpozaIdentyfikatoraZbiorczegoOstrzezenie</c>, <c>BrakIdentyfikatoraZbiorczegoTytulOstrzezenie</c>,
    /// ...). Absent on a read.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? NexoMessages { get; set; }
}

/// <summary>
/// Result of <c>POST /api/payments/settlements</c>: documents settled against each other, a pair or one compensation of
/// several documents.
/// </summary>
public class DocumentPairSettlementDto
{
    /// <summary><c>compensation</c> (FS/KFS with FZ/KFZ: a Nexo <c>Kompensata</c>) or <c>correction</c> (FS with KFS, FZ with KFZ).</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The compensation document (<c>Kompensata.Id</c>); null for a correction or in a dry run.</summary>
    public int? CompensationId { get; set; }

    /// <summary>The compensation's number (<c>Kompensata.Sygnatura.PelnaSygnatura</c>); null for a correction or in a dry run.</summary>
    public string? CompensationNumber { get; set; }

    /// <summary>
    /// A pair: the amount settled on each of the two. A compensation of several documents: each side's total, equal on
    /// both; <see cref="Documents"/> gives each document's own amount.
    /// </summary>
    public decimal Amount { get; set; }

    /// <summary>The settlement date Nexo set; null in a dry run.</summary>
    public DateTime? Date { get; set; }

    /// <summary>The client's reference (<c>externalReference</c>).</summary>
    public string? ExternalReference { get; set; }

    /// <summary>
    /// Every document (a pair: in the request's order; a compensation of several: receivables, then payables, each in the
    /// request's order), with the amount settled on it and its open balance read from Nexo after the save (in a dry run:
    /// its balance less that amount).
    /// </summary>
    public List<SettledDocumentDto> Documents { get; set; } = new();

    /// <summary>
    /// Nexo's warnings and info on the compensation or the settlement, read before the save (also in a dry run); they do
    /// not stop it. SDK 63 adds the KSeF collective-identifier warnings here
    /// (<c>RozliczeniaBezNumeruKSeFOstrzezenie</c>, <c>RozliczeniaSpozaIdentyfikatoraZbiorczegoOstrzezenie</c>, ...).
    /// </summary>
    public List<string> NexoMessages { get; set; } = new();
}

/// <summary>
/// One settlement of a payment: the document (or other settlement) it paid and how much.
/// </summary>
public class SettledDocumentDto
{
    /// <summary>The document; null when the payment settled something that is not a document (another payment).</summary>
    public int? DocumentId { get; set; }

    /// <summary>The document's number, or the settlement's source (<c>Rozrachunek.DokumentZrodlowy</c>) without one.</summary>
    public string? DocumentNumber { get; set; }

    /// <summary>FS, KFS, FZ, KFZ, ... (<c>Dokument.Symbol</c>).</summary>
    public string? DocumentSymbol { get; set; }

    /// <summary>The amount paid on the document, in its settlement's currency.</summary>
    public decimal SettledAmount { get; set; }

    /// <summary>
    /// The document's open balance (<c>Rozrachunek.KwotaPozostala</c>) as read from Nexo with this response: after the
    /// save, or after a dry run the balance Nexo computed in memory before discarding it.
    /// </summary>
    public decimal? RemainingAmount { get; set; }

    /// <summary>The settlement date (<c>Rozliczenie.DataRozliczenia</c>); null in a dry run.</summary>
    public DateTime? SettlementDate { get; set; }
}

/// <summary>
/// Receivable/Payable (rozrachunek) DTO
/// </summary>
public class ReceivableDto
{
    public int Id { get; set; }
    public ReceivableType Type { get; set; }
    public ReceivableStatus Status { get; set; }

    /// <summary>
    /// Source document
    /// </summary>
    public int? DocumentId { get; set; }
    public string? DocumentNumber { get; set; }
    public string? DocumentType { get; set; }

    public int? ContractorId { get; set; }
    public string? ContractorName { get; set; }
    public string? ContractorNIP { get; set; }

    /// <summary>
    /// Original amount
    /// </summary>
    public decimal OriginalAmount { get; set; }

    /// <summary>
    /// Already settled
    /// </summary>
    public decimal SettledAmount { get; set; }

    /// <summary>
    /// Remaining to settle
    /// </summary>
    public decimal RemainingAmount { get; set; }

    public string? Currency { get; set; }

    public DateTime? IssueDate { get; set; }
    public DateTime? DueDate { get; set; }

    /// <summary>
    /// Days overdue (0 if not overdue)
    /// </summary>
    public int DaysOverdue { get; set; }
    public bool IsOverdue { get; set; }
    public bool IsSettled { get; set; }

    /// <summary>Amount not yet settled at all (SDK: Rozrachunek.KwotaNierozliczona) - differs from RemainingAmount when a settlement is only preliminary.</summary>
    public decimal UnsettledAmount { get; set; }
    public decimal? VatAmount { get; set; }

    /// <summary>Date of the source document (SDK: DataDokumentuZrodlowego).</summary>
    public DateTime? DocumentDate { get; set; }
    /// <summary>Date of the most recent settlement operation (SDK: DataOstatniegoRozliczenia).</summary>
    public DateTime? LastSettlementDate { get; set; }

    /// <summary>Settlement title (SDK: Tytul) and subtype name (SDK: Podtyp.Nazwa).</summary>
    public string? Title { get; set; }
    public string? Subtype { get; set; }
    public bool? IsCollectible { get; set; }
    public bool? SplitPayment { get; set; }

    /// <summary>KSeF number of the settled invoice (SDK 62.0.0: Rozrachunek.NumerKSeF).</summary>
    public string? KsefNumber { get; set; }

    public string? Notes { get; set; }
}

/// <summary>
/// Contractor balance summary
/// </summary>
public class ContractorBalanceDto
{
    public int ContractorId { get; set; }
    public string? ContractorName { get; set; }
    public string? ContractorNIP { get; set; }

    /// <summary>
    /// Total receivables (customer owes us)
    /// </summary>
    public decimal TotalReceivables { get; set; }

    /// <summary>
    /// Total payables (we owe supplier)
    /// </summary>
    public decimal TotalPayables { get; set; }

    /// <summary>
    /// Net balance (receivables - payables)
    /// </summary>
    public decimal Balance { get; set; }

    /// <summary>
    /// Overdue receivables
    /// </summary>
    public decimal OverdueReceivables { get; set; }

    /// <summary>
    /// Overdue payables
    /// </summary>
    public decimal OverduePayables { get; set; }

    public int OpenReceivablesCount { get; set; }
    public int OpenPayablesCount { get; set; }
}

/// <summary>
/// Inventory/stock item DTO. Always <c>StockQuantity = ReservedQuantity + AvailableQuantity</c>; the rule is
/// <see cref="Helpers.StockFigures"/>.
/// </summary>
public class InventoryItemDto
{
    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? ProductName { get; set; }
    public string? ProductEan { get; set; }

    public string? WarehouseSymbol { get; set; }
    public string? WarehouseName { get; set; }

    /// <summary>
    /// Physical stock (<c>IloscDostepna</c>), reserved goods included
    /// </summary>
    public decimal StockQuantity { get; set; }

    /// <summary>
    /// Everything that holds goods back: <see cref="ReservedByQuantity"/> + <see cref="ReservedForDeliveries"/> +
    /// <see cref="Allocated"/>
    /// </summary>
    public decimal ReservedQuantity { get; set; }

    /// <summary>
    /// Free to issue: <see cref="StockQuantity"/> - <see cref="ReservedQuantity"/>. Below zero when Nexo's counters hold
    /// back more than there is
    /// </summary>
    public decimal AvailableQuantity { get; set; }

    /// <summary>Quantity reservations (<c>IloscZarezerwowanaIlosciowo</c>).</summary>
    public decimal ReservedByQuantity { get; set; }

    /// <summary>Reservations of particular deliveries (<c>IloscZarezerwowanaDostawowo</c>).</summary>
    public decimal ReservedForDeliveries { get; set; }

    /// <summary>Taken by documents being issued right now (<c>IloscZadysponowana</c>).</summary>
    public decimal Allocated { get; set; }

    /// <summary>
    /// On order quantity (incoming)
    /// </summary>
    public decimal OnOrderQuantity { get; set; }

    public string? Unit { get; set; }

    /// <summary>
    /// Stock value
    /// </summary>
    public decimal? StockValue { get; set; }

    /// <summary>
    /// Average purchase price
    /// </summary>
    public decimal? AveragePurchasePrice { get; set; }

    /// <summary>
    /// Last purchase price
    /// </summary>
    public decimal? LastPurchasePrice { get; set; }

    /// <summary>
    /// Minimum stock level
    /// </summary>
    public decimal? MinStockLevel { get; set; }

    /// <summary>
    /// Maximum stock level
    /// </summary>
    public decimal? MaxStockLevel { get; set; }

    /// <summary>
    /// Reorder point
    /// </summary>
    public decimal? ReorderPoint { get; set; }
}

/// <summary>
/// Reservation DTO
/// </summary>
public class ReservationDto
{
    /// <summary>The reservation (<c>Rezerwacje.Id</c>); a line can hold two, its own and a supplementary one.</summary>
    public int Id { get; set; }

    /// <summary>The document line that holds it (<c>PozycjeDokumentu.Id</c>); null for an inventory count or an unlinked one.</summary>
    public int? LineId { get; set; }

    /// <summary>
    /// The line holds it as <c>RezerwacjaDopelniajaca</c>: the quantity part of a partial reservation (a document with a
    /// status like "Częściowa rezerwacja dostaw").
    /// </summary>
    public bool IsSupplementary { get; set; }

    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? ProductName { get; set; }

    public string? WarehouseSymbol { get; set; }
    /// <summary>Open reserved quantity in the stock unit (Rezerwacja.Ilosc - Rezerwacja.IloscZrealizowana).</summary>
    public decimal ReservedQuantity { get; set; }
    /// <summary>Stock unit symbol of the product.</summary>
    public string? Unit { get; set; }

    /// <summary>Rezerwacja.Ilosc: quantity reserved in total (stock unit).</summary>
    public decimal? TotalReservedQuantity { get; set; }

    /// <summary>Rezerwacja.IloscZrealizowana: part of the reservation already consumed (stock unit).</summary>
    public decimal? ConsumedQuantity { get; set; }

    /// <summary>"stock" (Rezerwacja.Ilosciowa: reservation of stock) or "delivery" (reservation of deliveries).</summary>
    public string? ReservationKind { get; set; }

    /// <summary>
    /// Source document of any type (ZK, FS, WZ, RW...); null for an inventory count or an unlinked reservation
    /// </summary>
    public int? SourceDocumentId { get; set; }
    public string? SourceDocumentSymbol { get; set; }
    public string? SourceDocumentNumber { get; set; }

    /// <summary>Inventory count (<c>Inwentaryzacje.Id</c>) whose line holds the reservation.</summary>
    public int? InventoryId { get; set; }

    public int? CustomerId { get; set; }
    public string? CustomerName { get; set; }

    public DateTime? ReservationDate { get; set; }
    public DateTime? ExpirationDate { get; set; }

    public string? Status { get; set; }
    public string? Notes { get; set; }
}

/// <summary>
/// Batch/Lot DTO
/// </summary>
public class BatchDto
{
    public int Id { get; set; }
    public string? BatchNumber { get; set; }

    public int ProductId { get; set; }
    public string? ProductSymbol { get; set; }
    public string? ProductName { get; set; }

    public string? WarehouseSymbol { get; set; }

    public decimal Quantity { get; set; }
    public string? Unit { get; set; }

    public DateTime? ProductionDate { get; set; }
    public DateTime? ExpirationDate { get; set; }

    /// <summary>
    /// Days until expiration (negative if expired)
    /// </summary>
    public int? DaysUntilExpiration { get; set; }

    public string? SupplierName { get; set; }
    public string? SupplierBatchNumber { get; set; }

    public string? Notes { get; set; }
}
