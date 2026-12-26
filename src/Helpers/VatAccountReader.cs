using InsERT.Moria.Bank;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed read of the VAT account linked to a main bank account (<c>GET /api/payments/bank/vat-account</c>), and the reads
/// <see cref="VatTransferWriter"/> needs before it writes: the account and the company's parameter.
/// </summary>
/// <remarks>
/// <para>
/// The balance is Nexo's own sum (<c>FinanseUtils.WyliczSaldoRachunku</c>, IL of SDK 63.0.0.9652, what
/// <c>OperacjaBankowaBO.WalidujSaldoRachunkuVAT</c> warns by): the operations of the account that are reconciled
/// (<c>Status</c> is not <c>Nieuzgodniona</c>), <c>Wplyw</c> plus, the others minus, by <c>Data</c>. An account has no opening
/// balance. Nexo also filters by currency; an operation takes that of its account (<c>RachunekOfOperacjaBankowaSet</c>).
/// </para>
/// <para>Must run on the SDK thread. A failed read throws, it never comes back as 0 or an empty list.</para>
/// </remarks>
public static class VatAccountReader
{
    /// <summary><c>StatusOperacjiBankowej.Nieuzgodniona</c>: the operation is not in the balance.</summary>
    private const byte Unreconciled = (byte)StatusOperacjiBankowej.Nieuzgodniona;

    /// <summary>The own bank account <paramref name="id"/> with its VAT account; null when the company has no such account.</summary>
    public static VatTransferRules.AccountFacts? FindAccount(Uchwyt sfera, int id) =>
        Accounts(BankAccountReader.Own(sfera).Where(r => r.Id == id))
            .ToList()
            .Select(r => new VatTransferRules.AccountFacts(
                r.Id, r.Name, r.Active, r.ManualOperations, r.IsVatAccount,
                r.VatId is int vatId
                    ? new VatTransferRules.VatAccountFacts(vatId, r.VatName, r.VatNumber, r.VatActive == true, r.VatManualOperations == true)
                    : null))
            .FirstOrDefault();

    /// <summary>
    /// The company's <c>TworzOperacjeBankowaNaWartoscVATDlaPP</c>, straight from the database. Not
    /// <c>IParametryBankowosci.TworzOperacjeBankowaNaWartoscVATDlaPP</c>: Nexo serves that from a cache of up to 5 minutes
    /// (<c>ParametryBankowosci.GetEntity</c>), so a change made in Subiekt would show late.
    /// </summary>
    public static byte ReadParameter(Uchwyt sfera) =>
        sfera.ParametryBankowosci().Dane.Wszystkie().Select(p => p.TworzOperacjeBankowaNaWartoscVATDlaPP).ToList().Single();

    /// <summary>
    /// The VAT account of <paramref name="account"/>, whose <see cref="VatTransferRules.AccountFacts.VatAccount"/> is there:
    /// everything dated <paramref name="dateFrom"/> or later, and the balance before that day and in total.
    /// </summary>
    public static VatAccountDto Read(Uchwyt sfera, VatTransferRules.AccountFacts account, DateTime dateFrom)
    {
        var vat = account.VatAccount!;
        var from = dateFrom.Date;
        var all = sfera.OperacjeBankowe().Dane.Wszystkie();
        var before = BalanceBefore(all, vat.Id, from);
        var operations = Operations(all, vat.Id, from);

        return new VatAccountDto
        {
            BankAccountId = account.Id,
            VatAccountId = vat.Id,
            VatAccountName = vat.Name,
            VatAccountNumber = vat.Number,
            AutomaticVatTransfers = VatTransferRules.ParameterName(ReadParameter(sfera)),
            DateFrom = from,
            BalanceBefore = before,
            Balance = before + Change(operations),
            Operations = operations,
        };
    }

    /// <summary>What <paramref name="operations"/> add to the balance: the reconciled ones, <c>to_vat</c> plus, <c>from_vat</c> minus.</summary>
    public static decimal Change(IEnumerable<VatAccountOperationDto> operations) =>
        operations.Where(o => o.Reconciled).Sum(o => o.Direction == VatTransferRules.ToVat ? o.Amount : -o.Amount);

    /// <summary>The balance of the account <paramref name="vatAccountId"/> before <paramref name="from"/>; 0 without operations.</summary>
    public static decimal BalanceBefore(IQueryable<OperacjaBankowa> operations, int vatAccountId, DateTime from) =>
        operations
            .Where(o => o.Rachunek.Id == vatAccountId && o.Data < from && o.Status != Unreconciled)
            .Sum(o => (decimal?)(o.Wplyw ? o.Kwota : -o.Kwota)) ?? 0m;

    /// <summary>
    /// The operations of the account <paramref name="vatAccountId"/> dated <paramref name="from"/> or later, oldest first,
    /// each with the other side of its transfer.
    /// </summary>
    public static List<VatAccountOperationDto> Operations(IQueryable<OperacjaBankowa> operations, int vatAccountId, DateTime from)
    {
        var onAccount = operations.Where(o => o.Rachunek.Id == vatAccountId && o.Data >= from);
        var counterparts = BankOperationReader.Counterparts(onAccount, operations).ToDictionary(c => c.OperationId);

        return onAccount
            .OrderBy(o => o.Data)
            .ThenBy(o => o.Id)
            .Select(o => new { o.Id, o.Data, o.Kwota, o.Wplyw, o.TypTransferuVAT, o.Status })
            .ToList()
            .Select(o =>
            {
                counterparts.TryGetValue(o.Id, out var other);
                return new VatAccountOperationDto
                {
                    Id = o.Id,
                    Date = o.Data,
                    Amount = o.Kwota,
                    Direction = VatTransferRules.DirectionOfVatOperation(o.Wplyw),
                    VatTransferType = VatTransferRules.TransferTypeName(o.TypTransferuVAT),
                    CounterpartOperationId = other?.Id,
                    PairReference = string.IsNullOrEmpty(other?.Reference) ? null : other.Reference,
                    Reconciled = o.Status != Unreconciled,
                };
            })
            .ToList();
    }

    private static IQueryable<AccountRow> Accounts(IQueryable<RachunekBankowy> accounts) =>
        accounts.Select(r => new AccountRow
        {
            Id = r.Id,
            Name = r.Nazwa,
            Active = r.Aktywny,
            ManualOperations = r.DozwoloneReczneDodawanieOperacji,
            IsVatAccount = r.JestRachunkiemVAT,
            VatId = r.RachunekBankowyVAT == null ? (int?)null : r.RachunekBankowyVAT.Id,
            VatName = r.RachunekBankowyVAT == null ? null : r.RachunekBankowyVAT.Nazwa,
            VatNumber = r.RachunekBankowyVAT == null ? null : r.RachunekBankowyVAT.Numer,
            VatActive = r.RachunekBankowyVAT == null ? (bool?)null : r.RachunekBankowyVAT.Aktywny,
            VatManualOperations = r.RachunekBankowyVAT == null ? (bool?)null : r.RachunekBankowyVAT.DozwoloneReczneDodawanieOperacji,
        });

    /// <summary>Raw values of one main account and its VAT account, read in SQL.</summary>
    private sealed class AccountRow
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public bool Active { get; set; }
        public bool ManualOperations { get; set; }
        public bool IsVatAccount { get; set; }
        public int? VatId { get; set; }
        public string? VatName { get; set; }
        public string? VatNumber { get; set; }
        public bool? VatActive { get; set; }
        public bool? VatManualOperations { get; set; }
    }
}
