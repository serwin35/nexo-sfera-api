using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/payments/bank/vat-transfers</c>: one transfer between a main bank account and its VAT account.
/// Checked by <see cref="Helpers.VatTransferRules.CheckRequest"/>, so every refusal carries a <c>code</c>.
/// </summary>
public class CreateVatTransferRequest
{
    /// <summary><c>to_vat</c> (main account to VAT account) or <c>from_vat</c> (VAT account to main account). Required.</summary>
    public string? Direction { get; set; }

    /// <summary>The amount moved, greater than 0, at most 2 decimal places. Required.</summary>
    public decimal? Amount { get; set; }

    /// <summary>The date of both operations (<c>Data</c> and <c>DataEfektywna</c>); a time of day is dropped. Required.</summary>
    public DateTime? PaymentDate { get; set; }

    /// <summary>The title of both operations, at most 500 characters.</summary>
    public string? Title { get; set; }

    /// <summary>
    /// The client's own reference of the transfer, at most 100 characters, stored in <c>TNR</c> of the operation on the main
    /// account. Required: a reference a bank operation already carries is refused with 409, so a repeated request never
    /// moves the money twice.
    /// </summary>
    public string? ExternalReference { get; set; }

    /// <summary>The main bank account; the VAT account is the one Nexo links to it (<c>RachunekBankowyVAT</c>). Required.</summary>
    public int? BankAccountId { get; set; }

    /// <summary>Build both operations in memory and report what Nexo says, then save nothing (200 instead of 201).</summary>
    public bool DryRun { get; set; }

    /// <summary>Any other field: refused by name.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
