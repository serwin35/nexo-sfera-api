using InsERT.Moria.Klienci;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed write path of <c>PUT /api/customers/{id}</c>: the card's business object (<c>IPodmioty.Znajdz(Podmiot)</c>), the
/// fields of <see cref="CustomerUpdateRules.WritableFields"/>, one <c>Zapisz()</c>. Must run on the SDK thread.
/// </summary>
/// <remarks>
/// <para>
/// All-or-nothing: every problem is collected before the save, and a business object that is not saved is disposed,
/// which discards the changes. Right before <c>Zapisz()</c> the card is compared with the request
/// (<see cref="CustomerUpdateRules.Mismatches"/>); the caller reads the saved values back in SQL with
/// <see cref="SavedValues"/>.
/// </para>
/// <para>
/// SDK 62.0.0.9537 (InsERT.Moria.Klienci): setting <c>Kontakt.Podstawowy</c> demotes the other primary contacts of the
/// same kind (<c>KontaktPart.PodstawowyOfKontaktChanging</c>), and Nexo requires a primary contact of every kind in use
/// (<c>BrakPodstawowegoKontaktuBlad</c>); <c>Podmiot.Telefon</c> is the primary phone contact, rewritten on save
/// (<c>PodmiotPart.AktualizujTelefon</c>). Setting address details regenerates the address lines
/// (<c>AdresPart.WygenerujLinieZeSzczegolow</c>). <c>IPodmiot.DodajAdres(TypAdresu)</c> adds an address with details and
/// makes the first main one <c>AdresPodstawowy</c>. Changing <c>Podmiot.Aktywny</c> on a saved card needs the right
/// <c>KlienciCheckPoints.AktywacjaIDezaktywacja</c> (<c>PodmiotBO.AktywnyOfPodmiotChanging</c>).
/// </para>
/// </remarks>
public static class CustomerUpdater
{
    /// <summary>Result of <see cref="Update"/>.</summary>
    public sealed class UpdateOutcome
    {
        /// <summary>200 saved; 400 refused, nothing saved; 404 no such card; 409 the NIP belongs to other cards.</summary>
        public int StatusCode { get; set; } = 200;

        public string Message { get; set; } = "Customer updated successfully";

        public List<string> Errors { get; } = new();

        /// <summary>The other cards that hold the requested NIP (409).</summary>
        public List<CustomerNipOwnerDto> NipOwners { get; } = new();

        /// <summary>The values the request wrote, for the read-back after the save.</summary>
        public CustomerUpdateRules.CardValues Expected { get; set; } = new();

        /// <summary>Ids of the contact kinds the request wrote, for the read-back.</summary>
        public CustomerReader.ContactKinds Kinds { get; set; } = new();

        /// <summary>The saved card, mapped before the business object is disposed; null when the mapping failed.</summary>
        public CustomerDto? Card { get; set; }

        /// <summary>Why the saved card could not be mapped.</summary>
        public string? MapError { get; set; }

        public bool Saved => StatusCode == 200;
    }

    /// <summary>
    /// Writes the request onto the card and saves it. Call <see cref="CustomerUpdateRules.Validate"/> first.
    /// <paramref name="mapSaved"/> maps the saved card while its business object is still open.
    /// </summary>
    public static UpdateOutcome Update(Uchwyt sfera, int customerId, UpdateCustomerRequest request, Func<Podmiot, CustomerDto> mapSaved)
    {
        var outcome = new UpdateOutcome();
        var errors = outcome.Errors;
        var podmioty = sfera.Podmioty();
        var entity = podmioty.Dane.Wszystkie().FirstOrDefault(p => p.Id == customerId);
        if (entity == null) return NotFound(outcome, customerId);

        // What the request needs from Nexo, before the card is opened.
        var contactKinds = request.Email == null && request.Phone == null && request.Website == null
            ? null
            : SdkMember.Read(() => sfera.RodzajeKontaktu().DaneDomyslne, null);
        var emailKind = request.Email == null ? null : RequireKind(contactKinds?.Email, "email", errors);
        var phoneKind = request.Phone == null ? null : RequireKind(contactKinds?.Telefon, "phone", errors);
        var websiteKind = request.Website == null ? null : RequireKind(contactKinds?.StronaInternetowa, "website", errors);
        outcome.Kinds = new CustomerReader.ContactKinds { EmailId = emailKind?.Id, PhoneId = phoneKind?.Id, WebsiteId = websiteKind?.Id };

        var countryName = request.Address?.Country?.Trim();
        var country = countryName == null ? null : FindCountry(sfera, countryName, errors);

        if (errors.Count > 0) return Refused(outcome);

        using IPodmiot podmiot = podmioty.Znajdz(entity);
        if (podmiot == null) return NotFound(outcome, customerId);
        var dane = podmiot.Dane;

        // NIP, normalised (the key of every NIP lookup). Written, and checked against other cards, only when it changes.
        var nip = string.IsNullOrEmpty(request.NIP) ? null : CustomerNipRules.Normalize(request.NIP);
        if (nip != null && nip != CustomerNipRules.Normalize(dane.NIP))
        {
            if (CustomerCreator.InvalidPolishNip(nip) is { } invalidNip)
            {
                errors.Add(invalidNip);
            }
            else
            {
                var others = CustomerReader.NipOwners(sfera, nip).Where(o => o.Id != customerId).ToList();
                if (others.Count > 0)
                {
                    outcome.StatusCode = 409;
                    outcome.Message = $"NIP {nip} belongs to another customer; nothing was saved";
                    outcome.NipOwners.AddRange(others);
                    errors.Add(CustomerNipRules.TakenMessage(nip, others));
                    return outcome;
                }

                Set(errors, "nip", () => dane.NIP = nip);
            }
        }

        if (!string.IsNullOrEmpty(request.ShortName)) Set(errors, "shortName", () => dane.NazwaSkrocona = request.ShortName);

        // Full name and REGON live on Firma (Podmiot has no NazwaPelna/REGON).
        var firma = SdkMember.Read(() => dane.Firma, null);
        if (!string.IsNullOrEmpty(request.FullName))
        {
            if (firma != null) Set(errors, "fullName", () => firma.Nazwa = request.FullName);
            else errors.Add("fullName: only companies have a full name in Nexo; for a person change the first/last name in Subiekt");
        }

        if (!string.IsNullOrEmpty(request.REGON))
        {
            if (firma != null) Set(errors, "regon", () => firma.REGON = request.REGON);
            else errors.Add("regon: only companies have a REGON in Nexo");
        }

        if (request.IsActive is { } active && dane.Aktywny != active) Set(errors, "isActive", () => dane.Aktywny = active);

        if (emailKind != null) SetPrimaryContact(errors, "email", dane, emailKind, request.Email!.Trim());
        if (phoneKind != null) SetPrimaryContact(errors, "phone", dane, phoneKind, request.Phone!.Trim());
        if (websiteKind != null) SetPrimaryContact(errors, "website", dane, websiteKind, request.Website!.Trim());

        var createsAddress = false;
        if (request.Address != null) createsAddress = ApplyAddress(sfera, podmiot, request.Address, country, errors);

        // Merchant credit, typed: set and checked as the card holds it before the save.
        if (request.AllowTradeCredit is { } allowTradeCredit)
        {
            try
            {
                dane.ZezwalajNaKredytKupiecki = allowTradeCredit;
                if (CustomerTradeCreditRules.NotHeldBeforeSave(allowTradeCredit, dane.ZezwalajNaKredytKupiecki) is { } held)
                {
                    errors.Add(held);
                }
            }
            catch (Exception creditEx) when (IsRefusal(creditEx))
            {
                errors.Add(CustomerTradeCreditRules.Rejected(creditEx.Message));
            }
        }

        if (errors.Count > 0) return Refused(outcome);

        // Every written value as the card holds it after all changes, last before the save.
        outcome.Expected = CustomerUpdateRules.Expected(request, createsAddress);
        errors.AddRange(CustomerUpdateRules.Mismatches(outcome.Expected, HeldBeforeSave(dane, outcome.Kinds))
            .Select(CustomerUpdateRules.NotHeldBeforeSave));
        if (errors.Count > 0) return Refused(outcome);

        if (!podmiot.Zapisz())
        {
            errors.AddRange(SdkErrors.Of(podmiot));
            if (errors.Count == 0) errors.Add("Nexo refused to save the contractor.");
            outcome.StatusCode = 400;
            outcome.Message = "Failed to update customer";
            return outcome;
        }

        try
        {
            outcome.Card = mapSaved(dane);
        }
        catch (Exception mapEx) when (mapEx is not OutOfMemoryException)
        {
            // The card is saved; a mapping failure must not turn that into an error the client retries blindly.
            outcome.MapError = mapEx.Message;
        }

        return outcome;
    }

    /// <summary>
    /// The written fields of a saved card, read in SQL (a projection, not the entity the save just wrote): the active flag,
    /// the primary e-mail and website contacts, the phone as <c>GET</c> reports it (<c>Podmiot.Telefon</c>, else the
    /// primary phone contact), the main address details and country, the NIP's key.
    /// </summary>
    public static CustomerUpdateRules.CardValues SavedValues(Uchwyt sfera, int customerId, CustomerReader.ContactKinds kinds)
    {
        // -1: no contact kind written, so no contact matches (ids are positive).
        var emailId = kinds.EmailId ?? -1;
        var phoneId = kinds.PhoneId ?? -1;
        var websiteId = kinds.WebsiteId ?? -1;

        var row = sfera.Podmioty().Dane.Wszystkie()
            .Where(p => p.Id == customerId)
            .Select(p => new
            {
                p.Aktywny,
                p.NIP,
                p.Telefon,
                Email = p.Kontakty.Where(k => k.Podstawowy && k.Rodzaj.Id == emailId).Select(k => k.Wartosc).FirstOrDefault(),
                PhoneContact = p.Kontakty.Where(k => k.Podstawowy && k.Rodzaj.Id == phoneId).Select(k => k.Wartosc).FirstOrDefault(),
                Website = p.Kontakty.Where(k => k.Podstawowy && k.Rodzaj.Id == websiteId).Select(k => k.Wartosc).FirstOrDefault(),
                Street = p.AdresPodstawowy.Szczegoly.Ulica,
                BuildingNumber = p.AdresPodstawowy.Szczegoly.NrDomu,
                ApartmentNumber = p.AdresPodstawowy.Szczegoly.NrLokalu,
                City = p.AdresPodstawowy.Szczegoly.Miejscowosc,
                PostalCode = p.AdresPodstawowy.Szczegoly.KodPocztowy,
                Country = p.AdresPodstawowy.Panstwo.Nazwa,
            })
            .FirstOrDefault();

        if (row == null) return new CustomerUpdateRules.CardValues();

        return new CustomerUpdateRules.CardValues
        {
            IsActive = row.Aktywny,
            Email = row.Email,
            Phone = string.IsNullOrWhiteSpace(row.Telefon) ? row.PhoneContact : row.Telefon,
            Website = row.Website,
            Street = row.Street,
            BuildingNumber = row.BuildingNumber,
            ApartmentNumber = row.ApartmentNumber,
            City = row.City,
            PostalCode = row.PostalCode,
            Country = row.Country,
            Nip = CustomerNipRules.Normalize(row.NIP),
        };
    }

    /// <summary>
    /// The written fields as the open card holds them before <c>Zapisz()</c>. The phone is the primary phone contact:
    /// <c>Podmiot.Telefon</c> follows it only on save.
    /// </summary>
    private static CustomerUpdateRules.CardValues HeldBeforeSave(Podmiot dane, CustomerReader.ContactKinds kinds)
    {
        var adres = SdkMember.Read(() => dane.AdresPodstawowy, null);
        var szczegoly = adres == null ? null : SdkMember.Read(() => adres.Szczegoly, null);
        return new CustomerUpdateRules.CardValues
        {
            IsActive = SdkMember.Read<bool?>(() => dane.Aktywny, null),
            Email = PrimaryContact(dane, kinds.EmailId),
            Phone = PrimaryContact(dane, kinds.PhoneId),
            Website = PrimaryContact(dane, kinds.WebsiteId),
            Street = szczegoly == null ? null : SdkMember.Read(() => szczegoly.Ulica, null),
            BuildingNumber = szczegoly == null ? null : SdkMember.Read(() => szczegoly.NrDomu, null),
            ApartmentNumber = szczegoly == null ? null : SdkMember.Read(() => szczegoly.NrLokalu, null),
            City = szczegoly == null ? null : SdkMember.Read(() => szczegoly.Miejscowosc, null),
            PostalCode = szczegoly == null ? null : SdkMember.Read(() => szczegoly.KodPocztowy, null),
            Country = adres == null ? null : SdkMember.Read(() => adres.Panstwo == null ? null : adres.Panstwo.Nazwa, null),
            Nip = CustomerNipRules.Normalize(SdkMember.Read(() => dane.NIP, null)),
        };
    }

    private static string? PrimaryContact(Podmiot dane, int? kindId) => kindId == null
        ? null
        : SdkMember.Read(() => dane.Kontakty
            .Where(k => k != null && k.Podstawowy && k.Rodzaj != null && k.Rodzaj.Id == kindId)
            .Select(k => k.Wartosc)
            .FirstOrDefault(), null);

    /// <summary>
    /// Makes <paramref name="value"/> the primary contact of the kind: the contact of that kind that already holds it, or
    /// a new one. Any other primary contact of the kind becomes secondary and stays on the card.
    /// </summary>
    private static void SetPrimaryContact(List<string> errors, string field, Podmiot dane, RodzajKontaktu kind, string value)
    {
        Set(errors, field, () =>
        {
            var ofKind = dane.Kontakty.Where(k => k != null && k.Rodzaj != null && k.Rodzaj.Id == kind.Id).ToList();
            var target = ofKind.Where(k => k.Podstawowy).FirstOrDefault(k => Same(k.Wartosc, value))
                         ?? ofKind.FirstOrDefault(k => Same(k.Wartosc, value));

            if (target == null)
            {
                // As the SDK sample: add the entity first, then set kind and value. The kind instance of the card's own
                // contacts, when it has some, so the SDK's same-kind rules compare one instance.
                target = new Kontakt();
                dane.Kontakty.Add(target);
                target.Rodzaj = ofKind.Select(k => k.Rodzaj).FirstOrDefault() ?? kind;
                target.Wartosc = value;
            }

            if (!target.Podstawowy) target.Podstawowy = true;

            // Nexo demotes the other primary contacts of the kind itself; this covers a kind held as another instance.
            foreach (var other in ofKind.Where(k => !ReferenceEquals(k, target) && k.Podstawowy))
            {
                other.Podstawowy = false;
            }
        });
    }

    /// <summary>
    /// The main address: only the fields sent change. A card without one gets a new main address
    /// (<c>IPodmiot.DodajAdres</c>, country <see cref="CustomerUpdateRules.DefaultCountry"/> unless one is sent). True when
    /// the address is new.
    /// </summary>
    private static bool ApplyAddress(Uchwyt sfera, IPodmiot podmiot, UpdateAddressRequest request, Panstwo? country, List<string> errors)
    {
        var dane = podmiot.Dane;
        var adres = SdkMember.Read(() => dane.AdresPodstawowy, null);
        var createsAddress = adres == null;
        var detailsExist = adres != null && SdkMember.Read(() => adres.Szczegoly, null) != null;

        if (CustomerUpdateRules.NewAddressDetailsMissing(request, !createsAddress, detailsExist) is { } missing)
        {
            errors.Add(missing);
            return createsAddress;
        }

        if (adres == null)
        {
            var mainType = SdkMember.Read(() => sfera.TypyAdresu().DaneDomyslne.Glowny, null);
            if (mainType == null)
            {
                errors.Add("address: the default main address type is not available in Nexo.");
                return true;
            }

            country ??= FindCountry(sfera, CustomerUpdateRules.DefaultCountry, errors);
            if (country == null) return true;

            Set(errors, "address", () =>
            {
                adres = podmiot.DodajAdres(mainType);
                if (adres != null && dane.AdresPodstawowy == null) dane.AdresPodstawowy = adres;
            });

            if (adres == null)
            {
                if (errors.Count == 0) errors.Add("address: Nexo did not add the main address.");
                return true;
            }
        }

        var address = adres;
        Set(errors, "address", () => address.Szczegoly ??= new AdresSzczegoly());
        var details = SdkMember.Read(() => address.Szczegoly, null);
        if (details == null)
        {
            if (errors.Count == 0) errors.Add("address: Nexo did not keep the address details.");
            return createsAddress;
        }

        SetText(errors, "address.street", request.Street, details.Ulica, value => details.Ulica = value);
        SetText(errors, "address.buildingNumber", request.BuildingNumber, details.NrDomu, value => details.NrDomu = value);
        SetText(errors, "address.apartmentNumber", request.ApartmentNumber, details.NrLokalu, value => details.NrLokalu = value);
        SetText(errors, "address.city", request.City, details.Miejscowosc, value => details.Miejscowosc = value);
        SetText(errors, "address.postalCode", request.PostalCode, details.KodPocztowy, value => details.KodPocztowy = value);

        if (country != null && SdkMember.Read<int?>(() => address.Panstwo == null ? null : address.Panstwo.Id, null) != country.Id)
        {
            Set(errors, "address.country", () => address.Panstwo = country);
        }

        return createsAddress;
    }

    /// <summary>A sent text field, trimmed, written only when it differs from the card.</summary>
    private static void SetText(List<string> errors, string field, string? requested, string? current, Action<string> set)
    {
        if (requested == null) return;
        var value = requested.Trim();
        if (value != current) Set(errors, field, () => set(value));
    }

    private static Panstwo? FindCountry(Uchwyt sfera, string name, List<string> errors)
    {
        var country = sfera.Panstwa().Dane.Wszystkie().FirstOrDefault(c => c.Nazwa == name);
        if (country == null) errors.Add($"address.country: country '{name}' not found in Nexo.");
        return country;
    }

    private static RodzajKontaktu? RequireKind(RodzajKontaktu? kind, string field, List<string> errors)
    {
        if (kind == null) errors.Add($"{field}: the default contact kind is not available in Nexo.");
        return kind;
    }

    private static bool Same(string? stored, string value) => stored != null && stored.Trim() == value;

    private static UpdateOutcome NotFound(UpdateOutcome outcome, int customerId)
    {
        outcome.StatusCode = 404;
        outcome.Message = $"Customer with ID {customerId} not found";
        return outcome;
    }

    private static UpdateOutcome Refused(UpdateOutcome outcome)
    {
        // Not saved: disposing the business object discards the changes.
        outcome.StatusCode = 400;
        outcome.Message = "Invalid customer update; nothing was saved";
        return outcome;
    }

    /// <summary>An exception from a setter that is Nexo refusing the value: a bad argument, a rule, a missing right.</summary>
    private static bool IsRefusal(Exception ex) =>
        ex is ArgumentException or InvalidOperationException or InsERT.Mox.Security.CheckpointException;

    private static void Set(List<string> errors, string field, Action set)
    {
        try
        {
            set();
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            errors.Add($"{field}: Nexo rejected the value ({ex.Message}).");
        }
    }
}
