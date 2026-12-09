using System.ComponentModel.DataAnnotations;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Models.Requests;

public class CreateCustomerRequest
{
    /// <summary>
    /// Contractor symbol (<c>Podmiot.Sygnatura</c>), unique. Empty: Nexo assigns the next automatic symbol (<c>AutoSymbol()</c>).
    /// </summary>
    [MaxLength(20)]
    public string? Symbol { get; set; }

    /// <summary>Short name (<c>Podmiot.NazwaSkrocona</c>, 1-128 characters).</summary>
    [Required]
    [MaxLength(200)]
    public string ShortName { get; set; } = string.Empty;

    /// <summary>Full company name (<c>Firma.Nazwa</c>, up to 512 characters); defaults to the short name. Companies only.</summary>
    [MaxLength(512)]
    public string? FullName { get; set; }

    /// <summary>First name (<c>Osoba.Imie</c>, 1-32 characters). Required for a person, not allowed for a company.</summary>
    [MaxLength(32)]
    public string? FirstName { get; set; }

    /// <summary>Last name (<c>Osoba.Nazwisko</c>, 1-64 characters). Required for a person, not allowed for a company.</summary>
    [MaxLength(64)]
    public string? LastName { get; set; }

    /// <summary>Contractor groups the new contractor joins (ids from <c>GET /api/contractor-groups</c>).</summary>
    public List<int>? GroupIds { get; set; }

    [MaxLength(13)]
    public string? NIP { get; set; }

    /// <summary>
    /// EU VAT number
    /// </summary>
    [MaxLength(20)]
    public string? EuTaxId { get; set; }

    [MaxLength(14)]
    public string? REGON { get; set; }

    /// <summary>
    /// Supplier identification number (SUN)
    /// </summary>
    [MaxLength(64)]
    public string? SUN { get; set; }

    [EmailAddress]
    [MaxLength(100)]
    public string? Email { get; set; }

    [MaxLength(50)]
    public string? Phone { get; set; }

    [MaxLength(200)]
    public string? Website { get; set; }

    public CustomerType Type { get; set; } = CustomerType.Company;

    /// <summary>
    /// Is this entity a contractor
    /// </summary>
    public bool IsContractor { get; set; } = true;

    /// <summary>
    /// Contractor type: Customer, Supplier, or Both
    /// </summary>
    public ContractorType ContractorType { get; set; } = ContractorType.Customer;

    /// <summary>
    /// Active status
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// One-time customer
    /// </summary>
    public bool IsOneTime { get; set; } = false;

    public CreateAddressRequest? Address { get; set; }

    [MaxLength(34)]
    public string? BankAccount { get; set; }

    [MaxLength(100)]
    public string? BankName { get; set; }

    // Payment terms
    /// <summary>
    /// Payment term in days for sales
    /// </summary>
    public int? PaymentTermSales { get; set; }

    /// <summary>
    /// Payment term in days for purchases
    /// </summary>
    public int? PaymentTermPurchase { get; set; }

    // Credit limits
    /// <summary>
    /// Trade credit limit
    /// </summary>
    public decimal? TradeCreditLimit { get; set; }

    /// <summary>
    /// Merchant credit (Podmiot.ZezwalajNaKredytKupiecki): true allows deferred payments for this buyer; false or no field
    /// writes nothing, so the card keeps what Nexo gives a new contractor.
    /// </summary>
    public bool AllowTradeCredit { get; set; } = false;

    // VAT & Tax
    /// <summary>
    /// EU taxpayer status
    /// </summary>
    public bool IsEuTaxpayer { get; set; } = false;

    /// <summary>
    /// Always use EU VAT number
    /// </summary>
    public bool AlwaysUseEuVat { get; set; } = false;

    /// <summary>
    /// VAT deductible status
    /// </summary>
    public bool VatDeductible { get; set; } = true;

    /// <summary>
    /// Agricultural producer (rolnik ryczałtowy)
    /// </summary>
    public bool AgriculturalProducer { get; set; } = false;

    // Blocking & Messages
    /// <summary>
    /// Block document issuance for this customer
    /// </summary>
    public bool DocumentBlock { get; set; } = false;

    /// <summary>
    /// Display warning message when selecting this customer
    /// </summary>
    public bool DisplayMessage { get; set; } = false;

    /// <summary>
    /// Warning message text
    /// </summary>
    [MaxLength(2000)]
    public string? MessageText { get; set; }

    /// <summary>
    /// Additional notes
    /// </summary>
    [MaxLength(256)]
    public string? Notes { get; set; }

    // Programs
    /// <summary>
    /// Participant of loyalty program
    /// </summary>
    public bool LoyaltyProgramParticipant { get; set; } = false;
}

public class CreateAddressRequest
{
    [MaxLength(100)]
    public string? Street { get; set; }

    [MaxLength(10)]
    public string? BuildingNumber { get; set; }

    [MaxLength(10)]
    public string? ApartmentNumber { get; set; }

    [Required]
    [MaxLength(100)]
    public string City { get; set; } = string.Empty;

    [Required]
    [MaxLength(10)]
    public string PostalCode { get; set; } = string.Empty;

    [MaxLength(50)]
    public string Country { get; set; } = "Polska";
}

public class UpdateCustomerRequest
{
    [MaxLength(200)]
    public string? ShortName { get; set; }

    [MaxLength(500)]
    public string? FullName { get; set; }

    [MaxLength(13)]
    public string? NIP { get; set; }

    [MaxLength(20)]
    public string? EuTaxId { get; set; }

    [MaxLength(14)]
    public string? REGON { get; set; }

    [MaxLength(64)]
    public string? SUN { get; set; }

    /// <summary>
    /// Primary e-mail contact. Becomes the card's primary e-mail; a different previous primary e-mail stays on the card as
    /// a secondary contact. No field leaves the contacts as they are; a blank value is refused.
    /// </summary>
    [EmailAddress]
    [MaxLength(100)]
    public string? Email { get; set; }

    /// <summary>Primary phone contact (and <c>Podmiot.Telefon</c>), as <see cref="Email"/>.</summary>
    [MaxLength(50)]
    public string? Phone { get; set; }

    /// <summary>Primary website contact, as <see cref="Email"/>.</summary>
    [MaxLength(200)]
    public string? Website { get; set; }

    public ContractorType? ContractorType { get; set; }

    /// <summary>Active card (<c>Podmiot.Aktywny</c>); no field leaves it as it is.</summary>
    public bool? IsActive { get; set; }

    public bool? IsOneTime { get; set; }

    /// <summary>The main address; only the fields sent change. No field leaves the address as it is.</summary>
    public UpdateAddressRequest? Address { get; set; }

    [MaxLength(34)]
    public string? BankAccount { get; set; }

    [MaxLength(100)]
    public string? BankName { get; set; }

    // Payment terms
    public int? PaymentTermSales { get; set; }
    public int? PaymentTermPurchase { get; set; }

    // Credit limits
    public decimal? TradeCreditLimit { get; set; }

    /// <summary>Merchant credit (Podmiot.ZezwalajNaKredytKupiecki), true or false; no field leaves it as it is.</summary>
    public bool? AllowTradeCredit { get; set; }

    // VAT & Tax
    public bool? IsEuTaxpayer { get; set; }
    public bool? AlwaysUseEuVat { get; set; }
    public bool? VatDeductible { get; set; }
    public bool? AgriculturalProducer { get; set; }

    // Blocking & Messages
    public bool? DocumentBlock { get; set; }
    public bool? DisplayMessage { get; set; }

    [MaxLength(2000)]
    public string? MessageText { get; set; }

    [MaxLength(256)]
    public string? Notes { get; set; }

    // Programs
    public bool? LoyaltyProgramParticipant { get; set; }
}

public class CustomerQueryRequest
{
    /// <summary>
    /// Search by code, name or NIP
    /// </summary>
    public string? Search { get; set; }

    /// <summary>
    /// Filter by customer type (Company/Person)
    /// </summary>
    public CustomerType? Type { get; set; }

    /// <summary>
    /// Filter by contractor type (Customer/Supplier/Both)
    /// </summary>
    public ContractorType? ContractorType { get; set; }

    /// <summary>
    /// Show only active customers (default: true)
    /// </summary>
    public bool ActiveOnly { get; set; } = true;

    /// <summary>
    /// Filter: only contractors
    /// </summary>
    public bool ContractorsOnly { get; set; } = true;

    /// <summary>
    /// Filter: only customers with document block
    /// </summary>
    public bool? HasDocumentBlock { get; set; }

    /// <summary>
    /// Filter: only EU taxpayers
    /// </summary>
    public bool? IsEuTaxpayer { get; set; }

    /// <summary>
    /// Return the full contractor card per item (CustomerFullListItemDto) instead of the light item. With full=true the
    /// filters and paging run in SQL and pageSize must be 1..200. Default: false.
    /// </summary>
    public bool Full { get; set; } = false;

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

/// <summary>
/// The main address in <c>PUT /api/customers/{id}</c>: every field is optional and only the fields sent change. A card
/// without a main address needs <c>city</c> and <c>postalCode</c>, and the new address gets <c>country</c> Polska unless
/// another one is sent. An address Nexo holds as lines is replaced only whole: <c>buildingNumber</c>, <c>city</c>,
/// <c>postalCode</c>, plus <c>street</c>, <c>apartmentNumber</c> and <c>postOffice</c> when the address has them (a village
/// address has no street: "Wysoka 12"). Blank values are refused.
/// </summary>
public class UpdateAddressRequest
{
    [MaxLength(100)]
    public string? Street { get; set; }

    [MaxLength(10)]
    public string? BuildingNumber { get; set; }

    [MaxLength(10)]
    public string? ApartmentNumber { get; set; }

    [MaxLength(100)]
    public string? City { get; set; }

    [MaxLength(10)]
    public string? PostalCode { get; set; }

    /// <summary>
    /// Post office (<c>AdresSzczegoly.Poczta</c>), when it is in another town than <see cref="City"/>, as for many villages.
    /// </summary>
    [MaxLength(64)]
    public string? PostOffice { get; set; }

    /// <summary>Country name as Nexo lists it (<c>Panstwo.Nazwa</c>, e.g. Polska, Niemcy).</summary>
    [MaxLength(50)]
    public string? Country { get; set; }
}
