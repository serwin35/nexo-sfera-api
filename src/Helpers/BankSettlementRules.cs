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
    public static readonly IReadOnlyList<string> SupportedOptions = new[] { "allowUnsettledRemainder", "vatAmount" };

    /// <summary>The refusal's <c>code</c> when a split payment comes without <c>vatAmount</c>. Clients act on it: do not change it.</summary>
    public const string VatAmountRequired = "vat_amount_required";

    /// <summary>Capabilities → <c>bankOperationSettlement</c>.</summary>
    public static readonly IReadOnlyList<string> OperationSettlementEndpoints = new[] { "/api/payments/bank/{id}/settlements" };

    /// <summary>Capabilities → <c>documentSettlement</c>.</summary>
    public static readonly IReadOnlyList<string> DocumentSettlementEndpoints = new[] { "/api/payments/settlements" };

    /// <summary>Capabilities → <c>documentSettlementKinds</c>.</summary>
    public static readonly IReadOnlyList<string> DocumentSettlementKinds = new[] { Compensation, Correction };

    /// <summary>
    /// Optional fields of <see cref="DocumentSettlementEndpoints"/>; capabilities → <c>documentSettlementOptions</c>:
    /// one compensation of several documents (<see cref="SettleDocumentsRequest.Receivables"/>,
    /// <see cref="SettleDocumentsRequest.Payables"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> DocumentSettlementOptions = new[] { "receivables", "payables" };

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

        if (request.VatAmount is decimal vatAmount)
        {
            if (vatAmount <= 0) errors.Add("vatAmount: must be greater than 0.");
            else if (!IsMoney(vatAmount)) errors.Add("vatAmount: at most 2 decimal places.");
            else if (request.Amount > 0 && vatAmount >= request.Amount)
            {
                errors.Add($"vatAmount: must be less than the payment amount {Money(request.Amount)}.");
            }
        }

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
    /// The refusal of every KP and KW request, never empty: the write behind it does not put <c>amount</c> on the cash
    /// operation (<c>docs/SDK-COVERAGE.md</c>), so a KP saved for nothing used to be answered with a success. The other
    /// fields a KP or KW may not carry are named too: only BP and BW settle documents or take a reference, a dry run or a
    /// VAT amount. Take the <c>amount</c> refusal away together with a write that sets the amount and reads it back.
    /// </summary>
    public static List<string> CheckCashRequest(CreatePaymentRequest request)
    {
        var errors = new List<string>
        {
            "amount: KP and KW are not supported; the bridge cannot write the amount of a cash operation. Enter it in Subiekt.",
        };
        errors.AddRange(UnappliedFields.Check("KP and KW", request.Currency));
        if (request.DocumentIdsToSettle is { Count: > 0 })
        {
            errors.Add("documentIdsToSettle: settling documents is not supported by this endpoint. Create the payment without " +
                       "documentIdsToSettle and settle it in Subiekt.");
        }

        if (request.Settlements is { Count: > 0 }) errors.Add("settlements: BP and BW only; KP and KW do not settle documents.");
        if (request.AllowUnsettledRemainder) errors.Add("allowUnsettledRemainder: BP and BW only.");
        if (request.ExternalReference != null) errors.Add("externalReference: BP and BW only.");
        if (request.DryRun) errors.Add("dryRun: BP and BW only.");
        if (request.VatAmount.HasValue) errors.Add("vatAmount: BP and BW only.");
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
    /// <paramref name="currency"/> (the bank account's), with that much open. A document outside
    /// <paramref name="grantedBranches"/> (<see cref="RequestBranch.Granted"/>; empty: no limit) is refused first and
    /// alone, as if Nexo did not hold it (<see cref="NotAccessible"/>). Returns the reasons it may not, each naming the
    /// document (empty when it may).
    /// </summary>
    public static List<string> CheckDocument(
        DocumentFacts document,
        decimal amount,
        bool income,
        int contractorId,
        string? currency,
        IReadOnlyCollection<string> grantedBranches)
    {
        if (!Accessible(document, grantedBranches))
        {
            return new List<string> { NotAccessible("documentId", document.Id) };
        }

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
        return errors;
    }

    /// <summary>
    /// One document of a compensation of several documents, with what Nexo holds for it; <paramref name="Field"/> names
    /// its line in refusals (<c>receivables[0]</c>).
    /// </summary>
    public sealed record CompensationLine(DocumentFacts Document, decimal Amount, string Field);

    /// <summary>Whether the request is one compensation of several documents (<c>receivables</c>, <c>payables</c>), not one pair.</summary>
    public static bool IsCompensationOfLines(SettleDocumentsRequest request) =>
        request.Receivables != null || request.Payables != null;

    /// <summary>Checks of <see cref="SettleDocumentsRequest"/> that need no SDK, for either of its shapes.</summary>
    public static List<string> CheckDocumentsRequest(SettleDocumentsRequest request)
    {
        var errors = new List<string>();
        if (IsCompensationOfLines(request))
        {
            if (request.DocumentId != null || request.AgainstDocumentId != null || request.Amount != null)
            {
                errors.Add("documentId, againstDocumentId, amount: send one pair, or receivables and payables for one " +
                           "compensation of several documents; not both.");
            }

            CheckCompensationLines(request, errors);
            CheckReference(request.ExternalReference, errors);
            return errors;
        }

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
    /// of the same payer and currency, each with that much open. A document outside <paramref name="grantedBranches"/> is
    /// refused first and alone, as if Nexo did not hold it (<see cref="NotAccessible"/>), and nothing else is said of either.
    /// A compensation needs a date not before either settlement arose
    /// (<c>DataWystawieniaWczesniejszaNizRozrachunkiKompensatyBlad</c>); a correction takes none. Returns the reasons they
    /// may not, and the kind (null for a pair of no kind or one refused for its branch).
    /// </summary>
    public static (List<string> Errors, string? Kind) CheckPair(
        DocumentFacts first,
        DocumentFacts second,
        decimal amount,
        DateTime? date,
        IReadOnlyCollection<string> grantedBranches)
    {
        var inaccessible = new List<string>();
        if (!Accessible(first, grantedBranches)) inaccessible.Add(NotAccessible("documentId", first.Id));
        if (!Accessible(second, grantedBranches)) inaccessible.Add(NotAccessible("againstDocumentId", second.Id));
        if (inaccessible.Count > 0) return (inaccessible, null);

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

    /// <summary>
    /// Whether the documents of one compensation of several documents may be offset on <paramref name="date"/>: each an
    /// FS, KFS, FZ or KFZ, not cancelled, of one instalment, listed on the side of its settlement's type, with its amount
    /// open, its settlement arisen by then; all of one payer and one currency, the system currency when Nexo named it
    /// (<paramref name="systemCurrency"/>; see <see cref="CheckSystemCurrency"/>); sales documents against purchase
    /// documents. A document outside <paramref name="grantedBranches"/> is refused first, as if Nexo did not hold it
    /// (<see cref="NotAccessible"/>), and then nothing else is said of any. The equal sums were checked with the request
    /// (<see cref="CheckDocumentsRequest"/>). Returns the reasons they may not.
    /// </summary>
    public static List<string> CheckCompensation(
        IReadOnlyList<CompensationLine> receivables,
        IReadOnlyList<CompensationLine> payables,
        DateTime date,
        IReadOnlyCollection<string> grantedBranches,
        string? systemCurrency)
    {
        var inaccessible = receivables.Concat(payables)
            .Where(l => !Accessible(l.Document, grantedBranches))
            .Select(l => NotAccessible($"{l.Field}.documentId", l.Document.Id))
            .ToList();
        if (inaccessible.Count > 0) return inaccessible;

        var errors = new List<string>();
        foreach (var (lines, type, otherSide) in new[] { (receivables, Receivable, "payables"), (payables, Payable, "receivables") })
        {
            foreach (var line in lines)
            {
                var document = line.Document;
                var name = $"{line.Field}: {Name(document)}";
                if (!SettledSymbols.Any(symbol => Is(document.Symbol, symbol)))
                {
                    errors.Add($"{name}: only an FS, KFS, FZ or KFZ is compensated, not {document.Symbol ?? "a document without a symbol"}.");
                    continue;
                }

                if (!Settleable(document, name, errors)) continue;
                if (document.SettlementType != type)
                {
                    var actual = type == Receivable ? "a payable" : "a receivable";
                    errors.Add($"{name}: its settlement is {actual}; list it under {otherSide}.");
                }

                CheckBalance(document, line.Amount, name, errors);
                if (document.SettlementArose is DateTime arose && date.Date < arose.Date)
                {
                    errors.Add($"date: {date:yyyy-MM-dd} is before {Name(document)}'s settlement arose ({arose:yyyy-MM-dd}).");
                }
            }
        }

        var documents = receivables.Concat(payables).Select(l => l.Document).ToList();
        if (documents.Count == 0) return errors;

        if (!documents.Any(d => SalesSymbols.Any(s => Is(d.Symbol, s))) || !documents.Any(d => PurchaseSymbols.Any(s => Is(d.Symbol, s))))
        {
            errors.Add("receivables, payables: a compensation offsets sales documents (FS, KFS) against purchase documents " +
                       "(FZ, KFZ); for an FS with a KFS, or an FZ with a KFZ, send documentId, againstDocumentId and amount.");
        }

        var payers = documents.Select(d => d.PayerId).Distinct().ToList();
        if (payers.Count > 1 || payers[0] == null)
        {
            var named = documents.GroupBy(d => d.PayerId).Select(g => Payer(g.First()));
            errors.Add($"receivables, payables: one contractor's documents only; these are of {string.Join(", ", named)}.");
        }

        var currencies = documents.Select(d => d.Currency).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (currencies.Count > 1)
        {
            errors.Add("receivables, payables: their settlements are in " +
                       $"{string.Join(", ", currencies.Select(c => c ?? "an unknown currency"))}; a compensation is in one currency.");
        }
        else if (CheckSystemCurrency(currencies[0], systemCurrency) is { } wrongCurrency)
        {
            errors.Add($"receivables, payables: {wrongCurrency}");
        }

        return errors;
    }

    /// <summary>
    /// Why a compensation in <paramref name="currency"/> is refused, or null: the bridge compensates only in the system
    /// currency (<c>IParametryWalut.WalutaSystemowa</c>), as it sets no exchange rates (<c>Kompensata.Kursy</c>,
    /// <c>KompensataBO.UstawKursNaleznosci</c>), which Nexo requires for any other. Null as well when the system currency
    /// is unknown (<paramref name="systemCurrency"/> null): Nexo's own check then decides.
    /// </summary>
    public static string? CheckSystemCurrency(string? currency, string? systemCurrency) =>
        systemCurrency == null || string.Equals(currency, systemCurrency, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"their settlements are in {currency ?? "an unknown currency"}; the bridge compensates only in the system " +
              $"currency ({systemCurrency}), as it sets no exchange rates.";

    /// <summary>What the bridge does with a compensation's side currency before adding the positions.</summary>
    public enum CurrencyAction
    {
        /// <summary>Nexo holds none yet: the bridge sets it.</summary>
        Set,

        /// <summary>Nexo already holds this currency: left as it is.</summary>
        Keep,

        /// <summary>Nexo already holds another currency: refused, nothing is assigned.</summary>
        Clash,
    }

    /// <summary>
    /// What to do with a side currency of a new compensation (<c>Kompensata.WalutaNaleznosci</c>,
    /// <c>WalutaZobowiazan</c>) that holds <paramref name="held"/> (null: none) when the documents' settlements are in
    /// <paramref name="wanted"/>: set it only when it is empty, never overwrite what Nexo set.
    /// </summary>
    public static CurrencyAction PlanCurrency(string? held, string? wanted) =>
        held == null ? CurrencyAction.Set
        : wanted != null && string.Equals(held, wanted, StringComparison.OrdinalIgnoreCase) ? CurrencyAction.Keep
        : CurrencyAction.Clash;

    /// <summary>
    /// Members of a new <c>Kompensata</c> that only Nexo sets, and on a real save at the latest, so a "not set" on them
    /// before the save is no refusal: <c>WalutaWartosci</c>, set by <c>KompensataBO.AktualizujWaluteKompensaty</c> when a
    /// position's amount changes and again in <c>ChangesSaving</c>, which Mox runs before it validates
    /// (<c>BusinessObject.HandleBeforeSavingChanges</c>). Its setter refuses any other caller
    /// (<c>WalutaWartosciOfKompensataSetting</c>: "Nie można edytować tego pola.").
    /// </summary>
    public static readonly IReadOnlyList<string> CompensationSaveOnlyMembers = new[] { "WalutaWartosci" };

    /// <summary>
    /// Whether a validation error on <paramref name="members"/> concerns only <paramref name="ignored"/> members; an
    /// error on no member, or on any other member, still counts.
    /// </summary>
    public static bool OnlyMembers(IEnumerable<string> members, IReadOnlyCollection<string> ignored)
    {
        var named = members.Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
        return named.Count > 0 && named.All(m => ignored.Contains(m, StringComparer.Ordinal));
    }

    /// <summary>"DodajPozycjeKompensaty (documentId 12)": the step that adds a document to a compensation.</summary>
    public static string PositionStep(int documentId) => $"DodajPozycjeKompensaty (documentId {documentId})";

    /// <summary>
    /// Nexo's refusal of <paramref name="what"/> (the compensation, the settlement) at <paramref name="step"/>, the SDK
    /// member or call that refused, with Nexo's own <paramref name="reason"/>: "Nexo refused the compensation at
    /// WalutaWartosci: Nie można edytować tego pola."
    /// </summary>
    public static string RefusedAt(string what, string step, string reason) => $"Nexo refused the {what} at {step}: {reason}";

    /// <summary>The refusal when Nexo already holds another side currency than the documents' settlements.</summary>
    public static string CurrencyClash(string field, string? held, string? wanted) =>
        $"Nexo refused the compensation at {field}: it holds {held ?? "an unknown currency"}, the documents' settlements " +
        $"are in {wanted ?? "an unknown currency"}.";

    /// <summary>
    /// The refusal of a document the request names that Nexo does not hold or that is outside the API key's branches: one
    /// message for both, so a key limited to branches learns nothing of another branch's documents (not whether they
    /// exist, nor their number, payer, balance or currency).
    /// </summary>
    public static string NotAccessible(string field, int documentId) => RequestBranch.NotAccessible(field, documentId);

    /// <summary>
    /// Whether a key granted <paramref name="grantedBranches"/> (<see cref="RequestBranch.Granted"/>; empty: no limit) may
    /// settle <paramref name="document"/>: it was entered in one of them (<c>Dokument.MiejsceWprowadzenia</c>).
    /// </summary>
    public static bool Accessible(DocumentFacts document, IReadOnlyCollection<string> grantedBranches) =>
        RequestBranch.Grants(grantedBranches, document.Branch);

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

        return CheckLines(settlements, "settlements", l => l.DocumentId, l => l.Amount, errors);
    }

    /// <summary>
    /// The lines of <paramref name="field"/>: each a document and a positive amount in cents, no document twice. Returns
    /// their sum when every amount is there.
    /// </summary>
    private static decimal? CheckLines<T>(
        IReadOnlyList<T?> lines,
        string field,
        Func<T, int?> documentId,
        Func<T, decimal?> amountOf,
        List<string> errors)
        where T : class
    {
        var amounts = new List<decimal>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line == null)
            {
                errors.Add($"{field}[{i}]: empty.");
                continue;
            }

            if (documentId(line) is not > 0) errors.Add($"{field}[{i}].documentId: required.");
            if (amountOf(line) is not decimal amount)
            {
                errors.Add($"{field}[{i}].amount: required.");
                continue;
            }

            if (amount <= 0) errors.Add($"{field}[{i}].amount: must be greater than 0.");
            else if (!IsMoney(amount)) errors.Add($"{field}[{i}].amount: at most 2 decimal places.");
            amounts.Add(amount);
        }

        foreach (var repeated in lines
                     .Where(l => l != null && documentId(l) is > 0)
                     .GroupBy(l => documentId(l!)!.Value)
                     .Where(g => g.Count() > 1))
        {
            errors.Add($"{field}: document {repeated.Key} is listed {repeated.Count()} times; send one line per document.");
        }

        return amounts.Count == lines.Count ? amounts.Sum() : null;
    }

    /// <summary>
    /// <see cref="SettleDocumentsRequest.Receivables"/> and <see cref="SettleDocumentsRequest.Payables"/>: both sides
    /// there, each line valid, no document on both sides, at most <see cref="MaxSettlements"/> documents, equal sums
    /// (<c>BilansowanieKompensatyBlad</c>), and the date.
    /// </summary>
    private static void CheckCompensationLines(SettleDocumentsRequest request, List<string> errors)
    {
        var receivables = request.Receivables ?? new List<CompensationLineRequest>();
        var payables = request.Payables ?? new List<CompensationLineRequest>();
        if (receivables.Count == 0) errors.Add("receivables: at least one document whose settlement is a receivable.");
        if (payables.Count == 0) errors.Add("payables: at least one document whose settlement is a payable.");

        var count = receivables.Count + payables.Count;
        if (count > MaxSettlements)
        {
            errors.Add($"receivables, payables: at most {MaxSettlements} documents per compensation, {count} sent.");
        }

        var beforeLines = errors.Count;
        var receivableTotal = CheckLines(receivables, "receivables", l => l.DocumentId, l => l.Amount, errors);
        var payableTotal = CheckLines(payables, "payables", l => l.DocumentId, l => l.Amount, errors);
        var linesValid = errors.Count == beforeLines;

        static IEnumerable<int> Ids(List<CompensationLineRequest> lines) =>
            lines.Where(l => l?.DocumentId is > 0).Select(l => l.DocumentId!.Value).Distinct();
        foreach (var both in Ids(receivables).Intersect(Ids(payables)))
        {
            errors.Add($"receivables, payables: document {both} is on both sides; a document is offset on one side only.");
        }

        if (linesValid && receivables.Count > 0 && payables.Count > 0
            && receivableTotal is decimal receivable && payableTotal is decimal payable && receivable != payable)
        {
            errors.Add($"receivables, payables: they total {Money(receivable)} and {Money(payable)}; a compensation offsets " +
                       "equal sums.");
        }

        if (request.Date == null)
        {
            errors.Add("date: required for a compensation (its issue and completion date).");
        }
    }

    internal static void CheckReference(string? reference, List<string> errors)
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

    private static string Payer(DocumentFacts document) =>
        document.PayerId.HasValue
            ? $"contractor {document.PayerId}{(string.IsNullOrEmpty(document.PayerName) ? string.Empty : $" ({document.PayerName})")}"
            : "no contractor";

    private static bool Is(string? symbol, string expected) => string.Equals(symbol, expected, StringComparison.OrdinalIgnoreCase);

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
