using System.ComponentModel.DataAnnotations;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Request for payment document creation (BP, BW). KP and KW are not supported: <c>POST /api/payments/cash/kp</c> and
/// <c>/kw</c> refuse every request (400), because the bridge cannot write the amount of a cash operation.
/// </summary>
public class CreatePaymentRequest
{
    /// <summary>
    /// Payment type: KP (cash receipt), KW (cash disbursement),
    /// BP (bank receipt), BW (bank disbursement)
    /// </summary>
    [Required]
    public PaymentType Type { get; set; }

    /// <summary>
    /// Contractor (customer/supplier) ID
    /// </summary>
    public int? ContractorId { get; set; }

    /// <summary>
    /// Contractor NIP (alternative to ContractorId)
    /// </summary>
    [MaxLength(13)]
    public string? ContractorNIP { get; set; }

    /// <summary>
    /// Contractor name (for one-time contractors)
    /// </summary>
    [MaxLength(200)]
    public string? ContractorName { get; set; }

    /// <summary>
    /// Payment amount
    /// </summary>
    [Required]
    [Range(0.01, double.MaxValue)]
    public decimal Amount { get; set; }

    /// <summary>
    /// Currency
    /// </summary>
    [MaxLength(3)]
    public string Currency { get; set; } = "PLN";

    /// <summary>
    /// Cash register ID (for KP, KW)
    /// </summary>
    public int? CashRegisterId { get; set; }

    /// <summary>
    /// Cash register symbol (alternative to CashRegisterId)
    /// </summary>
    [MaxLength(20)]
    public string? CashRegisterSymbol { get; set; }

    /// <summary>
    /// Bank account ID (for BP, BW)
    /// </summary>
    public int? BankAccountId { get; set; }

    /// <summary>
    /// Bank account symbol (alternative to BankAccountId)
    /// </summary>
    [MaxLength(50)]
    public string? BankAccountSymbol { get; set; }

    /// <summary>
    /// Payment date
    /// </summary>
    public DateTime? PaymentDate { get; set; }

    /// <summary>
    /// Payment title/description
    /// </summary>
    [MaxLength(500)]
    public string? Title { get; set; }

    /// <summary>
    /// Not supported: a non-empty list is rejected with 400 and no payment is created (it names no amounts). BP and BW
    /// settle documents with <see cref="Settlements"/>; KP and KW do not settle. Previously the list was accepted and
    /// silently ignored.
    /// </summary>
    public List<int>? DocumentIdsToSettle { get; set; }

    /// <summary>
    /// BP and BW only: the documents this payment settles, each with the amount it pays. FS, KFS, FZ or KFZ: a BP pays
    /// receivables (what the contractor owes), a BW payables, all of the payment's contractor and in the bank account's
    /// currency. Each amount is at most the document's open balance and the amounts add up to <see cref="Amount"/>
    /// (or to less, with <see cref="AllowUnsettledRemainder"/>). Any refusal saves nothing. Empty or left out: the bank
    /// operation is created unsettled.
    /// </summary>
    public List<PaymentSettlementRequest>? Settlements { get; set; }

    /// <summary>
    /// BP and BW with <see cref="Settlements"/> only: the amounts may add up to less than <see cref="Amount"/>; the rest
    /// stays unsettled on the operation (its <c>unsettledAmount</c>). Without it they must be equal.
    /// </summary>
    public bool AllowUnsettledRemainder { get; set; }

    /// <summary>
    /// BP and BW that are a split payment (podzielona płatność) only: the VAT part of <see cref="Amount"/>, greater than 0
    /// and less than it, stored in the operation's <c>KwotaVAT</c>. Nexo makes the operation a split payment when that is
    /// the contractor's default kind of receipt or disbursement (<c>Podmiot.DomyslnyRodzajWplatyBankowej</c>,
    /// <c>DomyslnyRodzajWyplatyBankowej</c>), and then requires the amount: without it the request is refused with
    /// <c>code</c> <c>vat_amount_required</c>. Any other operation refuses it.
    /// </summary>
    public decimal? VatAmount { get; set; }

    /// <summary>
    /// BP and BW only: the client's own reference of the payment (for example the source system's payment id), stored in
    /// the bank operation's <c>TNR</c>. A reference that a bank operation already carries is refused with 409 and that
    /// operation, nothing saved; <c>GET /api/payments/bank?externalReference=</c> finds it.
    /// </summary>
    [MaxLength(100)]
    public string? ExternalReference { get; set; }

    /// <summary>
    /// BP and BW only: resolve and check everything, settle in memory and report what would be settled, then save
    /// nothing (200 instead of 201).
    /// </summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Notes. KP and KW only: a bank operation has no notes in Nexo, so BP and BW refuse a non-empty value.
    /// </summary>
    [MaxLength(2000)]
    public string? Notes { get; set; }
}

/// <summary>
/// One document a bank payment settles (<see cref="CreatePaymentRequest.Settlements"/>).
/// </summary>
public class PaymentSettlementRequest
{
    /// <summary>The document (<c>Dokument.Id</c>): FS, KFS, FZ or KFZ whose settlement the payment's direction pays.</summary>
    [Required]
    public int? DocumentId { get; set; }

    /// <summary>The amount this payment pays on the document, in the account's currency; at most its open balance.</summary>
    [Required]
    public decimal? Amount { get; set; }
}

/// <summary>
/// Payment document types
/// </summary>
public enum PaymentType
{
    /// <summary>KP - Kasa przyjmie (cash receipt)</summary>
    KP = 0,
    /// <summary>KW - Kasa wyda (cash disbursement)</summary>
    KW = 1,
    /// <summary>BP - Bank przyjmie (bank receipt)</summary>
    BP = 2,
    /// <summary>BW - Bank wyda (bank disbursement)</summary>
    BW = 3
}

/// <summary>
/// Query parameters for payments
/// </summary>
public class PaymentQueryRequest
{
    public PaymentType? Type { get; set; }
    public int? ContractorId { get; set; }
    public string? CashRegisterSymbol { get; set; }
    public string? BankAccountSymbol { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public decimal? AmountMin { get; set; }
    public decimal? AmountMax { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

/// <summary>
/// <c>POST /api/payments/bank/{id}/settlements</c>: settles an existing bank operation (for example one imported from a
/// statement) with documents. Its <c>TNR</c> and title stay as they are.
/// </summary>
public class SettleBankOperationRequest
{
    /// <summary>
    /// The documents, each with the amount the operation pays on it: FS, KFS, FZ or KFZ whose settlement the operation's
    /// direction pays (a BP receivables, a BW payables), of its contractor, in its currency, each at most its open
    /// balance. Together at most the operation's unsettled amount; the rest stays unsettled.
    /// </summary>
    public List<PaymentSettlementRequest>? Settlements { get; set; }

    /// <summary>
    /// The contractor (one of id or NIP). Optional when the operation has one, and then it must be the same. Required
    /// when it has none (an imported operation Nexo did not recognise): it must be every document's payer and is
    /// assigned to the operation.
    /// </summary>
    public int? ContractorId { get; set; }

    /// <summary>The contractor by NIP, instead of <see cref="ContractorId"/>.</summary>
    [MaxLength(20)]
    public string? ContractorNIP { get; set; }

    /// <summary>
    /// The client's reference of this settlement, stored in the settlement session's description
    /// (<c>SesjaRozliczeniowa.Opis</c>). One already used by a settlement or a compensation is refused with 409.
    /// </summary>
    [MaxLength(100)]
    public string? ExternalReference { get; set; }

    /// <summary>Check and settle in memory, report, save nothing.</summary>
    public bool DryRun { get; set; }
}

/// <summary>
/// <c>POST /api/payments/settlements</c>: settles existing documents of one contractor against each other, sent in one of
/// two shapes.
/// <list type="bullet">
/// <item>One pair: <see cref="DocumentId"/>, <see cref="AgainstDocumentId"/>, <see cref="Amount"/>. An FS or KFS with an
/// FZ or KFZ is a compensation (Nexo's <c>Kompensata</c> document, numbered); an FS with a KFS, or an FZ with a KFZ, a
/// settlement of a correction with no document of its own.</item>
/// <item>One compensation of several documents: <see cref="Receivables"/> and <see cref="Payables"/>, each side's sum
/// equal, sales documents (FS, KFS) against purchase documents (FZ, KFZ); one <c>Kompensata</c> with a position per
/// document.</item>
/// </list>
/// </summary>
public class SettleDocumentsRequest
{
    /// <summary>One pair: one document (<c>Dokument.Id</c>). Not with <see cref="Receivables"/> and <see cref="Payables"/>.</summary>
    public int? DocumentId { get; set; }

    /// <summary>One pair: the document it is settled against.</summary>
    public int? AgainstDocumentId { get; set; }

    /// <summary>One pair: the amount settled on each of the two; at most either one's open balance.</summary>
    public decimal? Amount { get; set; }

    /// <summary>
    /// One compensation of several documents: the documents whose settlement is a receivable (<c>Rozrachunek.Typ</c> 1:
    /// an FS, a KFS that raises its invoice, a KFZ that lowers its invoice), each with the amount offset on it. With
    /// <see cref="Payables"/>; both sums must be equal.
    /// </summary>
    public List<CompensationLineRequest>? Receivables { get; set; }

    /// <summary>
    /// One compensation of several documents: the documents whose settlement is a payable (<c>Rozrachunek.Typ</c> 2: an
    /// FZ, a KFZ that raises its invoice, a KFS that lowers its invoice), each with the amount offset on it.
    /// </summary>
    public List<CompensationLineRequest>? Payables { get; set; }

    /// <summary>
    /// Compensations only, and required for them: the compensation's issue and completion date
    /// (<c>Kompensata.DataWystawienia</c>, <c>Zrealizuj</c>), not before any document's settlement arose. A
    /// correction's settlement takes the later of the two documents' dates from Nexo, so it refuses a date.
    /// </summary>
    public DateTime? Date { get; set; }

    /// <summary>
    /// The client's reference, stored in the compensation's description (<c>Kompensata.Opis</c>) or the settlement
    /// session's (<c>SesjaRozliczeniowa.Opis</c>). One already used is refused with 409.
    /// </summary>
    [MaxLength(100)]
    public string? ExternalReference { get; set; }

    /// <summary>Check and settle in memory, report, save nothing.</summary>
    public bool DryRun { get; set; }
}

/// <summary>One document of a compensation of several documents (<see cref="SettleDocumentsRequest.Receivables"/>, <see cref="SettleDocumentsRequest.Payables"/>).</summary>
public class CompensationLineRequest
{
    /// <summary>The document (<c>Dokument.Id</c>): an FS, KFS, FZ or KFZ of the compensation's contractor.</summary>
    public int? DocumentId { get; set; }

    /// <summary>The amount offset on it, in cents; at most its open balance.</summary>
    public decimal? Amount { get; set; }
}

/// <summary>
/// Query parameters for receivables/payables
/// </summary>
public class ReceivableQueryRequest
{
    public int? ContractorId { get; set; }
    public ReceivableType? Type { get; set; }
    public ReceivableStatus? Status { get; set; }
    public DateTime? DueDateFrom { get; set; }
    public DateTime? DueDateTo { get; set; }
    public bool? Overdue { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public enum ReceivableType
{
    /// <summary>Należność - receivable (customer owes us)</summary>
    Receivable = 0,
    /// <summary>Zobowiązanie - payable (we owe supplier)</summary>
    Payable = 1
}

public enum ReceivableStatus
{
    /// <summary>Nierozliczone - unsettled</summary>
    Unsettled = 0,
    /// <summary>Częściowo rozliczone - partially settled</summary>
    PartiallySettled = 1,
    /// <summary>Rozliczone - fully settled</summary>
    Settled = 2
}
