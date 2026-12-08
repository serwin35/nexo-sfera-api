using System.Globalization;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The checks of settling documents that need no SDK: with a bank payment (BP, BW) the bridge creates, with an existing
/// bank operation, or two documents against each other. They take the request and the facts read from Nexo
/// (<see cref="DocumentFacts"/>, <see cref="OperationFacts"/>); the writers run them before anything is created, and any
/// error refuses the request with nothing saved.
/// </summary>
/// <remarks>
/// <para>
/// A settlement pairs a receivable (<c>TypRozrachunku.Naleznosc</c> = 1, what the contractor owes) with a payable
/// (<c>TypRozrachunku.Zobowiazanie</c> = 2); Nexo refuses two of the same type
/// (<c>RozliczenieRozrachunkowTegoSamegoTypu</c>). A BP's own settlement is a payable
/// (<c>OperacjaBankowaBO.AktualizujRozrachunek</c>: <c>Wplyw</c> → type 2), so a BP pays receivables (an FS, a KFS that
/// raises it, or a KFZ the supplier owes back) and a BW payables. Only FS, KFS, FZ and KFZ are settled.
/// </para>
/// <para>
/// <c>IRozliczenie.Rozlicz(Rozrachunek, decimal)</c> refuses a settlement with more than one instalment
/// (<c>RozliczenieRozrachunekWieloratowy</c>) or in another currency (<c>RozliczenieRozrachunkowWRoznychWalutach</c>);
/// both are refused here first, by document. Nexo does not compare contractors or branches when it settles (no such
/// check in <c>RozrachunekBO</c>, <c>SesjaRozliczeniowaBO</c> or <c>OperacjaBankowaBO</c>, SDK 62.0.0.9537): the
/// contractor must be the document's payer (<c>Rozrachunek.Podmiot</c>) by this bridge's rule, and a document must be in a
/// branch the API key was granted when the key has branches. A compensation (<c>KompensataBO</c>) does check its
/// contractor (<c>PodmiotKompensowanegoRozrachunkuNiezgodnyZPodmiotemKompensatyBlad</c>).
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

    /// <summary>Two documents settled against each other: an FS or KFS with an FZ or KFZ, a Nexo <c>Kompensata</c>.</summary>
    public const string Compensation = "compensation";

    /// <summary>Two documents settled against each other: an FS with a KFS, or an FZ with a KFZ.</summary>
    public const string Correction = "correction";

    /// <summary>The endpoints that apply <c>settlements</c>; <c>GET /api/documents/capabilities</c> → <c>bankSettlement</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[]
    {
        "/api/payments/bank/bp",
        "/api/payments/bank/bw"
    };

    /// <summary>Optional fields of <see cref="SupportedEndpoints"/>; capabilities → <c>bankSettlementOptions</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedOptions = new[] { "allowUnsettledRemainder" };

    /// <summary>Capabilities → <c>bankOperationSettlement</c>.</summary>
    public static readonly IReadOnlyList<string> OperationSettlementEndpoints = new[] { "/api/payments/bank/{id}/settlements" };

    /// <summary>Capabilities → <c>documentSettlement</c>.</summary>
    public static readonly IReadOnlyList<string> DocumentSettlementEndpoints = new[] { "/api/payments/settlements" };

    /// <summary>Capabilities → <c>documentSettlementKinds</c>.</summary>
    public static readonly IReadOnlyList<string> DocumentSettlementKinds = new[] { Compensation, Correction };

    private static readonly string[] SettledSymbols = { "FS", "KFS", "FZ", "KFZ" };
    private static readonly string[] SalesSymbols = { "FS", "KFS" };
    private static readonly string[] PurchaseSymbols = { "FZ", "KFZ" };

    /// <summary>BP for a receipt (<c>Wplyw</c>), BW for a disbursement.</summary>
    public static string Tag(bool income) => income ? "BP" : "BW";

    /// <summary>The settlement type (<c>Rozrachunek.Typ</c>) a BP or a BW pays.</summary>
    public static byte SettledType(bool income) => income ? Receivable : Payable;

    /// <summary>
    /// What Nexo holds for one document to settle, read in one SQL query: its symbol and number, whether it is cancelled
    /// (<c>StatusDokumentu.Uniewazniony</c>), its settlement (<c>Dokument.Rozrachunek</c>: id, type, payer, open balance,
    /// instalments, currency, the date it arose, <c>DataPowstania</c>) and its branch (<c>MiejsceWprowadzenia.Symbol</c>).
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
        string? Branch,
        DateTime? SettlementArose = null);

    /// <summary>
    /// What Nexo holds for an existing bank operation, read in SQL: direction (<c>Wplyw</c>), amount, currency, contractor
    /// (<c>Kontrahent</c>) and its own settlement (<c>PrzeplywFinansowy.Rozrachunek</c>: open balance, instalments).
    /// </summary>
    public sealed record OperationFacts(
        int Id,
        bool Income,
        decimal Amount,
        string? Currency,
        int? ContractorId,
        string? ContractorName,
        decimal? SettlementRemaining,
        int Installments)
    {
        /// <summary>What is left to settle: the settlement's open balance, or the whole amount when Nexo holds none yet.</summary>
        public decimal Unsettled => SettlementRemaining ?? Amount;
    }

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

        CheckReference(request.ExternalReference, errors);

        var settlements = request.Settlements ?? new List<PaymentSettlementRequest>();
        if (settlements.Count == 0)
        {
            if (request.AllowUnsettledRemainder)
            {
                errors.Add("allowUnsettledRemainder: only with settlements; without them the whole amount stays unsettled.");
            }

            return errors;
        }

        if (!hasAccount) errors.Add("bankAccountId or bankAccountSymbol: required to settle documents.");
        if (!hasContractor)
        {
            errors.Add("contractorId or contractorNIP: required to settle documents; it must be each document's payer.");
        }

        var sum = CheckLines(settlements, errors);
        if (sum is decimal total && request.Amount > 0)
        {
            if (request.AllowUnsettledRemainder)
            {
                if (total > request.Amount)
                {
                    errors.Add($"settlements: the amounts add up to {Money(total)}, more than the payment amount " +
                               $"{Money(request.Amount)}.");
                }
            }
            else if (total != request.Amount)
            {
                errors.Add($"settlements: the amounts add up to {Money(total)}, the payment amount is {Money(request.Amount)}; " +
                           "they must be equal (or send allowUnsettledRemainder: true to leave the rest unsettled).");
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
        if (request.AllowUnsettledRemainder) errors.Add("allowUnsettledRemainder: BP and BW only.");
        if (request.ExternalReference != null) errors.Add("externalReference: BP and BW only.");
        if (request.DryRun) errors.Add("dryRun: BP and BW only.");
        return errors;
    }

    /// <summary>Checks of <see cref="SettleBankOperationRequest"/> that need no SDK.</summary>
    public static List<string> CheckOperationRequest(SettleBankOperationRequest request)
    {
        var errors = new List<string>();
        if (request.ContractorId.HasValue && !string.IsNullOrWhiteSpace(request.ContractorNIP))
        {
            errors.Add("contractorId, contractorNIP: send one of them.");
        }

        CheckReference(request.ExternalReference, errors);

        var settlements = request.Settlements ?? new List<PaymentSettlementRequest>();
        if (settlements.Count == 0)
        {
            errors.Add("settlements: required, at least one document.");
            return errors;
        }

        CheckLines(settlements, errors);
        return errors;
    }

    /// <summary>
    /// Whether an existing bank operation may settle documents for <paramref name="total"/>: one instalment, something
    /// left to settle and enough of it, and a contractor. <paramref name="requestContractorId"/>: the contractor the request
    /// named, resolved (null: none). Returns the errors and the contractor the documents' payer must be (null on an
    /// error); <c>Assign</c> when the operation has none and the request's is to be set on it.
    /// </summary>
    public static (List<string> Errors, int? ContractorId, bool Assign) CheckOperation(
        OperationFacts operation,
        decimal total,
        int? requestContractorId)
    {
        var errors = new List<string>();
        var tag = Tag(operation.Income);
        if (operation.Installments > 1)
        {
            errors.Add($"bank operation {operation.Id}: its settlement has {operation.Installments} instalments; only " +
                       "operations with one are settled.");
        }

        if (operation.Unsettled <= 0)
        {
            errors.Add($"bank operation {operation.Id}: the {tag} is settled in full already.");
        }
        else if (total > operation.Unsettled)
        {
            errors.Add($"settlements: the amounts add up to {Money(total)}, more than what is left to settle on the {tag} " +
                       $"({Money(operation.Unsettled)} of {Money(operation.Amount)}).");
        }

        if (operation.ContractorId is int own)
        {
            if (requestContractorId is int named && named != own)
            {
                var name = string.IsNullOrEmpty(operation.ContractorName) ? string.Empty : $" ({operation.ContractorName})";
                errors.Add($"contractor: the {tag} is contractor {own}{name}'s; the request names {named}.");
            }

            return (errors, errors.Count == 0 ? own : null, false);
        }

        if (requestContractorId is not int assigned)
        {
            errors.Add($"contractorId or contractorNIP: the {tag} has no contractor in Nexo; name the documents' payer, " +
                       "and it is assigned to the operation.");
            return (errors, null, false);
        }

        return (errors, errors.Count == 0 ? assigned : null, true);
    }

    /// <summary>
    /// Whether a BP or BW may settle <paramref name="amount"/> of <paramref name="document"/>: an FS, KFS, FZ or KFZ whose
    /// settlement the payment's direction pays, whose payer is <paramref name="contractorId"/>, in
    /// <paramref name="currency"/> (the bank account's), with that much open, in one of <paramref name="grantedBranches"/>
    /// (<see cref="RequestBranch.Granted"/>; empty: no limit). Returns the reasons it may not, each naming the document
    /// (empty when it may).
    /// </summary>
    public static List<string> CheckDocument(
        DocumentFacts document,
        decimal amount,
        bool income,
        int contractorId,
        string? currency,
        IReadOnlyCollection<string> grantedBranches)
    {
        var errors = new List<string>();
        var name = Name(document);

        if (!SettledSymbols.Any(s => Is(document.Symbol, s)))
        {
            errors.Add($"{name}: a {Tag(income)} settles FS, KFS, FZ and KFZ; {document.Symbol ?? "this document"} is not one of them.");
            return errors;
        }

        if (!Settleable(document, name, errors))
        {
            return errors;
        }

        if (document.SettlementType != SettledType(income))
        {
            errors.Add(income
                ? $"{name}: its settlement is a payable (owed to the contractor); a BP pays receivables only."
                : $"{name}: its settlement is a receivable (owed by the contractor); a BW pays payables only.");
            return errors;
        }

        if (!string.Equals(document.Currency, currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: its settlement is in {document.Currency ?? "an unknown currency"}, the bank account in " +
                       $"{currency ?? "an unknown currency"}.");
        }

        if (document.PayerId != contractorId)
        {
            errors.Add($"{name}: its payer is {Payer(document)}; the payment's contractor is {contractorId}.");
        }

        CheckBalance(document, amount, name, errors);
        CheckBranch(document, name, grantedBranches, errors);
        return errors;
    }

    /// <summary>Checks of <see cref="SettleDocumentsRequest"/> that need no SDK.</summary>
    public static List<string> CheckDocumentsRequest(SettleDocumentsRequest request)
    {
        var errors = new List<string>();
        if (request.DocumentId is not > 0) errors.Add("documentId: required.");
        if (request.AgainstDocumentId is not > 0) errors.Add("againstDocumentId: required.");
        if (request.DocumentId is > 0 && request.DocumentId == request.AgainstDocumentId)
        {
            errors.Add("againstDocumentId: must be another document than documentId.");
        }

        if (request.Amount is not decimal amount) errors.Add("amount: required.");
        else if (amount <= 0) errors.Add("amount: must be greater than 0.");
        else if (!IsMoney(amount)) errors.Add("amount: at most 2 decimal places.");

        CheckReference(request.ExternalReference, errors);
        return errors;
    }

    /// <summary>
    /// <see cref="Compensation"/> for an FS or KFS with an FZ or KFZ, <see cref="Correction"/> for an FS with a KFS or an FZ
    /// with a KFZ, null for any other pair.
    /// </summary>
    public static string? Kind(DocumentFacts first, DocumentFacts second)
    {
        bool Sales(DocumentFacts d) => SalesSymbols.Any(s => Is(d.Symbol, s));
        bool Purchase(DocumentFacts d) => PurchaseSymbols.Any(s => Is(d.Symbol, s));

        if ((Sales(first) && Purchase(second)) || (Purchase(first) && Sales(second))) return Compensation;
        if (Sales(first) && Sales(second) && Is(first.Symbol, "KFS") != Is(second.Symbol, "KFS")) return Correction;
        if (Purchase(first) && Purchase(second) && Is(first.Symbol, "KFZ") != Is(second.Symbol, "KFZ")) return Correction;
        return null;
    }

    /// <summary>
    /// Whether <paramref name="first"/> and <paramref name="second"/> may be settled against each other for
    /// <paramref name="amount"/> on <paramref name="date"/>: a pair of <see cref="Kind"/>, one receivable and one payable,
    /// of the same payer and currency, each with that much open and in a granted branch. A compensation needs a date not
    /// before either settlement arose (<c>DataWystawieniaWczesniejszaNizRozrachunkiKompensatyBlad</c>); a correction takes
    /// none. Returns the reasons they may not, and the kind (null for a pair of no kind).
    /// </summary>
    public static (List<string> Errors, string? Kind) CheckPair(
        DocumentFacts first,
        DocumentFacts second,
        decimal amount,
        DateTime? date,
        IReadOnlyCollection<string> grantedBranches)
    {
        var errors = new List<string>();
        var kind = Kind(first, second);
        if (kind == null)
        {
            errors.Add($"{Name(first)}, {Name(second)}: settled against each other are an FS or KFS with an FZ or KFZ " +
                       $"(compensation), an FS with a KFS, or an FZ with a KFZ; not {first.Symbol} with {second.Symbol}.");
            return (errors, null);
        }

        var firstOpen = Settleable(first, Name(first), errors);
        var secondOpen = Settleable(second, Name(second), errors);
        if (!firstOpen || !secondOpen)
        {
            return (errors, kind);
        }

        if (first.SettlementType == second.SettlementType)
        {
            var type = first.SettlementType == Receivable ? "receivables" : "payables";
            errors.Add($"{Name(first)}, {Name(second)}: both settlements are {type}; only a receivable settles a payable " +
                       "(a correction that raises its invoice adds to it).");
        }

        if (first.PayerId == null || first.PayerId != second.PayerId)
        {
            errors.Add($"{Name(first)}, {Name(second)}: their payers differ ({Payer(first)}, {Payer(second)}); only one " +
                       "contractor's documents are settled against each other.");
        }

        if (!string.Equals(first.Currency, second.Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{Name(first)}, {Name(second)}: their settlements are in {first.Currency ?? "an unknown currency"} " +
                       $"and {second.Currency ?? "an unknown currency"}.");
        }

        CheckBalance(first, amount, Name(first), errors);
        CheckBalance(second, amount, Name(second), errors);
        CheckBranch(first, Name(first), grantedBranches, errors);
        CheckBranch(second, Name(second), grantedBranches, errors);

        if (kind == Compensation)
        {
            if (date is not DateTime issued)
            {
                errors.Add("date: required for a compensation (its issue and completion date).");
            }
            else
            {
                foreach (var document in new[] { first, second })
                {
                    if (document.SettlementArose is DateTime arose && issued.Date < arose.Date)
                    {
                        errors.Add($"date: {issued:yyyy-MM-dd} is before {Name(document)}'s settlement arose ({arose:yyyy-MM-dd}).");
                    }
                }
            }
        }
        else if (date.HasValue)
        {
            errors.Add("date: a correction's settlement takes the later of the two documents' dates from Nexo; leave it out.");
        }

        return (errors, kind);
    }

    /// <summary>"documentId 12 (FS 5/2024)": the document as refusals name it, by its full number when it has one.</summary>
    public static string Name(DocumentFacts document) =>
        string.IsNullOrEmpty(document.Number)
            ? $"documentId {document.Id} ({document.Symbol})"
            : $"documentId {document.Id} ({document.Number})";

    /// <summary>An amount with at most two decimal places.</summary>
    public static bool IsMoney(decimal amount) => decimal.Round(amount, 2) == amount;

    /// <summary>
    /// The settlement lines: each a document and a positive amount in cents, no document twice, at most
    /// <see cref="MaxSettlements"/>. Returns their sum when every amount is there.
    /// </summary>
    private static decimal? CheckLines(List<PaymentSettlementRequest> settlements, List<string> errors)
    {
        if (settlements.Count > MaxSettlements)
        {
            errors.Add($"settlements: at most {MaxSettlements} documents per payment, {settlements.Count} sent.");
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

        return amounts.Count == settlements.Count ? amounts.Sum() : null;
    }

    private static void CheckReference(string? reference, List<string> errors)
    {
        if (reference != null && (string.IsNullOrWhiteSpace(reference) || reference.Trim() != reference))
        {
            errors.Add("externalReference: must not be empty or start or end with a space.");
        }
    }

    /// <summary>Not cancelled, with a settlement of one instalment. False when nothing more can be said about it.</summary>
    private static bool Settleable(DocumentFacts document, string name, List<string> errors)
    {
        if (document.Canceled)
        {
            errors.Add($"{name}: the document is cancelled.");
            return false;
        }

        if (document.SettlementId == null)
        {
            errors.Add($"{name}: Nexo holds no settlement (rozrachunek) for it.");
            return false;
        }

        if (document.Installments > 1)
        {
            errors.Add($"{name}: its settlement has {document.Installments} instalments; only documents with one instalment are settled.");
        }

        return true;
    }

    private static void CheckBalance(DocumentFacts document, decimal amount, string name, List<string> errors)
    {
        if (document.Remaining <= 0)
        {
            errors.Add($"{name}: it is already settled (open balance {Money(document.Remaining)}).");
        }
        else if (amount > document.Remaining)
        {
            errors.Add($"{name}: amount {Money(amount)} exceeds its open balance {Money(document.Remaining)}.");
        }
    }

    private static void CheckBranch(
        DocumentFacts document,
        string name,
        IReadOnlyCollection<string> grantedBranches,
        List<string> errors)
    {
        if (grantedBranches.Count > 0
            && (document.Branch == null || !grantedBranches.Contains(document.Branch, StringComparer.Ordinal)))
        {
            errors.Add($"{name}: it is in branch {document.Branch ?? "(none)"}, which this API key was not granted " +
                       $"(granted: {string.Join(", ", grantedBranches)}).");
        }
    }

    private static string Payer(DocumentFacts document) =>
        document.PayerId.HasValue
            ? $"contractor {document.PayerId}{(string.IsNullOrEmpty(document.PayerName) ? string.Empty : $" ({document.PayerName})")}"
            : "no contractor";

    private static bool Is(string? symbol, string expected) => string.Equals(symbol, expected, StringComparison.OrdinalIgnoreCase);

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
