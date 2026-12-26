using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed read of bank accounts (<c>GET /api/finance/bank-accounts</c>) through <c>sfera.RachunkiBankowe().Dane</c>, in
/// one SQL query.
/// </summary>
/// <remarks>
/// <c>RachunekBankowy</c> (SDK 62.0.0.9537) has <c>Nazwa</c>, <c>Numer</c>, <c>NumerBezSeparatorow</c>, <c>Aktywny</c>,
/// <c>Waluta</c>, <c>KodSWIFT</c> (<c>Kod</c>, <c>NazwaBanku</c>), <c>PodmiotBankowy</c>, <c>Wlasciciel</c>,
/// <c>PodstawowyDlaWaluty</c>, <c>DozwoloneReczneDodawanieOperacji</c> and <c>JestRachunkiemVAT</c>, and no symbol,
/// bank name, balance or default flag of its own: the old late-bound mapping read <c>Symbol</c>, <c>NumerRachunku</c>,
/// <c>NazwaBanku</c>, <c>Swift</c>, <c>StanRachunku</c> and <c>Domyslny</c>, so every account came back without a symbol,
/// number or bank. The company's own accounts are those of <c>PodmiotMojaFirma</c>; its default is
/// <c>PodmiotMojaFirma.RachunekPodstawowy</c>, the one Nexo gives a new bank operation. Read only; must run on the SDK
/// thread.
/// </remarks>
public static class BankAccountReader
{
    /// <summary>
    /// The bank accounts by name: the company's own only (<paramref name="ownOnly"/>), active only
    /// (<paramref name="activeOnly"/>).
    /// </summary>
    public static List<BankAccountDto> List(Uchwyt sfera, bool activeOnly, bool ownOnly)
    {
        // The query shape Nexo uses itself (OperacjaBankowaBO.NewInitializing: Podmioty OfType<PodmiotMojaFirma>).
        var companies = sfera.Podmioty().Dane.Wszystkie()
            .OfType<PodmiotMojaFirma>()
            .Select(p => new { p.Id, DefaultAccountId = p.RachunekPodstawowy == null ? (int?)null : p.RachunekPodstawowy.Id })
            .ToList();
        var companyIds = companies.Select(c => c.Id).ToList();
        var defaults = companies.Where(c => c.DefaultAccountId.HasValue).Select(c => c.DefaultAccountId!.Value).ToHashSet();

        var accounts = sfera.RachunkiBankowe().Dane.Wszystkie();
        if (activeOnly) accounts = accounts.Where(r => r.Aktywny);
        if (ownOnly) accounts = accounts.Where(r => r.Wlasciciel != null && companyIds.Contains(r.Wlasciciel.Id));

        return accounts
            .Select(r => new Row
            {
                Id = r.Id,
                Name = r.Nazwa,
                Number = r.Numer,
                SwiftBankName = r.KodSWIFT == null ? null : r.KodSWIFT.NazwaBanku,
                Swift = r.KodSWIFT == null ? null : r.KodSWIFT.Kod,
                BankName = r.PodmiotBankowy == null ? null : r.PodmiotBankowy.NazwaSkrocona,
                Currency = r.Waluta == null ? null : r.Waluta.Symbol,
                Active = r.Aktywny,
                DefaultForCurrency = r.PodstawowyDlaWaluty,
                ManualOperations = r.DozwoloneReczneDodawanieOperacji,
                Vat = r.JestRachunkiemVAT,
                OwnerId = r.Wlasciciel == null ? (int?)null : r.Wlasciciel.Id,
            })
            .ToList()
            .Select(r => new BankAccountDto
            {
                Id = r.Id,
                Symbol = r.Name,
                Name = r.Name,
                AccountNumber = r.Number,
                BankName = string.IsNullOrEmpty(r.BankName) ? r.SwiftBankName : r.BankName,
                BankSwift = r.Swift,
                CurrencySymbol = r.Currency,
                IsActive = r.Active,
                IsDefault = defaults.Contains(r.Id),
                IsDefaultForCurrency = r.DefaultForCurrency,
                IsOwn = r.OwnerId is int owner && companyIds.Contains(owner),
                ManualOperationsAllowed = r.ManualOperations,
                IsVatAccount = r.Vat,
            })
            .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(b => b.Id)
            .ToList();
    }

    /// <summary>
    /// The company's own bank accounts, those of <c>PodmiotMojaFirma</c>: the query shape Nexo uses itself
    /// (<c>OperacjaBankowaBO.NewInitializing</c>).
    /// </summary>
    public static IQueryable<RachunekBankowy> Own(Uchwyt sfera)
    {
        var companyIds = sfera.Podmioty().Dane.Wszystkie().OfType<PodmiotMojaFirma>().Select(p => p.Id).ToList();
        return sfera.RachunkiBankowe().Dane.Wszystkie()
            .Where(r => r.Wlasciciel != null && companyIds.Contains(r.Wlasciciel.Id));
    }

    /// <summary>Raw values of one bank account, read in SQL.</summary>
    private sealed class Row
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Number { get; set; }
        public string? SwiftBankName { get; set; }
        public string? Swift { get; set; }
        public string? BankName { get; set; }
        public string? Currency { get; set; }
        public bool Active { get; set; }
        public bool DefaultForCurrency { get; set; }
        public bool ManualOperations { get; set; }
        public bool Vat { get; set; }
        public int? OwnerId { get; set; }
    }
}
