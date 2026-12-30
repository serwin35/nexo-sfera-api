using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexoSferaApi.PortableTests;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The requests of the two clients (<see cref="ClientPayloads"/>) through the whole HTTP pipeline: filters, model binding
/// and the checks of each controller. The Sfera service is a scripted fake that returns nothing, so what the answer says
/// about the document means nothing here; an accepted request is one that reached the SDK thread, a refused one did not.
/// </summary>
public sealed class ClientPayloadContractTests : IClassFixture<NexoApiFactory>, IDisposable
{
    private const string SalesInvoice = "/api/documents/sales-invoice";
    private const string Receipt = "/api/documents/receipt";

    private readonly WebApplicationFactory<Program> _app;
    private readonly ScriptedSferaProxy _sfera;
    private readonly HttpClient _client;

    public ClientPayloadContractTests(NexoApiFactory factory)
    {
        var proxy = DispatchProxy.Create<ISferaService, ScriptedSferaProxy>();
        _sfera = (ScriptedSferaProxy)(object)proxy;
        _app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(proxy);
        }));
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.BranchesApiKey);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    [Theory]
    [InlineData(true, ClientPayloads.GrossPrice)]
    [InlineData(false, ClientPayloads.NetPrice)]
    [InlineData(true, ClientPayloads.BothPrices)]
    public async Task TheSalesInvoiceAndTheReceiptOfTheMigrationClientReachNexo(bool fromGross, string prices)
    {
        await AssertReachesNexo(SalesInvoice, ClientPayloads.SalesInvoice(fromGross, prices), calls: 1);
        await AssertReachesNexo(Receipt, ClientPayloads.Receipt(fromGross, prices), calls: 2);
    }

    [Theory]
    [InlineData("/api/warehouse-documents/rw", 2)]
    [InlineData("/api/warehouse-documents/pw", 3)]
    public Task TheRwAndThePwOfTheMigrationClientReachNexo(string path, int type) =>
        AssertReachesNexo(path, ClientPayloads.WarehouseDocument(type), calls: 1);

    /// <summary>What the migration client has to change before this bridge is deployed (README).</summary>
    [Fact]
    public async Task BothPricesFromNetAndANipOnAPlainReceiptAreRefusedBeforeNexo()
    {
        const string bothPrices = "items[0]: send priceNet or priceGross, not both.";

        await AssertRefused(SalesInvoice, ClientPayloads.SalesInvoice(fromGross: false, ClientPayloads.BothPrices), bothPrices);
        await AssertRefused(Receipt, ClientPayloads.Receipt(fromGross: false, ClientPayloads.BothPrices), bothPrices);
        await AssertRefused(Receipt, ClientPayloads.Receipt(fromGross: true, ClientPayloads.GrossPrice, nip: "5260250274"),
            "customerNIP: not applied by POST /api/documents/receipt with type Regular; leave it out.");
    }

    [Theory]
    [InlineData("/api/customer-orders", ClientPayloads.CustomerOrder)]
    [InlineData("/api/documents/shop-sale", ClientPayloads.ShopSale)]
    [InlineData("/api/documents/realize-orders", ClientPayloads.RealizeOrders)]
    public Task TheDocumentsOfWolfFireReachNexo(string path, string json) => AssertReachesNexo(path, json, calls: 1);

    private async Task AssertReachesNexo(string path, string json, int calls)
    {
        using var response = await Post(path, json);

        Assert.True(_sfera.LockCalls == calls, $"{path} stopped before Nexo: {await response.Content.ReadAsStringAsync()}");
    }

    private async Task AssertRefused(string path, string json, string error)
    {
        using var response = await Post(path, json);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(new[] { error }, body.RootElement.GetProperty("errors").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(0, _sfera.LockCalls);
    }

    private Task<HttpResponseMessage> Post(string path, string json) =>
        _client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
}
