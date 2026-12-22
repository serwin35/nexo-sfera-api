using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/ksef/inbox/{id}/link</c>: link one e-invoice received from KSeF (the buffer's
/// <c>DokumentElektroniczny</c>, <c>{id}</c>) to the purchase invoice (FZ) or its correction (KFZ) that already holds it,
/// as Subiekt's "Powiąż ręcznie" does. Without <see cref="Apply"/> or <see cref="ValidateOnly"/> it is a dry run that
/// only reads.
/// </summary>
public class KsefInboxLinkRequest
{
    /// <summary>The FZ or KFZ (<c>Dokument.Id</c>) the e-invoice belongs to. Required.</summary>
    public int? DocumentId { get; set; }

    /// <summary>
    /// The document's current full number, e.g. "FZ 2026/12/73". Required with <see cref="Apply"/>; another number
    /// refuses with 409 and nothing changes.
    /// </summary>
    public string? ExpectedDocumentNumber { get; set; }

    /// <summary>
    /// The e-invoice's KSeF number (<c>DokumentElektroniczny.NumerKSeF</c>). Required with <see cref="Apply"/>; another
    /// number refuses with 409 and nothing changes.
    /// </summary>
    public string? ExpectedKsefNumber { get; set; }

    /// <summary>Link and save. Without it nothing is saved.</summary>
    public bool? Apply { get; set; }

    /// <summary>
    /// Check everything, let Nexo link the e-invoice in its own memory (its own validation and messages), and save
    /// nothing. Not together with <see cref="Apply"/>.
    /// </summary>
    public bool ValidateOnly { get; set; }

    /// <summary>Fields this endpoint does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
