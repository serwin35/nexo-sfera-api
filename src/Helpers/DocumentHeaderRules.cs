using System.Text.Json;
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
/// title <c>Tytul</c>), <c>wystawilaOsobaId</c> (<c>Dokument.WystawilaOsoba</c> is an <c>Osoba</c>; the endpoints looked the
/// id up among contractors, which never bound), <c>externalDocumentDate</c> (no such member in SDK 62), and any field the
/// endpoint does not know.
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
        "wystawilaOsobaId: not written: Nexo keeps the issuing person as an Osoba (Dokument.WystawilaOsoba), and this id " +
        "never bound to one (the ids of GET /api/employees are Pracownik ids). Send wystawil for the name on the document.";

    public static readonly string ExternalDocumentDateRefused =
        "externalDocumentDate: not written: SDK 62 has no member for the date of the contractor's document on a " +
        "warehouse document (Dokument.DataDokumentuZewnetrznego does not exist).";

    /// <summary>A status as the checks need it: what it is for and what it does.</summary>
    /// <param name="Id"><c>StatusDokumentu.Id</c>.</param>
    /// <param name="Name"><c>StatusDokumentu.Nazwa</c>.</param>
    /// <param name="DocumentTypes"><c>StatusDokumentu.TypyDokumentow</c>: flags of <c>TypDokumentu</c>.</param>
    /// <param name="Cancels"><c>StatusDokumentu.Uniewazniony</c>.</param>
    /// <param name="CreatesAutomaticDocuments"><c>StatusDokumentu.TworzDokumentyAutomatyczne</c> (an FS issues its WZ).</param>
    /// <param name="IssueEffect"><c>StatusDokumentu.SkutekMagazynowyWydania</c>.</param>
    /// <param name="ReceiptEffect"><c>StatusDokumentu.SkutekMagazynowyPrzyjecia</c>.</param>
    /// <param name="ReservationType"><c>StatusDokumentu.TypRezerwacji</c>.</param>
    public sealed record StatusFacts(
        int Id,
        string? Name,
        int DocumentTypes,
        bool Cancels,
        bool? CreatesAutomaticDocuments,
        byte? IssueEffect,
        byte? ReceiptEffect,
        byte? ReservationType);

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

    /// <summary>
    /// Whether a sale date can be written on <paramref name="document"/>: <paramref name="hasSaleDate"/> says whether it is
    /// a sales or purchase document, a correction of one, or a customer order, and a document whose dates have their own
    /// guarded endpoint goes there. Empty when allowed.
    /// </summary>
    public static List<string> CheckSaleDate(string document, string? symbol, bool hasSaleDate)
    {
        if (!hasSaleDate)
        {
            return new List<string>
            {
                $"saleDate: not written on {document}: PATCH writes the sale date (DataSprzedazy) of sales and purchase " +
                "documents, their corrections and customer orders only.",
            };
        }

        if (symbol != null && GuardedSaleDateSymbols.Contains(symbol, StringComparer.Ordinal))
        {
            return new List<string>
            {
                $"saleDate: the dates of an {symbol} are corrected with PUT /api/documents/{{id}}/dates, which checks the VAT " +
                "period, KSeF, bookings and settlements; PATCH does not write them.",
            };
        }

        return new List<string>();
    }

    /// <summary>
    /// Whether the document may take status <paramref name="requestedId"/>. Empty when allowed, including when it already has
    /// it. Refused: an unknown status, a status of other document types (<c>TypyDokumentow</c> without the document's
    /// <c>TypDokumentu</c>), a cancel status (<c>Uniewazniony</c>: cancelling gets its own guarded endpoint), a cancelled
    /// document, and a status that changes what the document does to stock (automatic documents, stock effect,
    /// reservations), which <c>{id}/issue-stock</c> and <c>{id}/reservations</c> do with their own checks.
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
            errors.Add($"{label} cancels the document (StatusDokumentu.Uniewazniony); PATCH does not cancel documents.");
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

        if (!target.Cancels && !current.Cancels && ChangesStock(current, target))
        {
            errors.Add($"{label}: it changes what {document} does to stock (automatic documents, stock effect or reservations) " +
                       $"compared with status {current.Id} '{current.Name}'; use POST /api/documents/{{id}}/issue-stock or " +
                       "POST /api/documents/{id}/reservations.");
        }

        return errors;
    }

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

    private static bool ChangesStock(StatusFacts current, StatusFacts target) =>
        current.CreatesAutomaticDocuments != target.CreatesAutomaticDocuments
        || current.IssueEffect != target.IssueEffect
        || current.ReceiptEffect != target.ReceiptEffect
        || current.ReservationType != target.ReservationType;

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
