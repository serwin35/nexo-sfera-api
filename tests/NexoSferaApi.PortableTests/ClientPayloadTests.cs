using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.PortableTests;

/// <summary>
/// The requests of the two clients (<see cref="ClientPayloads"/>) against the request models and the field checks of the
/// endpoints, without Nexo: every field sent is known to the model, and what the bridge refuses is only what the migration
/// client has to change before this bridge is deployed (README, „Odmowa zamiast cichej zmiany”). The same requests go
/// through the controllers in <c>NexoSferaApi.Tests/ClientPayloadContractTests</c>.
/// </summary>
public sealed class ClientPayloadTests
{
    private const string InvoiceEndpoint = "POST /api/documents/sales-invoice";
    private const string ReceiptEndpoint = "POST /api/documents/receipt";

    /// <summary>As the controllers read a body, except that a field the model does not know fails instead of being dropped.</summary>
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    [Theory]
    [InlineData(true, ClientPayloads.GrossPrice)]
    [InlineData(false, ClientPayloads.NetPrice)]
    [InlineData(true, ClientPayloads.BothPrices)]
    public void ASalesInvoiceOfTheMigrationClientIsAccepted(bool fromGross, string prices)
    {
        var request = Bind<CreateDocumentRequest>(ClientPayloads.SalesInvoice(fromGross, prices), r => r.Items);

        Assert.Empty(Refusals(request));
        Assert.Equal(fromGross, request.CalculatePricesFromGross);
        Assert.Equal(prices == ClientPayloads.GrossPrice ? (decimal?)null : 100m, request.Items[0].PriceNet);
        Assert.Equal(prices == ClientPayloads.NetPrice ? (decimal?)null : 123m, request.Items[0].PriceGross);
    }

    [Theory]
    [InlineData(true, ClientPayloads.GrossPrice)]
    [InlineData(false, ClientPayloads.NetPrice)]
    [InlineData(true, ClientPayloads.BothPrices)]
    public void AReceiptOfTheMigrationClientIsAcceptedWithoutANip(bool fromGross, string prices)
    {
        var request = Bind<CreateReceiptRequest>(ClientPayloads.Receipt(fromGross, prices), r => r.Items);

        Assert.Empty(Refusals(request));
        Assert.Equal(fromGross, request.CalculatePricesFromGross);
    }

    /// <summary>Change 1 of the migration client: one price per line of a document calculated from net.</summary>
    [Fact]
    public void BothPricesOnADocumentCalculatedFromNetAreRefused()
    {
        var expected = new[] { "items[0]: send priceNet or priceGross, not both." };

        Assert.Equal(expected, Refusals(Bind<CreateDocumentRequest>(
            ClientPayloads.SalesInvoice(fromGross: false, ClientPayloads.BothPrices), r => r.Items)));
        Assert.Equal(expected, Refusals(Bind<CreateReceiptRequest>(
            ClientPayloads.Receipt(fromGross: false, ClientPayloads.BothPrices), r => r.Items)));
    }

    /// <summary>Change 2 of the migration client: no NIP on a receipt of <c>type</c> 0. A named receipt takes it.</summary>
    [Fact]
    public void ANipOnAReceiptThatIsNotNamedIsRefused()
    {
        var request = Bind<CreateReceiptRequest>(
            ClientPayloads.Receipt(fromGross: true, ClientPayloads.GrossPrice, nip: "5260250274"), r => r.Items);

        Assert.Equal(new[] { "customerNIP: not applied by POST /api/documents/receipt with type Regular; leave it out." }, Refusals(request));

        request.Type = ReceiptType.Named;
        Assert.Empty(Refusals(request));
    }

    /// <summary>What the two endpoints refuse is in their controller; <c>ClientPayloadContractTests</c> posts these requests.</summary>
    [Theory]
    [InlineData(2, WarehouseDocumentType.RW)]
    [InlineData(3, WarehouseDocumentType.PW)]
    public void AnInternalDocumentOfTheMigrationClientIsRead(int type, WarehouseDocumentType expected)
    {
        var request = Bind<CreateWarehouseDocumentRequest>(ClientPayloads.WarehouseDocument(type), r => r.Items);

        Assert.Equal(expected, request.Type);
        Assert.Equal("MG", request.WarehouseSymbol);
        Assert.Equal(new DateTime(2025, 3, 7), request.IssueDate);
        Assert.Equal("Zamówienie 1234", request.Notes);
        Assert.Equal(new[] { "KURTKA-01", "NICI-01" }, request.Items.Select(item => item.ProductSymbol));
        Assert.Equal(new[] { "5901234123457", null }, request.Items.Select(item => item.ProductEan));
        Assert.Equal(new[] { 2m, 0.5m }, request.Items.Select(item => item.Quantity));
        Assert.Equal(new decimal?[] { 100m, null }, request.Items.Select(item => item.PriceNet));
    }

    [Fact]
    public void ACustomerOrderOfWolfFireIsRead()
    {
        var request = Bind<CreateCustomerOrderRequest>(ClientPayloads.CustomerOrder, r => r.Items);

        Assert.Equal(77, request.CustomerId);
        Assert.Equal("PLN", request.Currency);
        Assert.Equal(new DateTime(2026, 12, 1), request.IssueDate);
        Assert.Equal(new DateTime(2026, 12, 8), request.DeadlineDate);
        Assert.Equal("ABCDEF", request.ReferenceNumber);
        Assert.Equal("Zamówienie #1234", request.Title);
        Assert.Equal(4, request.DeliveryMethodId);
        Assert.True(request.ReserveNumber);
        Assert.Null(request.WarehouseSymbol);
        Assert.Equal(new decimal?[] { 10.00m, 12.20m }, request.Items.Select(item => item.PriceNet));
        Assert.Equal(10, request.Items[0].ProductId);
        Assert.Equal("Personalizacja", request.Items[1].Name);
    }

    [Fact]
    public void AShopSaleOfWolfFireIsRead()
    {
        var request = Bind<ShopSaleRequest>(ClientPayloads.ShopSale, r => r.Items!);

        Assert.Equal("wfshop:1234:1", request.ReferenceKey);
        Assert.True(DocumentKey.IsValid(request.ReferenceKey));
        Assert.Equal("FS", request.DocumentType);
        Assert.Equal(77, request.CustomerId);
        Assert.Equal("MG", request.WarehouseSymbol);
        Assert.Equal("2026-12-01", request.SaleDate);
        var item = Assert.Single(request.Items!);
        Assert.Equal(10, item.ProductId);
        Assert.Equal("2", item.Quantity);
        Assert.Equal("12.30", item.PriceGross);
        Assert.Equal("line-1", item.ItemRef);
        Assert.Equal(5, request.Payment!.MethodId);
        Assert.Equal("paid", request.Payment.Status);
    }

    [Fact]
    public void ARealizationOfWolfFireReservesItsNumberAndNamesNoWarehouse()
    {
        var request = Bind<RealizeOrderRequest>(ClientPayloads.RealizeOrders, _ => Array.Empty<object>());

        Assert.Equal(RealizeTargetDocumentType.FS, request.TargetDocumentType);
        Assert.Equal(new[] { 4567 }, request.OrderIds);
        Assert.Equal(new[] { 9001, 9002 }, request.PositionIds);
        Assert.Equal("#1234 ABCDEF", request.Notes);
        Assert.True(request.ReserveNumber);
        Assert.Null(request.WarehouseSymbol);
    }

    /// <summary>The checks below are the controllers' own: same fields, same options.</summary>
    [Theory]
    [InlineData("CreateSalesInvoice",
        @"UnappliedFields\.Check\(endpoint, request\.Currency\);\s*refusedFields\.AddRange\(DocumentLineProducts\.CheckRequest\(request\.Items, endpoint,\s*"
        + @"new DocumentLineProducts\.Applied\(VatRate: true, Warehouse: true, GrossOfBothPrices: request\.CalculatePricesFromGross\)\)\);")]
    [InlineData("CreateReceipt",
        @"UnappliedFields\.Check\(endpoint, request\.Currency\);\s*if \(request\.Type != ReceiptType\.Named\)\s*\{\s*"
        + @"refused\.AddRange\(UnappliedFields\.Check\([^;]*request\.CustomerId\),\s*\([^;]*request\.CustomerNIP\)\)\);\s*\}\s*"
        + @"refused\.AddRange\(DocumentLineProducts\.CheckRequest\(request\.Items, endpoint,\s*"
        + @"new DocumentLineProducts\.Applied\(VatRate: true, GrossOfBothPrices: request\.CalculatePricesFromGross\)\)\);")]
    public void TheControllerChecksTheSameFields(string method, string checks)
    {
        const string file = "Controllers/DocumentsController.cs";
        var source = new SourceCode(file, File.ReadAllText(Path.Combine(ExceptionLeakGuardTests.SourceRoot(), file)));

        Assert.Equal(method, source.MethodAt(Assert.Single(Regex.Matches(source.Code, checks).ToArray()).Index));
    }

    private static List<string> Refusals(CreateDocumentRequest request)
    {
        var refused = UnappliedFields.Check(InvoiceEndpoint, request.Currency);
        refused.AddRange(DocumentLineProducts.CheckRequest(request.Items, InvoiceEndpoint,
            new DocumentLineProducts.Applied(VatRate: true, Warehouse: true, GrossOfBothPrices: request.CalculatePricesFromGross)));
        refused.AddRange(RequestedPaymentRules.CheckRequest(new RequestedPaymentRules.Request(
            request.PaymentMethodId, request.PaymentMethod, request.IsDeferredPayment, request.DueDate, request.DueDays)));
        return refused;
    }

    private static List<string> Refusals(CreateReceiptRequest request)
    {
        var refused = UnappliedFields.Check(ReceiptEndpoint, request.Currency);
        if (request.Type != ReceiptType.Named)
        {
            refused.AddRange(UnappliedFields.Check($"{ReceiptEndpoint} with type {request.Type}", null,
                ("customerId", request.CustomerId),
                ("customerNIP", request.CustomerNIP)));
        }

        refused.AddRange(DocumentLineProducts.CheckRequest(request.Items, ReceiptEndpoint,
            new DocumentLineProducts.Applied(VatRate: true, GrossOfBothPrices: request.CalculatePricesFromGross)));
        refused.AddRange(RequestedPaymentRules.CheckRequest(new RequestedPaymentRules.Request(
            request.PaymentMethodId, request.PaymentMethod, request.IsDeferredPayment, request.DueDate, request.DueDays)));
        return refused;
    }

    /// <summary>The body as the model binder reads it, with the attributes of the model and of its lines checked.</summary>
    private static T Bind<T>(string json, Func<T, IEnumerable<object>> items)
        where T : class
    {
        var request = JsonSerializer.Deserialize<T>(json, Web)!;
        foreach (var model in items(request).Prepend(request))
        {
            var problems = new List<ValidationResult>();
            Assert.True(Validator.TryValidateObject(model, new ValidationContext(model), problems, validateAllProperties: true),
                string.Join("; ", problems.Select(problem => problem.ErrorMessage)));
        }

        return request;
    }
}
