using InsERT.Moria.Bank;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The checks and names of a transfer between a main bank account and its VAT account that need no open Nexo:
/// <c>POST /api/payments/bank/vat-transfers</c> and <c>GET /api/payments/bank/vat-account</c>.
/// </summary>
/// <remarks>
/// <para>
/// Every refusal has a stable code; clients act on it, so do not change one.
/// </para>
/// <para>
/// <c>OperacjaBankowa.TypTransferuVAT</c> says on which account an operation stands, not which way the money went (IL of SDK
/// 63.0.0.9652): Nexo gives the operation on the main account <c>TransferZRRNaVAT</c> and the one on the VAT account
/// <c>TransferZVATNaRR</c> in both directions (<c>OperacjaBankowaBO.UtworzPowiazanaOperacjeBankowaNaKwoteVAT</c>,
/// <c>WypelnijNaPodstawie</c>) and refuses the other way round
/// (<c>RachunekBankowyOperacjiBankowejMusiBycRachunkiemVATBlad</c>, <c>…NieMozeBycRachunkiemVATBlad</c>). The direction is
/// <c>Wplyw</c>. Hence the names <see cref="MainAccountSide"/> and <see cref="VatAccountSide"/>.
/// </para>
/// </remarks>
public static class VatTransferRules
{
    public const string TransfersPath = "/api/payments/bank/vat-transfers";
    public const string VatAccountPath = "/api/payments/bank/vat-account";

    /// <summary>Capabilities → <c>bankVatTransfers</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { TransfersPath, VatAccountPath };

    public const string ToVat = "to_vat";
    public const string FromVat = "from_vat";

    /// <summary>A field of the request or a query parameter is missing or wrong.</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>The company has no bank account with the id.</summary>
    public const string BankAccountNotFound = "bank_account_not_found";

    /// <summary>The account is a VAT account itself, or it or its VAT account takes no operations.</summary>
    public const string BankAccountUnusable = "bank_account_unusable";

    /// <summary>Nexo links no VAT account to the account.</summary>
    public const string VatAccountMissing = "vat_account_missing";

    /// <summary>The company's parameter makes Nexo add VAT transfers itself, so the bridge adds none.</summary>
    public const string CreatedByNexo = "vat_transfers_created_by_nexo";

    /// <summary>Nexo refused an operation; its reasons are in <c>errors</c>.</summary>
    public const string RefusedByNexo = "refused_by_nexo";

    /// <summary><see cref="TransferTypeName"/> of the operation on the main account.</summary>
    public const string MainAccountSide = "main_account_side";

    /// <summary><see cref="TransferTypeName"/> of the operation on the VAT account.</summary>
    public const string VatAccountSide = "vat_account_side";

    private const int MaxTitle = 500;

    /// <summary><c>OperacjaBankowa.TNR</c> is <c>nvarchar(100)</c>.</summary>
    private const int MaxReference = 100;

    private const string Fields = "direction, amount, paymentDate, title, externalReference, bankAccountId, dryRun";

    /// <summary>A main account and the VAT account linked to it, as Nexo holds them.</summary>
    public sealed record AccountFacts(
        int Id, string? Name, bool Active, bool ManualOperations, bool IsVatAccount, VatAccountFacts? VatAccount);

    /// <summary>The VAT account of <see cref="AccountFacts"/>.</summary>
    public sealed record VatAccountFacts(int Id, string? Name, string? Number, bool Active, bool ManualOperations);

    /// <summary>A refusal: its stable code and what is wrong.</summary>
    public sealed record Refusal(string Code, string Error);

    /// <summary>What is wrong with the request itself, one message per field.</summary>
    public static List<string> CheckRequest(CreateVatTransferRequest request)
    {
        var errors = (request.UnknownFields?.Keys ?? Enumerable.Empty<string>())
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => $"{name}: not applied by this endpoint (fields: {Fields}).")
            .ToList();

        if (request.Direction is not (ToVat or FromVat)) errors.Add($"direction: required, {ToVat} or {FromVat}.");

        if (request.Amount is not decimal amount) errors.Add("amount: required.");
        else if (amount <= 0) errors.Add("amount: must be greater than 0.");
        else if (!BankSettlementRules.IsMoney(amount)) errors.Add("amount: at most 2 decimal places.");

        if (request.PaymentDate == null) errors.Add("paymentDate: required.");
        if (request.BankAccountId is not > 0) errors.Add("bankAccountId: required, the main bank account.");
        if (request.Title != null && string.IsNullOrWhiteSpace(request.Title)) errors.Add("title: must not be blank; leave it out instead.");
        if (request.Title?.Length > MaxTitle) errors.Add($"title: at most {MaxTitle} characters.");

        if (request.ExternalReference == null)
        {
            errors.Add("externalReference: required; it keeps a repeated request from moving the money twice.");
        }
        else if (request.ExternalReference.Length > MaxReference)
        {
            errors.Add($"externalReference: at most {MaxReference} characters.");
        }

        BankSettlementRules.CheckReference(request.ExternalReference, errors);
        return errors;
    }

    /// <summary>What is wrong with the query of <c>vat-account</c>, one message per parameter.</summary>
    public static List<string> CheckQuery(int? bankAccountId, DateTime? dateFrom)
    {
        var errors = new List<string>();
        if (bankAccountId is not > 0) errors.Add("bankAccountId: required, the main bank account.");
        if (dateFrom == null) errors.Add("dateFrom: required.");
        return errors;
    }

    /// <summary>
    /// Why the account <paramref name="id"/> has no VAT account to read, or, with <paramref name="toWrite"/>, none to move
    /// money to or from; null when it has. <paramref name="account"/>: null when the company has no such account.
    /// </summary>
    public static Refusal? CheckAccount(int id, AccountFacts? account, bool toWrite)
    {
        if (account == null)
        {
            return new Refusal(BankAccountNotFound, $"bankAccountId: the company has no bank account {id}.");
        }

        if (account.IsVatAccount)
        {
            return new Refusal(BankAccountUnusable,
                $"bankAccountId: {id} ({account.Name}) is a VAT account; send the main account it belongs to.");
        }

        if (account.VatAccount is not { } vat)
        {
            return new Refusal(VatAccountMissing, $"bankAccountId: bank account {id} ({account.Name}) has no VAT account in Nexo.");
        }

        if (!toWrite) return null;

        return Unusable(account.Id, account.Name, account.Active, account.ManualOperations)
               ?? Unusable(vat.Id, vat.Name, vat.Active, vat.ManualOperations);
    }

    /// <summary>
    /// Refuses a transfer unless the company's parameter is <c>NieTworzOperacjiBankowej</c>. Otherwise Nexo adds the
    /// transfers of a split payment itself, and one from the bridge would be a second one. <c>Pytaj</c> ("ask") counts as
    /// on: there is nobody to ask behind the bridge, and Nexo then creates them.
    /// </summary>
    public static Refusal? CheckParameter(byte parameter) =>
        parameter == (byte)TworzOperacjeBankowaNaWartoscVATDlaPP.NieTworzOperacjiBankowej
            ? null
            : new Refusal(CreatedByNexo,
                "Nexo creates the VAT transfers of split payments itself (bank parameters, bank operation for the VAT amount: " +
                $"{ParameterName(parameter)}); set the parameter to no in Subiekt first.");

    /// <summary><c>TworzOperacjeBankowaNaWartoscVATDlaPP</c> as <c>off</c>, <c>on</c> or <c>ask</c>; an unknown value as its number.</summary>
    public static string ParameterName(byte parameter) => (TworzOperacjeBankowaNaWartoscVATDlaPP)parameter switch
    {
        TworzOperacjeBankowaNaWartoscVATDlaPP.NieTworzOperacjiBankowej => "off",
        TworzOperacjeBankowaNaWartoscVATDlaPP.TworzOperacjeBankowa => "on",
        TworzOperacjeBankowaNaWartoscVATDlaPP.Pytaj => "ask",
        _ => parameter.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// <c>TypTransferuVAT</c> by the side it marks: <see cref="MainAccountSide"/>, <see cref="VatAccountSide"/> or
    /// <c>own_transfer</c> (<c>PrzekazanieWlasne</c>: an operation between two main accounts, whose VAT transfers are
    /// operations of their own); an unknown value as its number, null for an operation that is no VAT transfer.
    /// </summary>
    public static string? TransferTypeName(byte? type) => (TypTransferuVAT?)type switch
    {
        null => null,
        TypTransferuVAT.TransferZRRNaVAT => MainAccountSide,
        TypTransferuVAT.TransferZVATNaRR => VatAccountSide,
        TypTransferuVAT.PrzekazanieWlasne => "own_transfer",
        _ => type!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>The direction of an operation on the VAT account: <paramref name="income"/> is its <c>Wplyw</c>.</summary>
    public static string DirectionOfVatOperation(bool income) => income ? ToVat : FromVat;

    private static Refusal? Unusable(int id, string? name, bool active, bool manualOperations)
    {
        if (!active) return new Refusal(BankAccountUnusable, $"bank account {id} ({name}) is inactive.");
        return manualOperations
            ? null
            : new Refusal(BankAccountUnusable, $"bank account {id} ({name}) takes operations only from a statement import.");
    }
}
