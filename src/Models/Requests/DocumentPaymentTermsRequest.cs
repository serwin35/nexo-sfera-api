using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>PUT /api/documents/{id}/payment-terms</c>: the one payment a saved FS, KFS, FZ or KFZ is to have
/// instead of its current one, for the document's full amount: deferred, or immediate with <see cref="PaymentDate"/>. Name the payment form by <see cref="PaymentMethodId"/>
/// or <see cref="PaymentMethod"/>, and the due date by <see cref="DueDate"/> or <see cref="DueDays"/>.
/// </summary>
public class DocumentPaymentTermsRequest
{
    /// <summary>Payment form id (<c>FormaPlatnosci.Id</c>, <c>GET /api/dictionary/payment-methods</c>). Or <see cref="PaymentMethod"/>.</summary>
    public int? PaymentMethodId { get; set; }

    /// <summary>Payment form name (<c>FormaPlatnosci.Nazwa</c>), e.g. "Przelew". Or <see cref="PaymentMethodId"/>.</summary>
    public string? PaymentMethod { get; set; }

    /// <summary>Due date of the deferred payment (<c>PlatnoscDokumentu.Termin</c>). Or <see cref="DueDays"/>.</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>Term in days (<c>PlatnoscDokumentu.TerminDni</c>); Nexo computes the due date. Or <see cref="DueDate"/>.</summary>
    public int? DueDays { get; set; }

    /// <summary>
    /// Date of an immediate payment (FS and FZ; <c>PlatnoscDokumentu.Data</c>): the date of the KP/KW or bank operation
    /// Nexo creates for it. Instead of <see cref="DueDate"/> and <see cref="DueDays"/>; always stated, never defaulted.
    /// </summary>
    public DateTime? PaymentDate { get; set; }

    /// <summary>Check everything and report what would change, without saving.</summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Optional: the payment the client expects the document to have now. Checked before anything else; a document whose
    /// payment differs is refused with 409 and nothing changes.
    /// </summary>
    public ExpectedDocumentPayment? Expected { get; set; }

    /// <summary>Fields this endpoint does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}

/// <summary>The document's current payment as the client expects it (<see cref="DocumentPaymentTermsRequest.Expected"/>).</summary>
public class ExpectedDocumentPayment
{
    /// <summary>"Prepayment", "Immediate" or "Deferred" (<c>PlatnoscDokumentu.RodzajPlatnosci</c> 1/2/3).</summary>
    public string? Kind { get; set; }

    /// <summary>Payment form id (<c>FormaPlatnosci.Id</c>).</summary>
    public int? PaymentMethodId { get; set; }

    /// <summary>Payment form name (<c>FormaPlatnosci.Nazwa</c>), compared ignoring letter case.</summary>
    public string? PaymentMethod { get; set; }

    /// <summary>Amount in the document currency (<c>PlatnoscDokumentu.KwotaDokumentu</c>).</summary>
    public decimal? Amount { get; set; }

    /// <summary>Fields this block does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
