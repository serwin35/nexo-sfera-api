using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// HTTP contract of the creating endpoints: a request that cannot be carried out exactly as sent is refused (400) with the
/// name of the field, before anything reaches Nexo. A line without a product, a currency other than PLN and a field the
/// endpoint does not write used to be dropped, and the document was answered with 201. None of these requests reaches the
/// SDK; the refusals that need Nexo (an unknown warehouse, contractor or product) are in
/// <c>NexoSferaApi.PortableTests/RefusedBeforeSaveTests</c>.
/// </summary>
public sealed class RefusedRequestContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string Line = "\"items\":[{\"productSymbol\":\"A\",\"quantity\":1}]";

    [Theory]
    [InlineData("/api/documents/sales-invoice")]
    [InlineData("/api/documents/receipt")]
    [InlineData("/api/documents/customer-order")]
    [InlineData("/api/documents/purchase-invoice")]
    [InlineData("/api/documents/advance-invoice")]
    [InlineData("/api/documents/vat-margin-invoice")]
    [InlineData("/api/orders/supplier")]
    [InlineData("/api/orders/offers")]
    public async Task ALineWithoutAProductIsRefusedBeforeAnythingIsCreated(string path)
    {
        var (message, errors) = await Refused(path,
            "{\"type\":0,\"items\":[{\"productSymbol\":\"A\",\"quantity\":1},{\"productEan\":\"5901234123457\",\"quantity\":2}]}");

        Assert.EndsWith(" not created; nothing was saved", message);
        Assert.Equal(new[] { $"items[1]: productId or productSymbol is required (productEan is not looked up by POST {path})." }, errors);
    }

    [Theory]
    [InlineData("/api/warehouse-documents/wz")]
    [InlineData("/api/warehouse-documents/pz")]
    [InlineData("/api/warehouse-documents/rw")]
    [InlineData("/api/warehouse-documents/pw")]
    public async Task AWarehouseLineWithoutAProductIsRefusedBeforeAnythingIsCreated(string path)
    {
        var (message, errors) = await Refused(path,
            "{\"type\":0,\"warehouseSymbol\":\"MG\",\"items\":[{\"productEan\":\"5901234123457\",\"quantity\":1},{\"unit\":\"szt\",\"quantity\":2}]}");

        Assert.Equal("Not every line could be added - document not created", message);
        Assert.Equal(new[] { "items[1]: productId, productSymbol or productEan is required." }, errors);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice")]
    [InlineData("/api/documents/receipt")]
    [InlineData("/api/documents/customer-order")]
    [InlineData("/api/documents/purchase-invoice")]
    [InlineData("/api/documents/advance-invoice")]
    [InlineData("/api/documents/vat-margin-invoice")]
    [InlineData("/api/orders/supplier")]
    [InlineData("/api/orders/offers")]
    public async Task AnyCurrencyButPlnIsRefused(string path)
    {
        var (_, errors) = await Refused(path, "{\"type\":0,\"currency\":\"EUR\"," + Line + "}");

        Assert.Equal(new[] { $"currency: EUR is not applied by POST {path}, which issues in PLN only; leave it out or send PLN." }, errors);
    }

    /// <remarks>A request with nothing to refuse would reach the SDK, so the line is wrong and must be the only error.</remarks>
    [Theory]
    [InlineData("/api/documents/sales-invoice", "PLN")]
    [InlineData("/api/documents/receipt", "pln")]
    [InlineData("/api/documents/customer-order", "PLN")]
    [InlineData("/api/documents/purchase-invoice", "PLN")]
    [InlineData("/api/documents/advance-invoice", "pln")]
    [InlineData("/api/documents/vat-margin-invoice", "PLN")]
    [InlineData("/api/orders/supplier", "PLN")]
    [InlineData("/api/orders/offers", "PLN")]
    public async Task PlnIsAccepted(string path, string currency)
    {
        var (_, errors) = await Refused(path, "{\"type\":0,\"currency\":\"" + currency + "\",\"items\":[{\"quantity\":1}]}");

        Assert.StartsWith("items[0]: ", Assert.Single(errors));
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice")]
    [InlineData("/api/documents/receipt")]
    [InlineData("/api/documents/customer-order")]
    [InlineData("/api/documents/purchase-invoice")]
    [InlineData("/api/documents/advance-invoice")]
    [InlineData("/api/documents/vat-margin-invoice")]
    [InlineData("/api/orders/supplier")]
    public async Task ALineDiscountIsRefusedWhereItIsNotWritten(string path)
    {
        var (_, errors) = await Refused(path,
            "{\"type\":0,\"items\":[{\"productSymbol\":\"A\",\"quantity\":1,\"priceNet\":100,\"discountPercent\":10}]}");

        Assert.Equal(new[] { $"items[0].discountPercent: not applied by POST {path}; send the price after the discount." }, errors);
    }

    [Theory]
    [InlineData("/api/documents/customer-order",
        "\"type\":0,\"paymentMethodId\":2,\"paymentMethod\":\"Przelew\",\"isDeferredPayment\":true,\"dueDate\":\"2026-01-10\"," +
        "\"saleDate\":\"2026-01-02\",\"statusId\":4,\"calculatePricesFromGross\":true",
        "paymentMethodId,paymentMethod,isDeferredPayment,dueDate,saleDate,statusId,calculatePricesFromGross")]
    [InlineData("/api/documents/purchase-invoice",
        "\"type\":10,\"paymentMethodId\":2,\"paymentMethod\":\"Przelew\",\"isDeferredPayment\":true,\"dueDate\":\"2026-01-10\"," +
        "\"saleDate\":\"2026-01-02\",\"statusId\":4,\"calculatePricesFromGross\":true,\"notes\":\"pilne\"",
        "paymentMethodId,paymentMethod,isDeferredPayment,dueDate,saleDate,statusId,calculatePricesFromGross,notes")]
    [InlineData("/api/documents/advance-invoice",
        "\"orderId\":7,\"advanceAmount\":100,\"advancePercentage\":30,\"paymentMethod\":\"Przelew\",\"notes\":\"pilne\"",
        "orderId,advanceAmount,advancePercentage,paymentMethod,notes")]
    [InlineData("/api/documents/vat-margin-invoice",
        "\"type\":0,\"paymentMethodId\":2,\"paymentMethod\":\"Przelew\",\"isDeferredPayment\":true,\"dueDate\":\"2026-01-10\"," +
        "\"statusId\":4,\"calculatePricesFromGross\":true,\"notes\":\"pilne\"",
        "paymentMethodId,paymentMethod,isDeferredPayment,dueDate,statusId,calculatePricesFromGross,notes")]
    [InlineData("/api/orders/supplier", "\"paymentMethod\":\"Przelew\",\"expectedDeliveryDate\":\"2026-01-10\"", "paymentMethod,expectedDeliveryDate")]
    [InlineData("/api/orders/offers", "\"validUntil\":\"2026-01-31\"", "validUntil")]
    public async Task EveryFieldTheEndpointDoesNotWriteIsNamed(string path, string fields, string names)
    {
        var (_, errors) = await Refused(path, "{" + fields + "," + Line + "}");

        Assert.Equal(names.Split(',').Select(name => $"{name}: not applied by POST {path}; leave it out."), errors);
    }

    [Fact]
    public async Task TheBuyerOfAReceiptThatIsNotNamedIsRefused()
    {
        var (message, errors) = await Refused("/api/documents/receipt",
            "{\"type\":0,\"customerId\":7,\"customerNIP\":\"5260250274\"," + Line + "}");

        Assert.Equal("Receipt not created; nothing was saved", message);
        Assert.Equal(new[]
        {
            "customerId: not applied by POST /api/documents/receipt with type Regular; leave it out.",
            "customerNIP: not applied by POST /api/documents/receipt with type Regular; leave it out.",
        }, errors);
    }

    [Theory]
    [InlineData("/api/warehouse-documents/wz", "relatedDocumentNumber")]
    [InlineData("/api/warehouse-documents/pz", "")]
    [InlineData("/api/warehouse-documents/rw", "contractorId,contractorNIP,contractorSymbol,relatedDocumentNumber")]
    [InlineData("/api/warehouse-documents/pw", "contractorId,contractorNIP,contractorSymbol,relatedDocumentNumber")]
    public async Task AWarehouseDocumentNamesEveryFieldItDoesNotWrite(string path, string ownFields)
    {
        // The contractor and the number of their document belong to a PZ; a WZ has no such number, an RW and a PW neither.
        var (message, errors) = await Refused(path,
            "{\"type\":0,\"warehouseSymbol\":\"MG\",\"contractorId\":7,\"contractorNIP\":\"5260250274\",\"contractorSymbol\":\"K-7\"," +
            "\"relatedDocumentNumber\":\"WZ 12\",\"targetWarehouseSymbol\":\"MAG2\",\"operationDate\":\"2026-01-02\"," +
            "\"externalDocumentDate\":\"2026-01-02\",\"items\":[{\"productSymbol\":\"A\",\"quantity\":1,\"batchNumber\":\"P1\"," +
            "\"serialNumber\":\"S1\",\"expirationDate\":\"2027-01-01\",\"productionDate\":\"2025-01-01\",\"sourceLocation\":\"R1\"," +
            "\"targetLocation\":\"R2\"}]}");

        Assert.Equal("Fields this endpoint does not apply - document not created", message);
        Assert.Equal(
            ownFields.Split(',', StringSplitOptions.RemoveEmptyEntries).Concat(new[]
            {
                "targetWarehouseSymbol", "operationDate", "externalDocumentDate", "items[0].batchNumber", "items[0].serialNumber",
                "items[0].expirationDate", "items[0].productionDate", "items[0].sourceLocation", "items[0].targetLocation",
            }),
            errors.Select(error => error[..error.IndexOf(':')]));
    }

    [Fact]
    public async Task AnOfferLineThatCannotBeWrittenAndTheSalesRepAreRefused()
    {
        var (message, errors) = await Refused("/api/offers",
            "{\"customerId\":7,\"salesRepId\":3,\"items\":[{\"productId\":0,\"quantity\":0,\"unitPriceNet\":-1,\"discountPercent\":101}]}");

        Assert.Equal("Offer not created; nothing was saved", message);
        Assert.Equal(new[]
        {
            "salesRepId: not applied by POST /api/offers; leave it out.",
            "items[0].productId: must be greater than 0.",
            "items[0].quantity: must be greater than 0.",
            "items[0]: a price must not be negative.",
            "items[0].discountPercent: must be between 0 and 100.",
        }, errors);
    }

    /// <remarks>The cash operation was saved without its amount and answered with 201.</remarks>
    [Theory]
    [InlineData("/api/payments/cash/kp", 0)]
    [InlineData("/api/payments/cash/kw", 1)]
    public async Task ACashPaymentIsAlwaysRefused(string path, int type)
    {
        const string unsupported =
            "amount: KP and KW are not supported; the bridge cannot write the amount of a cash operation. Enter it in Subiekt.";

        var (message, errors) = await Refused(path, $"{{\"type\":{type},\"amount\":10,\"contractorId\":7,\"cashRegisterSymbol\":\"KG\"}}");
        Assert.Equal("Invalid payment; nothing was created", message);
        Assert.Equal(new[] { unsupported }, errors);

        (_, errors) = await Refused(path, $"{{\"type\":{type},\"amount\":10,\"currency\":\"EUR\"}}");
        Assert.Equal(new[]
        {
            unsupported,
            "currency: EUR is not applied by KP and KW, which issues in PLN only; leave it out or send PLN.",
        }, errors);
    }

    /// <remarks>The order was saved unchanged and the answer was 200.</remarks>
    [Fact]
    public async Task ClosingACustomerOrderIsAlwaysRefused()
    {
        var (message, errors) = await Refused("/api/customer-orders/12/close", "{}");

        Assert.Equal("Customer order 12 was not closed; nothing was changed", message);
        Assert.StartsWith("status: closing a customer order is not supported by the bridge.", Assert.Single(errors));
    }

    /// <summary>Posts <paramref name="json"/>, asserts 400 and returns the message and the errors of the answer.</summary>
    private async Task<(string Message, string[] Errors)> Refused(string path, string json)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        var response = await client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (document.RootElement.GetProperty("message").GetString()!,
            document.RootElement.GetProperty("errors").EnumerateArray().Select(error => error.GetString()!).ToArray());
    }
}
