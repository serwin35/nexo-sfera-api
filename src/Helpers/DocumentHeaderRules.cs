using System.Text.Json;
using InsERT.Moria.ModelDanych;
using NexoSferaApi.Models.Requests;

namespace NexoSferaApi.Helpers;

/// <summary>
/// What <c>PATCH /api/documents/{id}</c> and <c>PATCH /api/warehouse-documents/{id}</c> write on a saved document's
/// header, the checks that need no SDK access, the status check and the read-back comparison. The write itself is
/// <see cref="DocumentHeaderWriter"/>.
/// </summary>
/// <remarks>
/// <para>
/// All or nothing: every requested field is checked before the document is opened, and a field that cannot be written is
/// refused (400, nothing saved) instead of being logged and skipped while the rest is saved with 200 "with some warnings",
/// as the endpoints did. A field that is not sent is not touched; an empty string clears a text field.
/// </para>
/// <para>
/// Refused fields, each with the reason: <c>dueDate</c> (<c>Dokument</c> has no due date, the payment has it:
/// <c>PlatnoscDokumentu.Termin</c>), <c>description</c> (<c>Dokument</c> has no <c>Opis</c>; the old fallback wrote the
/// title <c>Tytul</c>), <c>wystawilaOsobaId</c> (the member exists, <c>Dokument.WystawilaOsoba</c>, an <c>Osoba</c>; but
/// the id the endpoints took was looked up among contractors (<c>Podmioty</c>) and assigned as is, so it never bound, and
/// mapping an employee id of <c>GET /api/employees</c> to its <c>Osoba</c> is not verified), <c>externalDocumentDate</c> (no
/// such member in SDK 62), and any field the endpoint does not know.
/// </para>
/// <para>
/// <c>saleDate</c> is written on customer orders (ZK) only. On a sales or purchase document <c>DataSprzedazy</c> is the VAT
/// tax point, and <c>PATCH</c> has none of the KSeF, booking and VAT period checks such a change needs, so it is refused
/// there (an FZ has <c>PUT {id}/dates</c>, which has them).
/// </para>
/// </remarks>
public static class DocumentHeaderRules
{
    public const string DocumentEndpoint = "PATCH /api/documents/{id}";
    public const string WarehouseEndpoint = "PATCH /api/warehouse-documents/{id}";

    /// <summary>Fields <c>PATCH /api/documents/{id}</c> writes; <c>GET /api/documents/capabilities</c> → <c>documentUpdateFields</c>.</summary>
    public static readonly IReadOnlyList<string> DocumentFields = new[]
    {
        "wystawil", "odebral", "notes", "externalNumber", "saleDate", "statusId", "validateOnly",
    };

    /// <summary>
    /// Fields <c>PATCH /api/warehouse-documents/{id}</c> writes; <c>GET /api/documents/capabilities</c> →
    /// <c>warehouseDocumentUpdateFields</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> WarehouseFields = new[]
    {
        "wystawil", "odebral", "notes", "externalNumber", "validateOnly",
    };

    /// <summary>Document symbols whose sale date has its own guarded endpoint (<c>PUT {id}/dates</c>), refused here.</summary>
    public static IReadOnlyList<string> GuardedSaleDateSymbols => DocumentDatesRules.SupportedSymbols;

    public static readonly string DueDateRefused =
        "dueDate: not written by PATCH: Nexo keeps the due date on the document's payment (PlatnoscDokumentu.Termin), " +
        "not on the document. Use PUT /api/documents/{id}/payment-terms (FS, KFS, FZ, KFZ) or, for an FZ, " +
        "PUT /api/documents/{id}/dates.";

    public static readonly string DescriptionRefused =
        "description: not written: a Nexo document has no description (Dokument has no Opis). Notes are written with " +
        "notes (Uwagi); the title (Tytul, read as title) is not changed by PATCH.";

    public static readonly string IssuingPersonRefused =
        "wystawilaOsobaId: not written: Nexo keeps the issuing person as an Osoba (Dokument.WystawilaOsoba), but this " +
        "endpoint looked the id up among contractors and never bound it, and which Osoba an employee id of " +
        "GET /api/employees stands for is not verified. Send wystawil for the name on the document.";

    public static readonly string ExternalDocumentDateRefused =
        "externalDocumentDate: not written: SDK 62 has no member for the date of the contractor's document on a " +
        "warehouse document (Dokument.DataDokumentuZewnetrznego does not exist).";

    /// <summary>
    /// The members of <c>StatusDokumentu</c> that only name or order a status. A status change through <c>PATCH</c> is
    /// allowed only between statuses that differ in nothing else (<see cref="BehaviourDifferences"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> PresentationFields = new[]
    {
        nameof(StatusDokumentu.Id), nameof(StatusDokumentu.Nazwa), nameof(StatusDokumentu.Mnemonik),
        nameof(StatusDokumentu.Opis), nameof(StatusDokumentu.Kolejnosc), nameof(StatusDokumentu.TimeStamp),
    };

    /// <summary>Members with a check of their own in <see cref="CheckStatus"/>, so not listed again as a difference.</summary>
    public static readonly IReadOnlyList<string> SeparatelyCheckedFields = new[]
    {
        nameof(StatusDokumentu.TypyDokumentow), nameof(StatusDokumentu.Uniewazniony),
    };

    /// <summary>The value of a status member that could not be read; never equal to anything, itself included.</summary>
    public const string Unreadable = "(unreadable)";

    /// <summary>A status as the checks need it.</summary>
    /// <param name="Id"><c>StatusDokumentu.Id</c>.</param>
    /// <param name="Name"><c>StatusDokumentu.Nazwa</c>.</param>
    /// <param name="DocumentTypes"><c>StatusDokumentu.TypyDokumentow</c>: flags of <c>TypDokumentu</c>.</param>
    /// <param name="Cancels"><c>StatusDokumentu.Uniewazniony</c>.</param>
    /// <param name="Behaviour">
    /// Every other member by name, as text (read by <see cref="DocumentHeaderWriter"/>): the flags (<c>Zamkniety</c>,
    /// <c>Edycja</c>, <c>Zaakceptowany</c>, stock effects, reservation, automatic documents …) and the statuses it gives
    /// linked documents, by id.
    /// </param>
    public sealed record StatusFacts(
        int Id,
        string? Name,
        int DocumentTypes,
        bool Cancels,
        IReadOnlyDictionary<string, string?> Behaviour);

    /// <summary>The header values the endpoints write, as sent or as read back.</summary>
    public sealed record HeaderValues(
        string? Wystawil,
        string? Odebral,
        string? Notes,
        string? ExternalNumber,
        DateTime? SaleDate,
        int? StatusId);

    /// <summary>
    /// Checks of <c>PATCH /api/documents/{id}</c> that need no SDK, one message per problem, prefixed with the field.
    /// Empty when the request may go to Nexo.
    /// </summary>
    public static List<string> CheckRequest(UpdateDocumentRequest request)
    {
        var errors = Unknown(request.UnknownFields, DocumentEndpoint, DocumentFields);
        if (request.DueDate.HasValue) errors.Add(DueDateRefused);
        if (request.Description != null) errors.Add(DescriptionRefused);
        if (request.WystawilaOsobaId.HasValue) errors.Add(IssuingPersonRefused);

        if (request.StatusId is <= 0)
        {
            errors.Add("statusId: must be greater than 0.");
        }

        if (request.SaleDate is DateTime sale && (sale.Year < 2000 || sale.Year > 2099))
        {
            errors.Add("saleDate: must be a date between 2000 and 2099.");
        }

        if (errors.Count == 0 && request.Wystawil == null && request.Odebral == null && request.Notes == null
            && request.ExternalNumber == null && !request.SaleDate.HasValue && !request.StatusId.HasValue)
        {
            errors.Add($"Nothing to change: send at least one of {string.Join(", ", DocumentFields.Where(f => f != "validateOnly"))}.");
        }

        return errors;
    }

    /// <summary>
    /// Checks of <c>PATCH /api/warehouse-documents/{id}</c> that need no SDK, one message per problem. Empty when the
    /// request may go to Nexo.
    /// </summary>
    public static List<string> CheckRequest(UpdateWarehouseDocumentRequest request)
    {
        var errors = Unknown(request.UnknownFields, WarehouseEndpoint, WarehouseFields);
        if (request.ExternalDocumentDate.HasValue) errors.Add(ExternalDocumentDateRefused);
        if (request.Description != null) errors.Add(DescriptionRefused);
        if (request.WystawilaOsobaId.HasValue) errors.Add(IssuingPersonRefused);

        if (errors.Count == 0 && request.Wystawil == null && request.Odebral == null && request.Notes == null
            && request.ExternalNumber == null)
        {
            errors.Add($"Nothing to change: send at least one of {string.Join(", ", WarehouseFields.Where(f => f != "validateOnly"))}.");
        }

        return errors;
    }

    /// <summary>What a document is for <c>saleDate</c>.</summary>
    public enum SaleDateKind
    {
        /// <summary>No sale date (warehouse, offers, …).</summary>
        None,

        /// <summary>A sales or purchase document or a correction of one (<c>DokumentHandlowy.DataSprzedazy</c>).</summary>
        Trade,

        /// <summary>A customer order (<c>DokumentZK.DataSprzedazy</c>): the only one PATCH writes.</summary>
        CustomerOrder,
    }

    /// <summary>
    /// Whether <c>saleDate</c> can be written on <paramref name="document"/>: only on a customer order. On a trade document
    /// it is the VAT tax point and needs checks PATCH does not have. Empty when allowed.
    /// </summary>
    public static List<string> CheckSaleDate(string document, string? symbol, SaleDateKind kind)
    {
        return kind switch
        {
            SaleDateKind.CustomerOrder => new List<string>(),
            SaleDateKind.Trade => new List<string>
            {
                $"saleDate: not written on {document}: the sale date of a sales or purchase document is its VAT tax point, " +
                "and PATCH has no KSeF, booking or VAT period check" +
                (symbol != null && GuardedSaleDateSymbols.Contains(symbol, StringComparer.Ordinal)
                    ? $"; the dates of an {symbol} are corrected with PUT /api/documents/{{id}}/dates, which has them."
                    : "."),
            },
            _ => new List<string> { $"saleDate: not written on {document}: PATCH writes the sale date of customer orders (ZK) only." },
        };
    }

    /// <summary>
    /// Whether the document may take status <paramref name="requestedId"/>, from its current status
    /// (<paramref name="current"/>, read on the opened copy). Empty when allowed, including when it already has it. Refused:
    /// an unknown status, a status of other document types (<c>TypyDokumentow</c> without the document's
    /// <c>TypDokumentu</c>), a cancel status (<c>Uniewazniony</c>: cancelling has its own guarded endpoint, <c>POST {id}/cancel</c>), a status change
    /// on a cancelled document, and a status that differs from the current one in anything but its name, symbol,
    /// description or order (<see cref="BehaviourDifferences"/>): stock effect, reservations, automatic documents, closing,
    /// editing, acceptance and the statuses it gives linked documents each change what Nexo does with the document.
    /// </summary>
    public static List<string> CheckStatus(int requestedId, StatusFacts? target, StatusFacts? current, int? documentType, string document)
    {
        var errors = new List<string>();
        if (target == null)
        {
            errors.Add($"statusId {requestedId}: no such document status.");
            return errors;
        }

        if (current != null && current.Id == target.Id)
        {
            return errors;
        }

        var label = $"statusId {target.Id} '{target.Name}'";
        if (documentType is not > 0)
        {
            errors.Add($"statusId: the document type of {document} cannot be read (Konfiguracja.TypDokumentu), so the status cannot be checked.");
            return errors;
        }

        if ((target.DocumentTypes & documentType.Value) == 0)
        {
            errors.Add($"{label}: a status of other document types, not of {document}.");
        }

        if (target.Cancels)
        {
            errors.Add($"{label} cancels the document (StatusDokumentu.Uniewazniony); PATCH does not cancel documents. POST " +
                       $"/api/documents/{{id}}/cancel cancels {string.Join(", ", DocumentRemovalRules.CancelSymbols)} where the bridge " +
                       "enables it (documentRemoval in GET /api/documents/capabilities).");
        }

        if (current == null)
        {
            errors.Add($"statusId: the current status of {document} cannot be read, so the change cannot be checked.");
            return errors;
        }

        if (current.Cancels)
        {
            errors.Add($"statusId: {document} is cancelled (status {current.Id} '{current.Name}'); PATCH does not change its status.");
        }

        var differences = BehaviourDifferences(current, target);
        if (!target.Cancels && !current.Cancels && differences.Count > 0)
        {
            errors.Add($"{label}: differs from the current status {current.Id} '{current.Name}' in {string.Join(", ", differences)}; " +
                       "PATCH changes a status only for one that differs in name, symbol, description or order. Stock and " +
                       "reservations go through POST /api/documents/{id}/issue-stock and POST /api/documents/{id}/reservations.");
        }

        return errors;
    }

    /// <summary>
    /// The members, by name and in order, in which two statuses differ, leaving out <see cref="PresentationFields"/> and
    /// <see cref="SeparatelyCheckedFields"/>. A member only one of them has, or one that could not be read
    /// (<see cref="Unreadable"/>), counts as a difference.
    /// </summary>
    public static List<string> BehaviourDifferences(StatusFacts current, StatusFacts target) =>
        current.Behaviour.Keys.Union(target.Behaviour.Keys, StringComparer.Ordinal)
            .Where(name => !PresentationFields.Contains(name, StringComparer.Ordinal)
                           && !SeparatelyCheckedFields.Contains(name, StringComparer.Ordinal))
            .Where(name => !current.Behaviour.TryGetValue(name, out var before)
                           || !target.Behaviour.TryGetValue(name, out var after)
                           || before == Unreadable || after == Unreadable
                           || !string.Equals(before, after, StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The requested values Nexo did not keep, one message per field, comparing <paramref name="requested"/> with the
    /// values read back after <c>Zapisz()</c>. Text is compared without surrounding blanks and with line ends unified; an
    /// empty text and none are the same. A field that was not requested is not compared.
    /// </summary>
    public static List<string> NotKept(HeaderValues requested, HeaderValues after)
    {
        var notKept = new List<string>();
        Text(notKept, "wystawil", requested.Wystawil, after.Wystawil);
        Text(notKept, "odebral", requested.Odebral, after.Odebral);
        Text(notKept, "notes", requested.Notes, after.Notes);
        Text(notKept, "externalNumber", requested.ExternalNumber, after.ExternalNumber);

        if (requested.SaleDate is DateTime sale && after.SaleDate?.Date != sale.Date)
        {
            notKept.Add($"saleDate: sent {sale:yyyy-MM-dd}, Nexo has {after.SaleDate:yyyy-MM-dd}.");
        }

        if (requested.StatusId is int status && after.StatusId != status)
        {
            notKept.Add($"statusId: sent {status}, Nexo has {after.StatusId}.");
        }

        return notKept;
    }

    private static void Text(List<string> notKept, string field, string? requested, string? after)
    {
        if (requested == null || Same(requested, after))
        {
            return;
        }

        notKept.Add($"{field}: sent '{requested}', Nexo has '{after}'.");
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(Comparable(left), Comparable(right), StringComparison.Ordinal);

    private static string Comparable(string? text) => (text ?? string.Empty).Replace("\r\n", "\n").Trim();

    private static List<string> Unknown(Dictionary<string, JsonElement>? fields, string endpoint, IReadOnlyList<string> written) =>
        (fields ?? new Dictionary<string, JsonElement>()).Keys
            .OrderBy(key => key, StringComparer.Ordinal)
            .Select(key => $"{key}: not applied by {endpoint} (written: {string.Join(", ", written)}).")
            .ToList();
}
