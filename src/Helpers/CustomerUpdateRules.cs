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
/// copying contacts from a duplicate card never deletes anything. The main address changes only in the fields sent. The
/// bank account, terms, credit limit, VAT settings, message, notes and flags are <see cref="CustomerCardFieldRules"/>,
/// shared with <c>POST</c>.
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
    public const int MaxPostOfficeLength = 64;

    /// <summary>
    /// Fields <c>PUT</c> writes (JSON names), as its refusals list them (<c>GET /api/documents/capabilities</c> →
    /// <c>customerUpdateFields</c>).
    /// </summary>
    public static readonly IReadOnlyList<string> WritableFields = new[]
    {
        "shortName", "fullName", "nip", "regon", "allowTradeCredit", "email", "phone", "website", "address", "isActive",
        "bankAccount", "paymentTermSales", "paymentTermPurchase", "tradeCreditLimit", "maxCreditPaymentTerm", "euTaxId",
        "isEuTaxpayer", "alwaysUseEuVat", "vatDeductible", "agriculturalProducer", "displayMessage", "messageText", "notes",
        "isOneTime", "loyaltyProgramParticipant",
    };

    /// <summary>
    /// Why <c>PUT</c> (and <c>POST</c>) refuse the fields of the request model they do not write, by JSON name. SDK
    /// 62.0.0.9537: <c>Podmiot.SUN</c>'s setter throws "Pole jest tylko do odczytu" unless InsERT's own synchronisation
    /// sets it (<c>PodmiotPart.SUNOfPodmiotChanging</c>, <c>IPodmiot.SynchronizujSUN</c>); <c>RodzajKontrahenta</c> and
    /// <c>BlokadaWystawianiaDokumentow</c> are documented as unused; the bank of an account is another card
    /// (<c>RachunekBankowy.PodmiotBankowy</c>), and choosing it by name is not verified.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> RefusedFieldReasons = new Dictionary<string, string>
    {
        ["sun"] = "Nexo keeps Podmiot.SUN read-only; only InsERT's own nexo-to-nexo synchronisation sets it",
        ["contractorType"] = "Podmiot.RodzajKontrahenta is unused in Nexo (\"pole nieużywane\")",
        ["bankName"] = "the bank of an account is a bank's own card in Nexo (RachunekBankowy.PodmiotBankowy), not a name; " +
                       "send bankAccount alone",
        ["documentBlock"] = "Podmiot.BlokadaWystawianiaDokumentow is unused in Nexo (\"nie jest używane\")",
    };

    /// <summary>The fields of the main address (<see cref="UpdateAddressRequest"/>), JSON names.</summary>
    public static readonly IReadOnlyList<string> AddressFields = new[]
    {
        "street", "buildingNumber", "apartmentNumber", "city", "postalCode", "postOffice", "country",
    };

    /// <summary>
    /// The JSON properties of the body that <see cref="UpdateCustomerRequest"/> does not have, as sent; those inside
    /// <c>address</c> as <c>address.name</c>. Model binding would drop them while the rest is saved: a misspelt
    /// <c>validateOnly</c> would save. <c>GET /api/documents/capabilities</c> → <c>customerUpdateValidateOnly</c> announces
    /// this check together with <c>validateOnly</c>.
    /// </summary>
    public static List<string> UnknownFields(UpdateCustomerRequest r)
    {
        var fields = (r.UnknownFields?.Keys ?? Enumerable.Empty<string>()).ToList();
        if (r.Address?.UnknownFields is { } addressFields) fields.AddRange(addressFields.Keys.Select(name => $"address.{name}"));
        return fields;
    }

    /// <summary>The refusal of a property <see cref="UpdateCustomerRequest"/> does not have.</summary>
    public static string UnknownField(string field) =>
        field.StartsWith("address.", StringComparison.Ordinal)
            ? $"{field}: unknown field; the address takes {string.Join(", ", AddressFields)}."
            : $"{field}: unknown field; PUT /api/customers/{{id}} takes {string.Join(", ", WritableFields)}, validateOnly " +
              "(and refuses sun, contractorType, bankName, documentBlock).";

    /// <summary>JSON names of the <see cref="UpdateCustomerRequest"/> fields <c>PUT</c> does not write and that were sent.</summary>
    public static List<string> UnsupportedFields(UpdateCustomerRequest r)
    {
        var fields = new List<string>();
        void Check(bool present, string name) { if (present) fields.Add(name); }

        Check(r.SUN != null, "sun");
        Check(r.ContractorType.HasValue, "contractorType");
        Check(r.BankName != null, "bankName");
        Check(r.DocumentBlock.HasValue, "documentBlock");

        return fields;
    }

    /// <summary>The refusal of one field <c>PUT</c> does not write, with the reason.</summary>
    public static string UnsupportedField(string field) =>
        $"{field}: not supported by PUT /api/customers/{{id}}" +
        (RefusedFieldReasons.TryGetValue(field, out var reason) ? $": {reason}" : string.Empty) +
        $" (writable: {string.Join(", ", WritableFields)})";

    /// <summary>
    /// Every refusal that needs no SDK access, one message per problem: unknown and unsupported fields, blank or too long contacts,
    /// an empty or blank address, a NIP with nothing left after normalising, and the checks of
    /// <see cref="CustomerCardFieldRules.FromUpdate"/> (bank account number, days, credit limit, VATIN, text). Empty when
    /// the request may go to Nexo.
    /// </summary>
    public static List<string> Validate(UpdateCustomerRequest r)
    {
        var errors = UnknownFields(r).Select(UnknownField).ToList();
        errors.AddRange(UnsupportedFields(r).Select(UnsupportedField));
        CustomerCardFieldRules.FromUpdate(r, errors);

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
                && a.PostalCode == null && a.PostOffice == null && a.Country == null)
            {
                errors.Add("address: send at least one field (street, buildingNumber, apartmentNumber, city, postalCode, " +
                           "postOffice, country).");
            }

            CheckText(errors, "address.street", a.Street, MaxStreetLength);
            CheckText(errors, "address.buildingNumber", a.BuildingNumber, MaxBuildingNumberLength);
            CheckText(errors, "address.apartmentNumber", a.ApartmentNumber, MaxApartmentNumberLength);
            CheckText(errors, "address.city", a.City, MaxCityLength);
            CheckText(errors, "address.postalCode", a.PostalCode, MaxPostalCodeLength);
            CheckText(errors, "address.postOffice", a.PostOffice, MaxPostOfficeLength);
            CheckText(errors, "address.country", a.Country, MaxCountryLength);
        }

        return errors;
    }

    /// <summary>How the card holds its main address before the update.</summary>
    public enum AddressState
    {
        /// <summary>No main address: the update creates one.</summary>
        None,

        /// <summary>Details (<c>AdresSzczegoly</c>) are current: only the fields sent change.</summary>
        Details,

        /// <summary>
        /// Lines are current: no details, or lines edited by hand (<c>Adres.LiniowyAktualny</c>). Writing any detail makes
        /// Nexo rewrite every line from the details alone (<c>AdresPart.WygenerujLinieZeSzczegolow</c>), so whatever the
        /// lines hold and the request does not send would be lost.
        /// </summary>
        Lines,
    }

    /// <summary>
    /// The refusal of an address update that would lose data or cannot make an address; null when it may be written.
    /// No main address: <c>city</c> and <c>postalCode</c> are needed. Lines current: the request replaces the address and
    /// must send it whole: <c>buildingNumber</c>, <c>city</c>, <c>postalCode</c>, and <c>street</c>,
    /// <c>apartmentNumber</c>, <c>postOffice</c> when the address has them (a village address has no street, "Wysoka 12";
    /// any of the three not sent is kept empty). <paramref name="currentLines"/>: the lines as Nexo holds them, for the
    /// message.
    /// </summary>
    public static string? AddressRefusal(UpdateAddressRequest address, AddressState state, string? currentLines)
    {
        switch (state)
        {
            case AddressState.None when address.City == null || address.PostalCode == null:
                return $"address: the card has no main address; send city and postalCode (country defaults to {DefaultCountry}).";
            case AddressState.Lines when address.BuildingNumber == null || address.City == null || address.PostalCode == null:
                var lines = string.IsNullOrWhiteSpace(currentLines) ? string.Empty : $" (\"{currentLines.Trim()}\")";
                return $"address: the main address is held as lines in Nexo{lines}; writing details rewrites the lines from the " +
                       "details alone, so send the whole address: buildingNumber, city and postalCode, and street, " +
                       "apartmentNumber and postOffice when the address has them. Nothing was saved.";
            default:
                return null;
        }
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
        public string? PostOffice { get; set; }
        public string? Country { get; set; }

        /// <summary>The NIP's <see cref="CustomerNipRules.Normalize"/> key.</summary>
        public string? Nip { get; set; }

        /// <summary>True when any value is set: as an expected set, the request writes a field the read-back compares.</summary>
        public bool Writes => IsActive != null || Email != null || Phone != null || Website != null || Street != null
                              || BuildingNumber != null || ApartmentNumber != null || City != null || PostalCode != null
                              || PostOffice != null || Country != null || Nip != null;
    }

    /// <summary>
    /// The values the request writes (trimmed; the NIP as its key). <paramref name="addressBefore"/>: with
    /// <see cref="AddressState.None"/> the update creates the main address, whose country is <see cref="DefaultCountry"/>
    /// unless one is sent; with <see cref="AddressState.Lines"/> it replaces the address, so a street, apartment number or
    /// post office not sent is expected to be empty ("" = no value).
    /// </summary>
    public static CardValues Expected(UpdateCustomerRequest r, AddressState addressBefore = AddressState.Details)
    {
        var a = r.Address;
        return new CardValues
        {
            IsActive = r.IsActive,
            Email = Trimmed(r.Email),
            Phone = Trimmed(r.Phone),
            Website = Trimmed(r.Website),
            Street = Trimmed(a?.Street) ?? EmptyWhenReplaced(a, addressBefore),
            BuildingNumber = Trimmed(a?.BuildingNumber),
            ApartmentNumber = Trimmed(a?.ApartmentNumber) ?? EmptyWhenReplaced(a, addressBefore),
            City = Trimmed(a?.City),
            PostalCode = Trimmed(a?.PostalCode),
            PostOffice = Trimmed(a?.PostOffice) ?? EmptyWhenReplaced(a, addressBefore),
            Country = Trimmed(a?.Country) ?? (a != null && addressBefore == AddressState.None ? DefaultCountry : null),
            Nip = string.IsNullOrEmpty(r.NIP) ? null : CustomerNipRules.Normalize(r.NIP),
        };
    }

    /// <summary>A written field the card does not hold, with both values as messages show them.</summary>
    public sealed record Mismatch(string Field, string Requested, string Held);

    /// <summary>
    /// The written fields (non-null in <paramref name="expected"/>; "" expects no value) whose value differs from
    /// <paramref name="held"/>. Text compares trimmed and case-sensitive, as Nexo stores it; e-mail, website and the
    /// country name case-insensitive.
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
            if (want == null) return;
            var target = want.Length == 0 ? null : want;
            if (!string.Equals(target, Trimmed(have), comparison))
            {
                mismatches.Add(new Mismatch(field, Format(target), Format(Trimmed(have))));
            }
        }

        // An e-mail or website differing only in case is the same contact (the update promotes it, keeping its case).
        Text("email", expected.Email, held.Email, StringComparison.OrdinalIgnoreCase);
        Text("phone", expected.Phone, held.Phone);
        Text("website", expected.Website, held.Website, StringComparison.OrdinalIgnoreCase);
        Text("address.street", expected.Street, held.Street);
        Text("address.buildingNumber", expected.BuildingNumber, held.BuildingNumber);
        Text("address.apartmentNumber", expected.ApartmentNumber, held.ApartmentNumber);
        Text("address.city", expected.City, held.City);
        Text("address.postalCode", expected.PostalCode, held.PostalCode);
        Text("address.postOffice", expected.PostOffice, held.PostOffice);
        // Nexo finds the country by name in SQL (case-insensitive collation), so "polska" sets Polska.
        Text("address.country", expected.Country, held.Country, StringComparison.OrdinalIgnoreCase);
        Text("nip", expected.Nip, held.Nip);

        return mismatches;
    }

    /// <summary>
    /// The refusal of a replaced address whose lines Nexo did not rewrite from the new details; null when they match.
    /// <paramref name="expected"/>: the lines Nexo writes from the details (<c>AdresFormatter.NaFormatPocztowy</c>, what
    /// <c>AdresPart.WygenerujLinieZeSzczegolow</c> puts in Linia1-3, "" past the last), or null when the bridge could not
    /// compute them. Lines compare trimmed and exact.
    /// </summary>
    public static string? LinesNotRewritten(IReadOnlyList<string>? expected, string? linia1, string? linia2, string? linia3)
    {
        if (expected == null)
        {
            return "address: the bridge could not compute the address lines Nexo writes from the details " +
                   "(AdresFormatter.NaFormatPocztowy); nothing was saved.";
        }

        var want = Enumerable.Range(0, 3).Select(i => i < expected.Count ? (expected[i] ?? string.Empty).Trim() : string.Empty).ToArray();
        var have = new[] { linia1, linia2, linia3 }.Select(line => (line ?? string.Empty).Trim()).ToArray();
        if (want.SequenceEqual(have, StringComparer.Ordinal)) return null;

        static string Show(IEnumerable<string> lines) => string.Join(" | ", lines.Where(line => line.Length > 0));
        return $"address: Nexo did not rewrite the address lines from the new details (lines \"{Show(have)}\", the details " +
               $"give \"{Show(want)}\"); nothing was saved. Address details may be filled in by hand for this card: " +
               "correct the address in Subiekt.";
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

    private static string? EmptyWhenReplaced(UpdateAddressRequest? address, AddressState addressBefore) =>
        address != null && addressBefore == AddressState.Lines ? string.Empty : null;

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Format(string? value) => value == null ? "no value" : $"\"{value}\"";

    private static string Format(bool? value) => value switch { true => "true", false => "false", null => "no value" };
}
