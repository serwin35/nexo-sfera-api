namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Result of <c>POST /api/payments/bank/vat-transfers</c>: the two bank operations of one transfer between a main account
/// and its VAT account. With 409: the pair that already carries the reference.
/// </summary>
public class VatTransferDto
{
    /// <summary>The operation on the main account, the one with <c>externalReference</c>; null in a dry run.</summary>
    public int? OperationId { get; set; }

    /// <summary>
    /// The operation on the VAT account; null in a dry run, and with 409 when the operation that carries the reference has no
    /// other side (it is not a VAT transfer, or the other side was deleted).
    /// </summary>
    public int? VatOperationId { get; set; }

    /// <summary>
    /// <see cref="OperationId"/> read back from Nexo, or as Nexo held it before a dry run discarded it. Null when reading it
    /// back failed; the transfer is saved all the same.
    /// </summary>
    public PaymentDto? Operation { get; set; }

    /// <summary><see cref="VatOperationId"/>, as <see cref="Operation"/>.</summary>
    public PaymentDto? VatOperation { get; set; }

    /// <summary>
    /// Nexo's warnings and info on both operations; they do not stop the save. The warning that the VAT account's balance
    /// goes below zero comes only with a save: Nexo checks the balance while saving.
    /// </summary>
    public List<string> NexoMessages { get; set; } = new();
}

/// <summary>
/// The VAT account of a main bank account (<c>GET /api/payments/bank/vat-account</c>): its balance, its operations from a
/// date on and whether Nexo adds VAT transfers itself. Always
/// <c>Balance = BalanceBefore + the reconciled Operations (to_vat plus, from_vat minus)</c>.
/// </summary>
public class VatAccountDto
{
    /// <summary>The main bank account asked for.</summary>
    public int BankAccountId { get; set; }

    /// <summary>Its VAT account (<c>RachunekBankowy.RachunekBankowyVAT</c>).</summary>
    public int VatAccountId { get; set; }
    public string? VatAccountName { get; set; }
    public string? VatAccountNumber { get; set; }

    /// <summary>
    /// The company's parameter "create a bank operation for the VAT amount of a split payment"
    /// (<c>TworzOperacjeBankowaNaWartoscVATDlaPP</c>), read from the database on every request: <c>off</c>, <c>on</c> or
    /// <c>ask</c>. Anything but <c>off</c> makes <c>vat-transfers</c> refuse.
    /// </summary>
    public string AutomaticVatTransfers { get; set; } = string.Empty;

    /// <summary>The first day of <see cref="Operations"/>.</summary>
    public DateTime DateFrom { get; set; }

    /// <summary>The balance of the VAT account before <see cref="DateFrom"/>.</summary>
    public decimal BalanceBefore { get; set; }

    /// <summary>The balance of all operations, later ones included.</summary>
    public decimal Balance { get; set; }

    /// <summary>Every operation on the VAT account dated <see cref="DateFrom"/> or later, oldest first, not paged.</summary>
    public List<VatAccountOperationDto> Operations { get; set; } = new();
}

/// <summary>One bank operation on a VAT account.</summary>
public class VatAccountOperationDto
{
    public int Id { get; set; }

    /// <summary>The operation's date (<c>Data</c>), the one Nexo computes the balance by.</summary>
    public DateTime Date { get; set; }

    public decimal Amount { get; set; }

    /// <summary><c>to_vat</c>: money came to the VAT account (<c>Wplyw</c>); <c>from_vat</c>: it left.</summary>
    public string Direction { get; set; } = string.Empty;

    /// <summary>As <see cref="PaymentDto.VatTransferType"/>; null when Nexo holds none.</summary>
    public string? VatTransferType { get; set; }

    /// <summary>The operation on the other account; null when it is no longer in Nexo or the operation is no transfer.</summary>
    public int? CounterpartOperationId { get; set; }

    /// <summary>The client's reference of the pair: <c>TNR</c> of <see cref="CounterpartOperationId"/>.</summary>
    public string? PairReference { get; set; }

    /// <summary>Whether the operation is reconciled (<c>Status</c>). Nexo leaves the others out of the balance.</summary>
    public bool Reconciled { get; set; }
}
