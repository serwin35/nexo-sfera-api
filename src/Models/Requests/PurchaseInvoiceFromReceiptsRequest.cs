using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexoSferaApi.Models.Requests;

/// <summary>
/// Body of <c>POST /api/documents/purchase-invoice/from-receipts</c>: a purchase invoice (FZ) that realizes saved external
/// receipts (PZ) of one supplier, as Subiekt's "Faktura zakupu do PZ" does. The FZ takes its lines from the PZ and moves no
/// stock; the PZ already did.
/// </summary>
public class PurchaseInvoiceFromReceiptsRequest
{
    /// <summary>The PZ the invoice realizes (<c>Dokument.Id</c>), 1 to 50, one supplier, none realized yet.</summary>
    public List<int>? ReceiptIds { get; set; }

    /// <summary>
    /// The PZ whose header the invoice copies (supplier, warehouse, branch), one of <see cref="ReceiptIds"/>. Null: the first.
    /// </summary>
    public int? MainReceiptId { get; set; }

    /// <summary>The supplier's invoice date (<c>DataWydaniaWystawienia</c>). Required; not after today.</summary>
    public DateTime? IssueDate { get; set; }

    /// <summary>
    /// The date the invoice is entered (<c>DataWprowadzenia</c>), not before the issue date nor after today; the FZ number
    /// (FZ yyyy/MM/n) is expected to take its month (check the predicted number with <see cref="ValidateOnly"/>). Null: the
    /// issue date.
    /// </summary>
    public DateTime? EntryDate { get; set; }

    /// <summary>
    /// The purchase (delivery) date on the invoice (<c>DataSprzedazy</c>), not after today. Null: as Nexo fills it from the
    /// PZ; the response states it, and a filled date after today is refused.
    /// </summary>
    public DateTime? SaleDate { get; set; }

    /// <summary>
    /// The supplier's invoice number (<c>NumerZewnetrzny</c>, up to 64 characters). Required to save: an FZ of the same
    /// supplier with this number already in Nexo is refused. <see cref="ValidateOnly"/> may leave it out (Nexo's is shown
    /// and checked the same way).
    /// </summary>
    public string? ExternalNumber { get; set; }

    /// <summary>Payment form id (<c>FormaPlatnosci.Id</c>): a deferred purchase form. Or <see cref="PaymentMethod"/>.</summary>
    public int? PaymentMethodId { get; set; }

    /// <summary>Payment form name (<c>FormaPlatnosci.Nazwa</c>), e.g. "Przelew". Or <see cref="PaymentMethodId"/>.</summary>
    public string? PaymentMethod { get; set; }

    /// <summary>Due date of the deferred payment (<c>PlatnoscDokumentu.Termin</c>). Or <see cref="DueDays"/>.</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>Term in days (<c>PlatnoscDokumentu.TerminDni</c>). Or <see cref="DueDate"/>.</summary>
    public int? DueDays { get; set; }

    /// <summary>
    /// The trade transaction (<c>TransakcjaHandlowa.Symbol</c>, exact), e.g. the one for an intra-EU acquisition (WNT).
    /// Null: as Nexo sets it from the supplier and the PZ. Either way the response states it.
    /// </summary>
    public string? TradeTransactionSymbol { get; set; }

    /// <summary>
    /// Lines the invoice has and the PZ do not: transport, services. Only products that keep no stock
    /// (<c>RodzajAsortymentu.StanyMagazynowe</c> false); a stock product here would need a receipt of its own.
    /// </summary>
    public List<PurchaseInvoiceAdditionalItem>? AdditionalItems { get; set; }

    /// <summary>
    /// The invoice's gross total (<c>Wartosc.BruttoPoRabacie</c>). When given, the invoice is not saved unless Nexo's is
    /// within <see cref="Tolerance"/> of it. To save, send this or <see cref="ExpectedAmountToPay"/> (or both).
    /// </summary>
    public decimal? ExpectedTotalGross { get; set; }

    /// <summary>
    /// The amount to pay (<c>KwotaDoZaplaty</c>). For WNT it is the net amount, while the gross also holds the
    /// self-assessed VAT, so compare this one. When given, checked like <see cref="ExpectedTotalGross"/>.
    /// </summary>
    public decimal? ExpectedAmountToPay { get; set; }

    /// <summary>Allowed difference to each expected amount, 0 to 10.00. Null: 0.00.</summary>
    public decimal? Tolerance { get; set; }

    /// <summary>Remarks on the invoice (<c>Uwagi</c>). The PZ remarks are not carried over.</summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Fill and check the invoice as it would be saved, then drop it: nothing is saved and no number is reserved. The
    /// response shows its lines, totals, payment and the number Nexo predicts for it now. <see cref="ExternalNumber"/> and
    /// the expected amounts may be left out.
    /// </summary>
    public bool ValidateOnly { get; set; }

    /// <summary>Fields this endpoint does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}

/// <summary>A line the invoice adds to the PZ lines (<see cref="PurchaseInvoiceFromReceiptsRequest.AdditionalItems"/>).</summary>
public class PurchaseInvoiceAdditionalItem
{
    /// <summary>Product id (<c>Asortyment.Id</c>). Or <see cref="ProductSymbol"/>.</summary>
    public int? ProductId { get; set; }

    /// <summary>Product symbol (<c>Asortyment.Symbol</c>, exact). Or <see cref="ProductId"/>.</summary>
    public string? ProductSymbol { get; set; }

    /// <summary>Quantity, greater than 0, in the product's default unit.</summary>
    public decimal Quantity { get; set; }

    /// <summary>Net unit price (<c>Cena.NettoPrzedRabatem</c>), 0 or more; no discount.</summary>
    public decimal? PriceNet { get; set; }

    /// <summary>VAT rate symbol (<c>StawkaVat.Symbol</c>: "23", "8", "5", "0", "zw", "np"). Required.</summary>
    public string? VatRate { get; set; }

    /// <summary>Fields this block does not know; each one is refused (400), never ignored.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }
}
