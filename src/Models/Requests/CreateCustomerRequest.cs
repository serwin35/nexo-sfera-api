using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    /// EU VAT number (<c>Podmiot.NIPUE</c>), stored as letters and digits in upper case (at most 20); separators are
    /// removed first.
    /// </summary>
    [MaxLength(32)]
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

    /// <summary>
    /// The card's main bank account: a Polish account number (NRB, 26 digits, with or without "PL") or an IBAN; spaces
    /// and '-' between groups are accepted. Checked by its check digits (<c>BankAccountNumberRules</c>).
    /// </summary>
    [MaxLength(42)]
    public string? BankAccount { get; set; }

    /// <summary>Refused: the bank of an account is a bank's own card in Nexo (<c>RachunekBankowy.PodmiotBankowy</c>).</summary>
    [MaxLength(100)]
    public string? BankName { get; set; }

    // Payment terms
    /// <summary>Default payment term of sales documents in days (<c>Podmiot.TerminPlatnosciSprzedaz</c>), 0-999.</summary>
    public int? PaymentTermSales { get; set; }

    /// <summary>Default payment term of purchase documents in days (<c>Podmiot.TerminPlatnosciZakup</c>), 0-999.</summary>
    public int? PaymentTermPurchase { get; set; }

    // Credit limits
    /// <summary>
    /// Merchant credit limit (<c>Podmiot.LimitKredytuKupieckiego</c>), at least 0, two decimal places. Above 0 on a card
    /// without a limits currency, the system currency is set as <c>WalutaLimitow</c>.
    /// </summary>
    public decimal? TradeCreditLimit { get; set; }

    /// <summary>Longest payment term of merchant credit in days (<c>Podmiot.MaksymalnyTerminPlatnosciKredytu</c>), 0-999.</summary>
    public int? MaxCreditPaymentTerm { get; set; }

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

    /// <summary>Always use the VATIN on documents (<c>Podmiot.ZawszeStosujNIPUE</c>); true is written and needs euTaxId.</summary>
    public bool AlwaysUseEuVat { get; set; } = false;

    /// <summary>VAT on purchases is deductible (<c>Podmiot.VatPodlegaOdliczeniu</c>); false is written.</summary>
    public bool VatDeductible { get; set; } = true;

    /// <summary>Agricultural producer (<c>Podmiot.ProducentRolny</c>); true is written.</summary>
    public bool AgriculturalProducer { get; set; } = false;

    // Blocking & Messages
    /// <summary>
    /// Refused when true: <c>Podmiot.BlokadaWystawianiaDokumentow</c> is unused in Nexo ("nie jest używane"), so the card
    /// would not block anything. False (the default) writes nothing.
    /// </summary>
    public bool DocumentBlock { get; set; } = false;

    /// <summary>Show the message on documents (<c>Podmiot.WyswietlajKomunikat</c>); true is written and needs messageText.</summary>
    public bool DisplayMessage { get; set; } = false;

    /// <summary>The message shown on documents (<c>Podmiot.TekstKomunikatu</c>).</summary>
    [MaxLength(2000)]
    public string? MessageText { get; set; }

    /// <summary>
    /// Additional notes
    /// </summary>
    [MaxLength(256)]
    public string? Notes { get; set; }

    // Programs
    /// <summary>
    /// Loyalty programme participant (<c>Podmiot.UczestnikProgramuLojalnosciowego</c>); true is written, and Nexo adds the
    /// default loyalty programme.
    /// </summary>
    public bool LoyaltyProgramParticipant { get; set; } = false;

    /// <summary>
    /// JSON properties this model does not have. Refused with 400 (<c>CustomerCreator.UnknownFields</c>), as on
    /// <c>PUT</c>: a misspelt field must not be dropped while the card is created without it.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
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

    /// <summary>JSON properties this model does not have; refused with 400 like those of the request.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}

public class UpdateCustomerRequest
{
    [MaxLength(200)]
    public string? ShortName { get; set; }

    [MaxLength(500)]
    public string? FullName { get; set; }

    [MaxLength(13)]
    public string? NIP { get; set; }

    /// <summary>
    /// EU VAT number (<c>Podmiot.NIPUE</c>), stored as letters and digits in upper case (at most 20; separators are removed
    /// first); makes the card an EU taxpayer (<c>PodatnikUE</c>), as <c>POST</c> does.
    /// </summary>
    [MaxLength(32)]
    public string? EuTaxId { get; set; }

    [MaxLength(14)]
    public string? REGON { get; set; }

    /// <summary>Refused: Nexo keeps <c>Podmiot.SUN</c> read-only.</summary>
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

    /// <summary>Refused: <c>Podmiot.RodzajKontrahenta</c> is unused in Nexo.</summary>
    public ContractorType? ContractorType { get; set; }

    /// <summary>Active card (<c>Podmiot.Aktywny</c>); no field leaves it as it is.</summary>
    public bool? IsActive { get; set; }

    /// <summary>One-time contractor (<c>Podmiot.Jednorazowy</c>).</summary>
    public bool? IsOneTime { get; set; }

    /// <summary>The main address; only the fields sent change. No field leaves the address as it is.</summary>
    public UpdateAddressRequest? Address { get; set; }

    /// <summary>
    /// Becomes the card's main bank account (<c>Podmiot.RachunekPodstawowy</c>): the card's account with this number, or a
    /// new active account in the system currency. The previous main account stays on the card; nothing is deleted or
    /// deactivated. When a new account makes it two accounts on the card, Nexo itself reactivates an inactive main
    /// account (<c>RachunekBankowyPart.RachunekOfWlascicielAdded</c>): deactivate it again in Subiekt if it must stay
    /// inactive. A Polish account number (NRB, 26 digits, with or without "PL") or an IBAN, checked by its check digits.
    /// </summary>
    [MaxLength(42)]
    public string? BankAccount { get; set; }

    /// <summary>Refused: the bank of an account is a bank's own card in Nexo (<c>RachunekBankowy.PodmiotBankowy</c>).</summary>
    [MaxLength(100)]
    public string? BankName { get; set; }

    // Payment terms
    /// <summary>Default payment term of sales documents in days (<c>Podmiot.TerminPlatnosciSprzedaz</c>), 0-999.</summary>
    public int? PaymentTermSales { get; set; }

    /// <summary>Default payment term of purchase documents in days (<c>Podmiot.TerminPlatnosciZakup</c>), 0-999.</summary>
    public int? PaymentTermPurchase { get; set; }

    // Credit limits
    /// <summary>
    /// Merchant credit limit (<c>Podmiot.LimitKredytuKupieckiego</c>), at least 0, two decimal places. Above 0 on a card
    /// without a limits currency, the system currency is set as <c>WalutaLimitow</c>. Nexo may require the right to grant
    /// credit limits.
    /// </summary>
    public decimal? TradeCreditLimit { get; set; }

    /// <summary>Longest payment term of merchant credit in days (<c>Podmiot.MaksymalnyTerminPlatnosciKredytu</c>), 0-999.</summary>
    public int? MaxCreditPaymentTerm { get; set; }

    /// <summary>Merchant credit (Podmiot.ZezwalajNaKredytKupiecki), true or false; no field leaves it as it is.</summary>
    public bool? AllowTradeCredit { get; set; }

    // VAT & Tax
    /// <summary>
    /// EU taxpayer (<c>Podmiot.PodatnikUE</c>). True needs a VATIN (sent as <c>euTaxId</c> or on the card); false is
    /// refused while the card holds a VATIN.
    /// </summary>
    public bool? IsEuTaxpayer { get; set; }

    /// <summary>Always use the VATIN on documents (<c>Podmiot.ZawszeStosujNIPUE</c>); true needs a VATIN.</summary>
    public bool? AlwaysUseEuVat { get; set; }

    /// <summary>VAT on purchases from this contractor is deductible (<c>Podmiot.VatPodlegaOdliczeniu</c>).</summary>
    public bool? VatDeductible { get; set; }

    /// <summary>Agricultural producer (<c>Podmiot.ProducentRolny</c>); Nexo refuses it in a product without the feature.</summary>
    public bool? AgriculturalProducer { get; set; }

    // Blocking & Messages
    /// <summary>Refused: <c>Podmiot.BlokadaWystawianiaDokumentow</c> is unused in Nexo.</summary>
    public bool? DocumentBlock { get; set; }

    /// <summary>Show the message when the contractor is put on a document (<c>Podmiot.WyswietlajKomunikat</c>); true needs a text.</summary>
    public bool? DisplayMessage { get; set; }

    /// <summary>The message shown on documents (<c>Podmiot.TekstKomunikatu</c>); blank is refused.</summary>
    [MaxLength(2000)]
    public string? MessageText { get; set; }

    /// <summary>Notes (<c>Podmiot.Uwagi</c>, 256 characters); blank is refused.</summary>
    [MaxLength(256)]
    public string? Notes { get; set; }

    // Programs
    /// <summary>
    /// Loyalty programme participant (<c>Podmiot.UczestnikProgramuLojalnosciowego</c>); true makes Nexo add the default
    /// loyalty programme when the card is in none.
    /// </summary>
    public bool? LoyaltyProgramParticipant { get; set; }

    /// <summary>
    /// Apply every field on the card, check it as before the save, ask Nexo whether it would save
    /// (<c>MoznaZapisac</c>), and save nothing. The response is the card as it would be saved. Default false. An older
    /// bridge ignores this field and saves: check first that <c>customerUpdateFields</c> in
    /// <c>GET /api/documents/capabilities</c> has <c>customerUpdateValidateOnly: true</c>.
    /// </summary>
    public bool ValidateOnly { get; set; }

    /// <summary>
    /// JSON properties this model does not have. Refused with 400 (<c>CustomerUpdateRules.UnknownFields</c>): a misspelt
    /// field, <c>validateOnly</c> above all, must not be dropped while the rest is saved.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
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

    /// <summary>JSON properties this model does not have; refused with 400 like those of the request.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
