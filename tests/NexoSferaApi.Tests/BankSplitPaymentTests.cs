using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using InsERT.Moria.Bank;
using InsERT.Moria.ModelDanych;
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
/// The VAT amount of a BP or BW (<c>OperacjaBankowa.KwotaVAT</c>): a split payment needs it from the request, any other
/// operation takes none. Whether an operation is a split payment is its kind in Nexo, which follows the contractor.
/// </summary>
public sealed class BankSplitPaymentTests
{
    private static OperacjaBankowa Operation(TypOperacjiBankowejEnum kind, decimal? vatAmount = null) => new()
    {
        Wplyw = true,
        Kwota = 123m,
        KwotaVAT = vatAmount,
        RodzajOperacji = new RodzajOperacjiBankowej { TypOperacjiBankowej = (byte)kind },
    };

    [Theory]
    [InlineData(TypOperacjiBankowejEnum.PrzelewPlatnoscPodzielona)]
    [InlineData(TypOperacjiBankowejEnum.PrzelewPlatnoscPodzielonaWewnetrzna)]
    public void ASplitPaymentTakesTheVatAmountOfTheRequest(TypOperacjiBankowejEnum kind)
    {
        var errors = new List<string>();
        var operation = Operation(kind, vatAmount: 0m);

        Assert.Null(BankSettlementWriter.SetVatAmount(operation, 23m, errors));
        Assert.Empty(errors);
        Assert.Equal(23m, operation.KwotaVAT);
    }

    /// <remarks>
    /// Nexo gives a new split payment a <c>KwotaVAT</c> of 0 and refuses it; on a BW it puts min(amount, balance of the
    /// VAT account) there instead when that balance is positive. Neither is what the client knows of the payment.
    /// </remarks>
    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("123")]
    public void ASplitPaymentWithoutAVatAmountIsRefusedWithItsCodeWhateverNexoPutThere(string? heldByNexo)
    {
        var errors = new List<string>();
        decimal? held = heldByNexo == null ? null : decimal.Parse(heldByNexo);
        var operation = Operation(TypOperacjiBankowejEnum.PrzelewPlatnoscPodzielona, held);

        Assert.Equal("vat_amount_required", BankSettlementWriter.SetVatAmount(operation, null, errors));
        Assert.StartsWith("vatAmount: required", Assert.Single(errors));
        Assert.Equal(held, operation.KwotaVAT);
    }

    [Theory]
    [InlineData(TypOperacjiBankowejEnum.Przelew)]
    [InlineData(TypOperacjiBankowejEnum.Gotowka)]
    [InlineData(TypOperacjiBankowejEnum.Karta)]
    [InlineData(TypOperacjiBankowejEnum.PozostaleOperacje)]
    [InlineData(TypOperacjiBankowejEnum.Transfer)]
    public void AnyOtherOperationWithoutAVatAmountIsLeftAsNexoMadeIt(TypOperacjiBankowejEnum kind)
    {
        var errors = new List<string>();
        var operation = Operation(kind);

        Assert.Null(BankSettlementWriter.SetVatAmount(operation, null, errors));
        Assert.Empty(errors);
        Assert.Null(operation.KwotaVAT);
    }

    [Fact]
    public void AnyOtherOperationRefusesAVatAmount()
    {
        var errors = new List<string>();
        var operation = Operation(TypOperacjiBankowejEnum.Przelew);

        Assert.Null(BankSettlementWriter.SetVatAmount(operation, 23m, errors));
        Assert.StartsWith("vatAmount: only for a split payment", Assert.Single(errors));
        Assert.Null(operation.KwotaVAT);
    }

    [Fact]
    public void AnOperationWithoutAKindIsNoSplitPayment()
    {
        var errors = new List<string>();

        Assert.Null(BankSettlementWriter.SetVatAmount(new OperacjaBankowa { Kwota = 123m }, null, errors));
        Assert.Empty(errors);
    }
}

/// <summary>
/// HTTP contract of <c>vatAmount</c> and of the refusal's <c>code</c> on <c>POST /api/payments/bank/bp|bw</c>. The SDK
/// thread answers with a prepared outcome.
/// </summary>
public sealed class BankSplitPaymentContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string Bp = "/api/payments/bank/bp";
    private const string Bw = "/api/payments/bank/bw";

    [Theory]
    [InlineData(Bp, false)]
    [InlineData(Bp, true)]
    [InlineData(Bw, false)]
    [InlineData(Bw, true)]
    public async Task AMissingVatAmountIsA400WithAStableCode(string path, bool dryRun)
    {
        var refused = new BankSettlementWriter.Outcome { Message = "not saved", Code = BankSettlementRules.VatAmountRequired };
        refused.Errors.Add("vatAmount: required.");

        var (status, body) = await Post(path, $"{{\"type\":2,\"amount\":123,\"dryRun\":{(dryRun ? "true" : "false")}}}", refused);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("vat_amount_required", body.GetProperty("code").GetString());
        Assert.False(body.GetProperty("success").GetBoolean());
    }

    [Theory]
    [InlineData(Bp)]
    [InlineData(Bw)]
    public async Task AVatAmountAsBigAsThePaymentIsRefusedBeforeNexo(string path)
    {
        var (status, body) = await Post(path, "{\"type\":2,\"amount\":123,\"vatAmount\":123}", outcome: null);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("vatAmount: must be less than the payment amount 123.00.", body.GetProperty("errors").ToString());
        Assert.False(body.TryGetProperty("code", out _));
    }

    [Fact]
    public async Task ADryRunAndASaveReturnTheVatAmountNexoHolds()
    {
        const string request = "{\"type\":2,\"amount\":123,\"vatAmount\":23}";
        var held = new PaymentDto { Amount = 123m, VatAmount = 23m };

        var (dryRun, preview) = await Post(Bp, request, new BankSettlementWriter.Outcome { DryRun = true, Preview = held });
        var (saved, created) = await Post(Bp, request, new BankSettlementWriter.Outcome { OperationId = 4411 }, held);

        Assert.Equal(HttpStatusCode.OK, dryRun);
        Assert.Equal(23m, preview.GetProperty("data").GetProperty("vatAmount").GetDecimal());
        Assert.Equal(HttpStatusCode.Created, saved);
        Assert.Equal(23m, created.GetProperty("data").GetProperty("vatAmount").GetDecimal());
    }

    [Fact]
    public async Task APaymentThatIsNoSplitPaymentAnswersAsBefore()
    {
        var (status, body) = await Post(Bp, "{\"type\":2,\"amount\":123}",
            new BankSettlementWriter.Outcome { OperationId = 4411 }, new PaymentDto { Id = 4411, Amount = 123m });

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.False(body.TryGetProperty("code", out _));
        Assert.False(body.GetProperty("data").TryGetProperty("vatAmount", out _));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> Post(
        string path, string json, BankSettlementWriter.Outcome? outcome, PaymentDto? readBack = null)
    {
        var sfera = DispatchProxy.Create<ISferaService, OutcomeSferaProxy>();
        ((OutcomeSferaProxy)(object)sfera).Result = (outcome, readBack);
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(sfera);
        }));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);

        var response = await client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, document.RootElement.Clone());
    }
}

/// <summary><see cref="SferaServiceProxy"/> that answers the creation of a BP or BW with <see cref="Result"/>.</summary>
public class OutcomeSferaProxy : SferaServiceProxy
{
    public (BankSettlementWriter.Outcome? Outcome, PaymentDto? Dto) Result { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.ReturnType == typeof(Task<(BankSettlementWriter.Outcome?, PaymentDto?)>)
            ? Task.FromResult(Result)
            : base.Invoke(targetMethod, args);
}
