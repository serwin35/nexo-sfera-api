using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>PUT /api/documents/{id}/party</c>: move one party role of a saved document to another contractor card, e.g.
/// a WZ or FS issued to a duplicate card onto the card that is kept, or the supplier of a PZ entered on the own company's
/// card (a placeholder) onto the real supplier. One role per request.
/// </summary>
public class DocumentPartyRequest
{
    /// <summary>
    /// The role to change, in Nexo's terms: <c>buyer</c> (Nabywca), <c>recipient</c> (Odbiorca), <c>payer</c> (Płatnik),
    /// <c>seller</c> (Sprzedawca), <c>supplier</c> (Dostawca). Which roles a document symbol takes is listed in
    /// <c>GET /api/documents/capabilities</c> (<c>documentPartyRoles</c>). On a purchase invoice (FZ) the invoice's
    /// contractor is the <c>seller</c>.
    /// </summary>
    public string? Role { get; set; }

    /// <summary>The contractor card (<c>Podmiot.Id</c>) the role moves to.</summary>
    public int? ContractorId { get; set; }

    /// <summary>
    /// The contractor card the role names now. Required to save, optional with <see cref="ValidateOnly"/>; another card
    /// refuses with 409 and nothing changes.
    /// </summary>
    public int? ExpectedContractorId { get; set; }

    /// <summary>
    /// The document's current full number, e.g. "FS 123/12/2026". Required to save, optional with <see cref="ValidateOnly"/>;
    /// another number refuses with 409 and nothing changes.
    /// </summary>
    public string? ExpectedNumber { get; set; }

    /// <summary>Check everything, make the change in Nexo's memory, report it, and save nothing.</summary>
    public bool ValidateOnly { get; set; }

    /// <summary>Fields this endpoint does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
