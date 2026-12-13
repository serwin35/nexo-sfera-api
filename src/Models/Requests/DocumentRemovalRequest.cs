using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/documents/{id}/cancel</c> (unieważnij) and <c>DELETE /api/documents/{id}</c> (usuń): one saved
/// document, checked against what the caller expects it to be. Nothing else is touched: a linked document refuses the
/// request instead of being cancelled or deleted with it.
/// </summary>
public class DocumentRemovalRequest
{
    /// <summary>
    /// The document's current full number, e.g. "PZ 12/12/2026". Required to save, optional with
    /// <see cref="ValidateOnly"/>; another number refuses with 409 and nothing changes.
    /// </summary>
    public string? ExpectedNumber { get; set; }

    /// <summary>
    /// The document's gross total after discounts (<c>Wartosc.BruttoPoRabacie</c>), to the grosz. Required to save,
    /// optional with <see cref="ValidateOnly"/>; another total refuses with 409 and nothing changes.
    /// </summary>
    public decimal? ExpectedGrossTotal { get; set; }

    /// <summary>Why the document is cancelled or deleted (3–500 characters); logged and echoed. Required to save.</summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Cancel only: the cancel status (<c>StatusDokumentu</c> with <c>Uniewazniony</c>) to give the document. Needed only
    /// when Nexo has several cancel statuses for the document's type; the refusal lists them.
    /// </summary>
    public int? StatusId { get; set; }

    /// <summary>
    /// Check everything, let Nexo cancel or delete the document in its own memory, report what would happen, and save
    /// nothing.
    /// </summary>
    public bool ValidateOnly { get; set; }

    /// <summary>Fields this endpoint does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
