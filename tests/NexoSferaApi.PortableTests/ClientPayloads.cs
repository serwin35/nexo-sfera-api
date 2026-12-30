namespace NexoSferaApi.PortableTests;

/// <summary>
/// The document requests of the two clients of the bridge, with invented figures: the ILUO migration client (sales invoice
/// and receipt) and WolfFire (customer order, shop sale, realization of orders). Field by field from the review of both
/// clients and from <c>README.md</c> and <c>docs/shop-sale.md</c>. A request the bridge starts to refuse stops the client, so
/// a change here means a change in the client first. Also compiled into <c>NexoSferaApi.Tests</c>, which posts them.
/// </summary>
/// <remarks>Without <c>warehouseSymbol</c> on the invoice and the receipt: its stock check reads Nexo before the lock.</remarks>
internal static class ClientPayloads
{
    public const string GrossPrice = "\"priceGross\": 123.00";
    public const string NetPrice = "\"priceNet\": 100.00";
    public const string BothPrices = NetPrice + ", " + GrossPrice;

    /// <summary><c>POST /api/documents/sales-invoice</c> of the migration client: a historical invoice with its own number.</summary>
    public static string SalesInvoice(bool fromGross, string prices) => "{"
        + "\"type\": 1, \"customerNIP\": \"5260250274\", \"branchSymbol\": \"IT\", \"documentNumber\": 24, "
        + "\"issueDate\": \"2025-03-07\", \"saleDate\": \"2025-03-06\", \"dueDate\": \"2025-03-21\", \"paymentMethodId\": 2, "
        + "\"statusId\": 15, \"invoiceForm\": \"Papierowa\", \"notes\": \"Zamówienie 1234\", "
        + Lines(fromGross, prices) + "}";

    /// <summary>
    /// <c>POST /api/documents/receipt</c> of the migration client. It sends <c>type</c> 0 (a receipt without a buyer) also
    /// when the ILUO receipt has a NIP, so the NIP has to stay out of the request.
    /// </summary>
    public static string Receipt(bool fromGross, string prices, string? nip = null) => "{"
        + "\"type\": 0, " + (nip == null ? string.Empty : $"\"customerNIP\": \"{nip}\", ")
        + "\"branchSymbol\": \"IT\", \"documentNumber\": 7, \"issueDate\": \"2025-03-07\", \"paymentMethodId\": 1, "
        + "\"notes\": \"Zamówienie 1234\", "
        + Lines(fromGross, prices) + "}";

    /// <summary><c>POST /api/customer-orders</c> of WolfFire: PLN, no warehouse, a product and a one-off service.</summary>
    public const string CustomerOrder = """
        {
          "customerId": 77,
          "currency": "PLN",
          "externalNumber": "ABCDEF",
          "deliveryMethodId": 4,
          "notes": "#1234 ABCDEF",
          "items": [
            { "productId": 10, "quantity": 2, "priceGross": 12.30 },
            { "name": "Personalizacja", "quantity": 1, "priceGross": 15.00 }
          ]
        }
        """;

    /// <summary><c>POST /api/documents/shop-sale</c> of WolfFire: an invoice, paid.</summary>
    public const string ShopSale = """
        {
          "referenceKey": "wfshop:1234:1",
          "documentType": "FS",
          "customerId": 77,
          "warehouseSymbol": "MG",
          "saleDate": "2026-12-01",
          "items": [ { "productId": 10, "quantity": "2", "priceGross": "12.30", "itemRef": "line-1" } ],
          "payment": { "methodId": 5, "status": "paid" },
          "invoiceForm": "KSEF",
          "externalNumber": "ABCDEF"
        }
        """;

    /// <summary><c>POST /api/documents/realize-orders</c> of WolfFire: always <c>reserveNumber</c>, never a warehouse.</summary>
    public const string RealizeOrders = """
        { "targetDocumentType": 0, "orderIds": [4567], "reserveNumber": true }
        """;

    private static string Lines(bool fromGross, string prices) =>
        $"\"calculatePricesFromGross\": {(fromGross ? "true" : "false")}, "
        + "\"items\": [{\"productSymbol\": \"KURTKA-01\", \"quantity\": 2, " + prices + ", \"vatRate\": \"23\"}]";
}
