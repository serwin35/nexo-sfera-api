using System.Globalization;
using NexoSferaApi.Models.Requests;
using Terms = NexoSferaApi.Helpers.DocumentPaymentTermsRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// The checks of <c>PUT /api/documents/{id}/payment-terms</c> with <c>paymentDate</c>: an unpaid deferred payment of a
/// saved FS or FZ replaced with one immediate payment (e.g. Gotówka), for which Nexo itself creates the KP/KW, the bank
/// operation or the settlement record on that date. No SDK here; <see cref="DocumentPaymentTermsWriter"/> reads the facts.
/// The refusals are in Polish: an accountant reads them.
/// </summary>
/// <remarks>
/// SDK 63.0.0.9652: <c>PlatnoscDokumentu.Data</c> ("Inna data płatności") is the date of the finance document; without it
/// Nexo takes the document's own date. A KP/KW is refused by Nexo on or before the last cash report of the register's
/// Kasa and before the opening of its current session, but only while saving (<c>OperacjaKasowaBO.WalidujPoprawnoscDaty</c>),
/// so a dry run checks both here. No open cash report is needed.
/// </remarks>
public static class DocumentImmediatePaymentRules
{
    /// <summary>The document symbols that take an immediate payment; <c>capabilities</c> → <c>documentImmediatePayment</c>.</summary>
    public static readonly IReadOnlyList<string> SupportedSymbols = new[] { "FS", "FZ" };

    /// <summary>
    /// What else decides the change: the cash register of the finance document (<c>Dokument.StanowiskoKasowe</c>, or the
    /// branch's main one when the document has none), the end of the last cash report of its Kasa and the opening of its
    /// current session, the accounting and send status (<c>DokumentDoKsiegowania</c>), the number of corrections, the
    /// period locks, the document's date the lock follows (null: unknown) and its issue date.
    /// </summary>
    public sealed record State(
        string? CashRegister,
        DateTime? LastCashReportEnd,
        DateTime? SessionOpened,
        byte? BookingStatus,
        byte? SendStatus,
        int Corrections,
        DateTime? SubiektLock,
        DateTime? AccountingLock,
        bool LockUnreadable,
        DateTime? LockDate,
        DateTime? IssueDate);

    /// <summary>The request's <c>paymentDate</c>; empty when it has none. Called by <see cref="Terms.CheckRequest"/>.</summary>
    public static IEnumerable<string> CheckRequest(DocumentPaymentTermsRequest request)
    {
        if (request.PaymentDate is not DateTime date) yield break;
        if (request.DueDate.HasValue || request.DueDays.HasValue)
        {
            yield return "paymentDate: podaj datę płatności natychmiastowej (paymentDate) albo termin odroczonej (dueDate, dueDays), nie oba.";
        }

        if (date.Year < 2000 || date.Year > 2099)
        {
            yield return "paymentDate: data musi być z lat 2000–2099.";
        }
    }

    /// <summary>
    /// True when the document already has exactly this payment: one immediate payment in form <paramref name="formId"/> for
    /// the full amount, whose finance document is dated <paramref name="date"/>. A replay changes nothing.
    /// </summary>
    public static bool IsAlreadyApplied(Terms.DocumentFacts document, int formId, DateTime date)
    {
        if (document.Payments.Count != 1) return false;

        var payment = document.Payments[0];
        return payment.Kind == Terms.Immediate
               && payment.MethodId == formId
               && payment.Amount == document.AmountToPay
               && payment.Finance is { } finance
               && Math.Abs(finance.Amount) == Math.Abs(payment.Amount)
               && finance.Date?.Date == date.Date;
    }

    /// <summary>
    /// Whether the document's payment may become an immediate one in <paramref name="form"/> on <paramref name="date"/>:
    /// the refusals in Polish, empty when it may. The caller has checked the API key's branches first.
    /// </summary>
    public static List<string> Check(
        Terms.DocumentFacts document, Terms.FormFacts form, State state, DateTime date, DateTime today)
    {
        var errors = new List<string>();
        var name = Terms.Name(document);
        if (document.Symbol is "KFS" or "KFZ")
        {
            errors.Add($"{name}: to korekta; płatność natychmiastową zmienia się tylko na {string.Join(" i ", SupportedSymbols)}. Zmień ją w nexo.");
            return errors;
        }

        if (!SupportedSymbols.Contains(document.Symbol, StringComparer.Ordinal))
        {
            errors.Add($"{name}: płatność natychmiastową zmienia się tylko na {string.Join(" i ", SupportedSymbols)}.");
            return errors;
        }

        CheckDocument(document, state, name, errors);
        CheckPayment(document, form, date, name, errors);
        CheckForm(document, form, errors);
        CheckDate(form, state, date.Date, today.Date, name, errors);
        return errors;
    }

    /// <summary>
    /// What the client should know about the finance document Nexo creates. A form such as Przelewy24 / PayNow gives a BP or
    /// BW on the bank account, although the money may never have passed through it.
    /// </summary>
    public static List<string> Warnings(Terms.FinanceDocument? created)
    {
        var warnings = new List<string>();
        if (created?.Kind is Terms.FinanceKind.BankReceipt or Terms.FinanceKind.BankDisbursement)
        {
            warnings.Add($"Forma płatności tworzy operację bankową ({(created.Kind == Terms.FinanceKind.BankReceipt ? "BP" : "BW")}) " +
                         $"na rachunku {created.BankAccount ?? "(brak)"} na {Money(Math.Abs(created.Amount))}. Jeśli ten sam przelew jest " +
                         "na wyciągu, rozlicz dokument operacją z wyciągu, bo saldo rachunku policzy go dwa razy.");
        }

        return warnings;
    }

    /// <summary>What the document read back after the save has that the request did not ask for.</summary>
    public static List<string> SavedDifferences(
        Terms.DocumentFacts before, Terms.DocumentFacts after, int formId, DateTime date, decimal? remaining)
    {
        var differences = new List<string>();
        if (!IsAlreadyApplied(after, formId, date))
        {
            differences.Add("Nexo zapisało inną płatność, niż żądano; sprawdź payments i createdFinanceDocument.");
        }

        if (after.AmountToPay != before.AmountToPay)
        {
            differences.Add($"Kwota do zapłaty zmieniła się z {Money(before.AmountToPay)} na {Money(after.AmountToPay)}.");
        }

        if (RemainingDifference(remaining) is { } unsettled) differences.Add(unsettled);
        return differences;
    }

    /// <summary>
    /// What an immediate payment of the full amount left to settle (<paramref name="remaining"/>; null: not known); null when
    /// nothing. Compared after the save and again when the request is repeated.
    /// </summary>
    public static string? RemainingDifference(decimal? remaining) => remaining == 0m
        ? null
        : $"Po zapisie zostało do rozliczenia {(remaining is decimal left ? Money(left) : "(nieznane)")}.";

    /// <summary><see cref="Terms.KsefRefusal"/> of an immediate payment, in Polish; a purchase invoice is never refused.</summary>
    public static string? KsefRefusal(Terms.DocumentFacts document)
    {
        // The payment form and date are part of the sales e-invoice (FA(3) Platnosc) from the moment it is generated.
        if (!Terms.KsefFixesPayment(document)) return null;

        var name = Terms.Name(document);
        if (!string.IsNullOrWhiteSpace(document.KsefNumber)
            || Terms.SentKsefStatuses.Contains(document.KsefStatus, StringComparer.Ordinal))
        {
            return $"{name}: faktura jest w KSeF ({document.KsefNumber ?? document.KsefStatus}); jej płatności się nie zmienia.";
        }

        if (document.ElectronicDocuments > 0)
        {
            return $"{name}: faktura ma w nexo e-Fakturę ({document.ElectronicDocuments}), a w niej płatność; jej płatności się nie zmienia.";
        }

        return document.KsefStatus == null
            ? $"{name}: nie udało się odczytać statusu KSeF faktury; nic nie zmieniono."
            : $"{name}: faktura ma wygenerowaną e-Fakturę (status KSeF: {document.KsefStatus}), a w niej płatność; " +
              "jej płatności się nie zmienia.";
    }

    private static void CheckDocument(Terms.DocumentFacts document, State state, string name, List<string> errors)
    {
        if (document.Canceled) errors.Add($"{name}: dokument jest unieważniony.");
        if (document.FromFiscalDevice) errors.Add($"{name}: dokument pochodzi z urządzenia fiskalnego.");
        if (!string.Equals(document.Currency, Terms.SystemCurrency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{name}: dokument jest w walucie {document.Currency ?? "nieznanej"}; zmieniane są tylko dokumenty w {Terms.SystemCurrency}.");
        }

        if (KsefRefusal(document) is { } ksef) errors.Add(ksef);

        if (state.Corrections > 0)
        {
            errors.Add($"{name}: dokument ma korekty ({state.Corrections}); jego płatność zmień w nexo.");
        }

        if (state.BookingStatus is byte booking && DocumentDatesRules.LockingBookingStatuses.Contains(booking))
        {
            errors.Add($"{name}: dokument jest w księgowości (status księgowy: {DocumentDatesRules.BookingStatusName(booking)}).");
        }

        if (state.SendStatus == DocumentDatesRules.SentToOffice)
        {
            errors.Add($"{name}: dokument został wysłany do biura rachunkowego.");
        }

        if (state.LockUnreadable)
        {
            errors.Add($"{name}: nie udało się odczytać blokady okresu w nexo; nic nie zmieniono.");
        }
        else if (Lock(state) is DateTime locked && (state.LockDate == null || state.LockDate.Value.Date <= locked))
        {
            errors.Add($"{name}: dokument jest w okresie zablokowanym do {Day(locked)}.");
        }
    }

    private static void CheckPayment(
        Terms.DocumentFacts document, Terms.FormFacts form, DateTime date, string name, List<string> errors)
    {
        if (document.SettlementId is not int settlementId)
        {
            errors.Add($"{name}: dokument nie ma rozrachunku w nexo.");
            return;
        }

        if (document.Installments > 1)
        {
            errors.Add($"{name}: rozrachunek ma {document.Installments} raty; zmieniana jest tylko pojedyncza płatność.");
        }

        if (document.AmountToPay <= 0)
        {
            errors.Add($"{name}: kwota do zapłaty to {Money(document.AmountToPay)}; nie ma czego płacić.");
        }

        if (document.Payments.Count != 1)
        {
            errors.Add($"{name}: dokument ma {document.Payments.Count} płatności; zmieniana jest tylko jedna płatność na całą kwotę.");
            return;
        }

        var payment = document.Payments[0];
        if (payment.Amount != document.AmountToPay)
        {
            errors.Add($"{name}: płatność jest na {Money(payment.Amount)}, a do zapłaty jest {Money(document.AmountToPay)}.");
        }

        if (payment.Kind == Terms.Immediate)
        {
            var finance = payment.Finance == null ? "bez dokumentu finansowego" : $"{Terms.Describe(payment.Finance)} z {Day(payment.Finance.Date)}";
            errors.Add($"{name}: dokument ma już płatność natychmiastową {payment.MethodName ?? "?"} ({payment.MethodId}): {finance}; " +
                       $"żądana to {form.Name ?? "?"} ({form.Id}) z {Day(date)}. Najpierw zmień ją na odroczoną (dueDate albo dueDays).");
            return;
        }

        if (payment.Kind != Terms.Deferred || payment.Finance != null)
        {
            errors.Add($"{name}: obecna płatność nie jest zwykłą płatnością odroczoną; zmień ją w nexo.");
            return;
        }

        var settled = document.Links.Where(link => link.SettlementId == settlementId).ToList();
        if (settled.Count == 0) return;

        var amount = settled.Sum(link => Math.Abs(link.Amount));
        var others = string.Join(", ", settled.SelectMany(link => link.OtherSettlementIds).Distinct().OrderBy(id => id));
        errors.Add(amount < document.AmountToPay
            ? $"{name}: dokument jest częściowo rozliczony ({Money(amount)} z {Money(document.AmountToPay)}, rozrachunek {others}); " +
              $"zostało {Money(document.AmountToPay - amount)}. Samej reszty most nie zamienia na płatność natychmiastową; rozlicz ją w nexo."
            : $"{name}: dokument jest już rozliczony czymś innym ({Money(amount)}, rozrachunek {others}).");
    }

    private static void CheckForm(Terms.DocumentFacts document, Terms.FormFacts form, List<string> errors)
    {
        var name = $"forma płatności {form.Name ?? "?"} ({form.Id})";
        if (!form.Active) errors.Add($"paymentMethod: {name} jest nieaktywna.");
        if (form.Deferred != false)
        {
            errors.Add($"paymentMethod: {name} nie jest natychmiastowa; dla odroczonej podaj dueDate albo dueDays zamiast paymentDate.");
        }

        var sales = Terms.IsSales(document.Symbol);
        if (sales && form.Sales == false) errors.Add($"paymentMethod: {name} nie jest dla sprzedaży.");
        if (!sales && form.Purchase == false) errors.Add($"paymentMethod: {name} nie jest dla zakupu.");
        if (form.Currency != null && !string.Equals(form.Currency, document.Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"paymentMethod: {name} jest w walucie {form.Currency}, dokument w {document.Currency ?? "nieznanej"}.");
        }
    }

    private static void CheckDate(
        Terms.FormFacts form, State state, DateTime date, DateTime today, string name, List<string> errors)
    {
        if (date > today) errors.Add($"paymentDate: {Day(date)} jest w przyszłości.");
        if (state.IssueDate is DateTime issued && date < issued.Date)
        {
            errors.Add($"paymentDate: {Day(date)} jest przed datą wystawienia dokumentu ({Day(issued)}); wcześniejszą wpłatę rozlicz w nexo.");
        }

        if (!state.LockUnreadable && Lock(state) is DateTime locked && date <= locked)
        {
            errors.Add($"paymentDate: {Day(date)} jest w okresie zablokowanym do {Day(locked)}.");
        }

        // Nexo needs the document's cash register for every immediate payment, not only for cash.
        if (state.CashRegister == null)
        {
            errors.Add($"{name}: dokument i jego oddział nie mają stanowiska kasowego, a nexo wymaga go dla płatności natychmiastowej.");
            return;
        }

        if (form.Cash != true) return;
        if (state.LastCashReportEnd is DateTime report && date <= report.Date)
        {
            errors.Add($"paymentDate: kasa stanowiska {state.CashRegister} ma raport kasowy do {Day(report)}; nexo nie przyjmie KP/KW z {Day(date)}.");
        }

        if (state.SessionOpened is DateTime opened && date < opened.Date)
        {
            errors.Add($"paymentDate: na stanowisku {state.CashRegister} jest otwarta sesja kasowa od {Day(opened)}; nexo nie przyjmie KP/KW z {Day(date)}.");
        }
    }

    /// <summary>The later of the two period locks, as a day.</summary>
    private static DateTime? Lock(State state) =>
        state.SubiektLock is DateTime subiekt && state.AccountingLock is DateTime accounting
            ? (subiekt > accounting ? subiekt : accounting).Date
            : (state.SubiektLock ?? state.AccountingLock)?.Date;

    private static string Day(DateTime? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "(brak daty)";

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
