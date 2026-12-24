using System.Globalization;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The checks of <c>PUT /api/documents/{id}/payment-terms</c> that need no SDK: the request, the payment it expects, and
/// the document's facts as read from Nexo (<see cref="DocumentFacts"/>). <see cref="DocumentPaymentTermsWriter"/> runs
/// them before the document is opened; any refusal leaves it as it was.
/// </summary>
/// <remarks>
/// <para>
/// What an immediate payment leaves in Nexo (SDK 62.0.0.9537, <c>KoordynatorPlatnosci</c>
/// <c>IPlatnosciNatychmiastowe.Utworz</c>): a KP or KW (<c>OperacjaKasowa</c>) when the form's type is
/// <c>TypPlatnosci.Kasowy</c>; a bank operation (<c>OperacjaBankowa</c>, no number) when it is <c>Bankowy</c>; otherwise
/// only a settlement record (<c>PlatnoscDokumentu.Rozrachunek</c>). Either way it settles the document's own settlement
/// (<c>Dokument.Rozrachunek</c>) through one <c>Rozliczenie</c>. Removing the payment and saving makes Nexo delete that
/// finance document in the same save (<c>ZsynchronizujPlatnosciNatychmiastowe</c> → <c>DeleteOrCancel</c>).
/// </para>
/// <para>
/// So the bridge changes a payment only when that finance document settles this document and nothing else, and the
/// document is settled by nothing else: every <c>Rozliczenie</c> of the document's settlement pairs it with the payment's
/// own settlement, and every one of the payment's pairs it with the document's. A document paid by a BP or BW, a KP of
/// several documents, a compensation or a prepayment drawn from the KP is refused with the reason.
/// </para>
/// </remarks>
public static class DocumentPaymentTermsRules
{
    /// <summary>The document symbols this endpoint changes; <c>GET /api/documents/capabilities</c> → <c>documentPaymentTerms</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedSymbols = new[] { "FS", "KFS", "FZ", "KFZ" };

    /// <summary>Nexo's company currency in Poland; documents in another one are refused.</summary>
    public const string SystemCurrency = "PLN";

    /// <summary>Longest term in days accepted in <c>dueDays</c>.</summary>
    public const int MaxDueDays = 3650;

    /// <summary><c>InsERT.Moria.Dokumenty.Logistyka.RodzajPlatnosci</c>.</summary>
    public const byte Prepayment = 1;

    /// <inheritdoc cref="Prepayment"/>
    public const byte Immediate = 2;

    /// <inheritdoc cref="Prepayment"/>
    public const byte Deferred = 3;

    /// <summary><c>InsERT.Moria.Rozrachunki.RodzajRozliczenia.Kompensata</c>.</summary>
    public const int Compensation = 3;

    /// <summary>
    /// <c>StatusKSeF</c> values of a document sent to KSeF or on its way there: <c>WTrakcieWysylania</c>, <c>Wyslano</c>,
    /// <c>PrzyjetoWKsef</c>, <c>PobranoUPO</c>, <c>NumerNadanyRecznie</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> SentKsefStatuses = new[]
    {
        "WTrakcieWysylania", "Wyslano", "PrzyjetoWKsef", "PobranoUPO", "NumerNadanyRecznie"
    };

    /// <summary>
    /// The only <c>StatusKSeF</c> values of a sales document whose payment may change: no e-invoice was generated yet, or
    /// none will be. A generated e-invoice holds the payment (FA(3) <c>Platnosc</c>) even before it is sent, so every other
    /// status, and one that cannot be read, refuses.
    /// </summary>
    public static IReadOnlyList<string> PassingKsefStatuses => DocumentPartyRules.PassingKsefStatuses;

    /// <summary>
    /// Whether the document's KSeF state fixes its payment: a sales document with a KSeF number, an e-invoice or a status
    /// outside <see cref="PassingKsefStatuses"/>. A purchase invoice is only received from KSeF.
    /// </summary>
    public static bool KsefFixesPayment(DocumentFacts document) =>
        IsSales(document.Symbol)
        && (!string.IsNullOrWhiteSpace(document.KsefNumber)
            || document.ElectronicDocuments > 0
            || document.KsefStatus == null
            || !PassingKsefStatuses.Contains(document.KsefStatus, StringComparer.Ordinal));

    private static readonly string[] SalesSymbols = { "FS", "KFS" };
    private static readonly string[] Kinds = { "Prepayment", "Immediate", "Deferred" };

    /// <summary>What Nexo created for an immediate payment (<see cref="FinanceDocument"/>).</summary>
    public enum FinanceKind
    {
        /// <summary>KP: <c>OperacjaKasowa</c> with <c>Wplyw</c>.</summary>
        CashReceipt,

        /// <summary>KW: <c>OperacjaKasowa</c> without <c>Wplyw</c>.</summary>
        CashDisbursement,

        /// <summary><c>OperacjaBankowa</c> with <c>Wplyw</c>.</summary>
        BankReceipt,

        /// <summary><c>OperacjaBankowa</c> without <c>Wplyw</c>.</summary>
        BankDisbursement,

        /// <summary>Only a settlement record (<c>PlatnoscDokumentu.Rozrachunek</c>).</summary>
        SettlementOnly,

        /// <summary>A <c>PrzeplywFinansowy</c> that is neither a cash nor a bank operation: never removed by the bridge.</summary>
        Other,
    }

    /// <summary>
    /// The finance document of an immediate payment: its id (the operation's, or the settlement's for
    /// <see cref="FinanceKind.SettlementOnly"/>), the payment it was created for (<c>PrzeplywFinansowy.PlatnoscDokumentu</c>,
    /// null when Nexo does not say), its own settlement (<c>PrzeplywFinansowy.Rozrachunek</c>), whether a bank statement
    /// line holds it (<c>OperacjaBankowa.PozycjaWyciagu</c>) and whether a document draws a prepayment from it.
    /// </summary>
    public sealed record FinanceDocument(
        FinanceKind Kind,
        int Id,
        string? Number,
        decimal Amount,
        DateTime? Date,
        string? CashRegister,
        string? BankAccount,
        int? SourcePaymentId,
        int? SettlementId,
        bool OnBankStatement,
        bool UsedAsPrepayment);

    /// <summary>One payment of the document (<c>PlatnoscDokumentu</c>) with its finance document, if any.</summary>
    public sealed record Payment(
        int Id,
        byte Kind,
        int? MethodId,
        string? MethodName,
        decimal Amount,
        DateTime? DueDate,
        int? DueDays,
        FinanceDocument? Finance);

    /// <summary>
    /// One settlement entry (<c>PozycjaRozliczenia</c> <see cref="EntryId"/>) of the settlement
    /// <see cref="SettlementId"/>: its <c>Rozliczenie</c> and that one's kind (<c>RodzajRozliczenia</c>), the amount on
    /// this side, and the other settlements the <c>Rozliczenie</c> pairs it with.
    /// </summary>
    public sealed record Link(
        int SettlementId,
        int EntryId,
        int RozliczenieId,
        int Kind,
        decimal Amount,
        IReadOnlyList<int> OtherSettlementIds);

    /// <summary>
    /// What Nexo holds for the document: symbol and number, whether it is cancelled, from a fiscal device, its currency,
    /// branch, KSeF number and status, the amount to pay (<c>KwotaDoZaplaty</c>), its settlement and instalments, its
    /// payments, every <see cref="Link"/> of its settlement and of its payments' settlements, and the number of its
    /// e-invoices (<c>DokumentyElektroniczne</c>).
    /// </summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        bool Canceled,
        bool FromFiscalDevice,
        string? Currency,
        string? Branch,
        string? KsefNumber,
        string? KsefStatus,
        decimal AmountToPay,
        int? SettlementId,
        int Installments,
        IReadOnlyList<Payment> Payments,
        IReadOnlyList<Link> Links,
        int ElectronicDocuments = 0);

    /// <summary>The payment form a request names, as Nexo holds it (<c>FormaPlatnosci</c>, <c>TypPlatnosci</c>); Cash: <c>Kasowy</c>.</summary>
    public sealed record FormFacts(
        int Id, string? Name, bool Active, bool? Deferred, bool? Sales, bool? Purchase, string? Currency, bool? Cash = null);

    /// <summary>"Prepayment", "Immediate" or "Deferred" for <c>RodzajPlatnosci</c>, as <c>GET /api/documents/{id}</c> names it.</summary>
    public static string? KindName(byte kind) => kind switch
    {
        Prepayment => "Prepayment",
        Immediate => "Immediate",
        Deferred => "Deferred",
        _ => null,
    };

    /// <summary>True for FS and KFS (a receivable), false for FZ and KFZ.</summary>
    public static bool IsSales(string? symbol) => SalesSymbols.Contains(symbol, StringComparer.Ordinal);

    /// <summary>
    /// Checks of the request that need no SDK, one message per problem, prefixed with the field. Fields the endpoint does
    /// not know are refused, not ignored.
    /// </summary>
    public static List<string> CheckRequest(DocumentPaymentTermsRequest request)
    {
        var errors = new List<string>();
        errors.AddRange(Unknown(request.UnknownFields, string.Empty));

        var byName = request.PaymentMethod != null;
        if (request.PaymentMethodId.HasValue == byName)
        {
            errors.Add("paymentMethodId, paymentMethod: send one of them.");
        }
        else if (request.PaymentMethodId is <= 0)
        {
            errors.Add("paymentMethodId: must be greater than 0.");
        }
        else if (byName && string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            errors.Add("paymentMethod: must not be empty.");
        }

        if (request.PaymentDate.HasValue)
        {
            errors.AddRange(DocumentImmediatePaymentRules.CheckRequest(request));
        }
        else if (request.DueDate.HasValue == request.DueDays.HasValue)
        {
            errors.Add("dueDate, dueDays: send one of them.");
        }
        else if (request.DueDays is int days && (days < 0 || days > MaxDueDays))
        {
            errors.Add($"dueDays: must be between 0 and {MaxDueDays}.");
        }
        else if (request.DueDate is DateTime due && (due.Year < 2000 || due.Year > 2099))
        {
            errors.Add("dueDate: must be a date between 2000 and 2099.");
        }

        if (request.Expected is { } expected)
        {
            errors.AddRange(Unknown(expected.UnknownFields, "expected."));
            if (expected.Kind == null && expected.PaymentMethodId == null && expected.PaymentMethod == null && expected.Amount == null)
            {
                errors.Add("expected: name at least one of kind, paymentMethodId, paymentMethod, amount (or leave it out).");
            }

            if (expected.Kind != null && !Kinds.Contains(expected.Kind, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"expected.kind: '{expected.Kind}' is not one of {string.Join(", ", Kinds)}.");
            }

            if (expected.PaymentMethodId != null && expected.PaymentMethod != null)
            {
                errors.Add("expected.paymentMethodId, expected.paymentMethod: send one of them.");
            }

            if (expected.Amount is decimal amount && amount != Math.Round(amount, 2))
            {
                errors.Add("expected.amount: at most 2 decimal places.");
            }
        }

        return errors;
    }

    /// <summary>
    /// How the document's payment differs from <paramref name="expected"/>: one message per difference, empty when it is
    /// as expected. A document with more or less than one payment never matches.
    /// </summary>
    public static List<string> CheckExpected(ExpectedDocumentPayment expected, DocumentFacts document)
    {
        var differences = new List<string>();
        if (document.Payments.Count != 1)
        {
            differences.Add($"expected: {Name(document)} has {document.Payments.Count} payments, not one.");
            return differences;
        }

        var payment = document.Payments[0];
        var kind = KindName(payment.Kind);
        if (expected.Kind != null && !string.Equals(expected.Kind, kind, StringComparison.OrdinalIgnoreCase))
        {
            differences.Add($"expected.kind: the payment is {kind ?? "of unknown kind"}, expected {expected.Kind}.");
        }

        if (expected.PaymentMethodId is int methodId && payment.MethodId != methodId)
        {
            differences.Add($"expected.paymentMethodId: the payment form is {Form(payment)}, expected {methodId}.");
        }

        if (expected.PaymentMethod != null
            && !string.Equals(expected.PaymentMethod.Trim(), payment.MethodName?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            differences.Add($"expected.paymentMethod: the payment form is {Form(payment)}, expected {expected.PaymentMethod}.");
        }

        if (expected.Amount is decimal amount && amount != payment.Amount)
        {
            differences.Add($"expected.amount: the payment is {Money(payment.Amount)}, expected {Money(amount)}.");
        }

        return differences;
    }

    /// <summary>
    /// True when the document already has exactly the requested payment: one deferred payment in form
    /// <paramref name="formId"/> for the amount to pay, due on <paramref name="dueDate"/> (or in
    /// <paramref name="dueDays"/> days), and nothing settles it. A replay of a change that was saved is answered with the
    /// document as it is, nothing changed.
    /// </summary>
    public static bool IsAlreadyApplied(DocumentFacts document, int formId, DateTime? dueDate, int? dueDays)
    {
        if (document.Payments.Count != 1) return false;

        var payment = document.Payments[0];
        return payment.Kind == Deferred
               && payment.MethodId == formId
               && payment.Amount == document.AmountToPay
               && payment.Finance == null
               && (dueDate is not DateTime date || payment.DueDate?.Date == date.Date)
               && (dueDays is not int days || payment.DueDays == days)
               && !LinksOf(document, document.SettlementId).Any();
    }

    /// <summary>
    /// Whether the bridge may replace the document's payment: the refusals, each naming the document or the finance
    /// document, empty when it may. A document outside <paramref name="grantedBranches"/> (the API key's branches,
    /// <see cref="RequestBranch.Granted"/>; empty: no limit) gets only the refusal a missing one gets
    /// (<see cref="RequestBranch.NotAccessible"/>) and nothing else is said of it; the writer answers it before this, as
    /// not found (<see cref="Accessible"/>).
    /// </summary>
    public static List<string> CheckDocument(DocumentFacts document, IReadOnlyCollection<string> grantedBranches)
    {
        if (!Accessible(document, grantedBranches))
        {
            return new List<string> { RequestBranch.NotAccessible("documentId", document.Id) };
        }

        var errors = new List<string>();
        var name = Name(document);
        if (document.Symbol != null && document.Symbol.StartsWith("PA", StringComparison.Ordinal))
        {
            errors.Add($"{name}: receipts are not changed by this endpoint (a receipt is paid at the till).");
            return errors;
        }

        if (!SupportedSymbols.Contains(document.Symbol, StringComparer.Ordinal))
        {
            errors.Add($"{name}: only {string.Join(", ", SupportedSymbols)} are changed by this endpoint.");
            return errors;
        }

        if (document.Canceled) errors.Add($"{name}: it is cancelled.");
        if (document.FromFiscalDevice) errors.Add($"{name}: it comes from a fiscal device.");

        if (!string.Equals(document.Currency, SystemCurrency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: it is in {document.Currency ?? "an unknown currency"}; only {SystemCurrency} documents are changed.");
        }

        if (KsefRefusal(document) is { } ksef) errors.Add(ksef);

        if (document.SettlementId == null)
        {
            errors.Add($"{name}: Nexo holds no settlement (rozrachunek) for it.");
        }
        else if (document.Installments > 1)
        {
            errors.Add($"{name}: its settlement has {document.Installments} instalments; only a single payment is changed.");
        }

        if (document.Payments.Count != 1)
        {
            errors.Add(document.Payments.Count == 0
                ? $"{name}: it has no payment."
                : $"{name}: it has {document.Payments.Count} payments; only a document with a single payment is changed.");
            return errors;
        }

        var payment = document.Payments[0];
        if (payment.Amount != document.AmountToPay)
        {
            errors.Add($"{name}: its payment is {Money(payment.Amount)}, the amount to pay {Money(document.AmountToPay)}; " +
                       "only a payment of the full amount is changed.");
        }

        switch (payment.Kind)
        {
            case Immediate:
                errors.AddRange(CheckImmediate(document, payment));
                break;
            case Deferred:
                errors.AddRange(CheckDeferred(document, payment));
                break;
            default:
                errors.Add($"{name}: its payment is {KindName(payment.Kind) ?? $"of kind {payment.Kind}"}; only an immediate or " +
                           "a deferred payment is changed.");
                break;
        }

        return errors;
    }

    /// <summary>
    /// Why the document's KSeF state keeps its payment (<see cref="KsefFixesPayment"/>), or a purchase invoice's sent status;
    /// null when it does not. Asked before the document is opened and again on what Nexo holds once it is.
    /// </summary>
    public static string? KsefRefusal(DocumentFacts document)
    {
        var name = Name(document);

        // A sales invoice's payment terms are part of the invoice sent to KSeF (FA(3) Platnosc); a purchase invoice is only
        // received from KSeF, so its status, not its number, says whether it was sent.
        if (IsSales(document.Symbol) && !string.IsNullOrWhiteSpace(document.KsefNumber))
        {
            return $"{name}: it has KSeF number {document.KsefNumber}; an invoice sent to KSeF keeps its payment terms.";
        }

        if (document.KsefStatus != null && SentKsefStatuses.Contains(document.KsefStatus, StringComparer.Ordinal))
        {
            return $"{name}: its KSeF status is {document.KsefStatus}; an invoice sent to KSeF keeps its payment terms.";
        }

        if (!KsefFixesPayment(document)) return null;
        if (document.ElectronicDocuments > 0)
        {
            return $"{name}: Nexo holds {document.ElectronicDocuments} e-invoice(s) for it (DokumentElektroniczny), generated " +
                   "with its payment terms.";
        }

        return document.KsefStatus == null
            ? $"{name}: its KSeF status could not be read, so it cannot be shown that no e-invoice holds its payment terms; " +
              "nothing was changed."
            : $"{name}: its KSeF status is {document.KsefStatus}; an e-invoice was generated with its payment terms. Only " +
              $"{string.Join(", ", PassingKsefStatuses)} are changed here.";
    }

    /// <summary>
    /// Whether a key granted <paramref name="grantedBranches"/> (<see cref="RequestBranch.Granted"/>; empty: no limit) may
    /// change the document: it was entered in one of them (<see cref="RequestBranch.Grants"/>). One it may not is answered
    /// exactly as a missing one (<see cref="RequestBranch.NotAccessible"/>), first and alone: before a replay
    /// (<c>changed: false</c>), the expected payment (409) and every other check.
    /// </summary>
    public static bool Accessible(DocumentFacts document, IReadOnlyCollection<string> grantedBranches) =>
        RequestBranch.Grants(grantedBranches, document.Branch);

    /// <summary>
    /// Whether <paramref name="form"/> may be the document's deferred payment: active, of a deferred type
    /// (<c>TypPlatnosci.Odroczony</c>), for sales or purchases as the document, and in the document's currency.
    /// </summary>
    public static List<string> CheckForm(FormFacts form, DocumentFacts document)
    {
        var errors = new List<string>();
        var name = $"payment form {form.Name ?? "?"} ({form.Id})";
        if (!form.Active) errors.Add($"paymentMethod: {name} is inactive.");
        if (form.Deferred != true)
        {
            errors.Add($"paymentMethod: {name} is not a deferred payment type in Nexo (TypPlatnosci.Odroczony); choose e.g. Przelew.");
        }

        var sales = IsSales(document.Symbol);
        if (sales && form.Sales == false) errors.Add($"paymentMethod: {name} is not for sales documents.");
        if (!sales && form.Purchase == false) errors.Add($"paymentMethod: {name} is not for purchase documents.");

        if (form.Currency != null && !string.Equals(form.Currency, document.Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"paymentMethod: {name} is in {form.Currency}, the document in {document.Currency ?? "an unknown currency"}.");
        }

        return errors;
    }

    /// <summary>
    /// What a saved deferred payment has that the request did not ask for: anything but one deferred payment in form
    /// <paramref name="formId"/> for <paramref name="amountToPay"/> with the requested term, or a finance document of the
    /// replaced payment that Nexo still holds (<paramref name="stillHeld"/>). Empty when the save kept the request.
    /// </summary>
    public static List<string> SavedDifferences(
        IReadOnlyList<DocumentPaymentDto> payments, int formId, decimal amountToPay, DateTime? dueDate, int? dueDays, FinanceDocument? stillHeld)
    {
        var differences = new List<string>();
        var single = payments.Count == 1 ? payments[0] : null;
        if (single == null || single.Kind != KindName(Deferred) || single.PaymentMethodId != formId || single.Amount != amountToPay
            || (dueDate is DateTime date && single.DueDate?.Date != date.Date) || (dueDays is int days && single.DueDays != days))
        {
            differences.Add("Nexo saved payments that differ from the request; see payments.");
        }

        if (stillHeld != null)
        {
            differences.Add($"Nexo still holds {Describe(stillHeld)} after the save; check it in Nexo.");
        }

        return differences;
    }

    /// <summary>
    /// The warning of a repeated request whose deferred payment the document already has: a finance document an earlier save
    /// left in Nexo has no link to the document any more, so this answer cannot tell whether it is gone.
    /// </summary>
    public static string ReplayWarning(string name) =>
        $"{name}: this answer does not confirm that the KP/KW or bank operation of its former payment is gone. If an earlier " +
        "answer to this change was a 500, look in Nexo for that answer's removedFinanceDocument.";

    /// <summary>"documentId 12 (FS 5/2024)".</summary>
    public static string Name(DocumentFacts document)
    {
        var label = document.Number ?? document.Symbol;
        return string.IsNullOrEmpty(label) ? $"documentId {document.Id}" : $"documentId {document.Id} ({label})";
    }

    /// <summary>"KP 12/KAS/2022 (id 345)", "bank operation 77 (mBank)", "settlement record 91".</summary>
    public static string Describe(FinanceDocument finance) => finance.Kind switch
    {
        FinanceKind.CashReceipt => $"{CashNumber("KP", finance.Number)} (id {finance.Id})",
        FinanceKind.CashDisbursement => $"{CashNumber("KW", finance.Number)} (id {finance.Id})",
        FinanceKind.BankReceipt or FinanceKind.BankDisbursement =>
            $"bank operation {finance.Id}{(finance.BankAccount == null ? string.Empty : $" ({finance.BankAccount})")}",
        FinanceKind.SettlementOnly => $"settlement record {finance.Id}",
        _ => $"finance document {finance.Id}",
    };

    /// <summary>
    /// An immediate payment may go when its finance document settles this document and nothing else (see the class
    /// remarks), and Nexo would delete it.
    /// </summary>
    private static List<string> CheckImmediate(DocumentFacts document, Payment payment)
    {
        var errors = new List<string>();
        var name = Name(document);
        var finance = payment.Finance;
        if (finance == null)
        {
            errors.Add($"{name}: Nexo holds neither a KP/KW, a bank operation nor a settlement record for its immediate payment; " +
                       "it is not changed by the bridge.");
            return errors;
        }

        var label = Describe(finance);
        if (finance.Kind == FinanceKind.Other)
        {
            errors.Add($"{name}: {label} is neither a cash nor a bank operation; it is not removed by the bridge.");
        }

        if (finance.SourcePaymentId is int source && source != payment.Id)
        {
            errors.Add($"{name}: {label} belongs to another payment ({source}); it is not removed by the bridge.");
        }

        if (Math.Abs(finance.Amount) != Math.Abs(payment.Amount))
        {
            errors.Add($"{name}: {label} is for {Money(Math.Abs(finance.Amount))}, the payment {Money(Math.Abs(payment.Amount))}; " +
                       "it is not removed by the bridge.");
        }

        if (finance.OnBankStatement)
        {
            errors.Add($"{name}: {label} is on a bank statement; it is not removed by the bridge.");
        }

        if (finance.UsedAsPrepayment)
        {
            // Nexo's own refusal (PlatnoscNatychmiastowaBase.CzyEdycjaDozwolona).
            errors.Add($"{name}: {label} is used as a prepayment of another document; Nexo does not allow changing it.");
        }

        foreach (var link in LinksOf(document, document.SettlementId))
        {
            if (finance.SettlementId == null || !IsOnly(link.OtherSettlementIds, finance.SettlementId.Value))
            {
                errors.Add($"{name}: it is settled by {What(link)} with settlement {Others(link)}, not by its immediate payment; " +
                           "change it in Nexo.");
            }
        }

        foreach (var link in LinksOf(document, finance.SettlementId))
        {
            if (document.SettlementId == null || !IsOnly(link.OtherSettlementIds, document.SettlementId.Value))
            {
                errors.Add($"{name}: {label} also settles settlement {Others(link)} ({What(link)}); it is not removed by the bridge.");
            }
        }

        return errors;
    }

    /// <summary>A deferred payment may be replaced only while nothing settles the document.</summary>
    private static List<string> CheckDeferred(DocumentFacts document, Payment payment)
    {
        var errors = new List<string>();
        var name = Name(document);
        if (payment.Finance != null)
        {
            errors.Add($"{name}: its deferred payment has {Describe(payment.Finance)}; it is not changed by the bridge.");
        }

        foreach (var link in LinksOf(document, document.SettlementId))
        {
            errors.Add($"{name}: it is already settled by {What(link)} with settlement {Others(link)}; change it in Nexo.");
        }

        return errors;
    }

    /// <summary>The KP/KW number as Nexo holds it, with the symbol in front when it lacks one.</summary>
    private static string CashNumber(string symbol, string? number) =>
        string.IsNullOrWhiteSpace(number) ? $"{symbol} (no number)"
        : number.StartsWith(symbol, StringComparison.OrdinalIgnoreCase) ? number
        : $"{symbol} {number}";

    private static IEnumerable<Link> LinksOf(DocumentFacts document, int? settlementId) =>
        settlementId is int id ? document.Links.Where(l => l.SettlementId == id) : Enumerable.Empty<Link>();

    private static bool IsOnly(IReadOnlyList<int> others, int settlementId) =>
        others.Count > 0 && others.All(other => other == settlementId);

    private static string What(Link link) =>
        link.Kind == Compensation ? $"compensation {link.RozliczenieId}" : $"settlement entry {link.RozliczenieId}";

    private static string Others(Link link) =>
        link.OtherSettlementIds.Count == 0 ? "(none)" : string.Join(", ", link.OtherSettlementIds);

    private static string Form(Payment payment) =>
        payment.MethodId == null ? "none" : $"{payment.MethodName ?? "?"} ({payment.MethodId})";

    private static IEnumerable<string> Unknown(Dictionary<string, System.Text.Json.JsonElement>? fields, string prefix) =>
        (fields ?? new Dictionary<string, System.Text.Json.JsonElement>()).Keys
        .OrderBy(key => key, StringComparer.Ordinal)
        .Select(key => $"{prefix}{key}: not applied by this endpoint.");

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
