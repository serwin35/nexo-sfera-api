using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using InsERT.Moria.Waluty;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed write of the <see cref="CustomerCardFieldRules"/> fields on an open contractor card (<c>IPodmiot.Dane</c>), shared
/// by <see cref="CustomerUpdater"/> and <see cref="CustomerCreator"/>; the card as it holds them before <c>Zapisz()</c>
/// (<see cref="Held"/>) and as Nexo saved them, read in SQL (<see cref="Saved"/>). Must run on the SDK thread. Nothing here
/// saves: the caller compares, then saves or disposes the business object, which discards the changes.
/// </summary>
/// <remarks>
/// <para>
/// A value equal to the card's is not set again. Setters that Nexo refuses (an exception: a bad argument, a rule, a missing
/// right such as <c>KlienciCheckPoints</c> on the credit limit, <c>PodmiotBO.LimitKredytuKupieckiegoOfPodmiotChanging</c>)
/// become one message per field.
/// </para>
/// <para>
/// The main bank account follows Nexo's own code (SDK 62.0.0.9537, read from IL): a new account is added the way
/// <c>PodmiotBO.DodajRachunekBankowy</c> adds one (a new <c>RachunekBankowy</c> added to <c>Podmiot.Rachunki</c>, then
/// <c>Aktywny</c> true, <c>Numer</c>, <c>Waluta</c> the system currency, <c>IParametryWalut.WalutaSystemowa</c>), and becomes
/// the main one through <c>Podmiot.RachunekPodstawowy</c>, which Nexo sets the same way for a card's first account
/// (<c>RachunekBankowyPart.RachunekOfWlascicielAdded</c>). Nexo makes a new main account active itself
/// (<c>WlascicielPodstawowegoOfRachunekBankowySetting</c>). <c>DodajRachunekBankowy</c> also names the account after the bank
/// from InsERT's bank directory (<c>IDaneBankowJORG</c>, internal to the SDK); the bridge leaves the name empty, which Nexo
/// allows on a contractor's account (<c>WalidujNazweRachunku</c> requires it only for the own company). No account is
/// removed or deactivated: the previous main account stays on the card. Nexo checks whether another contractor holds the
/// number on an active account (<c>PodmiotPart.WalidujIstnienieRachunkuBankowegoUInnegoKlienta</c>,
/// <c>IstniejeRachunekOTymSamymNumerzeBlad</c>, naming those contractors); whether that blocks the save is not verified
/// against a database. If it does, Nexo's message is the 400; <c>validateOnly</c> lists Nexo's messages without saving.
/// </para>
/// </remarks>
public static class CustomerCardFieldWriter
{
    /// <summary>
    /// Writes <paramref name="fields"/> onto <paramref name="dane"/>. Returns the symbol of the credit-limit currency the
    /// bridge set (a limit above 0 on a card without <c>WalutaLimitow</c> gets the system currency), else null.
    /// </summary>
    public static string? Apply(Uchwyt sfera, Podmiot dane, CustomerCardFieldRules.CardFields fields, List<string> errors)
    {
        Waluta? systemCurrency = null;
        var systemCurrencyRead = false;
        Waluta? SystemCurrency()
        {
            if (systemCurrencyRead) return systemCurrency;
            systemCurrencyRead = true;
            systemCurrency = SdkMember.Read(() => sfera.PodajObiektTypu<IParametryWalut>().WalutaSystemowa, null);
            return systemCurrency;
        }

        // The VATIN first, with the EU taxpayer flag it needs (as POST /api/customers writes it).
        if (fields.EuTaxId is { } vatin && CustomerCardFieldRules.NormalizeVatin(dane.NIPUE) != vatin)
        {
            Set(errors, "euTaxId", () =>
            {
                if (!dane.PodatnikUE) dane.PodatnikUE = true;
                dane.NIPUE = vatin;
            });
        }

        if (fields.IsEuTaxpayer is { } euTaxpayer && dane.PodatnikUE != euTaxpayer) Set(errors, "isEuTaxpayer", () => dane.PodatnikUE = euTaxpayer);
        if (fields.AlwaysUseEuVat is { } alwaysEuVat && dane.ZawszeStosujNIPUE != alwaysEuVat) Set(errors, "alwaysUseEuVat", () => dane.ZawszeStosujNIPUE = alwaysEuVat);
        if (fields.VatDeductible is { } deductible && dane.VatPodlegaOdliczeniu != deductible) Set(errors, "vatDeductible", () => dane.VatPodlegaOdliczeniu = deductible);
        if (fields.AgriculturalProducer is { } farmer && dane.ProducentRolny != farmer) Set(errors, "agriculturalProducer", () => dane.ProducentRolny = farmer);

        if (fields.PaymentTermSales is { } sales && dane.TerminPlatnosciSprzedaz != sales) Set(errors, "paymentTermSales", () => dane.TerminPlatnosciSprzedaz = sales);
        if (fields.PaymentTermPurchase is { } purchase && dane.TerminPlatnosciZakup != purchase) Set(errors, "paymentTermPurchase", () => dane.TerminPlatnosciZakup = purchase);
        if (fields.MaxCreditPaymentTerm is { } maxTerm && dane.MaksymalnyTerminPlatnosciKredytu != maxTerm)
        {
            Set(errors, "maxCreditPaymentTerm", () => dane.MaksymalnyTerminPlatnosciKredytu = maxTerm);
        }

        string? currencySet = null;
        if (fields.TradeCreditLimit is { } limit)
        {
            // A limit above 0 needs the limits' currency (PodmiotPart.WalutaLimitowOfPodmiotValidating).
            if (limit > 0 && SdkMember.Read(() => dane.WalutaLimitow, null) == null)
            {
                var currency = SystemCurrency();
                if (currency == null)
                {
                    errors.Add("tradeCreditLimit: the card has no currency for its credit limits and the system currency " +
                               "(IParametryWalut.WalutaSystemowa) is not available in Nexo.");
                }
                else
                {
                    Set(errors, "tradeCreditLimit", () => dane.WalutaLimitow = currency);
                    currencySet = currency.Symbol;
                }
            }

            if (dane.LimitKredytuKupieckiego != limit) Set(errors, "tradeCreditLimit", () => dane.LimitKredytuKupieckiego = limit);
        }

        // The text before the flag that shows it.
        if (fields.MessageText is { } text && dane.TekstKomunikatu != text) Set(errors, "messageText", () => dane.TekstKomunikatu = text);
        if (fields.DisplayMessage is { } display && dane.WyswietlajKomunikat != display) Set(errors, "displayMessage", () => dane.WyswietlajKomunikat = display);
        if (fields.Notes is { } notes && dane.Uwagi != notes) Set(errors, "notes", () => dane.Uwagi = notes);
        if (fields.IsOneTime is { } oneTime && dane.Jednorazowy != oneTime) Set(errors, "isOneTime", () => dane.Jednorazowy = oneTime);
        if (fields.LoyaltyProgramParticipant is { } loyalty && dane.UczestnikProgramuLojalnosciowego != loyalty)
        {
            Set(errors, "loyaltyProgramParticipant", () => dane.UczestnikProgramuLojalnosciowego = loyalty);
        }

        if (fields.BankAccount is { } number) ApplyBankAccount(dane, number, SystemCurrency, errors);

        return currencySet;
    }

    /// <summary>The fields as the open card holds them before <c>Zapisz()</c>; the bank account only when the main one is active.</summary>
    public static CustomerCardFieldRules.CardFields Held(Podmiot dane)
    {
        var main = SdkMember.Read(() => dane.RachunekPodstawowy, null);
        return new CustomerCardFieldRules.CardFields
        {
            BankAccount = main == null ? null : SdkMember.Read(() => main.Aktywny ? main.Numer : null, null),
            PaymentTermSales = SdkMember.Read(() => dane.TerminPlatnosciSprzedaz, null),
            PaymentTermPurchase = SdkMember.Read(() => dane.TerminPlatnosciZakup, null),
            TradeCreditLimit = SdkMember.Read(() => dane.LimitKredytuKupieckiego, null),
            MaxCreditPaymentTerm = SdkMember.Read(() => dane.MaksymalnyTerminPlatnosciKredytu, null),
            CreditLimitCurrency = SdkMember.Read(() => dane.WalutaLimitow == null ? null : dane.WalutaLimitow.Symbol, null),
            EuTaxId = SdkMember.Read(() => dane.NIPUE, null),
            IsEuTaxpayer = SdkMember.Read<bool?>(() => dane.PodatnikUE, null),
            AlwaysUseEuVat = SdkMember.Read<bool?>(() => dane.ZawszeStosujNIPUE, null),
            VatDeductible = SdkMember.Read<bool?>(() => dane.VatPodlegaOdliczeniu, null),
            AgriculturalProducer = SdkMember.Read<bool?>(() => dane.ProducentRolny, null),
            DisplayMessage = SdkMember.Read<bool?>(() => dane.WyswietlajKomunikat, null),
            MessageText = SdkMember.Read(() => dane.TekstKomunikatu, null),
            Notes = SdkMember.Read(() => dane.Uwagi, null),
            IsOneTime = SdkMember.Read<bool?>(() => dane.Jednorazowy, null),
            LoyaltyProgramParticipant = SdkMember.Read<bool?>(() => dane.UczestnikProgramuLojalnosciowego, null),
        };
    }

    /// <summary>
    /// The fields of a saved card, read in SQL (a projection, not the entity the save just wrote); the bank account only
    /// when the main one is active. Empty when there is no such card.
    /// </summary>
    public static CustomerCardFieldRules.CardFields Saved(Uchwyt sfera, int customerId)
    {
        var row = sfera.Podmioty().Dane.Wszystkie()
            .Where(p => p.Id == customerId)
            .Select(p => new
            {
                MainAccount = p.RachunekPodstawowy.Numer,
                MainAccountActive = (bool?)p.RachunekPodstawowy.Aktywny,
                p.TerminPlatnosciSprzedaz,
                p.TerminPlatnosciZakup,
                p.LimitKredytuKupieckiego,
                p.MaksymalnyTerminPlatnosciKredytu,
                CreditLimitCurrency = p.WalutaLimitow.Symbol,
                p.NIPUE,
                p.PodatnikUE,
                p.ZawszeStosujNIPUE,
                p.VatPodlegaOdliczeniu,
                p.ProducentRolny,
                p.WyswietlajKomunikat,
                p.TekstKomunikatu,
                p.Uwagi,
                p.Jednorazowy,
                p.UczestnikProgramuLojalnosciowego,
            })
            .FirstOrDefault();

        if (row == null) return new CustomerCardFieldRules.CardFields();

        return new CustomerCardFieldRules.CardFields
        {
            BankAccount = row.MainAccountActive == true ? row.MainAccount : null,
            PaymentTermSales = row.TerminPlatnosciSprzedaz,
            PaymentTermPurchase = row.TerminPlatnosciZakup,
            TradeCreditLimit = row.LimitKredytuKupieckiego,
            MaxCreditPaymentTerm = row.MaksymalnyTerminPlatnosciKredytu,
            CreditLimitCurrency = row.CreditLimitCurrency,
            EuTaxId = row.NIPUE,
            IsEuTaxpayer = row.PodatnikUE,
            AlwaysUseEuVat = row.ZawszeStosujNIPUE,
            VatDeductible = row.VatPodlegaOdliczeniu,
            AgriculturalProducer = row.ProducentRolny,
            DisplayMessage = row.WyswietlajKomunikat,
            MessageText = row.TekstKomunikatu,
            Notes = row.Uwagi,
            IsOneTime = row.Jednorazowy,
            LoyaltyProgramParticipant = row.UczestnikProgramuLojalnosciowego,
        };
    }

    /// <summary>
    /// Makes <paramref name="number"/> the card's main account (<see cref="CustomerCardFieldRules.PlanBankAccount"/>): the
    /// account that has it, made active when it is not, or a new one added as <c>PodmiotBO.DodajRachunekBankowy</c> does.
    /// </summary>
    private static void ApplyBankAccount(Podmiot dane, string number, Func<Waluta?> systemCurrency, List<string> errors)
    {
        var accounts = SdkMember.Read(() => dane.Rachunki.Where(r => r != null).ToList(), null);
        if (accounts == null)
        {
            errors.Add("bankAccount: the card's bank accounts (Podmiot.Rachunki) could not be read; nothing was saved.");
            return;
        }

        var main = SdkMember.Read(() => dane.RachunekPodstawowy, null);
        var plan = CustomerCardFieldRules.PlanBankAccount(number, accounts
            .Select(a => new CustomerCardFieldRules.CardAccount(
                SdkMember.Read(() => a.Numer, null), SdkMember.Read(() => a.Aktywny, false), ReferenceEquals(a, main)))
            .ToList());

        RachunekBankowy? target = null;
        if (plan.Action == CustomerCardFieldRules.BankAccountAction.Add)
        {
            var currency = systemCurrency();
            if (currency == null)
            {
                errors.Add("bankAccount: the system currency (IParametryWalut.WalutaSystemowa), which a new account gets, is not " +
                           "available in Nexo.");
                return;
            }

            Set(errors, "bankAccount", () =>
            {
                var account = new RachunekBankowy();
                dane.Rachunki.Add(account);
                account.Aktywny = true;
                account.Numer = number;
                account.Waluta = currency;
                target = account;
            });
        }
        else
        {
            var existing = accounts[plan.Index];
            if (plan.Reactivate) Set(errors, "bankAccount", () => existing.Aktywny = true);
            target = existing;
        }

        if (target == null)
        {
            if (errors.Count == 0) errors.Add("bankAccount: Nexo did not add the account.");
            return;
        }

        var chosen = target;
        if (!ReferenceEquals(SdkMember.Read(() => dane.RachunekPodstawowy, null), chosen))
        {
            Set(errors, "bankAccount", () => dane.RachunekPodstawowy = chosen);
        }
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
