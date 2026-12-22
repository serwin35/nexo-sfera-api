using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexoSferaApi.Helpers;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The refusal of a key that does not act for the whole company (<see cref="RequestBranch.CompanyWideRefusal"/>). Which
/// keys cover every branch is in <see cref="ExistingSettlementRulesTests"/>.
/// </summary>
public sealed class CompanyWideRefusalTests
{
    [Fact]
    public void AKeyWithoutBranchesOrWithEveryUnitIsNotRefused()
    {
        Assert.Null(RequestBranch.CompanyWideRefusal("Why", Array.Empty<string>(), null));
        Assert.Null(RequestBranch.CompanyWideRefusal("Why", new[] { "DMs", "IT" }, new[] { "DMs", "IT" }));
    }

    [Fact]
    public void AKeyWithSomeBranchesIsRefusedNamingTheMissingOnes()
    {
        Assert.Equal(
            "Why; this API key is limited to DMs and it is not granted IT, WAW.",
            RequestBranch.CompanyWideRefusal("Why", new[] { "DMs" }, new[] { "DMs", "IT", "WAW" }));
    }

    [Fact]
    public void UnitsThatCouldNotBeReadRefuseAKeyWithBranches()
    {
        const string refusal = "Why; this API key is limited to DMs, IT and the company's branches could not be read.";

        Assert.Equal(refusal, RequestBranch.CompanyWideRefusal("Why", new[] { "DMs", "IT" }, null));
        Assert.Equal(refusal, RequestBranch.CompanyWideRefusal("Why", new[] { "DMs", "IT" }, Array.Empty<string?>()));
    }
}

/// <summary>
/// HTTP contract of the lot swaps and the cost correction (KK) for keys with and without branches: a key that does not
/// cover the company is refused, dry run and apply, before any other operation reaches the SDK.
/// </summary>
public sealed class CompanyWideInventoryContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string LotSwap = "/api/inventory/lot-swap";
    private const string ReturnedReissue = "/api/inventory/lot-swap/returned-reissue";
    private const string CostCorrection = "/api/inventory/cost-correction";

    public static TheoryData<string, bool> Requests => new()
    {
        { LotSwap, false },
        { LotSwap, true },
        { ReturnedReissue, false },
        { ReturnedReissue, true },
        { CostCorrection, false },
        { CostCorrection, true },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task AKeyWithSomeBranchesIsRefusedNamingTheMissingOne(string path, bool apply)
    {
        var (response, operations) = await Post(NexoApiFactory.BranchesApiKey, path, apply, () => new() { "DMs", "IT", "WAW" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.EndsWith(
            "so only a key of the whole company runs one; this API key is limited to DMs, IT and it is not granted WAW.",
            await RefusalOf(response));
        Assert.Equal(new[] { typeof(List<string?>) }, operations);
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task UnitsThatCannotBeReadRefuseAKeyWithBranches(string path, bool apply)
    {
        var (response, operations) = await Post(NexoApiFactory.BranchesApiKey, path, apply,
            () => throw new InvalidOperationException("SDK detail"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.EndsWith(
            "this API key is limited to DMs, IT and the company's branches could not be read.", await RefusalOf(response));
        Assert.Equal(new[] { typeof(List<string?>) }, operations);
    }

    [Fact]
    public async Task ALimitedKeyIsRefusedBeforeItsRequestIsChecked()
    {
        var (response, _) = await Post(NexoApiFactory.BranchesApiKey, CostCorrection, "{}", () => new() { "DMs", "IT", "WAW" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <remarks>The SDK stand-in answers the operation itself with nothing, so only that it was reached is checked.</remarks>
    [Theory]
    [InlineData(LotSwap)]
    [InlineData(ReturnedReissue)]
    [InlineData(CostCorrection)]
    public async Task AKeyWithEveryUnitReachesTheOperation(string path)
    {
        var (response, operations) = await Post(NexoApiFactory.BranchesApiKey, path, apply: false, () => new() { "DMs", "IT" });

        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(2, operations.Count);
        Assert.Equal(typeof(List<string?>), operations[0]);
    }

    [Theory]
    [InlineData(LotSwap)]
    [InlineData(ReturnedReissue)]
    [InlineData(CostCorrection)]
    public async Task AKeyWithoutBranchesReachesItWithoutReadingTheUnits(string path)
    {
        var (response, operations) = await Post(NexoApiFactory.ApiKey, path, apply: false,
            () => throw new InvalidOperationException("SDK detail"));

        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual(typeof(List<string?>), Assert.Single(operations));
    }

    /// <summary>The message of an error whose body holds nothing else: no data, no exception text.</summary>
    private static async Task<string> RefusalOf(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SDK detail", json);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.False(root.TryGetProperty("data", out var data) && data.ValueKind != JsonValueKind.Null, json);
        Assert.False(root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
            && errors.GetArrayLength() > 0, json);
        return root.GetProperty("message").GetString()!;
    }

    private Task<(HttpResponseMessage Response, IReadOnlyList<Type> Operations)> Post(
        string apiKey, string path, bool apply, Func<List<string?>> units)
    {
        var fields = path switch
        {
            LotSwap => "\"issueId\":1,\"toReceiptId\":2,\"quantity\":1",
            ReturnedReissue => "\"returnedIssueId\":1,\"reissueIssueId\":2",
            _ => "\"warehouse\":\"MG\",\"dateFrom\":\"2026-12-15\",\"dateTo\":\"2026-12-15\"",
        };
        return Post(apiKey, path, $"{{{fields},\"apply\":{(apply ? "true" : "false")}}}", units);
    }

    private async Task<(HttpResponseMessage Response, IReadOnlyList<Type> Operations)> Post(
        string apiKey, string path, string json, Func<List<string?>> units)
    {
        var sfera = DispatchProxy.Create<ISferaService, UnitsSferaProxy>();
        var recorder = (UnitsSferaProxy)(object)sfera;
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Inventory:LotSwapEnabled", "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ISferaService>();
                services.AddSingleton(sfera);
            });
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        recorder.Units = units;
        recorder.Operations.Clear();

        var response = await client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
        return (response, recorder.Operations);
    }
}

/// <summary>
/// <see cref="SferaServiceProxy"/> that answers the read of the company's units with <see cref="Units"/> and records the
/// result type of every operation sent to the SDK thread; the operations themselves do not run.
/// </summary>
public class UnitsSferaProxy : SferaServiceProxy
{
    public Func<List<string?>> Units { get; set; } = () => new List<string?>();

    public List<Type> Operations { get; } = new();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != nameof(ISferaService.ExecuteWithLockAsync))
        {
            return base.Invoke(targetMethod, args);
        }

        var result = targetMethod.GetGenericArguments()[0];
        Operations.Add(result);
        return result == typeof(List<string?>) ? Read() : base.Invoke(targetMethod, args);
    }

    private async Task<List<string?>> Read()
    {
        await Task.Yield();
        return Units();
    }
}
