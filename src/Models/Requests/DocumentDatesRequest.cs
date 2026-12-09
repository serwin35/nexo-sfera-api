using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>PUT /api/documents/{id}/dates</c>: the corrected dates of a saved purchase invoice (FZ). Send only the
/// dates to change. When the entry date moves the invoice into another numbering period, Nexo renumbers it into the
/// series of that period; <see cref="Number"/> states the number there instead of Nexo's next free one.
/// </summary>
public class DocumentDatesRequest
{
    /// <summary>The supplier's invoice date (<c>Dokument.DataWydaniaWystawienia</c>, "Data wystawienia" on an FZ).</summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// The date the invoice was received (<c>Dokument.DataWprowadzenia</c>, "Data otrzymania" on an FZ). The FZ number and,
    /// by default, the VAT register period follow it.
    /// </summary>
    public DateTime? EntryDate { get; set; }

    /// <summary>The purchase (delivery) date (<c>DokumentHandlowy.DataSprzedazy</c>).</summary>
    public DateTime? SaleDate { get; set; }

    /// <summary>Due date of the invoice's one deferred payment (<c>PlatnoscDokumentu.Termin</c>).</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>
    /// Optional: the sequence number in the series of the corrected entry date ("57" of "FZ 2024/11/57"). Only when the
    /// corrected date moves the invoice into another numbering period; the series must allow manual numbers. Without it
    /// Nexo gives the number its numbering rules give.
    /// </summary>
    public int? Number { get; set; }

    /// <summary>
    /// The invoice's current full number, e.g. "FZ 2924/11/1". Required to save, optional with <see cref="ValidateOnly"/>;
    /// a document with another number is refused with 409 and nothing changes.
    /// </summary>
    public string? ExpectedNumber { get; set; }

    /// <summary>
    /// Accept that Nexo re-evaluates <c>VatPodlegaOdliczeniu</c> or <c>WymagaPodzielonejPlatnosci</c> with the corrected
    /// dates. Without it such a change is refused (400) and nothing is saved; <c>validateOnly</c> shows it first.
    /// </summary>
    public bool AcceptVatFlagChanges { get; set; }

    /// <summary>
    /// Accept that a date being corrected currently lies in Nexo's locked period (<c>DoSubiekt</c>). The new dates are
    /// always checked strictly; without this flag an old date in the locked period refuses the change. Accepted, it gives a
    /// prominent warning.
    /// </summary>
    public bool AcceptOldDateInLockedPeriod { get; set; }

    /// <summary>
    /// The ids of the visible duplicate invoices (<c>duplicateInvoices</c>) the client has checked. When the change moves
    /// a year and these match exactly the active duplicates in the key's branches, the duplicate is a warning instead of a
    /// 409. Ids that do not match refuse.
    /// </summary>
    public List<int>? ExpectedDuplicateIds { get; set; }

    /// <summary>Check everything, report what would change (with the new number), and save nothing.</summary>
    public bool ValidateOnly { get; set; }

    /// <summary>Fields this endpoint does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
