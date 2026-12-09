using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// What <c>PUT /api/customers/{id}</c> writes, the request checks that need no SDK access, and the comparison of the
/// written fields with the card before and after <c>Zapisz()</c>. The write itself is <see cref="CustomerUpdater"/>.
/// </summary>
/// <remarks>
/// Partial update: a field that is not sent is not touched. <c>shortName</c>, <c>fullName</c>, <c>nip</c> and
/// <c>regon</c> keep their old handling of an empty string (not touched). The e-mail, phone and website become the
/// card's primary contact of their kind; a different previous primary contact stays on the card as a secondary one, so
/// copying contacts from a duplicate card never deletes anything. The main address changes only in the fields sent.
/// </remarks>
public static class CustomerUpdateRules
{
    /// <summary>Country of a main address the update creates when the request names none (as <c>POST</c>).</summary>
    public const string DefaultCountry = "Polska";

    public const int MaxStreetLength = 64;
    public const int MaxBuildingNumberLength = 10;
    public const int MaxApartmentNumberLength = 10;
    public const int MaxCityLength = 64;
    public const int MaxPostalCodeLength = 10;
    public const int MaxCountryLength = 50;

    /// <summary>
    /// Fields <c>PUT</c> writes (JSON names), as its refusals list them (<c>GET /api/documents/capabilities</c> →
    /// <c>customerUpdateFields</c>).
    /// </summary>
    public static readonly IReadOnlyList<string> WritableFields = new[]
    {
        "shortName", "fullName", "nip", "regon", "allowTradeCredit", "email", "phone", "website", "address", "isActive",
    };

    /// <summary>JSON names of the <see cref="UpdateCustomerRequest"/> fields <c>PUT</c> does not write and that were sent.</summary>
    public static List<string> UnsupportedFields(UpdateCustomerRequest r)
    {
        var fields = new List<string>();
        void Check(bool present, string name) { if (present) fields.Add(name); }

        Check(r.EuTaxId != null, "euTaxId");
        Check(r.SUN != null, "sun");
        Check(r.ContractorType.HasValue, "contractorType");
        Check(r.IsOneTime.HasValue, "isOneTime");
        Check(r.BankAccount != null, "bankAccount");
        Check(r.BankName != null, "bankName");
        Check(r.PaymentTermSales.HasValue, "paymentTermSales");
        Check(r.PaymentTermPurchase.HasValue, "paymentTermPurchase");
        Check(r.TradeCreditLimit.HasValue, "tradeCreditLimit");
        Check(r.IsEuTaxpayer.HasValue, "isEuTaxpayer");
        Check(r.AlwaysUseEuVat.HasValue, "alwaysUseEuVat");
        Check(r.VatDeductible.HasValue, "vatDeductible");
        Check(r.AgriculturalProducer.HasValue, "agriculturalProducer");
        Check(r.DocumentBlock.HasValue, "documentBlock");
        Check(r.DisplayMessage.HasValue, "displayMessage");
        Check(r.MessageText != null, "messageText");
        Check(r.Notes != null, "notes");
        Check(r.LoyaltyProgramParticipant.HasValue, "loyaltyProgramParticipant");

        return fields;
    }

    /// <summary>The refusal of one field <c>PUT</c> does not write.</summary>
    public static string UnsupportedField(string field) =>
        $"{field}: not supported by PUT /api/customers/{{id}} (writable: {string.Join(", ", WritableFields)})";

    /// <summary>
    /// Every refusal that needs no SDK access, one message per problem: unsupported fields, blank or too long contacts,
    /// an empty or blank address, a NIP with nothing left after normalising. Empty when the request may go to Nexo.
    /// </summary>
    public static List<string> Validate(UpdateCustomerRequest r)
    {
        var errors = UnsupportedFields(r).Select(UnsupportedField).ToList();

        if (!string.IsNullOrEmpty(r.NIP) && CustomerNipRules.Normalize(r.NIP) == null)
        {
            errors.Add("nip: must not be blank; omit it to keep the current NIP.");
        }

        CheckText(errors, "email", r.Email, CustomerCreator.MaxContactLength);
        CheckText(errors, "phone", r.Phone, CustomerCreator.MaxContactLength);
        CheckText(errors, "website", r.Website, CustomerCreator.MaxContactLength);

        if (r.Address is { } a)
        {
            if (a.Street == null && a.BuildingNumber == null && a.ApartmentNumber == null && a.City == null
                && a.PostalCode == null && a.Country == null)
            {
                errors.Add("address: send at least one field (street, buildingNumber, apartmentNumber, city, postalCode, country).");
            }

            CheckText(errors, "address.street", a.Street, MaxStreetLength);
            CheckText(errors, "address.buildingNumber", a.BuildingNumber, MaxBuildingNumberLength);
            CheckText(errors, "address.apartmentNumber", a.ApartmentNumber, MaxApartmentNumberLength);
            CheckText(errors, "address.city", a.City, MaxCityLength);
            CheckText(errors, "address.postalCode", a.PostalCode, MaxPostalCodeLength);
            CheckText(errors, "address.country", a.Country, MaxCountryLength);
        }

        return errors;
    }

    /// <summary>
    /// The refusal of new address details without the fields a new address needs: the card has no main address
    /// (<paramref name="addressExists"/> false), or its main address is held as lines only (no details). Null when the
    /// request may write the address.
    /// </summary>
    public static string? NewAddressDetailsMissing(UpdateAddressRequest address, bool addressExists, bool detailsExist)
    {
        if (addressExists && detailsExist) return null;
        if (address.City != null && address.PostalCode != null) return null;

        return addressExists
            ? "address: the main address has no details in Nexo (lines only); send city and postalCode with the other fields."
            : $"address: the card has no main address; send city and postalCode (country defaults to {DefaultCountry}).";
    }

    /// <summary>
    /// The values the card holds for the fields <c>PUT</c> compares before and after <c>Zapisz()</c>. Null: not written
    /// (in an expected set) or no value (in a held set).
    /// </summary>
    public sealed class CardValues
    {
        public bool? IsActive { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Website { get; set; }
        public string? Street { get; set; }
        public string? BuildingNumber { get; set; }
        public string? ApartmentNumber { get; set; }
        public string? City { get; set; }
        public string? PostalCode { get; set; }
        public string? Country { get; set; }

        /// <summary>The NIP's <see cref="CustomerNipRules.Normalize"/> key.</summary>
        public string? Nip { get; set; }

        /// <summary>True when any value is set: as an expected set, the request writes a field the read-back compares.</summary>
        public bool Writes => IsActive != null || Email != null || Phone != null || Website != null || Street != null
                              || BuildingNumber != null || ApartmentNumber != null || City != null || PostalCode != null
                              || Country != null || Nip != null;
    }

    /// <summary>
    /// The values the request writes (trimmed; the NIP as its key). <paramref name="createsAddress"/>: the card has no
    /// main address, so the update creates one and its country is <see cref="DefaultCountry"/> unless one is sent.
    /// </summary>
    public static CardValues Expected(UpdateCustomerRequest r, bool createsAddress)
    {
        var a = r.Address;
        return new CardValues
        {
            IsActive = r.IsActive,
            Email = Trimmed(r.Email),
            Phone = Trimmed(r.Phone),
            Website = Trimmed(r.Website),
            Street = Trimmed(a?.Street),
            BuildingNumber = Trimmed(a?.BuildingNumber),
            ApartmentNumber = Trimmed(a?.ApartmentNumber),
            City = Trimmed(a?.City),
            PostalCode = Trimmed(a?.PostalCode),
            Country = Trimmed(a?.Country) ?? (a != null && createsAddress ? DefaultCountry : null),
            Nip = string.IsNullOrEmpty(r.NIP) ? null : CustomerNipRules.Normalize(r.NIP),
        };
    }

    /// <summary>A written field the card does not hold, with both values as messages show them.</summary>
    public sealed record Mismatch(string Field, string Requested, string Held);

    /// <summary>
    /// The written fields (non-null in <paramref name="expected"/>) whose value differs from <paramref name="held"/>.
    /// Text compares trimmed and case-sensitive, as Nexo stores it; the country by name, case-insensitive.
    /// </summary>
    public static List<Mismatch> Mismatches(CardValues expected, CardValues held)
    {
        var mismatches = new List<Mismatch>();

        if (expected.IsActive is { } active && held.IsActive != active)
        {
            mismatches.Add(new Mismatch("isActive", Format(active), Format(held.IsActive)));
        }

        void Text(string field, string? want, string? have, StringComparison comparison = StringComparison.Ordinal)
        {
            if (want != null && !string.Equals(want, Trimmed(have), comparison))
            {
                mismatches.Add(new Mismatch(field, Format(want), Format(Trimmed(have))));
            }
        }

        Text("email", expected.Email, held.Email);
        Text("phone", expected.Phone, held.Phone);
        Text("website", expected.Website, held.Website);
        Text("address.street", expected.Street, held.Street);
        Text("address.buildingNumber", expected.BuildingNumber, held.BuildingNumber);
        Text("address.apartmentNumber", expected.ApartmentNumber, held.ApartmentNumber);
        Text("address.city", expected.City, held.City);
        Text("address.postalCode", expected.PostalCode, held.PostalCode);
        // Nexo finds the country by name in SQL (case-insensitive collation), so "polska" sets Polska.
        Text("address.country", expected.Country, held.Country, StringComparison.OrdinalIgnoreCase);
        Text("nip", expected.Nip, held.Nip);

        return mismatches;
    }

    /// <summary>A value Nexo did not take: checked on the card right before <c>Zapisz()</c>, so nothing was saved.</summary>
    public static string NotHeldBeforeSave(Mismatch m) =>
        $"{m.Field}: Nexo holds {m.Held} after the change, the request {m.Requested}; nothing was saved.";

    /// <summary>A value Nexo did not keep: read back in SQL after <c>Zapisz()</c>.</summary>
    public static string NotKeptAfterSave(int customerId, Mismatch m) =>
        $"{m.Field}: contractor {customerId} was saved, but Nexo keeps {m.Held} (the request {m.Requested}); " +
        $"check the card in Subiekt and send PUT /api/customers/{customerId} again.";

    /// <summary>The written fields could not be read back after the save.</summary>
    public static string ReadBackFailed(int customerId, string message) =>
        $"contractor {customerId} was saved, but reading the written fields back failed ({message}); " +
        $"check it with GET /api/customers/{customerId}.";

    private static void CheckText(List<string> errors, string field, string? value, int maxLength)
    {
        if (value == null) return;
        var trimmed = value.Trim();
        if (trimmed.Length == 0) errors.Add($"{field}: must not be blank; omit it to keep the current value.");
        else if (trimmed.Length > maxLength) errors.Add($"{field}: at most {maxLength} characters.");
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Format(string? value) => value == null ? "no value" : $"\"{value}\"";

    private static string Format(bool? value) => value switch { true => "true", false => "false", null => "no value" };
}
