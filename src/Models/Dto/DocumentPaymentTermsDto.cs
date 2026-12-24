namespace NexoSferaApi.Models.Dto;

/// <summary>Outcome of <c>PUT /api/documents/{id}/payment-terms</c>.</summary>
public class DocumentPaymentTermsDto
{
    public int DocumentId { get; set; }
    public string? Symbol { get; set; }
    public string? Number { get; set; }

    /// <summary>true: checked only, nothing saved.</summary>
    public bool DryRun { get; set; }

    /// <summary>false when the document already had the requested payment: nothing was changed.</summary>
    public bool Changed { get; set; }

    /// <summary>The document's payments before the change, as read from Nexo.</summary>
    public List<DocumentPaymentDto> PaymentsBefore { get; set; } = new();

    /// <summary>
    /// The document's payments after the save, read back from Nexo (same shape as <c>GET /api/documents/{id}</c>). A dry
    /// run: the payment as Nexo holds it in memory before it is discarded (no id).
    /// </summary>
    public List<DocumentPaymentDto> Payments { get; set; } = new();

    /// <summary>
    /// The document's settlement after the save, read back from Nexo (same shape as <c>GET /api/documents/{id}</c>). A
    /// dry run: as it is now; Nexo rebuilds it only when it saves.
    /// </summary>
    public DocumentSettlementDto? Settlement { get; set; }

    /// <summary>
    /// The finance document Nexo created for the immediate payment and removes with it in the same save, if any. A dry
    /// run: what would be removed.
    /// </summary>
    public RemovedFinanceDocumentDto? RemovedFinanceDocument { get; set; }

    /// <summary>
    /// The finance document of the requested immediate payment (<c>paymentDate</c>); null for a deferred one. A dry run: as
    /// Nexo made it in memory, with id 0 and a number that is only a preview.
    /// </summary>
    public CreatedFinanceDocumentDto? CreatedFinanceDocument { get; set; }

    /// <summary>
    /// What is left to settle: read back after the save. A dry run of an immediate payment: 0, what the save should leave
    /// (the payment covers the whole document); otherwise as <see cref="Settlement"/> says.
    /// </summary>
    public decimal? RemainingAmount { get; set; }

    /// <summary>
    /// What Nexo holds that differs from the request, or that it could not be read back. Non-empty means 500. With
    /// <see cref="Changed"/> true this request saved the document, but not as requested; with false an earlier one did, and
    /// this one saved nothing.
    /// </summary>
    public List<string> NotKept { get; set; } = new();

    /// <summary>Things the client should know that did not stop the change.</summary>
    public List<string> Warnings { get; set; } = new();
}

/// <summary>A finance document that settled only the changed document's immediate payment.</summary>
public class RemovedFinanceDocumentDto
{
    /// <summary>
    /// "CashReceipt" (KP), "CashDisbursement" (KW), "BankReceipt", "BankDisbursement" (a bank operation, which has no
    /// number) or "SettlementOnly" (a settlement record Nexo keeps for an immediate payment in a form with neither a cash
    /// register nor a bank account).
    /// </summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The cash or bank operation id (<c>PrzeplywFinansowy.Id</c>), or the settlement id for SettlementOnly.</summary>
    public int Id { get; set; }

    /// <summary>KP/KW number (<c>OperacjaKasowa.Numer</c>); null for a bank operation or a settlement.</summary>
    public string? Number { get; set; }

    public decimal Amount { get; set; }
    public DateTime? Date { get; set; }

    /// <summary>Cash register symbol of a KP/KW (<c>OperacjaKasowa.Stanowisko.Symbol</c>).</summary>
    public string? CashRegister { get; set; }

    /// <summary>Bank account name of a bank operation (<c>OperacjaBankowa.Rachunek.Nazwa</c>).</summary>
    public string? BankAccount { get; set; }

    /// <summary>
    /// After the save: whether Nexo still holds the cash or bank operation (expected false); null for a dry run and for
    /// SettlementOnly.
    /// </summary>
    public bool? StillExists { get; set; }
}

/// <summary>The finance document Nexo creates for the document's immediate payment.</summary>
public class CreatedFinanceDocumentDto
{
    /// <summary>"CashReceipt" (KP), "CashDisbursement" (KW), "BankReceipt" (BP), "BankDisbursement" (BW) or "SettlementOnly".</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The cash or bank operation id, or the settlement id for SettlementOnly; 0 in a dry run.</summary>
    public int Id { get; set; }

    /// <summary>KP/KW number; null for a bank operation or a settlement.</summary>
    public string? Number { get; set; }

    public decimal Amount { get; set; }
    public DateTime? Date { get; set; }

    /// <summary>Cash register symbol of a KP/KW.</summary>
    public string? CashRegister { get; set; }

    /// <summary>Bank account name of a BP/BW.</summary>
    public string? BankAccount { get; set; }
}
