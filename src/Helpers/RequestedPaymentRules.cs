using System.Globalization;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The payment a client asks for on <c>POST /api/documents/sales-invoice</c> and <c>POST /api/documents/receipt</c>:
/// a form (<c>paymentMethodId</c> or <c>paymentMethod</c>), optionally <c>isDeferredPayment</c> and, for a deferred form,
/// <c>dueDate</c> or <c>dueDays</c>. Pure rules; <see cref="RequestedPayment"/> reads Nexo and adds the payment.
/// </summary>
/// <remarks>
/// <para>The kind follows from the form. In SDK 62.0.0.9537 <c>IPlatnosciNaDokumencie.DodajPlatnoscOdroczona(FormaPlatnosci)</c>
/// throws unless <c>FormaPlatnosci.TypPlatnosci.Odroczony</c>, and <c>DodajPlatnoscNatychmiastowa(FormaPlatnosci)</c> throws
/// when it is (<c>PlatnoscDokumentuPart</c>, "Metoda umożliwia dodawanie jedynie odroczonych/natychmiastowych form
/// płatności"). So <c>isDeferredPayment</c> is optional and, when sent, must agree with the form.</para>
/// <para>A request without a form keeps Nexo's default payment
/// (<c>DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu()</c>), exactly as before. Due fields or
/// <c>isDeferredPayment: true</c> without a form are refused: the default payment would ignore them.</para>
/// </remarks>
public static class RequestedPaymentRules
{
    /// <summary>Endpoints (relative to <c>/api/documents</c>) that add the requested payment.</summary>
    public static readonly IReadOnlyList<string> SupportedEndpoints = new[] { "sales-invoice", "receipt" };

    public const string DueDaysField = "dueDays";

    public const int MaxDueDays = 3650;

    /// <summary>For the endpoints that share the request model but add no payment.</summary>
    public static readonly string DueDaysUnsupported =
        $"{DueDaysField} is supported only by POST /api/documents/{string.Join(" and POST /api/documents/", SupportedEndpoints)}";

    public const byte Immediate = 2;
    public const byte Deferred = 3;

    /// <summary>The payment fields of the request.</summary>
    public sealed record Request(int? MethodId, string? MethodName, bool? IsDeferred, DateTime? DueDate, int? DueDays)
    {
        /// <summary>A form is named: the request asks for its own payment instead of Nexo's default.</summary>
        public bool Named => MethodId.HasValue || !string.IsNullOrWhiteSpace(MethodName);

        public bool HasDue => DueDate.HasValue || DueDays.HasValue;
    }

    /// <summary>A payment form as Nexo holds it. <see cref="Deferred"/> is null when the form has no payment type.</summary>
    public sealed record Form(int Id, string Name, bool Active, bool? Deferred, bool Sales);

    /// <summary>A payment on the document before the save.</summary>
    public sealed record Added(int? MethodId, byte Kind, decimal Amount, DateTime? DueDate, int? DueDays);

    /// <summary>What the request asked for, as the response states it.</summary>
    public static string Label(Form form) => $"payment form {form.Id} ({form.Name})";

    /// <summary>Checks of the request alone, before Nexo is read. Empty when it is consistent.</summary>
    public static List<string> CheckRequest(Request request)
    {
        var errors = new List<string>();
        if (request.MethodId.HasValue && !string.IsNullOrWhiteSpace(request.MethodName))
        {
            errors.Add("paymentMethodId, paymentMethod: send one of them.");
        }

        if (request.MethodId is <= 0)
        {
            errors.Add("paymentMethodId: must be greater than 0.");
        }

        if (request.DueDate.HasValue && request.DueDays.HasValue)
        {
            errors.Add("dueDate, dueDays: send one of them.");
        }

        if (request.DueDays is < 0 or > MaxDueDays)
        {
            errors.Add($"dueDays: must be between 0 and {MaxDueDays}.");
        }

        if (request.DueDate is { } dueDate && (dueDate.Year < 2000 || dueDate.Year > 2099))
        {
            errors.Add($"dueDate: {Day(dueDate)} is outside 2000-2099.");
        }

        if (!request.Named)
        {
            var orphans = new List<string>();
            if (request.IsDeferred == true) orphans.Add("isDeferredPayment");
            if (request.DueDate.HasValue) orphans.Add("dueDate");
            if (request.DueDays.HasValue) orphans.Add(DueDaysField);
            if (orphans.Count > 0)
            {
                errors.Add($"{string.Join(", ", orphans)}: send paymentMethodId or paymentMethod with {(orphans.Count == 1 ? "it" : "them")}; " +
                           "without a form Nexo adds its default payment, which does not apply them.");
            }
        }

        return errors;
    }

    /// <summary>
    /// The requested form among Nexo's forms: by id, or by exact name (case ignored). Several forms with that name: the
    /// only active one, else a refusal naming their ids.
    /// </summary>
    public static (Form? Form, string? Refusal) Resolve(IReadOnlyCollection<Form> forms, Request request)
    {
        if (request.MethodId is int id)
        {
            var byId = forms.FirstOrDefault(f => f.Id == id);
            return byId == null
                ? (null, $"paymentMethodId: no payment form {id} in Nexo (GET /api/dictionary/payment-methods).")
                : (byId, null);
        }

        var name = request.MethodName!.Trim();
        var named = forms.Where(f => string.Equals(f.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0)
        {
            return (null, $"paymentMethod: no payment form named \"{name}\" in Nexo; send paymentMethodId " +
                          "(GET /api/dictionary/payment-methods).");
        }

        if (named.Count == 1)
        {
            return (named[0], null);
        }

        var active = named.Where(f => f.Active).ToList();
        return active.Count == 1
            ? (active[0], null)
            : (null, $"paymentMethod: {named.Count} payment forms are named \"{name}\" " +
                     $"(ids {string.Join(", ", named.Select(f => f.Id).OrderBy(x => x))}); send paymentMethodId.");
    }

    /// <summary>
    /// Whether the form fits the request and a sales document. <paramref name="issueDate"/> is the document's date
    /// (the request's <c>issueDate</c>, else today): an immediate payment is paid on it.
    /// </summary>
    public static string? CheckForm(Form form, Request request, DateTime issueDate)
    {
        if (!form.Active)
        {
            return $"payment: {Label(form)} is inactive in Nexo.";
        }

        if (form.Deferred is not bool deferred)
        {
            return $"payment: {Label(form)} has no payment type in Nexo.";
        }

        if (!form.Sales)
        {
            return $"payment: {Label(form)} is not a sales payment form in Nexo.";
        }

        if (request.IsDeferred is bool asked && asked != deferred)
        {
            return $"isDeferredPayment: {(asked ? "true" : "false")}, but {Label(form)} is " +
                   $"{(deferred ? "a deferred form in Nexo" : "an immediate form in Nexo (paid at issue)")}; " +
                   "send a form of the kind you want, or leave isDeferredPayment out and the form decides.";
        }

        if (!deferred)
        {
            if (request.DueDays is > 0)
            {
                return $"dueDays: {Label(form)} is an immediate form, paid at issue; a term of {request.DueDays} days needs a deferred form.";
            }

            if (request.DueDate is { } dueDate && dueDate.Date > issueDate.Date)
            {
                return $"dueDate: {Label(form)} is an immediate form, paid at issue ({Day(issueDate)}); " +
                       $"a due date of {Day(dueDate)} needs a deferred form.";
            }
        }

        return null;
    }

    /// <summary>
    /// Why <c>IPlatnosciNaDokumencie.CzyMoznaDodacPlatnosc</c> may have said no, from the facts the bridge can read. Nexo
    /// refuses a deferred form when the document has no buyer, or the buyer does not allow merchant credit
    /// (<c>Podmiot.ZezwalajNaKredytKupiecki</c>, unless the form is one instalment due the same day); it also refuses a
    /// form of another currency, one the cash register excludes, and a non-deferred form in a branch with its own cash
    /// register.
    /// </summary>
    public static string NotAllowed(Form form, bool hasBuyer, bool? buyerAllowsCredit)
    {
        var reason = form.Deferred == true && !hasBuyer
            ? " A deferred payment needs a buyer on the document."
            : form.Deferred == true && buyerAllowsCredit == false
                ? " The buyer does not allow merchant credit (ZezwalajNaKredytKupiecki), which a deferred form needs."
                : " Nexo also refuses a form of another currency, one the cash register excludes, and an immediate form in a " +
                  "branch with its own cash register.";
        return $"payment: Nexo does not allow {Label(form)} on this document (CzyMoznaDodacPlatnosc is false).{reason}";
    }

    /// <summary>A deferred form whose schedule (<c>FormaPlatnosci.HarmonogramSplat</c>) made several payments.</summary>
    public static string SplitByForm(Form form, int count) => count == 0
        ? $"payment: Nexo added no payment of {Label(form)}."
        : $"payment: {Label(form)} splits the payment into {count} instalments in Nexo; dueDate and dueDays apply to one payment.";

    /// <summary>
    /// The payments on the document right before the save: every one of the requested form and kind, together the amount
    /// to pay, and one payment due as asked when a due date or term was sent. A deferred form without one keeps Nexo's
    /// schedule (one or more instalments). Empty when they match.
    /// </summary>
    public static List<string> CheckBeforeSave(IReadOnlyList<Added> payments, Form form, Request request, decimal amountToPay)
    {
        var deferred = form.Deferred == true;
        var reasons = new List<string>();
        if (payments.Count == 0)
        {
            reasons.Add($"payment: the document has no payment, expected {Label(form)}.");
            return reasons;
        }

        if (payments.Count > 1 && (!deferred || request.HasDue))
        {
            reasons.Add($"payment: the document has {payments.Count} payments " +
                        $"({string.Join(", ", payments.Select(Describe))}), expected one of {Label(form)}.");
            return reasons;
        }

        foreach (var payment in payments)
        {
            if (payment.MethodId != form.Id)
            {
                reasons.Add($"payment: Nexo holds {Describe(payment)}, the request {Label(form)}.");
            }
            else if (payment.Kind != (deferred ? Deferred : Immediate))
            {
                reasons.Add($"payment: Nexo made the payment of {Label(form)} {KindName(payment.Kind)?.ToLowerInvariant() ?? "of an unknown kind"}, " +
                            $"expected {(deferred ? "deferred" : "immediate")}.");
            }
        }

        var total = payments.Sum(p => p.Amount);
        if (Money(total) != Money(amountToPay))
        {
            reasons.Add($"payment: the payment is {Format(total)}, the amount to pay {Format(amountToPay)}.");
        }

        if (deferred)
        {
            var first = payments[0];
            if (request.DueDate is { } dueDate && first.DueDate?.Date != dueDate.Date)
            {
                reasons.Add($"dueDate: Nexo holds {(first.DueDate.HasValue ? Day(first.DueDate.Value) : "no due date")}, the request {Day(dueDate)}.");
            }

            if (request.DueDays is int days && first.DueDays != days)
            {
                reasons.Add($"dueDays: Nexo holds {first.DueDays?.ToString(CultureInfo.InvariantCulture) ?? "no term"}, the request {days}.");
            }

            foreach (var negative in payments.Where(p => p.DueDays is < 0))
            {
                reasons.Add($"dueDate: {(negative.DueDate.HasValue ? Day(negative.DueDate.Value) : "the due date")} is " +
                            $"{-negative.DueDays} days before the date Nexo counts the term from (the issue or sale date).");
            }
        }

        return reasons;
    }

    public static string? KindName(byte kind) => kind switch
    {
        1 => "Prepayment",
        Immediate => "Immediate",
        Deferred => "Deferred",
        _ => null,
    };

    private static string Describe(Added payment) =>
        $"{KindName(payment.Kind)?.ToLowerInvariant() ?? "unknown"} form {payment.MethodId?.ToString(CultureInfo.InvariantCulture) ?? "none"}: {Format(payment.Amount)}";

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Format(decimal value) => Money(value).ToString("0.00", CultureInfo.InvariantCulture);

    private static string Day(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
