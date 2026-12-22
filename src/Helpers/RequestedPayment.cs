using InsERT.Moria.Dokumenty.Logistyka;
using InsERT.Moria.ModelDanych;
using InsERT.Moria.Sfera;
using NexoSferaApi.Models.Dto;
using Rules = NexoSferaApi.Helpers.RequestedPaymentRules;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Adds the payment a client asked for to a new sales invoice or receipt, through the typed
/// <see cref="IPlatnosciNaDokumencie"/> of <see cref="IDokumentSprzedazy"/>, and reads the saved payments back in SQL.
/// Must run on the SDK thread.
/// </summary>
/// <remarks>
/// SDK 62.0.0.9537: <c>DokumentSprzedazyBO.Platnosci</c> returns the business object itself, which implements
/// <c>IPlatnosciNaDokumencie.DodajPlatnoscOdroczona</c> and <c>DodajPlatnoscNatychmiastowa</c> explicitly (private
/// MethodImpl). A <c>dynamic</c> call does not bind them (RuntimeBinderException), which is why the bridge never added the
/// requested payment before; these calls go through the interface. <c>Usun</c>, <c>CzyMoznaDodacPlatnosc</c> and
/// <c>DodajDomyslnaPlatnoscNatychmiastowaNaKwoteDokumentu</c> are public on the object.
/// </remarks>
public static class RequestedPayment
{
    /// <summary>
    /// The requested form (by id or name) and its checks against the request, read in SQL before the document is
    /// created. A refusal leaves the form null.
    /// </summary>
    public static (FormaPlatnosci? Form, Rules.Form? Facts, string? Refusal) Resolve(Uchwyt sfera, Rules.Request request, DateTime issueDate)
    {
        var forms = sfera.FormyPlatnosci().Dane.Wszystkie()
            .Select(f => new FormRow
            {
                Id = f.Id,
                Name = f.Nazwa,
                Active = f.Aktywna,
                HasType = f.TypPlatnosci != null,
                Deferred = f.TypPlatnosci != null && f.TypPlatnosci.Odroczony,
                Sales = f.TypPlatnosci != null && f.TypPlatnosci.Sprzedazy,
            })
            .ToList()
            .Select(f => new Rules.Form(f.Id, f.Name ?? "", f.Active, f.HasType ? f.Deferred : null, f.Sales))
            .ToList();

        var (facts, refusal) = Rules.Resolve(forms, request);
        if (facts == null)
        {
            return (null, null, refusal);
        }

        if (Rules.CheckForm(facts, request, issueDate) is { } formRefusal)
        {
            return (null, facts, formRefusal);
        }

        var form = sfera.FormyPlatnosci().Dane.Wszystkie().FirstOrDefault(f => f.Id == facts.Id);
        return form == null
            ? (null, facts, $"payment: {Rules.Label(facts)} could not be loaded from Nexo.")
            : (form, facts, null);
    }

    /// <summary>
    /// Adds the one requested payment after the lines, in place of Nexo's default: any payment already on the new
    /// document is removed (<c>Usun</c>), the totals are recalculated (<c>Przelicz</c>, as the default payment does),
    /// <c>CzyMoznaDodacPlatnosc</c> must allow the form, then <c>DodajPlatnoscOdroczona(form)</c> with the due date or term
    /// set on the payment (<c>Termin</c> / <c>TerminDni</c>, Nexo keeps the other in step), or
    /// <c>DodajPlatnoscNatychmiastowa(form)</c>. Both take the whole amount still to pay. A refusal means nothing is
    /// saved: the caller returns before <c>Zapisz()</c>.
    /// </summary>
    public static (List<PlatnoscDokumentu> Added, string? Refusal) Add(
        object businessObject, FormaPlatnosci form, Rules.Form facts, Rules.Request request, ILogger logger, string tag)
    {
        var added = new List<PlatnoscDokumentu>();
        if (businessObject is not IDokumentSprzedazy document)
        {
            return (added, $"payment: Nexo did not give a sales document business object ({businessObject?.GetType().Name ?? "null"}), " +
                           $"so {Rules.Label(facts)} cannot be added.");
        }

        var header = document.Dane;
        var platnosci = document.Platnosci;
        try
        {
            var existing = header.PlatnosciDokumentow.ToList();
            if (existing.Count > 0)
            {
                logger.LogWarning("[{Tag}] The new document already has {Count} payment(s); removing them for {Form}",
                    tag, existing.Count, Rules.Label(facts));
                foreach (var payment in existing)
                {
                    platnosci.Usun(payment);
                }
            }

            document.Przelicz();

            if (!platnosci.CzyMoznaDodacPlatnosc(form))
            {
                var buyer = header.Podmiot;
                return (added, Rules.NotAllowed(facts, buyer != null, buyer == null ? null : SdkMember.Read<bool?>(() => buyer.ZezwalajNaKredytKupiecki, null)));
            }

            if (facts.Deferred == true)
            {
                added.AddRange(platnosci.DodajPlatnoscOdroczona(form));
                if (request.HasDue)
                {
                    if (added.Count != 1)
                    {
                        return (added, Rules.SplitByForm(facts, added.Count));
                    }

                    if (request.DueDate is { } dueDate)
                    {
                        added[0].Termin = dueDate.Date;
                    }
                    else
                    {
                        added[0].TerminDni = request.DueDays;
                    }
                }
            }
            else
            {
                added.Add(platnosci.DodajPlatnoscNatychmiastowa(form));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "[{Tag}] Adding {Form} failed; nothing is saved", tag, Rules.Label(facts));
            return (added, $"payment: Nexo did not add {Rules.Label(facts)}: {SdkRejection.Text(ex, logger, $"[{tag}] Adding the payment")}");
        }

        logger.LogInformation("[{Tag}] Added {Count} {Kind} payment(s) of {Form}", tag, added.Count,
            facts.Deferred == true ? "deferred" : "immediate", Rules.Label(facts));
        return (added, null);
    }

    /// <summary>
    /// The payments as Nexo holds them right before <c>Zapisz()</c>, after every other change to the document, checked
    /// against the request (<see cref="Rules.CheckBeforeSave"/>). Empty when they match.
    /// </summary>
    public static List<string> CheckBeforeSave(Dokument header, IEnumerable<PlatnoscDokumentu> added, Rules.Form facts, Rules.Request request)
    {
        var payments = header.PlatnosciDokumentow.Concat(added).Distinct()
            .Select(p => new Rules.Added(
                SdkMember.Read(() => p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id, null),
                p.RodzajPlatnosci,
                p.KwotaDokumentu,
                p.Termin,
                p.TerminDni))
            .ToList();
        return Rules.CheckBeforeSave(payments, facts, request, header.KwotaDoZaplaty);
    }

    /// <summary>
    /// The saved document's payments and settlement as <c>GET /api/documents/{id}</c> shows them, read in SQL after the
    /// save (projections, so nothing comes from the entities the save just wrote).
    /// </summary>
    public static (List<DocumentPaymentDto> Payments, DocumentSettlementDto? Settlement) ReadBack(Uchwyt sfera, int documentId)
    {
        var payments = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == documentId)
            .SelectMany(d => d.PlatnosciDokumentow)
            .Select(p => new PaymentRow
            {
                Id = p.Id,
                Kind = p.RodzajPlatnosci,
                MethodId = p.FormaPlatnosci == null ? (int?)null : p.FormaPlatnosci.Id,
                MethodName = p.FormaPlatnosci == null ? null : p.FormaPlatnosci.Nazwa,
                Amount = p.KwotaDokumentu,
                AmountInPaymentCurrency = p.KwotaPlatnosci,
                Percent = p.Procent,
                DueDate = p.Termin,
                DueDays = p.TerminDni,
                Date = p.Data,
                SettlementKind = p.RodzajZaplaty,
            })
            .ToList()
            .Select(p => new DocumentPaymentDto
            {
                Id = p.Id,
                Kind = Rules.KindName(p.Kind),
                PaymentMethod = p.MethodName,
                PaymentMethodId = p.MethodId,
                Amount = p.Amount,
                AmountInPaymentCurrency = p.AmountInPaymentCurrency,
                Percent = p.Percent,
                DueDate = p.DueDate,
                DueDays = p.DueDays,
                Date = p.Date,
                SettlementKind = p.SettlementKind switch { 0 => "Cash", 1 => "Transfer", _ => null },
            })
            .OrderBy(p => p.DueDate ?? DateTime.MinValue)
            .ToList();

        var row = sfera.Dokumenty().Dane.Wszystkie()
            .Where(d => d.Id == documentId && d.Rozrachunek != null)
            .Select(d => new SettlementRow
            {
                Id = d.Rozrachunek.Id,
                Type = d.Rozrachunek.Typ,
                Amount = d.Rozrachunek.Kwota,
                Remaining = d.Rozrachunek.KwotaPozostala,
                Unsettled = d.Rozrachunek.KwotaNierozliczona,
                Currency = d.Rozrachunek.Waluta == null ? null : d.Rozrachunek.Waluta.Symbol,
                DueDate = d.Rozrachunek.TerminPlatnosci,
                LastSettlementDate = d.Rozrachunek.DataOstatniegoRozliczenia,
            })
            .FirstOrDefault();
        if (row == null)
        {
            return (payments, null);
        }

        var daysOverdue = row.DueDate.HasValue && row.DueDate.Value.Date < DateTime.Today && row.Remaining > 0
            ? (int)(DateTime.Today - row.DueDate.Value.Date).TotalDays
            : 0;
        return (payments, new DocumentSettlementDto
        {
            Id = row.Id,
            Type = row.Type == 1 ? "Receivable" : row.Type == 2 ? "Payable" : null,
            Amount = row.Amount,
            RemainingAmount = row.Remaining,
            UnsettledAmount = row.Unsettled,
            SettledAmount = row.Amount - row.Remaining,
            Currency = row.Currency,
            DueDate = row.DueDate,
            LastSettlementDate = row.LastSettlementDate,
            IsSettled = row.Remaining <= 0,
            IsOverdue = daysOverdue > 0,
            DaysOverdue = daysOverdue,
        });
    }

    private sealed class FormRow
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public bool Active { get; set; }
        public bool HasType { get; set; }
        public bool Deferred { get; set; }
        public bool Sales { get; set; }
    }

    private sealed class PaymentRow
    {
        public int Id { get; set; }
        public byte Kind { get; set; }
        public int? MethodId { get; set; }
        public string? MethodName { get; set; }
        public decimal Amount { get; set; }
        public decimal? AmountInPaymentCurrency { get; set; }
        public decimal? Percent { get; set; }
        public DateTime? DueDate { get; set; }
        public int? DueDays { get; set; }
        public DateTime? Date { get; set; }
        public byte? SettlementKind { get; set; }
    }

    private sealed class SettlementRow
    {
        public int Id { get; set; }
        public byte Type { get; set; }
        public decimal Amount { get; set; }
        public decimal Remaining { get; set; }
        public decimal Unsettled { get; set; }
        public string? Currency { get; set; }
        public DateTime? DueDate { get; set; }
        public DateTime? LastSettlementDate { get; set; }
    }
}
