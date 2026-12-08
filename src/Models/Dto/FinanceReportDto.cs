namespace NexoSferaApi.Models.Dto;

/// <summary>
/// Cash report (Raport kasowy) DTO
/// </summary>
public class CashReportDto
{
    public int Id { get; set; }
    public string? Number { get; set; }
    public string? CashRegisterSymbol { get; set; }
    public string? CashRegisterName { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal TotalDeposits { get; set; }
    public decimal TotalWithdrawals { get; set; }
    public decimal ClosingBalance { get; set; }
    public string? Status { get; set; }
    public bool IsClosed { get; set; }
    public int OperationCount { get; set; }
    public List<CashReportOperationDto>? Operations { get; set; }
}

/// <summary>
/// Cash report operation DTO
/// </summary>
public class CashReportOperationDto
{
    public int Id { get; set; }
    public string? DocumentNumber { get; set; }
    public DateTime? Date { get; set; }
    public string? Description { get; set; }
    public string? OperationType { get; set; }
    public decimal Amount { get; set; }
    public string? ContractorName { get; set; }
    public string? SourceDocumentNumber { get; set; }
}

/// <summary>
/// Bank statement (Wyciąg bankowy) DTO
/// </summary>
public class BankStatementDto
{
    public int Id { get; set; }
    public string? Number { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankAccountName { get; set; }
    public string? BankName { get; set; }
    public DateTime? StatementDate { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal TotalDeposits { get; set; }
    public decimal TotalWithdrawals { get; set; }
    public decimal ClosingBalance { get; set; }
    public string? CurrencySymbol { get; set; }
    public string? Status { get; set; }
    public bool IsClosed { get; set; }
    public int OperationCount { get; set; }
    public List<BankStatementOperationDto>? Operations { get; set; }
}

/// <summary>
/// Bank statement operation DTO
/// </summary>
public class BankStatementOperationDto
{
    public int Id { get; set; }
    public string? DocumentNumber { get; set; }
    public DateTime? Date { get; set; }
    public DateTime? ValueDate { get; set; }
    public string? Description { get; set; }
    public string? OperationType { get; set; }
    public decimal Amount { get; set; }
    public string? ContractorName { get; set; }
    public string? ContractorAccountNumber { get; set; }
    public string? SourceDocumentNumber { get; set; }
    public string? ReferenceNumber { get; set; }
}

/// <summary>
/// Cash register (Stanowisko kasowe) DTO
/// </summary>
public class CashRegisterDto
{
    public int Id { get; set; }
    public string? Symbol { get; set; }
    public string? Name { get; set; }
    public string? CurrencySymbol { get; set; }
    public decimal CurrentBalance { get; set; }
    public bool IsActive { get; set; }
    public bool IsDefault { get; set; }
}

/// <summary>
/// Bank account DTO (<c>RachunekBankowy</c>)
/// </summary>
public class BankAccountDto
{
    public int Id { get; set; }

    /// <summary>
    /// The account's name (<c>Nazwa</c>): a Nexo bank account has no symbol, and this is the value
    /// <c>bankAccountSymbol</c> takes in the payment endpoints.
    /// </summary>
    public string? Symbol { get; set; }

    /// <summary>The account's name (<c>Nazwa</c>).</summary>
    public string? Name { get; set; }

    /// <summary>The account number as Nexo shows it (<c>Numer</c>).</summary>
    public string? AccountNumber { get; set; }

    /// <summary>The bank: <c>PodmiotBankowy.NazwaSkrocona</c>, else the SWIFT code's bank (<c>KodSWIFT.NazwaBanku</c>).</summary>
    public string? BankName { get; set; }

    /// <summary><c>KodSWIFT.Kod</c>.</summary>
    public string? BankSwift { get; set; }

    public string? CurrencySymbol { get; set; }

    /// <summary>
    /// Always null: Nexo keeps no balance on a bank account (the old mapping read a member that does not exist and
    /// returned 0). A statement's balances are in <c>GET /api/finance/bank-statements</c>.
    /// </summary>
    public decimal? CurrentBalance { get; set; }

    public bool IsActive { get; set; }

    /// <summary>The company's default account (<c>PodmiotMojaFirma.RachunekPodstawowy</c>), the one a new bank operation gets.</summary>
    public bool IsDefault { get; set; }

    /// <summary>The default account for its currency (<c>PodstawowyDlaWaluty</c>).</summary>
    public bool IsDefaultForCurrency { get; set; }

    /// <summary>One of the company's own accounts (its owner, <c>Wlasciciel</c>, is <c>PodmiotMojaFirma</c>).</summary>
    public bool IsOwn { get; set; }

    /// <summary>
    /// Whether operations may be added by hand (<c>DozwoloneReczneDodawanieOperacji</c>); without it the account takes
    /// operations only from a statement import, and <c>POST /api/payments/bank/bp|bw</c> refuses it.
    /// </summary>
    public bool ManualOperationsAllowed { get; set; }

    /// <summary>A VAT (split payment) account (<c>JestRachunkiemVAT</c>).</summary>
    public bool IsVatAccount { get; set; }
}
