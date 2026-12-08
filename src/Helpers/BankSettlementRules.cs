using System.Globalization;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The checks of a bank payment (BP, BW) and the documents it settles that need no SDK: the request itself, and each
/// document's facts as read from Nexo (<see cref="DocumentFacts"/>). <see cref="BankSettlementWriter"/> runs them before
/// anything is created; any error refuses the payment with nothing saved.
/// </summary>
/// <remarks>
/// <para>
/// A BP settles receivables (<c>TypRozrachunku.Naleznosc</c> = 1) of FS and KFS, a BW payables
/// (<c>TypRozrachunku.Zobowiazanie</c> = 2) of FZ and KFZ: Nexo pairs a payment's own settlement with one of the opposite
/// type (a BP's is a payable, <c>OperacjaBankowaBO.AktualizujRozrachunek</c>: <c>Wplyw</c> → type 2) and refuses two of
/// the same type (<c>RozliczenieRozrachunkowTegoSamegoTypu</c>).
/// </para>
/// <para>
/// <c>IRozliczenie.Rozlicz(Rozrachunek, decimal)</c> refuses a settlement with more than one instalment
/// (<c>RozliczenieRozrachunekWieloratowy</c>) or in another currency (<c>RozliczenieRozrachunkowWRoznychWalutach</c>);
/// both are refused here first, by document. Nexo does not compare contractors or branches when it settles (no such
/// check in <c>RozrachunekBO</c>, <c>SesjaRozliczeniowaBO</c> or <c>OperacjaBankowaBO</c>, SDK 62.0.0.9537): the
/// contractor must be the document's payer (<c>Rozrachunek.Podmiot</c>) by this bridge's rule, and a document must be in a
/// branch the API key was granted when the key has branches.
/// </para>
/// </remarks>
public static class BankSettlementRules
{
    /// <summary>Most documents one payment settles.</summary>
    public const int MaxSettlements = 100;

    /// <summary>Nexo's <c>InsERT.Moria.Rozrachunki.TypRozrachunku.Naleznosc</c>.</summary>
    public const byte Receivable = 1;

    /// <summary>Nexo's <c>InsERT.Moria.Rozrachunki.TypRozrachunku.Zobowiazanie</c>.</summary>
    public const byte Payable = 2;

    /// <summary>The endpoints that apply <c>settlements</c>; <c>GET /api/documents/capabilities</c> → <c>bankSettlement</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[]
    {
        "/api/payments/bank/bp",
        "/api/payments/bank/bw"
    };

    private static readonly string[] IncomeSymbols = { "FS", "KFS" };
    private static readonly string[] ExpenseSymbols = { "FZ", "KFZ" };

    /// <summary>BP for a receipt (<c>Wplyw</c>), BW for a disbursement.</summary>
    public static string Tag(bool income) => income ? "BP" : "BW";

    /// <summary>The document symbols (<c>Dokument.Symbol</c>) a BP or a BW settles.</summary>
    public static IReadOnlyList<string> Symbols(bool income) => income ? IncomeSymbols : ExpenseSymbols;

    /// <summary>The settlement type (<c>Rozrachunek.Typ</c>) a BP or a BW pays.</summary>
    public static byte SettledType(bool income) => income ? Receivable : Payable;

    /// <summary>
    /// What Nexo holds for one document to settle, read in one SQL query: its symbol and number, whether it is cancelled
    /// (<c>StatusDokumentu.Uniewazniony</c>), its settlement (<c>Dokument.Rozrachunek</c>: id, type, payer, open balance,
    /// instalments, currency) and its branch (<c>MiejsceWprowadzenia.Symbol</c>).
    /// </summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        bool Canceled,
        int? SettlementId,
        byte? SettlementType,
        int? PayerId,
        string? PayerName,
        decimal Remaining,
        int Installments,
        string? Currency,
        string? Branch);

    /// <summary>
    /// Checks of a BP or BW request that need no SDK. One message per problem, prefixed with the field. Fields only KP and
    /// KW use, and fields a bank operation cannot hold, are refused rather than ignored.
    /// </summary>
    public static List<string> CheckRequest(CreatePaymentRequest request, bool income)
    {
        var errors = new List<string>();

        if (request.DocumentIdsToSettle is { Count: > 0 })
        {
            errors.Add("documentIdsToSettle: not supported (it names no amounts); send settlements: [{documentId, amount}].");
        }

        if (request.CashRegisterId.HasValue) errors.Add("cashRegisterId: KP and KW only.");
        if (!string.IsNullOrEmpty(request.CashRegisterSymbol)) errors.Add("cashRegisterSymbol: KP and KW only.");
        if (!string.IsNullOrEmpty(request.Notes)) errors.Add("notes: a bank operation has no notes in Nexo; send title.");
        if (!string.IsNullOrEmpty(request.ContractorName))
        {
            errors.Add($"contractorName: not supported by {Tag(income)}; send contractorId or contractorNIP.");
        }

        var hasContractor = request.ContractorId.HasValue || !string.IsNullOrWhiteSpace(request.ContractorNIP);
        if (request.ContractorId.HasValue && !string.IsNullOrWhiteSpace(request.ContractorNIP))
        {
            errors.Add("contractorId, contractorNIP: send one of them.");
        }

        var hasAccount = request.BankAccountId.HasValue || !string.IsNullOrWhiteSpace(request.BankAccountSymbol);
        if (request.BankAccountId.HasValue && !string.IsNullOrWhiteSpace(request.BankAccountSymbol))
        {
            errors.Add("bankAccountId, bankAccountSymbol: send one of them.");
        }

        if (request.Amount <= 0) errors.Add("amount: must be greater than 0.");
        else if (!IsMoney(request.Amount)) errors.Add("amount: at most 2 decimal places.");

        if (request.ExternalReference != null
            && (string.IsNullOrWhiteSpace(request.ExternalReference) || request.ExternalReference.Trim() != request.ExternalReference))
        {
            errors.Add("externalReference: must not be empty or start or end with a space.");
        }

        var settlements = request.Settlements ?? new List<PaymentSettlementRequest>();
        if (settlements.Count == 0)
        {
            return errors;
        }

        if (settlements.Count > MaxSettlements)
        {
            errors.Add($"settlements: at most {MaxSettlements} documents per payment, {settlements.Count} sent.");
        }

        if (!hasAccount) errors.Add("bankAccountId or bankAccountSymbol: required to settle documents.");
        if (!hasContractor)
        {
            errors.Add("contractorId or contractorNIP: required to settle documents; it must be each document's payer.");
        }

        var amounts = new List<decimal>();
        for (var i = 0; i < settlements.Count; i++)
        {
            var line = settlements[i];
            if (line == null)
            {
                errors.Add($"settlements[{i}]: empty.");
                continue;
            }

            if (line.DocumentId is not > 0) errors.Add($"settlements[{i}].documentId: required.");
            if (line.Amount is not decimal amount)
            {
                errors.Add($"settlements[{i}].amount: required.");
                continue;
            }

            if (amount <= 0) errors.Add($"settlements[{i}].amount: must be greater than 0.");
            else if (!IsMoney(amount)) errors.Add($"settlements[{i}].amount: at most 2 decimal places.");
            amounts.Add(amount);
        }

        foreach (var repeated in settlements
                     .Where(s => s?.DocumentId is > 0)
                     .GroupBy(s => s.DocumentId!.Value)
                     .Where(g => g.Count() > 1))
        {
            errors.Add($"settlements: document {repeated.Key} is listed {repeated.Count()} times; send one line per document.");
        }

        if (amounts.Count == settlements.Count && request.Amount > 0)
        {
            var sum = amounts.Sum();
            if (sum != request.Amount)
            {
                errors.Add($"settlements: the amounts add up to {Money(sum)}, the payment amount is {Money(request.Amount)}; " +
                           "they must be equal.");
            }
        }

        return errors;
    }

    /// <summary>
    /// The fields a KP or KW request may not carry: only BP and BW settle documents or take a reference or a dry run.
    /// </summary>
    public static List<string> CheckCashRequest(CreatePaymentRequest request)
    {
        var errors = new List<string>();
        if (request.DocumentIdsToSettle is { Count: > 0 })
        {
            errors.Add("documentIdsToSettle: settling documents is not supported by this endpoint. Create the payment without " +
                       "documentIdsToSettle and settle it in Subiekt.");
        }

        if (request.Settlements is { Count: > 0 }) errors.Add("settlements: BP and BW only; KP and KW do not settle documents.");
        if (request.ExternalReference != null) errors.Add("externalReference: BP and BW only.");
        if (request.DryRun) errors.Add("dryRun: BP and BW only.");
        return errors;
    }

    /// <summary>
    /// Whether a BP or BW may settle <paramref name="amount"/> of <paramref name="document"/>: the payment's contractor
    /// (<paramref name="contractorId"/>) must be its payer, the bank account's currency (<paramref name="accountCurrency"/>)
    /// its settlement's, and its branch one of <paramref name="grantedBranches"/> (<see cref="RequestBranch.Granted"/>;
    /// empty: no limit). Returns the reasons it may not, each naming the document (empty when it may).
    /// </summary>
    public static List<string> CheckDocument(
        DocumentFacts document,
        decimal amount,
        bool income,
        int contractorId,
        string? accountCurrency,
        IReadOnlyCollection<string> grantedBranches)
    {
        var errors = new List<string>();
        var name = Name(document);
        var tag = Tag(income);
        var symbols = Symbols(income);

        if (!symbols.Contains(document.Symbol ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: a {tag} settles {string.Join(" and ", symbols)}; {document.Symbol ?? "this document"} is not one of them.");
            return errors;
        }

        if (document.Canceled)
        {
            errors.Add($"{name}: the document is cancelled.");
            return errors;
        }

        if (document.SettlementId == null)
        {
            errors.Add($"{name}: Nexo holds no settlement (rozrachunek) for it.");
            return errors;
        }

        if (document.SettlementType != SettledType(income))
        {
            errors.Add(income
                ? $"{name}: its settlement is a payable (owed to the contractor); a BP pays receivables only."
                : $"{name}: its settlement is a receivable (owed by the contractor); a BW pays payables only.");
            return errors;
        }

        if (document.Installments > 1)
        {
            errors.Add($"{name}: its settlement has {document.Installments} instalments; only documents with one instalment are settled.");
        }

        if (!string.Equals(document.Currency, accountCurrency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: its settlement is in {document.Currency ?? "an unknown currency"}, the bank account in " +
                       $"{accountCurrency ?? "an unknown currency"}.");
        }

        if (document.PayerId != contractorId)
        {
            var payer = document.PayerId.HasValue
                ? $"contractor {document.PayerId}{(string.IsNullOrEmpty(document.PayerName) ? string.Empty : $" ({document.PayerName})")}"
                : "no contractor";
            errors.Add($"{name}: its payer is {payer}; the payment's contractor is {contractorId}.");
        }

        if (document.Remaining <= 0)
        {
            errors.Add($"{name}: it is already settled (open balance {Money(document.Remaining)}).");
        }
        else if (amount > document.Remaining)
        {
            errors.Add($"{name}: amount {Money(amount)} exceeds its open balance {Money(document.Remaining)}.");
        }

        if (grantedBranches.Count > 0
            && (document.Branch == null || !grantedBranches.Contains(document.Branch, StringComparer.Ordinal)))
        {
            errors.Add($"{name}: it is in branch {document.Branch ?? "(none)"}, which this API key was not granted " +
                       $"(granted: {string.Join(", ", grantedBranches)}).");
        }

        return errors;
    }

    /// <summary>"documentId 12 (FS 5/2024)": the document as refusals name it, by its full number when it has one.</summary>
    public static string Name(DocumentFacts document) =>
        string.IsNullOrEmpty(document.Number)
            ? $"documentId {document.Id} ({document.Symbol})"
            : $"documentId {document.Id} ({document.Number})";

    /// <summary>An amount with at most two decimal places.</summary>
    public static bool IsMoney(decimal amount) => decimal.Round(amount, 2) == amount;

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
