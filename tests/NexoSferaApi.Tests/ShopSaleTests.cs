using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Models.Requests;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The rules of <c>POST /api/documents/shop-sale</c> that need no SDK: the 400 checks, the decision on an existing key,
/// and the comparisons that turn a document Nexo built differently into a 422.
/// </summary>
public sealed class ShopSaleRulesTests
{
    private static readonly DateTime Today = new(2026, 12, 3);

    internal static ShopSaleRequest ValidInvoice() => new()
    {
        ReferenceKey = "wfshop:1234:1",
        DocumentType = "FS",
        CustomerId = 77,
        WarehouseSymbol = "MG",
        SaleDate = "2026-12-01",
        Items = new List<ShopSaleItemRequest>
        {
            new() { ProductId = 10, Quantity = "2", PriceGross = "12.30", ItemRef = "line-1" },
            new() { ProductId = 11, Quantity = "1", PriceGross = "19.99", ItemRef = "line-2" },
        },
        Payment = new ShopSalePaymentRequest { MethodId = 5, Status = "paid" },
        InvoiceForm = "KSEF",
        ExternalNumber = "ABCDEF",
        Notes = "#1234 ABCDEF",
    };

    private static ShopSale Sale(ShopSaleRequest request)
    {
        var (errors, sale) = ShopSaleRules.Validate(request, Today);
        Assert.Empty(errors);
        return sale!;
    }

    [Fact]
    public void AValidInvoiceBecomesATypedSale()
    {
        var sale = Sale(ValidInvoice());

        Assert.Equal(ShopSaleDocumentType.Invoice, sale.Type);
        Assert.Equal("FS", sale.Symbol);
        Assert.Equal(77, sale.CustomerId);
        Assert.Equal(new DateTime(2026, 12, 1), sale.SaleDate);
        Assert.Equal(new[] { 1, 2 }, sale.Lines.Select(line => line.Lp));
        Assert.Equal(2m, sale.Lines[0].Quantity);
        Assert.Equal(12.30m, sale.Lines[0].PriceGross);
        Assert.Equal(24.60m, sale.Lines[0].ValueGross);
        Assert.Equal(44.59m, sale.TotalGross);
        Assert.Equal(new ShopSalePayment(5, true, null), sale.Payment);
        Assert.Equal("KSEF", sale.InvoiceForm);
    }

    [Fact]
    public void AReceiptHasNoBuyerAndADueSaleHasItsDate()
    {
        var request = ValidInvoice();
        request.DocumentType = "pa";
        request.CustomerId = null;
        request.InvoiceForm = null;
        request.Payment = new ShopSalePaymentRequest { MethodId = 6, Status = "DUE", DueDate = "2026-12-15" };

        var sale = Sale(request);

        Assert.Equal(ShopSaleDocumentType.Receipt, sale.Type);
        Assert.Equal("PA", sale.Symbol);
        Assert.Null(sale.CustomerId);
        Assert.Equal(new ShopSalePayment(6, false, new DateTime(2026, 12, 15)), sale.Payment);
    }

    [Fact]
    public void TodayAndAnExplicitNullIssueDateAreAccepted()
    {
        var request = ValidInvoice();
        request.SaleDate = "2026-12-03";
        request.IssueDate = JsonDocument.Parse("null").RootElement;

        Assert.Equal(Today, Sale(request).SaleDate);
    }

    private static readonly Dictionary<string, Action<ShopSaleRequest>> Mutations = new()
    {
        ["no key"] = r => r.ReferenceKey = null,
        ["empty key"] = r => r.ReferenceKey = "",
        ["key of 51"] = r => r.ReferenceKey = new string('k', 51),
        ["key with a space"] = r => r.ReferenceKey = "wfshop 1",
        ["key with a slash"] = r => r.ReferenceKey = "wfshop/1",
        ["unknown type"] = r => r.DocumentType = "FV",
        ["invoice without buyer"] = r => r.CustomerId = null,
        ["invoice with buyer 0"] = r => r.CustomerId = 0,
        ["receipt with buyer"] = r => { r.DocumentType = "PA"; r.InvoiceForm = null; },
        ["no warehouse"] = r => r.WarehouseSymbol = " ",
        ["no sale date"] = r => r.SaleDate = null,
        ["short sale date"] = r => r.SaleDate = "2026-12-1",
        ["polish sale date"] = r => r.SaleDate = "01.12.2026",
        ["sale date tomorrow"] = r => r.SaleDate = "2026-12-04",
        ["issue date"] = r => r.IssueDate = JsonDocument.Parse("\"2026-12-01\"").RootElement,
        ["no items"] = r => r.Items = new List<ShopSaleItemRequest>(),
        ["too many items"] = r => r.Items = Enumerable.Range(1, 501)
            .Select(i => new ShopSaleItemRequest { ProductId = i, Quantity = "1", PriceGross = "1.00" }).ToList(),
        ["no product"] = r => r.Items![0].ProductId = null,
        ["quantity 0"] = r => r.Items![0].Quantity = "0",
        ["negative quantity"] = r => r.Items![0].Quantity = "-1",
        ["quantity with a comma"] = r => r.Items![0].Quantity = "1,5",
        ["quantity with an exponent"] = r => r.Items![0].Quantity = "1e2",
        ["quantity of 5 places"] = r => r.Items![0].Quantity = "1.23456",
        ["price of 3 places"] = r => r.Items![0].PriceGross = "12.345",
        ["negative price"] = r => r.Items![0].PriceGross = "-1.00",
        ["price with a comma"] = r => r.Items![0].PriceGross = "12,30",
        ["no price"] = r => r.Items![0].PriceGross = null,
        ["bad item reference"] = r => r.Items![0].ItemRef = "line 1",
        ["duplicate item reference"] = r => r.Items![1].ItemRef = "line-1",
        ["no payment"] = r => r.Payment = null,
        ["no payment form"] = r => r.Payment!.MethodId = null,
        ["unknown payment status"] = r => r.Payment!.Status = "pending",
        ["paid with a due date"] = r => r.Payment!.DueDate = "2026-12-15",
        ["due without a date"] = r => r.Payment!.Status = "due",
        ["due before the sale"] = r => { r.Payment!.Status = "due"; r.Payment.DueDate = "2026-11-30"; },
        ["form on a receipt"] = r => { r.DocumentType = "PA"; r.CustomerId = null; },
        ["unknown form"] = r => r.InvoiceForm = "KSEFOffline",
        ["long external number"] = r => r.ExternalNumber = new string('x', 65),
        ["long notes"] = r => r.Notes = new string('x', 4001),
    };

    public static TheoryData<string, string> Refusals => new()
    {
        { "no key", "referenceKey:" },
        { "empty key", "referenceKey:" },
        { "key of 51", "referenceKey:" },
        { "key with a space", "referenceKey:" },
        { "key with a slash", "referenceKey:" },
        { "unknown type", "documentType:" },
        { "invoice without buyer", "customerId: required for FS" },
        { "invoice with buyer 0", "customerId: required for FS" },
        { "receipt with buyer", "customerId: not allowed for PA" },
        { "no warehouse", "warehouseSymbol:" },
        { "no sale date", "saleDate:" },
        { "short sale date", "saleDate:" },
        { "polish sale date", "saleDate:" },
        { "sale date tomorrow", "saleDate: 2026-12-04 is after today" },
        { "issue date", "issueDate:" },
        { "no items", "items:" },
        { "too many items", "items: at most 500" },
        { "no product", "items[0].productId:" },
        { "quantity 0", "items[0].quantity:" },
        { "negative quantity", "items[0].quantity:" },
        { "quantity with a comma", "items[0].quantity:" },
        { "quantity with an exponent", "items[0].quantity:" },
        { "quantity of 5 places", "items[0].quantity:" },
        { "price of 3 places", "items[0].priceGross:" },
        { "negative price", "items[0].priceGross:" },
        { "price with a comma", "items[0].priceGross:" },
        { "no price", "items[0].priceGross:" },
        { "bad item reference", "items[0].itemRef:" },
        { "duplicate item reference", "items[1].itemRef: line-1 is already on another item" },
        { "no payment", "payment:" },
        { "no payment form", "payment.methodId:" },
        { "unknown payment status", "payment.status:" },
        { "paid with a due date", "payment.dueDate: not allowed for a paid sale" },
        { "due without a date", "payment.dueDate: required for a due sale" },
        { "due before the sale", "payment.dueDate: 2026-11-30 is before the sale date" },
        { "form on a receipt", "invoiceForm: not allowed for PA" },
        { "unknown form", "invoiceForm: \"KSEFOffline\" is not a form this bridge applies" },
        { "long external number", "externalNumber:" },
        { "long notes", "notes:" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void AMalformedRequestIsRefusedNamingTheField(string mutation, string expected)
    {
        var request = ValidInvoice();
        Mutations[mutation](request);

        var (errors, sale) = ShopSaleRules.Validate(request, Today);

        Assert.Null(sale);
        Assert.Contains(errors, error => error.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void EveryProblemIsReportedAtOnce()
    {
        var request = ValidInvoice();
        request.ReferenceKey = null;
        request.Items![0].Quantity = "0";
        request.Items[1].PriceGross = "1.001";

        var (errors, _) = ShopSaleRules.Validate(request, Today);

        Assert.Equal(3, errors.Count);
        Assert.Equal(new[] { "body: the request is required." }, ShopSaleRules.Validate(null, Today).Errors);
    }

    private static ShopSaleExistingDocumentDto Existing(string type, int? customerId, bool canceled = false, string key = "wfshop:1234:1") =>
        new() { Id = 501, FullNumber = $"{type} 2026/12/1", Symbol = type, ReferenceKey = key, CustomerId = customerId, IsCanceled = canceled };

    [Fact]
    public void AKeyNobodyHoldsIsCreated()
    {
        Assert.Equal(ShopSaleDecision.Create, ShopSaleRules.Decide(Array.Empty<ShopSaleExistingDocumentDto>(), Sale(ValidInvoice())));
    }

    [Fact]
    public void TheSameTypeAndBuyerIsAReplayEvenWhenCancelled()
    {
        var sale = Sale(ValidInvoice());

        Assert.Equal(ShopSaleDecision.Replay, ShopSaleRules.Decide(new[] { Existing("FS", 77) }, sale));
        Assert.Equal(ShopSaleDecision.Replay, ShopSaleRules.Decide(new[] { Existing("FS", 77, canceled: true) }, sale));
    }

    [Fact]
    public void AnotherTypeBuyerOrSeveralHoldersIsAConflict()
    {
        var sale = Sale(ValidInvoice());

        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("FS", 78) }, sale));
        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("FS", null) }, sale));
        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("PA", 77) }, sale));
        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("ZK", 77) }, sale));
        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("FS", 77), Existing("FS", 77) }, sale));
    }

    [Fact]
    public void AKeyStoredInAnotherCaseIsAConflict()
    {
        // The database compares NumerReferencyjny without case, so the search finds it; it is still another key.
        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("FS", 77, key: "WFSHOP:1234:1") }, Sale(ValidInvoice())));
    }

    [Fact]
    public void AReceiptIsReplayedOnlyWithoutABuyer()
    {
        var request = ValidInvoice();
        request.DocumentType = "PA";
        request.CustomerId = null;
        request.InvoiceForm = null;
        var sale = Sale(request);

        Assert.Equal(ShopSaleDecision.Replay, ShopSaleRules.Decide(new[] { Existing("PA", null) }, sale));
        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("PA", 12) }, sale));
        Assert.Equal(ShopSaleDecision.Conflict, ShopSaleRules.Decide(new[] { Existing("FS", null) }, sale));
    }

    [Fact]
    public void APriceNexoKeptAsRequestedPasses()
    {
        var sale = Sale(ValidInvoice());

        // 12.304 and 24.604 round to the requested 12.30 and 24.60.
        Assert.Empty(ShopSaleRules.PriceMismatches(new[]
        {
            (sale.Lines[0], 12.304m, 24.604m),
            (sale.Lines[1], 19.99m, 19.99m),
        }));
    }

    [Fact]
    public void ADiscountOnTheUnitPriceIsRefused()
    {
        var sale = Sale(ValidInvoice());

        var reasons = ShopSaleRules.PriceMismatches(new[] { (sale.Lines[0], 11.07m, 22.14m) });

        Assert.Equal("items[0]: Nexo priced the line at 11.07 gross (22.14 for the line), the request at 12.30 (24.60); " +
                     "a discount, a promotion or a fixed price list price changes it.", Assert.Single(reasons));
    }

    [Fact]
    public void ADifferenceOnlyInTheLineValueIsRefused()
    {
        var sale = Sale(ValidInvoice());

        Assert.Single(ShopSaleRules.PriceMismatches(new[] { (sale.Lines[0], 12.30m, 24.59m) }));
    }

    [Fact]
    public void TheDocumentMustTotalWhatTheShopCharged()
    {
        Assert.Empty(ShopSaleRules.TotalMismatches(44.59m, 44.59m, 44.594m));
        Assert.Single(ShopSaleRules.TotalMismatches(44.59m, 44.58m, 44.59m));
        Assert.Single(ShopSaleRules.TotalMismatches(44.59m, 44.59m, 40.00m));
    }

    [Fact]
    public void StockIsCheckedPerProductOverAllItsLinesAndNotForServices()
    {
        var request = ValidInvoice();
        request.Items!.Add(new ShopSaleItemRequest { ProductId = 10, Quantity = "1.5", PriceGross = "12.30" });
        request.Items.Add(new ShopSaleItemRequest { ProductId = 90, Quantity = "1", PriceGross = "15.00" });
        var sale = Sale(request);

        var demand = ShopSaleRules.GoodsDemand(sale.Lines, new HashSet<int> { 90 });

        Assert.Equal(new Dictionary<int, decimal> { [10] = 3.5m, [11] = 1m }, demand);
        var symbols = new Dictionary<int, string> { [10] = "GAS-6", [11] = "HYD-1" };
        Assert.Empty(ShopSaleRules.StockShortages(demand, new Dictionary<int, decimal> { [10] = 3.5m, [11] = 4m }, symbols));
        Assert.Equal(new[]
            {
                "Insufficient stock for 'GAS-6': requested 3.50, available 3.00.",
                "Insufficient stock for 'HYD-1': requested 1.00, available 0.00.",
            },
            ShopSaleRules.StockShortages(demand, new Dictionary<int, decimal> { [10] = 3m }, symbols));
    }

    [Theory]
    [InlineData(7, null)]
    [InlineData(7.0001, "Insufficient stock for 'GAS-6': requested 7.0001, available 7.00.")]
    public void TheLastPieceCanBeSoldAndNotOneStepMore(decimal requested, string? refusal) =>
        Assert.Equal(refusal, ShopSaleRules.StockShortages(
            new Dictionary<int, decimal> { [10] = requested }, new Dictionary<int, decimal> { [10] = 7m },
            new Dictionary<int, string> { [10] = "GAS-6" }).SingleOrDefault());

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public void APaymentFormMustFitTheStatus(bool paid, bool deferredForm, bool refused)
    {
        var payment = new ShopSalePayment(5, paid, paid ? null : new DateTime(2026, 12, 15));

        Assert.Equal(refused, ShopSaleRules.PaymentKindMismatch(payment, deferredForm) != null);
    }

    [Fact]
    public void TheDocumentCarriesExactlyTheRequestedPayment()
    {
        var paid = new ShopSalePayment(5, true, null);
        var due = new ShopSalePayment(6, false, new DateTime(2026, 12, 15));

        Assert.Empty(ShopSaleRules.PaymentMismatches(new[] { ((int?)5, 44.59m, (DateTime?)null) }, paid, 44.59m));
        Assert.Empty(ShopSaleRules.PaymentMismatches(new[] { ((int?)6, 44.59m, (DateTime?)new DateTime(2026, 12, 15)) }, due, 44.59m));

        Assert.Equal("payment: the document has 0 payments, expected exactly one of form 5.",
            Assert.Single(ShopSaleRules.PaymentMismatches(Array.Empty<(int?, decimal, DateTime?)>(), paid, 44.59m)));
        // A default payment from the buyer's card next to the requested one, even when the sum is right.
        Assert.Single(ShopSaleRules.PaymentMismatches(new[] { ((int?)3, 0m, (DateTime?)null), ((int?)5, 44.59m, (DateTime?)null) }, paid, 44.59m));
        Assert.Single(ShopSaleRules.PaymentMismatches(new[] { ((int?)3, 44.59m, (DateTime?)null) }, paid, 44.59m));
        Assert.Single(ShopSaleRules.PaymentMismatches(new[] { ((int?)5, 40.00m, (DateTime?)null) }, paid, 44.59m));
        Assert.Single(ShopSaleRules.PaymentMismatches(new[] { ((int?)6, 44.59m, (DateTime?)new DateTime(2026, 12, 31)) }, due, 44.59m));
        Assert.Single(ShopSaleRules.PaymentMismatches(new[] { ((int?)6, 44.59m, (DateTime?)null) }, due, 44.59m));
    }

    [Theory]
    [InlineData("0.125", "0.13")]
    [InlineData("0.135", "0.14")]
    [InlineData("12.304", "12.30")]
    public void MoneyIsRoundedHalfAwayFromZero(string value, string rounded)
    {
        Assert.Equal(decimal.Parse(rounded, System.Globalization.CultureInfo.InvariantCulture),
            ShopSaleRules.Money(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
    }
}

/// <summary>
/// HTTP contract of <c>POST /api/documents/shop-sale</c> and <c>GET /api/documents/by-reference/{key}</c>. The Sfera
/// service is a scripted fake: it returns what a test sets and counts the calls, so a 400 provably never reaches Nexo.
/// </summary>
public sealed class ShopSaleContractTests : IClassFixture<NexoApiFactory>, IDisposable
{
    private const string Secret = "SECRET-SQL select * from ModelDanychContainer.Dokumenty";

    private readonly WebApplicationFactory<Program> _app;
    private readonly ScriptedSferaProxy _sfera;
    private readonly HttpClient _client;
    private readonly HttpClient _anonymous;

    public ShopSaleContractTests(NexoApiFactory factory)
    {
        var proxy = DispatchProxy.Create<ISferaService, ScriptedSferaProxy>();
        _sfera = (ScriptedSferaProxy)(object)proxy;
        _app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(proxy);
        }));
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        _anonymous = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public void Dispose()
    {
        _client.Dispose();
        _anonymous.Dispose();
        _app.Dispose();
    }

    private static string Body(Action<ShopSaleRequest>? change = null)
    {
        var request = ShopSaleRulesTests.ValidInvoice();
        request.SaleDate = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        change?.Invoke(request);
        return JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });
    }

    private Task<HttpResponseMessage> Post(string json, HttpClient? client = null) =>
        (client ?? _client).PostAsync("/api/documents/shop-sale", new StringContent(json, Encoding.UTF8, "application/json"));

    private static ShopSaleDocumentDto Document(bool? replayed) => new()
    {
        Id = 9001,
        FullNumber = "FS 2026/12/24",
        Symbol = "FS",
        ReferenceKey = "wfshop:1234:1",
        CustomerId = 77,
        IssueDate = "2026-12-03",
        SaleDate = "2026-12-01",
        TotalNet = 36.25m,
        TotalGross = 44.59m,
        AmountToPay = 44.59m,
        InvoiceForm = "KSEF",
        IsCanceled = false,
        Replayed = replayed,
        Items = new List<ShopSaleDocumentItemDto>
        {
            new() { Id = 1, Lp = 1, ItemRef = "line-1", ProductId = 10, Quantity = 2m, PriceGross = 12.30m, ValueGross = 24.60m },
            new() { Id = 2, Lp = 2, ItemRef = "line-2", ProductId = 11, Quantity = 1m, PriceGross = 19.99m, ValueGross = 19.99m },
        },
    };

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task BothRoutesNeedAnApiKey()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Body(), _anonymous)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.GetAsync("/api/documents/by-reference/wfshop:1:1")).StatusCode);
        Assert.Equal(0, _sfera.LockCalls);
    }

    [Fact]
    public async Task AMalformedRequestIs400AndNeverReachesNexo()
    {
        var response = await Post(Body(r => { r.ReferenceKey = "bad key"; r.Items![0].PriceGross = "12.345"; }));
        var json = await Json(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.Equal(2, json.GetProperty("errors").GetArrayLength());
        Assert.Equal(0, _sfera.LockCalls);
    }

    [Fact]
    public async Task ADocumentNumberIsRefusedBeforeTheController()
    {
        var response = await Post(Body().TrimEnd('}') + ",\"documentNumber\":24}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("documentNumber is supported only by", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, _sfera.LockCalls);
    }

    [Fact]
    public async Task AnInvoiceFormPassesTheFormFilterOnThisRoute()
    {
        _sfera.Respond = () => ShopSaleOutcome.Saved(Document(false));

        var response = await Post(Body(r => r.InvoiceForm = "KSEF"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, _sfera.LockCalls);
    }

    [Fact]
    public async Task AReceiptWithAFormIsRefusedByTheController()
    {
        var response = await Post(Body(r => { r.DocumentType = "PA"; r.CustomerId = null; r.InvoiceForm = "Papierowa"; }));
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invoiceForm: not allowed for PA", text);
        Assert.DoesNotContain("is supported only by", text);
        Assert.Equal(0, _sfera.LockCalls);
    }

    [Fact]
    public async Task ANewDocumentIs201WithItsLinesAndWhereToReadIt()
    {
        _sfera.Respond = () => ShopSaleOutcome.Saved(Document(false));

        var response = await Post(Body());
        var data = (await Json(response)).GetProperty("data");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/documents/by-reference/wfshop%3A1234%3A1", response.Headers.Location?.OriginalString);
        Assert.Equal(9001, data.GetProperty("id").GetInt32());
        Assert.Equal("FS 2026/12/24", data.GetProperty("fullNumber").GetString());
        Assert.False(data.GetProperty("replayed").GetBoolean());
        Assert.False(data.GetProperty("isCanceled").GetBoolean());
        var items = data.GetProperty("items");
        Assert.Equal(new[] { "line-1", "line-2" }, items.EnumerateArray().Select(i => i.GetProperty("itemRef").GetString()));
        Assert.Equal(new[] { 1, 2 }, items.EnumerateArray().Select(i => i.GetProperty("lp").GetInt32()));
    }

    [Fact]
    public async Task TheSameKeyAgainIs200WithReplayedAndTheSameDocument()
    {
        _sfera.Respond = () => ShopSaleOutcome.Replay(Document(true));

        var response = await Post(Body());
        var data = (await Json(response)).GetProperty("data");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(data.GetProperty("replayed").GetBoolean());
        Assert.Equal(9001, data.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task AKeyOnAnotherTypeIs409WithTheDocumentThatHoldsIt()
    {
        _sfera.Respond = () => ShopSaleOutcome.Conflicting(new List<ShopSaleExistingDocumentDto>
        {
            new() { Id = 501, FullNumber = "PA 2026/12/7", Symbol = "PA", ReferenceKey = "wfshop:1234:1", CustomerId = null, IsCanceled = false },
        });

        var response = await Post(Body());
        var json = await Json(response);
        var holder = Assert.Single(json.GetProperty("data").EnumerateArray());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.Equal(501, holder.GetProperty("id").GetInt32());
        Assert.Equal("PA 2026/12/7", holder.GetProperty("fullNumber").GetString());
        Assert.Equal("PA", holder.GetProperty("symbol").GetString());
    }

    [Fact]
    public async Task ARefusalIs422WithEveryReason()
    {
        _sfera.Respond = () => ShopSaleOutcome.Refusal(new List<string>
        {
            "items[0].productId: product 10 not found.",
            "Insufficient stock for 'HYD-1': requested 1.00, available 0.00.",
        });

        var response = await Post(Body());
        var json = await Json(response);

        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Contains("no number was used", json.GetProperty("message").GetString());
        Assert.Equal(2, json.GetProperty("errors").GetArrayLength());
    }

    [Fact]
    public async Task AFailedKeySearchIs503()
    {
        _sfera.Respond = () => ShopSaleOutcome.SearchFailure();

        var response = await Post(Body());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("nothing was created", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ASaveThatThrewIs500AndPointsToTheKeyRead()
    {
        _sfera.Respond = () => ShopSaleOutcome.SaveFailure();

        var response = await Post(Body());

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("by-reference", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AnExceptionNeverReachesTheResponse()
    {
        _sfera.Throw = new InvalidOperationException(Secret);

        var post = await Post(Body());
        var get = await _client.GetAsync("/api/documents/by-reference/wfshop:1234:1");

        Assert.Equal(HttpStatusCode.InternalServerError, post.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, get.StatusCode);
        Assert.DoesNotContain("SECRET", await post.Content.ReadAsStringAsync());
        Assert.DoesNotContain("SECRET", await get.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ADocumentFoundByItsKeyIs200()
    {
        _sfera.Respond = () => new DocumentByReference.ReferenceLookup
        {
            Matches = new List<ShopSaleExistingDocumentDto> { new() { Id = 9001, Symbol = "FS", ReferenceKey = "wfshop:1234:1", CustomerId = 77 } },
            Document = Document(null),
        };

        var response = await _client.GetAsync("/api/documents/by-reference/wfshop:1234:1");
        var data = (await Json(response)).GetProperty("data");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("FS", data.GetProperty("symbol").GetString());
        Assert.Equal(77, data.GetProperty("customerId").GetInt32());
        Assert.False(data.GetProperty("isCanceled").GetBoolean());
        Assert.False(data.TryGetProperty("replayed", out _));
    }

    [Fact]
    public async Task NoDocumentIs404OnlyAfterASearchThatWorked()
    {
        _sfera.Respond = () => new DocumentByReference.ReferenceLookup();
        var notFound = await _client.GetAsync("/api/documents/by-reference/wfshop:1234:1");

        _sfera.Respond = () => new DocumentByReference.ReferenceLookup { SearchFailed = true };
        var failed = await _client.GetAsync("/api/documents/by-reference/wfshop:1234:1");

        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
    }

    [Fact]
    public async Task SeveralDocumentsWithTheKeyAre409()
    {
        _sfera.Respond = () => new DocumentByReference.ReferenceLookup
        {
            Matches = new List<ShopSaleExistingDocumentDto> { new() { Id = 1 }, new() { Id = 2 } },
        };

        var response = await _client.GetAsync("/api/documents/by-reference/wfshop:1234:1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(2, (await Json(response)).GetProperty("data").GetArrayLength());
    }

    [Fact]
    public async Task OneDocumentWithTheKeyInAnotherCaseIs409()
    {
        _sfera.Respond = () => new DocumentByReference.ReferenceLookup
        {
            Matches = new List<ShopSaleExistingDocumentDto> { new() { Id = 1, Symbol = "FS", ReferenceKey = "WFSHOP:1234:1" } },
        };

        var response = await _client.GetAsync("/api/documents/by-reference/wfshop:1234:1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("WFSHOP:1234:1", Assert.Single((await Json(response)).GetProperty("data").EnumerateArray()).GetProperty("referenceKey").GetString());
    }

    [Fact]
    public async Task AKeyThisBridgeCannotStoreIs400WithoutASearch()
    {
        var response = await _client.GetAsync("/api/documents/by-reference/" + new string('k', 51));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _sfera.LockCalls);
    }
}

/// <summary>
/// An <see cref="ISferaService"/> whose <c>ExecuteWithLockAsync</c> returns what the test set (<see cref="Respond"/>) or
/// fails with <see cref="Throw"/>, without running the operation. Every other member returns its default.
/// </summary>
public class ScriptedSferaProxy : DispatchProxy
{
    private static readonly MethodInfo FromResult = typeof(Task).GetMethods()
        .Single(m => m.Name == nameof(Task.FromResult) && m.IsGenericMethodDefinition);

    private static readonly MethodInfo FromException = typeof(Task).GetMethods()
        .Single(m => m.Name == nameof(Task.FromException) && m.IsGenericMethodDefinition);

    private int _lockCalls;

    public Func<object?>? Respond { get; set; }

    public Exception? Throw { get; set; }

    public int LockCalls => Volatile.Read(ref _lockCalls);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var returnType = targetMethod?.ReturnType ?? typeof(void);
        if (targetMethod?.Name == nameof(ISferaService.ExecuteWithLockAsync))
        {
            Interlocked.Increment(ref _lockCalls);
            var resultType = returnType.GenericTypeArguments[0];
            return Throw != null
                ? FromException.MakeGenericMethod(resultType).Invoke(null, new object?[] { Throw })
                : FromResult.MakeGenericMethod(resultType).Invoke(null, new[] { Respond?.Invoke() });
        }

        if (returnType == typeof(Task))
        {
            return Task.CompletedTask;
        }

        return returnType.IsValueType && returnType != typeof(void) ? Activator.CreateInstance(returnType) : null;
    }
}
