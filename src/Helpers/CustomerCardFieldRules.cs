using System.Globalization;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The contractor card fields that <c>PUT /api/customers/{id}</c> and <c>POST /api/customers</c> write through
/// <see cref="CustomerCardFieldWriter"/>: the main bank account, payment terms, the credit limit and its longest payment
/// term, the VAT settings, the message shown on documents, notes, the one-time and loyalty flags. This class needs no
/// SDK access: the values a request writes, the checks of the request, the checks against what the card holds, the plan
/// for the bank account, and the comparison of the written values with the card before and after <c>Zapisz()</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each field is one <c>Podmiot</c> member of SDK 62.0.0.9537, read from the assembly metadata and the XML documentation
/// next to it: <c>TerminPlatnosciSprzedaz</c> and <c>TerminPlatnosciZakup</c> (int?, days: Nexo's
/// <c>FunkcjaWyznaczaniaTerminuPlatnosci.WyznaczTerminPlatnosciWDniach</c> reads them), <c>LimitKredytuKupieckiego</c>
/// (decimal?, the amount Nexo's credit check takes, <c>SprawdzaczLimitowKredytowych</c>; above 0 it needs
/// <c>WalutaLimitow</c>, <c>BrakWalutyLimituKredytowegoBlad</c>; negative is refused), <c>MaksymalnyTerminPlatnosciKredytu</c>
/// (int?, days, not negative), <c>NIPUE</c> with <c>PodatnikUE</c> (an EU taxpayer needs a VATIN,
/// <c>JestPodatnikiemUEWPowiazaniuZNIPUEBlad</c>), <c>ZawszeStosujNIPUE</c>, <c>VatPodlegaOdliczeniu</c>,
/// <c>ProducentRolny</c> (Nexo refuses it in a product without the feature, <c>VersionRuleBlad</c>),
/// <c>WyswietlajKomunikat</c> and <c>TekstKomunikatu</c>, <c>Uwagi</c> (256 characters), <c>Jednorazowy</c>,
/// <c>UczestnikProgramuLojalnosciowego</c> (setting it makes Nexo add the default loyalty programme,
/// <c>PodmiotBO.UczestnikProgramuLojalnosciowegoOfPodmiotChanged</c>), <c>Rachunki</c> and <c>RachunekPodstawowy</c>.
/// </para>
/// <para>
/// Partial update: a field that is not sent is not touched, and blank text is refused instead of clearing. Nothing here
/// deletes: a new main bank account leaves the previous one on the card.
/// </para>
/// </remarks>
public static class CustomerCardFieldRules
{
    /// <summary>Longest payment term the bridge accepts, in days (Nexo's column is a plain int).</summary>
    public const int MaxTermDays = 999;

    /// <summary>Largest credit limit the bridge accepts.</summary>
    public const decimal MaxCreditLimit = 999_999_999_999.99m;

    /// <summary>Decimal places of a credit limit (Nexo checks the limit against its currency's precision).</summary>
    public const int CreditLimitDecimals = 2;

    /// <summary>Longest message the bridge writes (<c>TekstKomunikatu</c> is nvarchar(max) in Nexo).</summary>
    public const int MaxMessageLength = 2000;

    /// <summary>Longest note (<c>Podmiot.Uwagi</c>, nvarchar(256)).</summary>
    public const int MaxNotesLength = 256;

    /// <summary>Longest VATIN (<c>Podmiot.NIPUE</c>, nvarchar(20)).</summary>
    public const int MaxEuTaxIdLength = 20;

    /// <summary>
    /// The values written (in an expected set: null is not written) or held (in a held set: null is no value). Text is
    /// trimmed; the bank account is its <see cref="BankAccountNumberRules.Key"/>; the VATIN is <see cref="NormalizeVatin"/>.
    /// </summary>
    public sealed class CardFields
    {
        /// <summary>The main bank account (<c>RachunekPodstawowy.Numer</c>).</summary>
        public string? BankAccount { get; set; }

        public int? PaymentTermSales { get; set; }
        public int? PaymentTermPurchase { get; set; }
        public decimal? TradeCreditLimit { get; set; }
        public int? MaxCreditPaymentTerm { get; set; }

        /// <summary>
        /// The currency of the credit limits (<c>WalutaLimitow.Symbol</c>). Expected only when the bridge sets it: a limit
        /// above 0 on a card that has none gets the system currency.
        /// </summary>
        public string? CreditLimitCurrency { get; set; }

        public string? EuTaxId { get; set; }
        public bool? IsEuTaxpayer { get; set; }
        public bool? AlwaysUseEuVat { get; set; }
        public bool? VatDeductible { get; set; }
        public bool? AgriculturalProducer { get; set; }
        public bool? DisplayMessage { get; set; }
        public string? MessageText { get; set; }
        public string? Notes { get; set; }
        public bool? IsOneTime { get; set; }
        public bool? LoyaltyProgramParticipant { get; set; }

        /// <summary>True when any value is set: as an expected set, the request writes a field of this class.</summary>
        public bool Writes => BankAccount != null || PaymentTermSales != null || PaymentTermPurchase != null
                              || TradeCreditLimit != null || MaxCreditPaymentTerm != null || CreditLimitCurrency != null
                              || EuTaxId != null || IsEuTaxpayer != null || AlwaysUseEuVat != null || VatDeductible != null
                              || AgriculturalProducer != null || DisplayMessage != null || MessageText != null
                              || Notes != null || IsOneTime != null || LoyaltyProgramParticipant != null;
    }

    /// <summary>
    /// The fields of a <c>PUT</c> request, checked; every problem goes to <paramref name="errors"/> (one message each).
    /// </summary>
    public static CardFields FromUpdate(UpdateCustomerRequest r, List<string> errors)
    {
        var fields = new CardFields
        {
            BankAccount = BankAccount(r.BankAccount, errors),
            PaymentTermSales = Days(errors, "paymentTermSales", r.PaymentTermSales),
            PaymentTermPurchase = Days(errors, "paymentTermPurchase", r.PaymentTermPurchase),
            TradeCreditLimit = CreditLimit(errors, r.TradeCreditLimit),
            MaxCreditPaymentTerm = Days(errors, "maxCreditPaymentTerm", r.MaxCreditPaymentTerm),
            EuTaxId = ParseVatin(errors, r.EuTaxId),
            IsEuTaxpayer = r.IsEuTaxpayer,
            AlwaysUseEuVat = r.AlwaysUseEuVat,
            VatDeductible = r.VatDeductible,
            AgriculturalProducer = r.AgriculturalProducer,
            DisplayMessage = r.DisplayMessage,
            MessageText = Text(errors, "messageText", r.MessageText, MaxMessageLength),
            Notes = Text(errors, "notes", r.Notes, MaxNotesLength),
            IsOneTime = r.IsOneTime,
            LoyaltyProgramParticipant = r.LoyaltyProgramParticipant,
        };

        // The VATIN makes the card an EU taxpayer, as POST does: false with a VATIN contradicts it.
        if (r.EuTaxId != null && r.IsEuTaxpayer == false)
        {
            errors.Add("isEuTaxpayer: false contradicts euTaxId; a VATIN makes the card an EU taxpayer (Podmiot.PodatnikUE).");
        }

        if (fields.EuTaxId != null) fields.IsEuTaxpayer = true;
        return fields;
    }

    /// <summary>
    /// The fields of a <c>POST</c> request that <see cref="CustomerCreator"/> does not write itself, checked. Its booleans
    /// are not nullable: only a value other than Nexo's default of a new card is written (<c>vatDeductible</c> false, the
    /// others true), as they used to be refused only then.
    /// </summary>
    public static CardFields FromCreate(CreateCustomerRequest r, List<string> errors) => new()
    {
        BankAccount = BankAccount(r.BankAccount, errors),
        PaymentTermSales = Days(errors, "paymentTermSales", r.PaymentTermSales),
        PaymentTermPurchase = Days(errors, "paymentTermPurchase", r.PaymentTermPurchase),
        TradeCreditLimit = CreditLimit(errors, r.TradeCreditLimit),
        MaxCreditPaymentTerm = Days(errors, "maxCreditPaymentTerm", r.MaxCreditPaymentTerm),
        AlwaysUseEuVat = r.AlwaysUseEuVat ? true : null,
        VatDeductible = r.VatDeductible ? null : false,
        AgriculturalProducer = r.AgriculturalProducer ? true : null,
        DisplayMessage = r.DisplayMessage ? true : null,
        MessageText = Text(errors, "messageText", r.MessageText, MaxMessageLength),
        LoyaltyProgramParticipant = r.LoyaltyProgramParticipant ? true : null,
    };

    /// <summary>
    /// The refusals that depend on what the card holds before the change: an EU taxpayer without a VATIN (Nexo refuses
    /// it), the EU taxpayer flag cleared while the card keeps a VATIN (the bridge does not delete the VATIN), the VATIN
    /// always used without a VATIN, a message shown without text. <paramref name="cardVatin"/>,
    /// <paramref name="cardMessageText"/>: the card's <c>NIPUE</c> and <c>TekstKomunikatu</c> (null for a new card).
    /// </summary>
    public static List<string> CardStateRefusals(CardFields fields, string? cardVatin, string? cardMessageText)
    {
        var errors = new List<string>();
        var vatinAfter = fields.EuTaxId ?? (string.IsNullOrWhiteSpace(cardVatin) ? null : cardVatin.Trim());

        if (fields.IsEuTaxpayer == true && vatinAfter == null)
        {
            errors.Add("isEuTaxpayer: Nexo requires a VATIN on an EU taxpayer (JestPodatnikiemUEWPowiazaniuZNIPUEBlad) and the " +
                       "card has none; send euTaxId too.");
        }

        if (fields.IsEuTaxpayer == false && vatinAfter != null)
        {
            errors.Add($"isEuTaxpayer: the card holds VATIN {vatinAfter}, which Nexo ties to the EU taxpayer flag " +
                       "(Podmiot.NIPUE); the bridge does not delete it. Remove the VATIN in Subiekt first.");
        }

        if (fields.AlwaysUseEuVat == true && vatinAfter == null)
        {
            errors.Add("alwaysUseEuVat: the card has no VATIN to use (Podmiot.NIPUE); send euTaxId too.");
        }

        if (fields.DisplayMessage == true && fields.MessageText == null && string.IsNullOrWhiteSpace(cardMessageText))
        {
            errors.Add("displayMessage: the card has no message text (Podmiot.TekstKomunikatu); send messageText too.");
        }

        return errors;
    }

    /// <summary>A bank account of the card as the plan sees it.</summary>
    public sealed record CardAccount(string? Number, bool Active, bool Main);

    /// <summary>What <see cref="PlanBankAccount"/> decided.</summary>
    public enum BankAccountAction
    {
        /// <summary>The main account already has the number: nothing changes (unless <see cref="BankAccountPlan.Reactivate"/>).</summary>
        AlreadyMain,

        /// <summary>Another account of the card has the number: it becomes the main one.</summary>
        MakeMain,

        /// <summary>No account of the card has the number: a new one is added and becomes the main one.</summary>
        Add,
    }

    /// <summary>
    /// The plan for the requested main account. <see cref="Index"/>: the account in the list given (-1 for
    /// <see cref="BankAccountAction.Add"/>); <see cref="Reactivate"/>: that account is inactive and is made active;
    /// <see cref="Refusal"/>: why the account cannot be added (nothing may be written), else null.
    /// </summary>
    public sealed record BankAccountPlan(BankAccountAction Action, int Index, bool Reactivate, string? Refusal = null);

    /// <summary>
    /// How the requested number becomes the card's main account, without deleting or deactivating anything: the main
    /// account when it has the number, else an active account with it, else an inactive one (made active), else a new
    /// account. Numbers compare by <see cref="BankAccountNumberRules.Key"/>. Nexo refuses two active accounts with one
    /// number on a card (<c>BrakUnikalnosciNumeruRachunkuBlad</c>), so an existing account is never added again.
    /// Refused: adding a second account to a card whose only account is not the main one. Nexo's
    /// <c>RachunekBankowyPart.RachunekOfWlascicielAdded</c> (SDK 62.0.0.9537, IL) reads the main account's <c>Aktywny</c>
    /// when a card reaches two accounts, without a null check.
    /// </summary>
    public static BankAccountPlan PlanBankAccount(string number, IReadOnlyList<CardAccount> accounts)
    {
        var key = BankAccountNumberRules.Key(number);
        var matches = Enumerable.Range(0, accounts.Count)
            .Where(i => key != null && BankAccountNumberRules.Key(accounts[i].Number) == key)
            .ToList();

        foreach (var i in matches.Where(i => accounts[i].Main))
        {
            return new BankAccountPlan(BankAccountAction.AlreadyMain, i, !accounts[i].Active);
        }

        foreach (var i in matches.Where(i => accounts[i].Active))
        {
            return new BankAccountPlan(BankAccountAction.MakeMain, i, false);
        }

        if (matches.Count > 0) return new BankAccountPlan(BankAccountAction.MakeMain, matches[0], true);

        if (accounts.Count == 1 && !accounts[0].Main)
        {
            var only = BankAccountNumberRules.Key(accounts[0].Number) ?? "without a number";
            return new BankAccountPlan(BankAccountAction.Add, -1, false,
                $"bankAccount: the card's only bank account ({only}) is not its main account, and Nexo fails when a second " +
                "account is added to such a card (RachunekBankowyPart.RachunekOfWlascicielAdded). Send that account's number " +
                "first to make it the main one, or set the main account in Subiekt; nothing was saved.");
        }

        return new BankAccountPlan(BankAccountAction.Add, -1, false);
    }

    /// <summary>
    /// The written fields (non-null in <paramref name="expected"/>) whose value differs from <paramref name="held"/>.
    /// Text compares trimmed and case-sensitive, the VATIN and the bank account by their keys, the currency symbol
    /// case-insensitive.
    /// </summary>
    public static List<CustomerUpdateRules.Mismatch> Mismatches(CardFields expected, CardFields held)
    {
        var mismatches = new List<CustomerUpdateRules.Mismatch>();

        void Value<T>(string field, T? want, T? have, Func<T, string> format) where T : struct
        {
            if (want is { } w && !Equals(have, w))
            {
                mismatches.Add(new CustomerUpdateRules.Mismatch(field, format(w), have is { } h ? format(h) : "no value"));
            }
        }

        void Text(string field, string? want, string? have, StringComparison comparison = StringComparison.Ordinal)
        {
            if (want == null) return;
            var wanted = ComparableText(want);
            var current = string.IsNullOrWhiteSpace(have) ? null : ComparableText(have);
            if (!string.Equals(wanted, current, comparison))
            {
                mismatches.Add(new CustomerUpdateRules.Mismatch(field, Quote(wanted), current == null ? "no value" : Quote(current)));
            }
        }

        Text("bankAccount", BankAccountNumberRules.Key(expected.BankAccount), BankAccountNumberRules.Key(held.BankAccount));
        Value("paymentTermSales", expected.PaymentTermSales, held.PaymentTermSales, Days);
        Value("paymentTermPurchase", expected.PaymentTermPurchase, held.PaymentTermPurchase, Days);
        Value("tradeCreditLimit", expected.TradeCreditLimit, held.TradeCreditLimit, Amount);
        Value("maxCreditPaymentTerm", expected.MaxCreditPaymentTerm, held.MaxCreditPaymentTerm, Days);
        Text("tradeCreditLimit (currency)", expected.CreditLimitCurrency, held.CreditLimitCurrency, StringComparison.OrdinalIgnoreCase);
        Text("euTaxId", NormalizeVatin(expected.EuTaxId), NormalizeVatin(held.EuTaxId));
        Value("isEuTaxpayer", expected.IsEuTaxpayer, held.IsEuTaxpayer, Bool);
        Value("alwaysUseEuVat", expected.AlwaysUseEuVat, held.AlwaysUseEuVat, Bool);
        Value("vatDeductible", expected.VatDeductible, held.VatDeductible, Bool);
        Value("agriculturalProducer", expected.AgriculturalProducer, held.AgriculturalProducer, Bool);
        Text("messageText", expected.MessageText, held.MessageText);
        Value("displayMessage", expected.DisplayMessage, held.DisplayMessage, Bool);
        Text("notes", expected.Notes, held.Notes);
        Value("isOneTime", expected.IsOneTime, held.IsOneTime, Bool);
        Value("loyaltyProgramParticipant", expected.LoyaltyProgramParticipant, held.LoyaltyProgramParticipant, Bool);

        return mismatches;
    }

    /// <summary>
    /// Text as the read-back compares it: trimmed, with Windows ("\r\n") and old Mac ("\r") line ends as "\n". Nexo's
    /// multi-line fields (<c>TekstKomunikatu</c>, <c>Uwagi</c>) may come back with other line ends than were sent.
    /// </summary>
    public static string ComparableText(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    /// <summary>
    /// A VATIN as the card gets it and as it is compared: letters and digits only, upper case ("de 123 456 789" →
    /// "DE123456789"). Null when nothing is left.
    /// </summary>
    public static string? NormalizeVatin(string? vatin)
    {
        if (vatin == null) return null;
        var key = new string(vatin.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return key.Length == 0 ? null : key;
    }

    private static string? BankAccount(string? raw, List<string> errors)
    {
        var parsed = BankAccountNumberRules.Parse(raw);
        if (parsed.Error != null) errors.Add(parsed.Error);
        return parsed.Number;
    }

    private static int? Days(List<string> errors, string field, int? days)
    {
        if (days is { } value && (value < 0 || value > MaxTermDays))
        {
            errors.Add($"{field}: from 0 to {MaxTermDays} days.");
            return null;
        }

        return days;
    }

    private static decimal? CreditLimit(List<string> errors, decimal? limit)
    {
        if (limit is not { } value) return null;

        if (value < 0 || value > MaxCreditLimit)
        {
            errors.Add($"tradeCreditLimit: from 0 to {Amount(MaxCreditLimit)}.");
            return null;
        }

        if (decimal.Round(value, CreditLimitDecimals) != value)
        {
            errors.Add($"tradeCreditLimit: at most {CreditLimitDecimals} decimal places.");
            return null;
        }

        return value;
    }

    /// <summary>
    /// The VATIN of <c>euTaxId</c> as the card gets it (<see cref="NormalizeVatin"/>), or null with the refusal in
    /// <paramref name="errors"/>: blank, other characters than letters, digits, spaces, '-' and '.', no country letters in
    /// front, more than <see cref="MaxEuTaxIdLength"/> letters and digits. Shared by <c>PUT</c> and <c>POST</c>.
    /// </summary>
    public static string? ParseVatin(List<string> errors, string? raw)
    {
        if (raw == null) return null;

        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            errors.Add("euTaxId: must not be blank; omit it when there is no VATIN to set.");
            return null;
        }

        if (trimmed.Any(c => !char.IsAsciiLetterOrDigit(c) && c != ' ' && c != '-' && c != '.'))
        {
            errors.Add($"euTaxId: only letters, digits, spaces, '-' and '.' are allowed (\"{trimmed}\").");
            return null;
        }

        var vatin = NormalizeVatin(trimmed)!;
        if (vatin.Length < 4 || !char.IsAsciiLetterUpper(vatin[0]) || !char.IsAsciiLetterUpper(vatin[1]))
        {
            errors.Add($"euTaxId: a VATIN starts with the two letters of its country (\"{trimmed}\").");
            return null;
        }

        if (vatin.Length > MaxEuTaxIdLength)
        {
            errors.Add($"euTaxId: at most {MaxEuTaxIdLength} letters and digits.");
            return null;
        }

        return vatin;
    }

    private static string? Text(List<string> errors, string field, string? value, int maxLength)
    {
        if (value == null) return null;

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            errors.Add($"{field}: must not be blank; omit it to keep the current value.");
            return null;
        }

        if (trimmed.Length > maxLength)
        {
            errors.Add($"{field}: at most {maxLength} characters.");
            return null;
        }

        return trimmed;
    }

    private static string Days(int days) => days.ToString(CultureInfo.InvariantCulture);

    private static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Quote(string value) => $"\"{value}\"";
}
