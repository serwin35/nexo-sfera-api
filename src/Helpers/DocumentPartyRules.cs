using System.Globalization;
using System.Text.Json;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// Rules of <c>PUT /api/documents/{id}/party</c> that need no SDK: which roles a document symbol takes, how Nexo reads
/// each role from the document's fields, what refuses the change before Nexo opens the document, what Nexo may change
/// with it, and what must hold after the save.
/// </summary>
/// <remarks>
/// <para>
/// Roles are Nexo's (<c>DokumentPodmiotExtensions.TypPodmiotu</c>, SDK 62.0.0.9537). Nexo reads a role as the first
/// non-empty field of a list that depends on the document's entity type (<c>DokumentPodmiotExtensions._getters</c>, read
/// from the IL of <c>InsERT.Moria.API</c>); <see cref="Party"/> is that table for FS (<c>DokumentDS</c>), FZ
/// (<c>DokumentDZ</c>), PZ and WZ. The writer checks it against Nexo's own reading
/// (<c>DokumentPodmiotExtensions.PodmiotNabywca</c> and its siblings) on the opened document and refuses on any
/// difference.
/// </para>
/// <para>
/// Every setter goes through <c>SferyczneUstawianiePodmiotu.SprobujUstawicPodmiot</c>, which itself refuses a missing
/// card, a role the document type does not have, and an inactive card (<c>PodmiotJestNieaktywnyKomunikat</c>), so no
/// request flag can put an inactive card on a document.
/// </para>
/// </remarks>
public static class DocumentPartyRules
{
    public const string Seller = "seller";
    public const string Buyer = "buyer";
    public const string Recipient = "recipient";
    public const string Supplier = "supplier";
    public const string Payer = "payer";

    /// <summary>Every role name, in Nexo's order (<c>TypPodmiotu</c>: Sprzedawca, Nabywca, Odbiorca, Dostawca, Platnik).</summary>
    public static readonly IReadOnlyList<string> AllRoles = new[] { Seller, Buyer, Recipient, Supplier, Payer };

    /// <summary>The document symbols this endpoint changes.</summary>
    public static readonly IReadOnlyList<string> SupportedSymbols = new[] { "FS", "WZ", "FZ", "PZ" };

    /// <summary>
    /// The roles this endpoint changes, per symbol; the first is the document's main contractor (<c>Dokument.Podmiot</c>,
    /// Nexo's "Nabywca" on an FS, "Odbiorca" on a WZ, "Sprzedawca" on an FZ, "Dostawca" on a PZ).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> SupportedRoles =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["FS"] = new[] { Buyer, Recipient, Payer },
            ["WZ"] = new[] { Recipient, Buyer, Payer },
            ["FZ"] = new[] { Seller },
            ["PZ"] = new[] { Supplier },
        };

    /// <summary>The body fields the endpoint applies.</summary>
    public static readonly IReadOnlyList<string> SupportedFields = new[]
    {
        "role", "contractorId", "expectedContractorId", "expectedNumber", "validateOnly",
    };

    public const int MaxNumberLength = 64;

    /// <summary><c>Dokument.RolaInnegoPodmiotu</c> of a WZ: the other party (<c>NabywcaSprzedawca</c>) is the buyer.</summary>
    public const byte OtherPartyIsBuyer = 0;

    /// <summary><c>Dokument.RolaInnegoPodmiotu</c> of a WZ: the other party is the seller.</summary>
    public const byte OtherPartyIsSeller = 1;

    /// <summary>
    /// The contractor cards a document's party fields name: <c>Podmiot</c>, <c>Odbiorca</c>, <c>NabywcaSprzedawca</c>
    /// (with <c>RolaInnegoPodmiotu</c>), <c>Dostawca</c>, <c>MojaFirma</c>, and the card of <c>Platnik</c> (a
    /// <c>PodmiotHistoria</c>).
    /// </summary>
    public sealed record PartyFields(int? Main, int? Recipient, int? Other, byte? OtherRole, int? Supplier, int? OwnCompany, int? Payer);

    /// <summary>A role as Nexo reads it: the card, and the <c>Dokument</c> field it comes from (null when empty).</summary>
    public sealed record RoleParty(string Role, int? ContractorId, string? Source);

    /// <summary>A contractor card (<c>Podmiot</c>).</summary>
    public sealed record Contractor(int Id, string? Symbol, string? Name, string? Nip, bool Active, bool OneTime, bool Undefined);

    /// <summary>A settlement of the document (<c>Rozrachunek</c>) and the contractor it names.</summary>
    public sealed record Settlement(int Id, decimal Amount, decimal Remaining, int Entries, int? ContractorId);

    /// <summary>A payment of the document (<c>PlatnoscDokumentu</c>).</summary>
    public sealed record Payment(int Id, byte Kind, decimal Amount, bool HasCashFlow);

    public sealed record LinkedDocument(int Id, string? Symbol, string? Number, string Relation);

    /// <summary>A date of the document, by the bridge's field name.</summary>
    public sealed record DatedField(string Field, DateTime? Date);

    /// <summary>The document's facts, read in SQL before anything is opened.</summary>
    public sealed record DocumentFacts(
        int Id,
        string? Symbol,
        string? Number,
        string? Branch,
        bool Canceled,
        PartyFields Parties,
        string? KsefNumber,
        string? KsefStatus,
        int ElectronicDocuments,
        IReadOnlyList<Settlement> Settlements,
        IReadOnlyList<Payment> Payments,
        int Corrections,
        IReadOnlyList<LinkedDocument> Linked,
        byte? BookingStatus,
        byte? BookingSendStatus,
        IReadOnlyList<DatedField> Dates,
        DateTime? SubiektLock,
        DateTime? AccountingLock,
        bool LockUnreadable);

    /// <summary>A line's quantity, prices and VAT rate.</summary>
    public sealed record Line(int Id, decimal Quantity, decimal UnitNet, decimal UnitGross, decimal Net, decimal Gross, string? VatRate);

    /// <summary>A payment's kind, amount and due date.</summary>
    public sealed record PaymentTerms(int Id, byte Kind, decimal Amount, DateTime? DueDate);

    /// <summary>
    /// What a party change must not move: amounts, currency, calculation method, transaction, price level, VAT flags,
    /// invoice form, lines and payments. <see cref="DeliveryMethod"/> may move (a warning).
    /// </summary>
    public sealed record Content(
        decimal Net,
        decimal Gross,
        decimal ToPay,
        string? Currency,
        Guid? Calculation,
        string? Transaction,
        int? PriceLevel,
        bool? VatDeductible,
        bool SplitPayment,
        byte? InvoiceForm,
        int? DeliveryMethod,
        IReadOnlyList<Line> Lines,
        IReadOnlyList<PaymentTerms> Payments);

    /// <summary>The change as Nexo made it in memory: refusals, roles that followed, warnings.</summary>
    public sealed record Plan(List<string> Errors, List<string> Followed, List<string> Warnings);

    /// <summary>The document after the save, read back in SQL.</summary>
    public sealed record SavedState(
        PartyFields Parties,
        int? MainHistoryContractorId,
        decimal Net,
        decimal Gross,
        IReadOnlyList<Settlement> Settlements);

    /// <summary>The role name in lower case, or null when it is not one of <see cref="AllRoles"/>.</summary>
    public static string? NormalizeRole(string? role)
    {
        var normalized = role?.Trim().ToLowerInvariant();
        return normalized != null && AllRoles.Contains(normalized, StringComparer.Ordinal) ? normalized : null;
    }

    /// <summary>The roles Nexo defines for a document symbol; empty for a symbol this endpoint does not know.</summary>
    public static IReadOnlyList<string> Roles(string? symbol) => symbol switch
    {
        "FS" or "WZ" => AllRoles,
        "FZ" or "PZ" => new[] { Seller, Buyer, Recipient, Supplier },
        _ => Array.Empty<string>(),
    };

    /// <summary>The role that is the document's main contractor (<c>Dokument.Podmiot</c>).</summary>
    public static string MainRole(string symbol) => SupportedRoles[symbol][0];

    /// <summary>
    /// How Nexo reads <paramref name="role"/> of a <paramref name="symbol"/> document: the first non-empty field of the
    /// role's list (<c>DokumentPodmiotExtensions._getters</c>, SDK 62.0.0.9537).
    /// </summary>
    public static RoleParty Party(string symbol, string role, PartyFields f) => (symbol, role) switch
    {
        ("FS", Seller) => First(role, (f.OwnCompany, "MojaFirma")),
        ("FS", Buyer) => First(role, (f.Main, "Podmiot")),
        ("FS", Recipient) => First(role, (f.Recipient, "Odbiorca"), (f.Main, "Podmiot")),
        ("FS", Supplier) => First(role, (f.Supplier, "Dostawca"), (f.OwnCompany, "MojaFirma")),
        ("FS", Payer) => First(role, (f.Payer, "Platnik")),
        ("FZ", Seller) => First(role, (f.Main, "Podmiot")),
        ("FZ", Buyer) => First(role, (f.OwnCompany, "MojaFirma")),
        ("FZ", Recipient) => First(role, (f.Recipient, "Odbiorca"), (f.OwnCompany, "MojaFirma")),
        ("FZ", Supplier) => First(role, (f.Supplier, "Dostawca"), (f.Main, "Podmiot")),
        ("PZ", Seller) => First(role, (f.Other, "NabywcaSprzedawca"), (f.Main, "Podmiot")),
        ("PZ", Buyer) or ("PZ", Recipient) => First(role, (f.OwnCompany, "MojaFirma")),
        ("PZ", Supplier) => First(role, (f.Main, "Podmiot")),
        ("WZ", Seller) => f.OtherRole == OtherPartyIsSeller
            ? First(role, (f.Other, "NabywcaSprzedawca"), (f.OwnCompany, "MojaFirma"))
            : First(role, (f.OwnCompany, "MojaFirma")),
        ("WZ", Buyer) => f.OtherRole == OtherPartyIsBuyer
            ? First(role, (f.Other, "NabywcaSprzedawca"), (f.Main, "Podmiot"))
            : First(role, (f.Main, "Podmiot")),
        ("WZ", Recipient) => First(role, (f.Main, "Podmiot")),
        ("WZ", Supplier) => First(role, (f.OwnCompany, "MojaFirma")),
        ("WZ", Payer) => First(role, (f.Payer, "Platnik")),
        _ => throw new ArgumentOutOfRangeException(nameof(role), $"Nexo defines no {role} on a {symbol}."),
    };

    /// <summary>Every role of the document, as Nexo reads it from <paramref name="fields"/>.</summary>
    public static Dictionary<string, int?> Effective(string symbol, PartyFields fields) =>
        Roles(symbol).ToDictionary(role => role, role => Party(symbol, role, fields).ContractorId, StringComparer.Ordinal);

    /// <summary>
    /// Checks of the request that need no SDK, one message per problem, prefixed with the field. Fields the endpoint does
    /// not know are refused, not ignored.
    /// </summary>
    public static List<string> CheckRequest(DocumentPartyRequest request)
    {
        var errors = new List<string>();
        errors.AddRange((request.UnknownFields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => $"{key}: not applied by this endpoint (fields: {string.Join(", ", SupportedFields)})."));

        if (string.IsNullOrWhiteSpace(request.Role))
        {
            errors.Add($"role: required, one of {string.Join(", ", AllRoles)}.");
        }
        else if (NormalizeRole(request.Role) == null)
        {
            errors.Add($"role: \"{request.Role}\" is not a party role; use one of {string.Join(", ", AllRoles)}.");
        }

        if (request.ContractorId is not int target)
        {
            errors.Add("contractorId: required (the contractor card the role moves to).");
        }
        else if (target <= 0)
        {
            errors.Add("contractorId: must be a contractor card id (above 0).");
        }

        if (request.ExpectedContractorId is int expected)
        {
            if (expected <= 0)
            {
                errors.Add("expectedContractorId: must be a contractor card id (above 0).");
            }
            else if (expected == request.ContractorId)
            {
                errors.Add("contractorId: it is expectedContractorId; nothing would change.");
            }
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedContractorId: required to save (the card the role names now); optional with validateOnly.");
        }

        if (request.ExpectedNumber is { } number)
        {
            if (string.IsNullOrWhiteSpace(number))
            {
                errors.Add("expectedNumber: must not be blank.");
            }
            else if (number.Length > MaxNumberLength)
            {
                errors.Add($"expectedNumber: at most {MaxNumberLength} characters.");
            }
        }
        else if (!request.ValidateOnly)
        {
            errors.Add("expectedNumber: required to save (the document's current full number); optional with validateOnly.");
        }

        return errors;
    }

    /// <summary>"documentId 113535 (FS 12/2026)".</summary>
    public static string Name(int id, string? symbol, string? number)
    {
        var label = number ?? symbol;
        return string.IsNullOrEmpty(label) ? $"documentId {id}" : $"documentId {id} ({label})";
    }

    public static string Name(DocumentFacts document) => Name(document.Id, document.Symbol, document.Number);

    /// <summary>Null when this endpoint changes <paramref name="role"/> on a <paramref name="symbol"/>; otherwise why not.</summary>
    public static string? CheckRole(int id, string? symbol, string? number, string role)
    {
        var name = Name(id, symbol, number);
        if (symbol == null || !SupportedRoles.TryGetValue(symbol, out var roles))
        {
            return symbol is "KFS" or "KFZ" or "KWZ" or "KPZ"
                ? $"{name}: a correction ({symbol}) is not changed here; it keeps the parties of the document it corrects."
                : $"{name}: only {string.Join(", ", SupportedSymbols)} are changed by this endpoint.";
        }

        if (roles.Contains(role, StringComparer.Ordinal))
        {
            return null;
        }

        return (symbol, role) switch
        {
            ("FZ", Supplier) => $"{name}: on a purchase invoice the invoice's contractor is the seller (Nexo: " +
                                "UstawSprzedawceWedlugId); supplier is a separate \"other supplier\" (DostawcaWybrany) this " +
                                "endpoint does not change. Send role \"seller\".",
            ("PZ", Seller) => $"{name}: on an external receipt the contractor is the supplier; the separate seller " +
                              "(NabywcaSprzedawcaWybrany) is not changed by this endpoint. Send role \"supplier\".",
            _ => $"{name}: the {role} of a {symbol} is not changed by this endpoint; it changes {string.Join(", ", roles)}.",
        };
    }

    /// <summary>
    /// Every refusal of the document before Nexo opens it, one message per problem. A document outside the key's branches
    /// gives only <see cref="RequestBranch.NotAccessible"/>.
    /// </summary>
    public static List<string> CheckDocument(DocumentFacts document, string role, IReadOnlyCollection<string> grantedBranches)
    {
        if (!RequestBranch.Grants(grantedBranches, document.Branch))
        {
            return new List<string> { RequestBranch.NotAccessible("documentId", document.Id) };
        }

        var errors = new List<string>();
        var name = Name(document);
        if (CheckRole(document.Id, document.Symbol, document.Number, role) is { } roleError)
        {
            errors.Add(roleError);
            return errors;
        }

        if (document.Canceled)
        {
            errors.Add($"{name}: it is cancelled.");
        }

        if (!string.IsNullOrWhiteSpace(document.KsefNumber))
        {
            errors.Add($"{name}: it has KSeF number {document.KsefNumber}; the e-invoice in KSeF names its parties and does not " +
                       "change. A wrong party on an invoice in KSeF is fixed with a correction invoice.");
        }
        else if (document.KsefStatus != null && DocumentDatesRules.SentKsefStatuses.Contains(document.KsefStatus, StringComparer.Ordinal))
        {
            errors.Add($"{name}: its KSeF status is {document.KsefStatus}; the e-invoice in KSeF names its parties and does not change.");
        }

        if (document.ElectronicDocuments > 0)
        {
            errors.Add($"{name}: Nexo holds {document.ElectronicDocuments} e-invoice(s) for it (DokumentElektroniczny), which " +
                       "keep the party they were made for.");
        }

        foreach (var settlement in document.Settlements)
        {
            if (settlement.Entries > 0 || settlement.Remaining != settlement.Amount)
            {
                errors.Add($"{name}: settlement {settlement.Id} is already settled (fully or in part: " +
                           $"{Money(settlement.Amount - settlement.Remaining)} of {Money(settlement.Amount)}); a settled " +
                           "document keeps its contractor. Undo the settlement first.");
            }
        }

        foreach (var payment in document.Payments)
        {
            if (payment.Kind != DocumentDatesRules.Deferred)
            {
                errors.Add($"{name}: payment {payment.Id} is not deferred (RodzajPlatnosci {payment.Kind}); a paid or prepaid " +
                           "document keeps its contractor.");
            }
            else if (payment.HasCashFlow)
            {
                errors.Add($"{name}: payment {payment.Id} has a finance document (PrzeplywFinansowy); it keeps its contractor.");
            }
        }

        if (document.BookingStatus is byte status && DocumentDatesRules.LockingBookingStatuses.Contains(status))
        {
            errors.Add($"{name}: its accounting status is DokumentDoKsiegowania.StatusKsiegowy {status}; a document the " +
                       "accountant is booking or has booked keeps its contractor.");
        }

        if (document.LockUnreadable)
        {
            errors.Add($"{name}: Nexo's period lock (BlokadaOkresowObrachunkowych) could not be read, so the document cannot be " +
                       "checked against it; nothing was changed.");
        }
        else if (document.SubiektLock is DateTime locked)
        {
            // Every date of the document, not only the one Nexo's lock follows: the change rewrites the whole document.
            foreach (var date in document.Dates.Where(d => d.Date.HasValue && d.Date.Value.Date <= locked.Date))
            {
                errors.Add($"{name}: its {date.Field} {DocumentDatesRules.Day(date.Date)} is in a locked period (Nexo's period " +
                           $"lock is {DocumentDatesRules.Day(locked)}); unlock it in Nexo first.");
            }
        }

        if (document.Corrections > 0)
        {
            errors.Add($"{name}: it has {document.Corrections} correction(s), which keep the party it had; Nexo does not edit a " +
                       "corrected document.");
        }

        if (document.Linked.Count > 0)
        {
            errors.Add($"{name}: it is linked to {string.Join(", ", document.Linked.Select(Describe))}; linked documents are not " +
                       "moved together by this endpoint, so nothing was changed. Each is listed in linkedDocuments.");
        }

        return errors;
    }

    /// <summary>Refusals of the card the role moves to.</summary>
    public static List<string> CheckTarget(Contractor? card, int id)
    {
        if (card == null)
        {
            return new List<string> { $"contractorId: there is no contractor card {id}." };
        }

        var errors = new List<string>();
        var label = Label(card);
        if (!card.Active)
        {
            errors.Add($"contractorId: {label} is inactive; Nexo does not put an inactive card on a document " +
                       "(PodmiotJestNieaktywny). Activate it first.");
        }

        if (card.Undefined)
        {
            errors.Add($"contractorId: {label} is Nexo's undefined contractor (Nieokreslony).");
        }

        if (card.OneTime)
        {
            errors.Add($"contractorId: {label} is a one-time card (Jednorazowy); a saved document moves only to a regular card.");
        }

        return errors;
    }

    /// <summary>
    /// Conflicts with what the client expects (409): the number, and the card the role names now. Checked after
    /// <see cref="IsAlreadyApplied"/>, so a retry after a save answers 200 with <c>changed: false</c>.
    /// </summary>
    public static List<string> CheckExpected(DocumentFacts document, DocumentPartyRequest request, string role, int? current)
    {
        var conflicts = new List<string>();
        var name = Name(document);
        if (request.ExpectedNumber != null && !DocumentDatesRules.SameNumber(request.ExpectedNumber, document.Number))
        {
            conflicts.Add($"expectedNumber: {name} has number {document.Number ?? "(none)"}, not {request.ExpectedNumber}; " +
                          "nothing was changed.");
        }

        if (request.ExpectedContractorId is int expected && expected != current)
        {
            conflicts.Add($"expectedContractorId: the {role} of {name} is {Card(current)}, not contractor {expected}; nothing was changed.");
        }

        return conflicts;
    }

    /// <summary>True when the role already names <paramref name="target"/>: a replay of a saved change.</summary>
    public static bool IsAlreadyApplied(int? current, int target) => current == target;

    /// <summary>Warnings that do not stop the change.</summary>
    public static List<string> Warnings(DocumentFacts document)
    {
        var warnings = new List<string>();
        var name = Name(document);
        if (document.BookingSendStatus == DocumentDatesRules.SentToOffice)
        {
            warnings.Add($"{name} was already sent to the accounting office (DokumentDoKsiegowania.StatusWysylki = " +
                         $"{DocumentDatesRules.SentToOffice}); tell the office about the new contractor.");
        }

        if (!document.LockUnreadable && document.AccountingLock is DateTime locked
            && document.Dates.Any(d => d.Date.HasValue && d.Date.Value.Date <= locked.Date))
        {
            warnings.Add($"{name} has a date on or before the accounting lock ({DocumentDatesRules.Day(locked)}); the accountant " +
                         "should know the contractor changed.");
        }

        return warnings;
    }

    /// <summary>
    /// Roles Nexo reads on the opened document (<paramref name="nexo"/>) that differ from <see cref="Party"/> applied to
    /// the document's fields (<paramref name="fields"/>, from SQL or from Nexo's copy): the document changed in between,
    /// or the role table does not match Nexo. Either refuses.
    /// </summary>
    public static List<string> CheckRoles(string name, IReadOnlyList<string> roles, IReadOnlyDictionary<string, int?> fields,
        IReadOnlyDictionary<string, int?> nexo, string fieldsSource)
    {
        return roles
            .Where(role => Value(fields, role) != Value(nexo, role))
            .Select(role => $"{name}: Nexo reads its {role} as {Card(Value(nexo, role))}, {fieldsSource} as " +
                            $"{Card(Value(fields, role))}; nothing was saved. Read the document again.")
            .ToList();
    }

    /// <summary>
    /// The change as Nexo made it in memory. The requested role must name <paramref name="target"/>. Another role may move
    /// only from the previous card (or from empty) to the target, as the payer of an FS follows its buyer; any other move
    /// refuses.
    /// </summary>
    public static Plan CheckPlanned(
        string name,
        string role,
        int? previous,
        int target,
        IReadOnlyList<string> roles,
        IReadOnlyDictionary<string, int?> before,
        IReadOnlyDictionary<string, int?> after)
    {
        var errors = new List<string>();
        var followed = new List<string>();
        var warnings = new List<string>();
        if (Value(after, role) != target)
        {
            errors.Add($"{name}: Nexo set its {role} to {Card(Value(after, role))}, not contractor {target} (e.g. the head " +
                       "office of the card); nothing was saved.");
        }

        foreach (var other in roles.Where(r => r != role))
        {
            var was = Value(before, other);
            var now = Value(after, other);
            if (was == now)
            {
                continue;
            }

            if (now == target && (was == previous || was == null))
            {
                followed.Add(other);
                warnings.Add(was == null
                    ? $"{name}: its {other} was empty; Nexo sets it to contractor {target} with the {role}."
                    : $"{name}: Nexo moves its {other} from contractor {was} to contractor {target} with the {role}.");
                continue;
            }

            errors.Add($"{name}: with the {role} Nexo would also change its {other} from {Card(was)} to {Card(now)}, which " +
                       "was not asked; nothing was saved. Change it in Nexo.");
        }

        return new Plan(errors, followed, warnings);
    }

    /// <summary>Everything a party change must not move, compared before and after Nexo made it in memory.</summary>
    public static List<string> ContentChanges(string name, Content before, Content after)
    {
        var changes = new List<string>();
        void Compare<T>(string what, T was, T now, Func<T, string> show)
        {
            if (!EqualityComparer<T>.Default.Equals(was, now))
            {
                changes.Add($"{name}: Nexo would change its {what} from {show(was)} to {show(now)} with the new contractor; " +
                            "nothing was saved. A party change keeps the document's amounts, VAT and payments.");
            }
        }

        Compare("net value", before.Net, after.Net, Money);
        Compare("gross value", before.Gross, after.Gross, Money);
        Compare("amount to pay", before.ToPay, after.ToPay, Money);
        Compare("currency", before.Currency, after.Currency, Text);
        Compare("calculation method (OperacjePrzeliczaniaPozycji)", before.Calculation, after.Calculation, g => g?.ToString() ?? "(none)");
        Compare("transaction (TransakcjaHandlowa)", before.Transaction, after.Transaction, Text);
        Compare("price level (PoziomCen)", before.PriceLevel, after.PriceLevel, i => i?.ToString(CultureInfo.InvariantCulture) ?? "(none)");
        Compare("VAT deduction flag (VatPodlegaOdliczeniu)", before.VatDeductible, after.VatDeductible, Bool);
        Compare("split payment flag (WymagaPodzielonejPlatnosci)", before.SplitPayment, after.SplitPayment, b => Bool(b));
        Compare("invoice form (FormaFaktury)", before.InvoiceForm, after.InvoiceForm, b => b?.ToString(CultureInfo.InvariantCulture) ?? "(none)");

        var lines = after.Lines.ToDictionary(l => l.Id);
        foreach (var line in before.Lines)
        {
            if (!lines.TryGetValue(line.Id, out var now))
            {
                changes.Add($"{name}: Nexo would remove or replace line {line.Id}; nothing was saved.");
            }
            else if (now != line)
            {
                changes.Add($"{name}: Nexo would change line {line.Id} from {Describe(line)} to {Describe(now)}; nothing was saved.");
            }
        }

        foreach (var added in after.Lines.Where(l => before.Lines.All(b => b.Id != l.Id)))
        {
            changes.Add($"{name}: Nexo would add line {Describe(added)}; nothing was saved.");
        }

        var payments = after.Payments.ToDictionary(p => p.Id);
        foreach (var payment in before.Payments)
        {
            if (!payments.TryGetValue(payment.Id, out var now))
            {
                changes.Add($"{name}: Nexo would remove or replace payment {payment.Id}; nothing was saved.");
            }
            else if (now != payment)
            {
                changes.Add($"{name}: Nexo would change payment {payment.Id} from {Describe(payment)} to {Describe(now)} (the new " +
                            "contractor's terms); nothing was saved.");
            }
        }

        foreach (var added in after.Payments.Where(p => before.Payments.All(b => b.Id != p.Id)))
        {
            changes.Add($"{name}: Nexo would add payment {Describe(added)}; nothing was saved.");
        }

        return changes;
    }

    /// <summary>What may move with the contractor and is only reported.</summary>
    public static List<string> SideEffects(string name, Content before, Content after)
    {
        var warnings = new List<string>();
        if (before.DeliveryMethod != after.DeliveryMethod)
        {
            warnings.Add($"{name}: Nexo changes its delivery method (SposobDostawy) from {Id(before.DeliveryMethod)} to " +
                         $"{Id(after.DeliveryMethod)}, the new contractor's default.");
        }

        return warnings;
    }

    /// <summary>
    /// What Nexo did not keep, compared in SQL after the save: the requested role, every other role against Nexo's plan,
    /// the main party's printed data, the totals, and each settlement's contractor against the document's financial party
    /// (<c>DokumentPodmiotExtensions.PodmiotFinansowy</c>, read before the save).
    /// </summary>
    public static List<string> NotKept(
        string symbol,
        string role,
        int target,
        IReadOnlyDictionary<string, int?> planned,
        SavedState saved,
        int? financialParty,
        decimal netBefore,
        decimal grossBefore)
    {
        var errors = new List<string>();
        var effective = Effective(symbol, saved.Parties);
        if (Value(effective, role) != target)
        {
            errors.Add($"{role}: saved as {Card(Value(effective, role))}, not contractor {target}.");
        }

        foreach (var other in Roles(symbol).Where(r => r != role && Value(effective, r) != Value(planned, r)))
        {
            errors.Add($"{other}: saved as {Card(Value(effective, other))}; Nexo had it as {Card(Value(planned, other))} before the save.");
        }

        if (saved.MainHistoryContractorId != saved.Parties.Main)
        {
            errors.Add($"the printed contractor data (PodmiotWybrany) belongs to {Card(saved.MainHistoryContractorId)}, the document " +
                       $"names {Card(saved.Parties.Main)}.");
        }

        if (saved.Net != netBefore || saved.Gross != grossBefore)
        {
            errors.Add($"totals: net {Money(netBefore)} → {Money(saved.Net)}, gross {Money(grossBefore)} → {Money(saved.Gross)}.");
        }

        foreach (var settlement in saved.Settlements.Where(s => s.ContractorId != financialParty))
        {
            errors.Add($"settlement {settlement.Id} names {Card(settlement.ContractorId)}; the document's financial party is " +
                       $"{Card(financialParty)}. Correct the settlement in Nexo.");
        }

        return errors;
    }

    /// <summary>The document's fields that still name <paramref name="previous"/>.</summary>
    public static List<string> RemainingReferences(int? previous, PartyFields fields, IReadOnlyList<Settlement> settlements)
    {
        if (previous is not int card)
        {
            return new List<string>();
        }

        var references = new (int? Id, string Field)[]
            {
                (fields.Main, "Podmiot"),
                (fields.Recipient, "Odbiorca"),
                (fields.Other, "NabywcaSprzedawca"),
                (fields.Supplier, "Dostawca"),
                (fields.Payer, "Platnik"),
            }
            .Where(f => f.Id == card)
            .Select(f => $"Dokument.{f.Field} still names contractor {card}.")
            .ToList();
        references.AddRange(settlements.Where(s => s.ContractorId == card).Select(s => $"settlement {s.Id} still names contractor {card}."));
        return references;
    }

    /// <summary>"contractor 12 (K0001, Firma)".</summary>
    public static string Label(Contractor card)
    {
        var parts = new[] { card.Symbol, card.Name }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count == 0 ? $"contractor {card.Id}" : $"contractor {card.Id} ({string.Join(", ", parts)})";
    }

    private static RoleParty First(string role, params (int? Id, string Field)[] fields)
    {
        foreach (var (id, field) in fields)
        {
            if (id.HasValue)
            {
                return new RoleParty(role, id, field);
            }
        }

        return new RoleParty(role, null, null);
    }

    private static int? Value(IReadOnlyDictionary<string, int?> roles, string role) =>
        roles.TryGetValue(role, out var id) ? id : null;

    private static string Card(int? id) => id is int value ? $"contractor {value}" : "empty";

    private static string Describe(LinkedDocument document) =>
        $"{document.Number ?? document.Symbol ?? "document"} (id {document.Id}, {document.Relation})";

    private static string Describe(Line line) =>
        $"{line.Quantity.ToString(CultureInfo.InvariantCulture)} × {Money(line.UnitNet)} net / {Money(line.UnitGross)} gross, " +
        $"{Money(line.Net)} net / {Money(line.Gross)} gross, VAT {line.VatRate ?? "(none)"}";

    private static string Describe(PaymentTerms payment) =>
        $"kind {payment.Kind}, {Money(payment.Amount)}, due {DocumentDatesRules.Day(payment.DueDate)}";

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Text(string? value) => string.IsNullOrEmpty(value) ? "(none)" : value;

    private static string Id(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "(none)";

    private static string Bool(bool? value) => value == true ? "true" : value == false ? "false" : "(none)";
}
