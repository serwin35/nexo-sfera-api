using System.Reflection;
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
/// <c>KlienciCheckPoints.AktywacjaIDezaktywacja</c> (<c>PodmiotBO.AktywnyOfPodmiotChanging</c>). The bank account, terms,
/// credit limit, VAT settings, message, notes and flags are written by <see cref="CustomerCardFieldWriter"/>.
/// </para>
/// <para>
/// <c>validateOnly</c>: every field is applied and checked as for a save, then Nexo is asked whether it would save
/// (<c>IObiektBiznesowy.MoznaZapisac</c>, with its messages), and the business object is disposed unsaved.
/// </para>
/// </remarks>
public static class CustomerUpdater
{
    /// <summary>Result of <see cref="Update"/>.</summary>
    public sealed class UpdateOutcome
    {
        /// <summary>
        /// 200 saved (or, with <see cref="ValidatedOnly"/>, would be saved); 400 refused, nothing saved; 404 no such card;
        /// 409 the NIP belongs to other cards; 500 <c>validateOnly</c> without Nexo's verdict, nothing saved.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        public string Message { get; set; } = "Customer updated successfully";

        public List<string> Errors { get; } = new();

        /// <summary>The other cards that hold the requested NIP (409).</summary>
        public List<CustomerNipOwnerDto> NipOwners { get; } = new();

        /// <summary>The values the request wrote, for the read-back after the save.</summary>
        public CustomerUpdateRules.CardValues Expected { get; set; } = new();

        /// <summary>Ids of the contact kinds the request wrote, for the read-back.</summary>
        public CustomerReader.ContactKinds Kinds { get; set; } = new();

        /// <summary>The <see cref="CustomerCardFieldRules"/> values the request wrote, for the read-back after the save.</summary>
        public CustomerCardFieldRules.CardFields CardFields { get; set; } = new();

        /// <summary>
        /// <c>validateOnly</c>: everything passed and nothing was saved; <see cref="Card"/> is the card as it would be saved.
        /// </summary>
        public bool ValidatedOnly { get; set; }

        /// <summary>Nexo's messages when it would save (<c>validateOnly</c>): notes and warnings, not errors.</summary>
        public List<string> NexoMessages { get; } = new();

        /// <summary>The saved card, mapped before the business object is disposed; null when the mapping failed.</summary>
        public CustomerDto? Card { get; set; }

        public bool Saved => StatusCode == 200 && !ValidatedOnly;
    }

    /// <summary>
    /// Writes the request onto the card and saves it. Call <see cref="CustomerUpdateRules.Validate"/> first.
    /// <paramref name="mapSaved"/> maps the saved card while its business object is still open.
    /// </summary>
    public static UpdateOutcome Update(
        Uchwyt sfera, int customerId, UpdateCustomerRequest request, Func<Podmiot, CustomerDto> mapSaved, ILogger logger)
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

        // E-mail and website: a contact differing only in case is the same one. Phones compare exactly, as before.
        if (emailKind != null) SetPrimaryContact(errors, "email", dane, emailKind, request.Email!.Trim(), StringComparison.OrdinalIgnoreCase);
        if (phoneKind != null)
        {
            // A phone held only in Podmiot.Telefon (no phone contact holds it) would be overwritten on save
            // (PodmiotPart.AktualizujTelefon copies the primary phone contact there): kept as a secondary phone contact.
            var legacyPhone = SdkMember.Text(() => dane.Telefon);
            SetPrimaryContact(errors, "phone", dane, phoneKind, request.Phone!.Trim(), StringComparison.Ordinal, legacyPhone);
        }

        if (websiteKind != null) SetPrimaryContact(errors, "website", dane, websiteKind, request.Website!.Trim(), StringComparison.OrdinalIgnoreCase);

        var addressBefore = CustomerUpdateRules.AddressState.Details;
        if (request.Address != null) addressBefore = ApplyAddress(sfera, podmiot, request.Address, country, errors);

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
                errors.Add(CustomerTradeCreditRules.Rejected(SdkRejection.Text(creditEx)));
            }
        }

        // Bank account, terms, credit limit, VAT settings, message, notes and flags. Validate() checked the values.
        var cardFields = CustomerCardFieldRules.FromUpdate(request, new List<string>());
        if (cardFields.Writes)
        {
            errors.AddRange(CustomerCardFieldRules.CardStateRefusals(cardFields,
                SdkMember.Read(() => dane.NIPUE, null), SdkMember.Read(() => dane.TekstKomunikatu, null)));
            if (CustomerCardFieldWriter.Apply(sfera, podmiot, cardFields, errors, logger) is { } limitsCurrency)
            {
                cardFields.CreditLimitCurrency = limitsCurrency;
            }
        }

        outcome.CardFields = cardFields;

        if (errors.Count > 0) return Refused(outcome);

        // Every written value as the card holds it after all changes, last before the save.
        outcome.Expected = CustomerUpdateRules.Expected(request, addressBefore);
        errors.AddRange(CustomerUpdateRules.Mismatches(outcome.Expected, HeldBeforeSave(dane, outcome.Kinds))
            .Select(CustomerUpdateRules.NotHeldBeforeSave));
        errors.AddRange(CustomerCardFieldRules.Mismatches(outcome.CardFields, CustomerCardFieldWriter.Held(dane))
            .Select(CustomerUpdateRules.NotHeldBeforeSave));
        if (errors.Count > 0) return Refused(outcome);

        if (request.ValidateOnly) return ValidateOnly(outcome, podmiot, dane, mapSaved, logger);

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
            logger.LogWarning(mapEx, "Customer {Id} could not be mapped after update", customerId);
        }

        return outcome;
    }

    /// <summary>
    /// <c>validateOnly</c>, after every check passed: Nexo's own verdict (<c>MoznaZapisac</c>; false refuses with its
    /// messages, no verdict is a 500), then the card as it would be saved. The caller disposes the business object, which
    /// discards the changes.
    /// </summary>
    private static UpdateOutcome ValidateOnly(
        UpdateOutcome outcome, IPodmiot podmiot, Podmiot dane, Func<Podmiot, CustomerDto> mapSaved, ILogger logger)
    {
        var canSave = SdkMember.Read<bool?>(() => podmiot.MoznaZapisac, null);
        var messages = SdkErrors.Of(podmiot);
        if (canSave == false)
        {
            outcome.Errors.AddRange(messages.Count > 0 ? messages : new List<string> { "Nexo says the contractor cannot be saved without naming a reason." });
            outcome.StatusCode = 400;
            outcome.Message = "Validate only: Nexo would refuse the update; nothing was saved";
            return outcome;
        }

        if (canSave != true)
        {
            // No verdict is not a yes: a client must not take it for one.
            outcome.Errors.AddRange(messages);
            outcome.StatusCode = 500;
            outcome.Message = "Validate only: Nexo gave no verdict (IObiektBiznesowy.MoznaZapisac could not be read); " +
                              "nothing was saved";
            return outcome;
        }

        outcome.ValidatedOnly = true;
        // Read from the entities: Bledy is empty once Nexo can save.
        outcome.NexoMessages.AddRange(SdkErrors.Notes(podmiot));
        outcome.Message = "Validate only: the update passes every check and Nexo would save it; nothing was saved";

        try
        {
            outcome.Card = mapSaved(dane);
        }
        catch (Exception mapEx) when (mapEx is not OutOfMemoryException)
        {
            logger.LogWarning(mapEx, "Customer {Id} could not be mapped after validateOnly", dane.Id);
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
                PostOffice = p.AdresPodstawowy.Szczegoly.Poczta,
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
            PostOffice = row.PostOffice,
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
            PostOffice = szczegoly == null ? null : SdkMember.Read(() => szczegoly.Poczta, null),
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
    /// Makes <paramref name="value"/> the primary contact of the kind: the contact of that kind that already holds it
    /// (compared by <paramref name="comparison"/>), or a new one. Any other primary contact of the kind becomes secondary
    /// and stays on the card. <paramref name="keepAsSecondary"/>: a value the card holds outside its contacts (the phone in
    /// <c>Podmiot.Telefon</c>); when no contact of the kind holds it and it is not the new value, it is added as a
    /// secondary contact first, so the update does not lose it.
    /// </summary>
    private static void SetPrimaryContact(List<string> errors, string field, Podmiot dane, RodzajKontaktu kind, string value,
        StringComparison comparison, string? keepAsSecondary = null)
    {
        Set(errors, field, () =>
        {
            var ofKind = dane.Kontakty.Where(k => k != null && k.Rodzaj != null && k.Rodzaj.Id == kind.Id).ToList();
            var kindOnCard = ofKind.Select(k => k.Rodzaj).FirstOrDefault() ?? kind;

            if (keepAsSecondary != null && !Same(keepAsSecondary, value, comparison)
                && !ofKind.Any(k => Same(k.Wartosc, keepAsSecondary, comparison)))
            {
                ofKind.Add(AddContact(dane, kindOnCard, keepAsSecondary));
            }

            var target = ofKind.Where(k => k.Podstawowy).FirstOrDefault(k => Same(k.Wartosc, value, comparison))
                         ?? ofKind.FirstOrDefault(k => Same(k.Wartosc, value, comparison))
                         ?? AddContact(dane, kindOnCard, value);

            if (!target.Podstawowy) target.Podstawowy = true;

            // Nexo demotes the other primary contacts of the kind itself; this covers a kind held as another instance.
            foreach (var other in ofKind.Where(k => !ReferenceEquals(k, target) && k.Podstawowy))
            {
                other.Podstawowy = false;
            }
        });
    }

    /// <summary>
    /// The main address. Details current: only the fields sent change. No main address: a new one
    /// (<c>IPodmiot.DodajAdres</c>, country <see cref="CustomerUpdateRules.DefaultCountry"/> unless one is sent). Lines
    /// current (no details, or <c>Adres.LiniowyAktualny</c>): the whole address must be sent
    /// (<see cref="CustomerUpdateRules.AddressRefusal"/>) and replaces it: a street, apartment number or post office the
    /// request does not send is cleared, <c>LiniowyAktualny</c> is set to false, and the lines must then be what Nexo writes
    /// from the new details (<see cref="CustomerUpdateRules.LinesNotRewritten"/>), else the update is refused. Returns how
    /// the card held the address before.
    /// </summary>
    private static CustomerUpdateRules.AddressState ApplyAddress(Uchwyt sfera, IPodmiot podmiot, UpdateAddressRequest request, Panstwo? country,
        List<string> errors)
    {
        var dane = podmiot.Dane;
        var adres = SdkMember.Read(() => dane.AdresPodstawowy, null);
        var state = AddressStateOf(adres);
        var currentLines = adres == null ? null : AddressLines(adres);

        if (CustomerUpdateRules.AddressRefusal(request, state, currentLines) is { } refusal)
        {
            errors.Add(refusal);
            return state;
        }

        if (adres == null)
        {
            var mainType = SdkMember.Read(() => sfera.TypyAdresu().DaneDomyslne.Glowny, null);
            if (mainType == null)
            {
                errors.Add("address: the default main address type is not available in Nexo.");
                return state;
            }

            country ??= FindCountry(sfera, CustomerUpdateRules.DefaultCountry, errors);
            if (country == null) return state;

            Set(errors, "address", () =>
            {
                adres = podmiot.DodajAdres(mainType);
                if (adres != null && dane.AdresPodstawowy == null) dane.AdresPodstawowy = adres;
            });

            if (adres == null)
            {
                if (errors.Count == 0) errors.Add("address: Nexo did not add the main address.");
                return state;
            }
        }

        var address = adres;
        Set(errors, "address", () => address.Szczegoly ??= new AdresSzczegoly());
        var details = SdkMember.Read(() => address.Szczegoly, null);
        if (details == null)
        {
            if (errors.Count == 0) errors.Add("address: Nexo did not keep the address details.");
            return state;
        }

        SetText(errors, "address.street", request.Street, details.Ulica, value => details.Ulica = value);
        SetText(errors, "address.buildingNumber", request.BuildingNumber, details.NrDomu, value => details.NrDomu = value);
        SetText(errors, "address.apartmentNumber", request.ApartmentNumber, details.NrLokalu, value => details.NrLokalu = value);
        SetText(errors, "address.city", request.City, details.Miejscowosc, value => details.Miejscowosc = value);
        SetText(errors, "address.postalCode", request.PostalCode, details.KodPocztowy, value => details.KodPocztowy = value);
        SetText(errors, "address.postOffice", request.PostOffice, details.Poczta, value => details.Poczta = value);

        var replacesLines = state == CustomerUpdateRules.AddressState.Lines;
        if (replacesLines)
        {
            // The request is the whole address: a street (village addresses have none), apartment number or post office it
            // does not send is cleared, so nothing left over from stale details goes into the lines.
            ClearUnsent(errors, "address.street", request.Street, details.Ulica, () => details.Ulica = null);
            ClearUnsent(errors, "address.apartmentNumber", request.ApartmentNumber, details.NrLokalu, () => details.NrLokalu = null);
            ClearUnsent(errors, "address.postOffice", request.PostOffice, details.Poczta, () => details.Poczta = null);

            // The details are now the address: said explicitly, before the country, because setting a Polish country on an
            // address whose lines are current makes Nexo parse the details back from the old lines
            // (AdresPart.PanstwoOfAdresSet → WygenerujSzczegolyZLinii).
            Set(errors, "address", () =>
            {
                if (address.LiniowyAktualny) address.LiniowyAktualny = false;
            });
        }

        if (country != null && SdkMember.Read<int?>(() => address.Panstwo == null ? null : address.Panstwo.Id, null) != country.Id)
        {
            Set(errors, "address.country", () => address.Panstwo = country);
        }

        // Nexo rewrites the lines from the details only while it reconciles them automatically
        // (AdresPart.AutomatyczneUzgadnianieSzczegolowAdresu); a replaced address whose lines still say something else is
        // refused, so the card never keeps details and lines that disagree.
        if (replacesLines && errors.Count == 0
            && CustomerUpdateRules.LinesNotRewritten(PostalLines(details), address.Linia1, address.Linia2, address.Linia3) is { } stale)
        {
            errors.Add(stale);
        }

        return state;
    }

    private static void ClearUnsent(List<string> errors, string field, string? requested, string? current, Action clear)
    {
        if (requested == null && !string.IsNullOrWhiteSpace(current)) Set(errors, field, clear);
    }

    private static MethodInfo? _postalFormatter;

    /// <summary>
    /// The lines Nexo writes from the details: <c>InsERT.Moria.Narzedzia.Klienci.AdresFormatter.NaFormatPocztowy(ulica,
    /// nrDomu, nrLokalu, kodPocztowy, miasto, poczta)</c>, the method <c>AdresPart.WygenerujLinieZeSzczegolow</c> calls.
    /// Through reflection: the bridge does not reference InsERT.Moria.Narzedzia at build time (it is an SDK runtime
    /// dependency). Null when it cannot be found or fails.
    /// </summary>
    private static List<string>? PostalLines(AdresSzczegoly details)
    {
        try
        {
            var formatter = _postalFormatter ??= FindPostalFormatter();
            if (formatter == null) return null;

            var lines = formatter.Invoke(null, new object?[]
            {
                details.Ulica, details.NrDomu, details.NrLokalu, details.KodPocztowy, details.Miejscowosc, details.Poczta,
            }) as IEnumerable<string>;
            return lines?.ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not found, not loadable or failing: the caller refuses the update rather than guess the lines.
            return null;
        }
    }

    private static MethodInfo? FindPostalFormatter()
    {
        const string typeName = "InsERT.Moria.Narzedzia.Klienci.AdresFormatter";
        var type = AppDomain.CurrentDomain.GetAssemblies()
                       .Where(assembly => assembly.GetName().Name == "InsERT.Moria.Narzedzia")
                       .Select(assembly => assembly.GetType(typeName, throwOnError: false))
                       .FirstOrDefault(found => found != null)
                   ?? Type.GetType(typeName + ", InsERT.Moria.Narzedzia", throwOnError: false);
        return type?.GetMethod("NaFormatPocztowy", BindingFlags.Public | BindingFlags.Static, null,
            new[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string) }, null);
    }

    private static CustomerUpdateRules.AddressState AddressStateOf(AdresPodmiotu? adres)
    {
        if (adres == null) return CustomerUpdateRules.AddressState.None;

        var detailsExist = SdkMember.Read(() => adres.Szczegoly, null) != null;
        // Unreadable: treated as lines, the state that refuses a partial update.
        var linesCurrent = SdkMember.Read(() => adres.LiniowyAktualny, true);
        return detailsExist && !linesCurrent ? CustomerUpdateRules.AddressState.Details : CustomerUpdateRules.AddressState.Lines;
    }

    private static string? AddressLines(Adres adres)
    {
        var lines = new[]
            {
                SdkMember.Text(() => adres.Linia1),
                SdkMember.Text(() => adres.Linia2),
                SdkMember.Text(() => adres.Linia3),
            }
            .Where(line => line != null);
        var text = string.Join(", ", lines);
        return text.Length == 0 ? null : text;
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

    private static bool Same(string? stored, string value, StringComparison comparison) =>
        stored != null && string.Equals(stored.Trim(), value.Trim(), comparison);

    /// <summary>
    /// A new secondary contact, as the SDK sample: the entity added first, then kind and value. The kind instance of the
    /// card's own contacts, when it has some, so the SDK's same-kind rules compare one instance.
    /// </summary>
    private static Kontakt AddContact(Podmiot dane, RodzajKontaktu kind, string value)
    {
        var kontakt = new Kontakt();
        dane.Kontakty.Add(kontakt);
        kontakt.Rodzaj = kind;
        kontakt.Wartosc = value;
        return kontakt;
    }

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
            errors.Add($"{field}: Nexo rejected the value ({SdkRejection.Text(ex)}).");
        }
    }
}
