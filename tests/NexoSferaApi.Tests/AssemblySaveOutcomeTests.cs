using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using InsERT.Mox.ObiektyBiznesowe;
using InsERT.Mox.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using NexoSferaApi.Controllers;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// An assembly or disassembly order whose <c>Zapisz()</c> threw may be saved. It is a refusal (400) only with validation
/// messages from Nexo, as on an RW; without them it is a 500 with an unknown outcome, so the client looks for the order
/// before it retries. The reserved number is kept either way.
/// </summary>
public sealed class AssemblySaveOutcomeTests : IClassFixture<NexoApiFactory>, IDisposable
{
    private const string ErrorId = "Internal bridge error; see the bridge log, traceId: ";

    private readonly WebApplicationFactory<Program> _app;
    private readonly ScriptedSferaProxy _sfera;
    private readonly HttpClient _client;

    public AssemblySaveOutcomeTests(NexoApiFactory factory)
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
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    public static IEnumerable<object[]> Endpoints => new[]
    {
        new object[] { "/api/assembly/assemble", "{\"productSymbol\":\"KPL\",\"quantity\":1,\"warehouseSymbol\":\"MG\",\"reserveNumber\":true}" },
        new object[] { "/api/assembly/disassemble", "{\"productSymbol\":\"KPL\",\"quantity\":1,\"warehouseSymbol\":\"MG\",\"reserveNumber\":true}" },
        new object[] { "/api/assembly/from-order-line", "{\"orderId\":7,\"lineId\":9,\"warehouseSymbol\":\"MG\",\"reserveNumber\":true}" },
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task WithoutValidationMessagesTheOutcomeIsUnknown(string path, string json)
    {
        _sfera.Respond = () => SaveThrew(ErrorId + "abc");

        var (status, message, errors) = await Post(path, json);

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Contains("the outcome is unknown", message);
        Assert.Contains("GET /api/assembly", message);
        Assert.Equal(new[] { ErrorId + "abc" }, errors);
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task WithValidationMessagesItIsARefusal(string path, string json)
    {
        _sfera.Respond = () => SaveThrew(ErrorId + "abc", "Ilosc: no stock");

        var (status, message, errors) = await Post(path, json);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.DoesNotContain("unknown", message);
        Assert.Equal(new[] { "Ilosc: no stock" }, errors);
    }

    [Fact]
    public void AThrowingSaveGivesTheValidationMessagesOfNexoAndKeepsTheNumber()
    {
        var entity = new DataErrorInfo();
        entity.AddError(new StockError(), "Ilosc");
        var order = DispatchProxy.Create<IObiektBiznesowy, BusinessObjectStub>();
        ((BusinessObjectStub)(object)order).Entities.Add(entity);

        var (save, released) = Save(order);

        Assert.False(save.Saved);
        Assert.StartsWith(ErrorId, save.Exception);
        Assert.Equal(new[] { "Ilosc: no stock" }, save.Errors);
        Assert.Equal(0, released);
    }

    /// <remarks>What <c>WalidujDane()</c> prints is not a typed validation message, so it does not make a refusal of a timeout.</remarks>
    [Fact]
    public void AThrowingSaveWithoutValidationMessagesGivesOnlyTheErrorIdAndKeepsTheNumber()
    {
        var (save, released) = Save(new OrderWithoutMessages());

        Assert.False(save.Saved);
        Assert.StartsWith(ErrorId, save.Exception);
        Assert.DoesNotContain("SECRET", save.Exception);
        Assert.Empty(save.Errors);
        Assert.Equal(0, released);
    }

    /// <summary>A business object of no SDK type: public, because the controller calls it through <c>dynamic</c>.</summary>
    public sealed class OrderWithoutMessages
    {
        public bool Zapisz() => throw new InvalidOperationException("SECRET: the connection was lost");

        public List<string> WalidujDane() => new() { "not a validation message" };
    }

    private sealed class StockError : DataErrorBase
    {
        public override string ToString() => "no stock";
    }

    /// <summary><c>SaveBusinessObject</c> of the controller on <paramref name="order"/>, with a reserved number.</summary>
    private static ((bool Saved, string? Exception, List<string> Errors) Save, int Released) Save(object order)
    {
        var controller = new AssemblyController(
            DispatchProxy.Create<ISferaService, SferaServiceProxy>(), null!, NullLogger<AssemblyController>.Instance);
        var save = typeof(AssemblyController).GetMethod("SaveBusinessObject", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var released = 0;
        (bool, string?, List<string>) result;
        using (var reservation = new NumberReservation(() => released++))
        {
            reservation.Reserved();
            result = ((bool, string?, List<string>))save.Invoke(controller, new[] { order, "ZPM", reservation })!;
        }

        return (result, released);
    }

    /// <summary>What the operation on the SDK thread returns after a throw: the controller's own (private) result type.</summary>
    private static object SaveThrew(string text, params string[] messages) =>
        typeof(AssemblyController).GetNestedType("OperationResult`1", BindingFlags.NonPublic)!
            .MakeGenericType(typeof(AssemblyDto))
            .GetMethod("Fail")!
            .Invoke(null, new object?[] { "saveException", text, messages.ToList() })!;

    private async Task<(HttpStatusCode Status, string Message, string[] Errors)> Post(string path, string json)
    {
        using var response = await _client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return (response.StatusCode, body.RootElement.GetProperty("message").GetString()!,
            body.RootElement.GetProperty("errors").EnumerateArray().Select(error => error.GetString()!).ToArray());
    }
}
