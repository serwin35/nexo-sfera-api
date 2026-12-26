using System.Linq.Expressions;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Models.Responses;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Typed read of bank operations (BP, BW): <c>GET /api/payments/bank</c>, <c>GET /api/payments/bank/{id}</c> and the
/// response of <c>POST /api/payments/bank/bp|bw</c>. One SQL query for the page, one count, and one for what the page's
/// operations settled; every filter in SQL.
/// </summary>
/// <remarks>
/// <para>
/// <c>OperacjaBankowa : PrzeplywFinansowy</c> (SDK 62.0.0.9537) has no number, notes, symbol or branch. Its direction is
/// <c>Wplyw</c> (<c>Kwota</c> is positive both ways), its contractor <c>Kontrahent</c>, its title <c>Tytul</c>, its client
/// reference <c>TNR</c>. The old late-bound mapping read <c>Podmiot</c>, <c>Numer</c>, <c>Opis</c> and
/// <c>Rachunek.Symbol</c>, none of which exist, and told BW from BP by a negative <c>Kwota</c>.
/// </para>
/// <para>
/// What an operation settled: its own settlement (<c>PrzeplywFinansowy.Rozrachunek</c>) → <c>Pozycje</c> →
/// <c>Rozliczenia</c> (this side's <c>PozycjaRozliczenia</c>) → <c>Rozliczenie.Pozycje</c> (the other side) →
/// <c>PozycjaHarmonogramuRozrachunku.Rozrachunek</c> and its <c>Dokument</c>. The old mapping never read it, so
/// <c>settledDocuments</c> was always empty. What is left to settle is the operation's own settlement's
/// <c>KwotaPozostala</c>, or its whole <c>Kwota</c> when Nexo holds no settlement for it.
/// </para>
/// <para>
/// From a statement: <c>ZrodloOperacji</c> (<c>ZrodloOperacjiBankowej</c>: <c>DodanaRecznie</c> = 1,
/// <c>BankowoscOfflineMT940</c> = 2, <c>BankowoscOfflineCSV</c> = 3, <c>BankowoscOnline</c> = 4,
/// <c>RozwiazanieWlasne</c> = 5), <c>NazwaKontrahentaZaimportowanego</c>, <c>NumerRachunkuKontrahenta</c> and
/// <c>Status</c> (<c>StatusOperacjiBankowej.Uzgodniona</c> = 0).
/// </para>
/// <para>
/// A transfer between a main account and its VAT account: <c>TypTransferuVAT</c> and the other side,
/// the operation of the linked <c>ElementTransferu</c> (<see cref="Counterparts"/>).
/// </para>
/// <para>Read only. Must run on the SDK thread.</para>
/// </remarks>
public static class BankOperationReader
{
    public const int MaxPageSize = 500;

    /// <summary>Filters of <c>GET /api/payments/bank</c>.</summary>
    public sealed class Query
    {
        public PaymentType? Type { get; init; }
        public int? ContractorId { get; init; }
        public string? BankAccountSymbol { get; init; }
        public DateTime? DateFrom { get; init; }
        public DateTime? DateTo { get; init; }
        public string? ExternalReference { get; init; }

        /// <summary>The operation's amount (<c>Kwota</c>), exactly.</summary>
        public decimal? Amount { get; init; }

        /// <summary>Only operations with something left to settle.</summary>
        public bool UnsettledOnly { get; init; }

        public int Page { get; init; } = 1;
        public int PageSize { get; init; } = 50;
    }

    /// <summary>Query validation that needs no SDK. One message per problem, prefixed with the parameter.</summary>
    public static List<string> Validate(Query query)
    {
        var errors = new List<string>();
        if (query.Page < 1) errors.Add("page: must be at least 1.");
        if (query.PageSize < 1 || query.PageSize > MaxPageSize) errors.Add($"pageSize: must be between 1 and {MaxPageSize}.");
        if (query.Type is PaymentType.KP or PaymentType.KW) errors.Add("type: BP or BW (KP and KW are cash operations).");
        if (query.DateFrom > query.DateTo) errors.Add("dateFrom: must not be after dateTo.");
        if (query.Amount is decimal amount && (amount <= 0 || !BankSettlementRules.IsMoney(amount)))
        {
            errors.Add("amount: greater than 0, at most 2 decimal places.");
        }

        return errors;
    }

    /// <summary>One page of bank operations, newest payment date first.</summary>
    public static PagedResponse<PaymentDto> List(Uchwyt sfera, Query query)
    {
        var operations = Filter(sfera.OperacjeBankowe().Dane.Wszystkie(), query);
        var total = operations.Count();
        var rows = Project(operations
                .OrderByDescending(o => o.DataEfektywna ?? o.Data)
                .ThenByDescending(o => o.Id)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize))
            .ToList();

        return new PagedResponse<PaymentDto>
        {
            Data = Map(sfera, rows),
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = total,
        };
    }

    /// <summary>One bank operation with what it settled; null when there is none with the id.</summary>
    public static PaymentDto? Get(Uchwyt sfera, int id)
    {
        var rows = Project(sfera.OperacjeBankowe().Dane.Wszystkie().Where(o => o.Id == id)).ToList();
        return rows.Count == 0 ? null : Map(sfera, rows)[0];
    }

    private static IQueryable<OperacjaBankowa> Filter(IQueryable<OperacjaBankowa> operations, Query query)
    {
        if (query.Type == PaymentType.BP) operations = operations.Where(o => o.Wplyw);
        else if (query.Type == PaymentType.BW) operations = operations.Where(o => !o.Wplyw);

        if (query.ContractorId is int contractorId)
        {
            operations = operations.Where(o => o.Kontrahent != null && o.Kontrahent.Id == contractorId);
        }

        if (!string.IsNullOrWhiteSpace(query.BankAccountSymbol))
        {
            operations = operations.Where(Account(query.BankAccountSymbol.Trim()));
        }

        if (query.DateFrom is DateTime from) operations = operations.Where(o => (o.DataEfektywna ?? o.Data) >= from);
        if (query.DateTo is DateTime to) operations = operations.Where(o => (o.DataEfektywna ?? o.Data) <= to);

        if (!string.IsNullOrEmpty(query.ExternalReference))
        {
            var reference = query.ExternalReference;
            operations = operations.Where(o => o.TNR == reference);
        }

        if (query.Amount is decimal amount) operations = operations.Where(o => o.Kwota == amount);
        if (query.UnsettledOnly) operations = operations.Where(o => o.Rozrachunek == null || o.Rozrachunek.KwotaPozostala > 0);

        return operations;
    }

    /// <summary>The account by name (<c>Nazwa</c>) or number, with or without separators, as <c>bankAccountSymbol</c> names it.</summary>
    private static Expression<Func<OperacjaBankowa, bool>> Account(string key)
    {
        var digits = new string(key.Where(char.IsLetterOrDigit).ToArray());
        var byDigits = digits.Length > 0;
        return o => o.Rachunek != null
                    && (o.Rachunek.Nazwa == key || o.Rachunek.Numer == key || (byDigits && o.Rachunek.NumerBezSeparatorow == digits));
    }

    private static IQueryable<Row> Project(IQueryable<OperacjaBankowa> operations) =>
        operations.Select(o => new Row
        {
            Id = o.Id,
            Income = o.Wplyw,
            Date = o.Data,
            EffectiveDate = o.DataEfektywna,
            Amount = o.Kwota,
            VatAmount = o.KwotaVAT,
            Currency = o.Waluta == null ? null : o.Waluta.Symbol,
            ContractorId = o.Kontrahent == null ? (int?)null : o.Kontrahent.Id,
            // An imported operation without a contractor keeps the name from the statement.
            ContractorName = o.Kontrahent == null ? o.NazwaKontrahentaZaimportowanego : o.Kontrahent.NazwaSkrocona,
            ContractorNIP = o.Kontrahent == null ? null : o.Kontrahent.NIP,
            AccountId = o.Rachunek == null ? (int?)null : o.Rachunek.Id,
            AccountName = o.Rachunek == null ? null : o.Rachunek.Nazwa,
            AccountNumber = o.Rachunek == null ? null : o.Rachunek.Numer,
            Title = o.Tytul,
            Reference = o.TNR,
            CreatedAt = o.Naglowek == null ? (DateTimeOffset?)null : o.Naglowek.Utworzono,
            Unsettled = o.Rozrachunek == null ? (decimal?)null : o.Rozrachunek.KwotaPozostala,
            Source = o.ZrodloOperacji,
            Status = o.Status,
            ImportedContractorName = o.NazwaKontrahentaZaimportowanego,
            CounterpartyAccountNumber = o.NumerRachunkuKontrahenta,
            VatTransferType = o.TypTransferuVAT,
        });

    private static List<PaymentDto> Map(Uchwyt sfera, List<Row> rows)
    {
        var settled = rows.Count == 0
            ? new Dictionary<int, List<SettledDocumentDto>>()
            : Settled(sfera, rows.Select(r => r.Id).ToList());
        var transfers = rows.Where(r => r.VatTransferType != null).Select(r => r.Id).ToList();
        var operations = sfera.OperacjeBankowe().Dane.Wszystkie();
        var counterparts = transfers.Count == 0
            ? new Dictionary<int, Counterpart>()
            : Counterparts(operations.Where(o => transfers.Contains(o.Id)), operations).ToDictionary(c => c.OperationId);

        return rows.Select(row => new PaymentDto
        {
            Id = row.Id,
            Type = row.Income ? PaymentType.BP : PaymentType.BW,
            PaymentDate = row.EffectiveDate ?? row.Date,
            ContractorId = row.ContractorId,
            ContractorName = row.ContractorName,
            ContractorNIP = string.IsNullOrEmpty(row.ContractorNIP) ? null : row.ContractorNIP,
            Amount = row.Amount,
            VatAmount = row.VatAmount,
            Currency = row.Currency,
            BankAccountId = row.AccountId,
            BankAccountSymbol = row.AccountName,
            BankAccountName = row.AccountName,
            BankAccountNumber = row.AccountNumber,
            Title = row.Title,
            ExternalReference = string.IsNullOrEmpty(row.Reference) ? null : row.Reference,
            CreatedAt = row.CreatedAt?.LocalDateTime,
            UnsettledAmount = row.Unsettled ?? row.Amount,
            Source = SourceName(row.Source),
            Reconciled = row.Status == Reconciled,
            VatTransferType = VatTransferRules.TransferTypeName(row.VatTransferType),
            CounterpartOperationId = counterparts.TryGetValue(row.Id, out var counterpart) ? counterpart.Id : null,
            ImportedContractorName = string.IsNullOrEmpty(row.ImportedContractorName) ? null : row.ImportedContractorName,
            CounterpartyAccountNumber = string.IsNullOrEmpty(row.CounterpartyAccountNumber) ? null : row.CounterpartyAccountNumber,
            SettledDocuments = settled.TryGetValue(row.Id, out var documents) ? documents : new List<SettledDocumentDto>(),
        }).ToList();
    }

    /// <summary><c>StatusOperacjiBankowej.Uzgodniona</c>.</summary>
    private const byte Reconciled = 0;

    /// <summary><c>ZrodloOperacji</c> by name; an unknown value as its number.</summary>
    public static string SourceName(byte source) => source switch
    {
        1 => "manual",
        2 => "mt940",
        3 => "csv",
        4 => "online",
        5 => "custom",
        _ => source.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The other side of each transfer in <paramref name="sides"/>, at most one row per side: an incoming operation is
    /// linked to an outgoing one (<c>ElementTransferu.PowiazaneWydanie</c>), an outgoing one to an incoming one
    /// (<c>PowiazanePrzyjecie</c>), chosen by <c>Wplyw</c> as Nexo does (<c>OperacjaBankowaBO</c>). The other side is looked
    /// up among the bank operations (<paramref name="all"/>), so one no longer in Nexo is left out, and so is a cash operation.
    /// </summary>
    /// <remarks>
    /// Two branches instead of one conditional key: a key that can be null makes Entity Framework add "or both are null" to
    /// the join, which SQL Server answers by comparing every pair.
    /// </remarks>
    public static IQueryable<Counterpart> Counterparts(IQueryable<OperacjaBankowa> sides, IQueryable<OperacjaBankowa> all)
    {
        var incoming = sides
            .Where(o => o.Wplyw && o.ElementTransferu != null && o.ElementTransferu.PowiazaneWydanie != null)
            .Select(o => new { o.Id, OtherId = o.ElementTransferu.PowiazaneWydanie.Przeplyw.Id });
        var outgoing = sides
            .Where(o => !o.Wplyw && o.ElementTransferu != null && o.ElementTransferu.PowiazanePrzyjecie != null)
            .Select(o => new { o.Id, OtherId = o.ElementTransferu.PowiazanePrzyjecie.Przeplyw.Id });

        return incoming.Concat(outgoing).Join(
            all,
            side => side.OtherId,
            other => other.Id,
            (side, other) => new Counterpart { OperationId = side.Id, Id = other.Id, Reference = other.TNR });
    }

    /// <summary>What each operation settled, by operation id, oldest settlement first; read in one SQL query.</summary>
    private static Dictionary<int, List<SettledDocumentDto>> Settled(Uchwyt sfera, List<int> ids) =>
        sfera.OperacjeBankowe().Dane.Wszystkie()
            .Where(o => ids.Contains(o.Id) && o.Rozrachunek != null)
            .SelectMany(o => o.Rozrachunek.Pozycje
                .SelectMany(p => p.Rozliczenia)
                .SelectMany(own => own.Rozliczenie.Pozycje
                    .Where(other => other.Id != own.Id)
                    .Select(other => new SettledRow
                    {
                        OperationId = o.Id,
                        SettlementId = own.Rozliczenie.Id,
                        DocumentId = other.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument == null
                            ? (int?)null
                            : other.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument.Id,
                        DocumentSymbol = other.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument == null
                            ? null
                            : other.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument.Symbol,
                        DocumentNumber = other.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument == null
                            ? null
                            : other.PozycjaHarmonogramuRozrachunku.Rozrachunek.Dokument.NumerWewnetrzny.PelnaSygnatura,
                        Source = other.PozycjaHarmonogramuRozrachunku.Rozrachunek.DokumentZrodlowy,
                        Amount = other.Kwota,
                        Remaining = other.PozycjaHarmonogramuRozrachunku.Rozrachunek.KwotaPozostala,
                        Date = own.Rozliczenie.DataRozliczenia,
                    })))
            .ToList()
            .OrderBy(r => r.Date)
            .ThenBy(r => r.SettlementId)
            .GroupBy(r => r.OperationId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => new SettledDocumentDto
                {
                    DocumentId = r.DocumentId,
                    DocumentNumber = r.DocumentNumber ?? r.Source,
                    DocumentSymbol = r.DocumentSymbol,
                    SettledAmount = r.Amount,
                    RemainingAmount = r.Remaining,
                    SettlementDate = r.Date,
                }).ToList());

    /// <summary>Raw values of one bank operation, read in SQL.</summary>
    private sealed class Row
    {
        public int Id { get; set; }
        public bool Income { get; set; }
        public DateTime Date { get; set; }
        public DateTime? EffectiveDate { get; set; }
        public decimal Amount { get; set; }
        public decimal? VatAmount { get; set; }
        public string? Currency { get; set; }
        public int? ContractorId { get; set; }
        public string? ContractorName { get; set; }
        public string? ContractorNIP { get; set; }
        public int? AccountId { get; set; }
        public string? AccountName { get; set; }
        public string? AccountNumber { get; set; }
        public string? Title { get; set; }
        public string? Reference { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public decimal? Unsettled { get; set; }
        public byte Source { get; set; }
        public byte Status { get; set; }
        public string? ImportedContractorName { get; set; }
        public string? CounterpartyAccountNumber { get; set; }
        public byte? VatTransferType { get; set; }
    }

    /// <summary>The other side of a transfer: the bank operation <see cref="Id"/> linked to <see cref="OperationId"/>.</summary>
    public sealed class Counterpart
    {
        public int OperationId { get; set; }
        public int Id { get; set; }

        /// <summary>Its <c>TNR</c>.</summary>
        public string? Reference { get; set; }
    }

    /// <summary>One settlement of an operation, read in SQL.</summary>
    private sealed class SettledRow
    {
        public int OperationId { get; set; }
        public int SettlementId { get; set; }
        public int? DocumentId { get; set; }
        public string? DocumentSymbol { get; set; }
        public string? DocumentNumber { get; set; }
        public string? Source { get; set; }
        public decimal Amount { get; set; }
        public decimal Remaining { get; set; }
        public DateTime Date { get; set; }
    }
}
