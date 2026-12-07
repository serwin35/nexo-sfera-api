using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using InsERT.Moria.ModelDanych;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A sales invoice of an API key with a branch (<c>DefaultBranch</c> IT) is saved in that branch or not at all: Nexo
/// reserved an IT key's stated number in the default branch's series (FS 2025/03/2 in DMs).
/// </summary>
public sealed class TenantBranchTests
{
    [Theory]
    [InlineData(null, "DMs")]
    [InlineData("", "DMs")]
    [InlineData(null, null)]
    public void AKeyWithoutABranchIsNeverRefused(string? keyBranch, string? documentBranch)
    {
        Assert.Null(TenantBranch.Check(keyBranch, documentBranch));
    }

    [Fact]
    public void AnInvoiceInTheKeysBranchGoesOn()
    {
        Assert.Null(TenantBranch.Check("IT", "IT"));
    }

    [Fact]
    public void AnInvoiceInAnotherBranchIsRefusedNamingBoth()
    {
        Assert.Equal("Branch IT of this API key: Nexo put the invoice in branch DMs; nothing saved.",
            TenantBranch.Check("IT", "DMs"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AnInvoiceWithoutABranchIsRefused(string? documentBranch)
    {
        Assert.Equal("Branch IT of this API key: the invoice has no branch (Dokument.MiejsceWprowadzenia); nothing saved.",
            TenantBranch.Check("IT", documentBranch));
    }

    [Fact]
    public void BranchSymbolsCompareExactlyAsNexoLooksThemUp()
    {
        // KonfiguratorKontekstu.UstawOddzialWedlugSymbolu compares symbols with ==, so "it" is not the branch IT.
        Assert.NotNull(TenantBranch.Check("it", "IT"));
    }

    [Fact]
    public void ReadsTheBranchTheDocumentIsEnteredIn()
    {
        var header = new DokumentDS { MiejsceWprowadzenia = new Oddzial { Symbol = "IT" } };

        Assert.Equal("IT", TenantBranch.Read(header));
        Assert.Null(TenantBranch.Read(new DokumentDS()));
    }

    [Fact]
    public void ReadsNoBranchFromWhatIsNotADocument()
    {
        Assert.Null(TenantBranch.Read(null));
        Assert.Null(TenantBranch.Read("FS 2025/03/1/IT"));
    }

    [Fact]
    public void OnlyTheSalesInvoiceCreatesInTheKeysBranch()
    {
        Assert.Equal(new[] { "sales-invoice" }, TenantBranch.SupportedEndpoints);
    }
}

/// <summary>
/// The working context (branch, warehouse) of a pooled connection: one key's branch never stays for the next key's
/// request, also when <c>Sfera:DefaultBranch</c> is empty, and an unknown context refuses the request.
/// </summary>
public sealed class WorkingContextSwitchTests
{
    [Fact]
    public void AKeysBranchIsSwitchedTo()
    {
        var decision = WorkingContextSwitch.Decide("branch", "IT", null, "DMs", "DMs", currentKnown: true);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Switch, "IT", null), decision);
    }

    [Fact]
    public void AKeysBranchAlreadySetIsKept()
    {
        var decision = WorkingContextSwitch.Decide("branch", "IT", null, "DMs", "IT", currentKnown: true);

        Assert.Equal(WorkingContextAction.Keep, decision.Action);
    }

    [Fact]
    public void AKeyWithoutABranchReturnsTheConnectionToItsStartingBranch()
    {
        // Sfera:DefaultBranch empty: before the fix the target was null and the connection stayed in IT.
        var decision = WorkingContextSwitch.Decide("branch", null, null, "DMs", "IT", currentKnown: true);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Switch, "DMs", null), decision);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void TheConfiguredDefaultComesBeforeTheStartingValue(string? requested)
    {
        var decision = WorkingContextSwitch.Decide("branch", requested, "WAW", "DMs", "IT", currentKnown: true);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Switch, "WAW", null), decision);
    }

    [Fact]
    public void AKeyWithoutABranchOnTheStartingBranchTouchesNothing()
    {
        var decision = WorkingContextSwitch.Decide("branch", null, null, "DMs", "DMs", currentKnown: true);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Keep, "DMs", null), decision);
    }

    [Fact]
    public void AnUnknownStartThatWasNeverLeftTouchesNothing()
    {
        var decision = WorkingContextSwitch.Decide("branch", null, null, null, null, currentKnown: true);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Keep, null, null), decision);
    }

    [Fact]
    public void AnUnknownStartAfterAnotherKeysBranchRefuses()
    {
        var decision = WorkingContextSwitch.Decide("branch", null, null, null, "IT", currentKnown: true);

        Assert.Equal(WorkingContextAction.Refuse, decision.Action);
        Assert.Equal("The Nexo branch of this connection cannot be restored: its starting branch is unknown and the " +
                     "connection is now in branch IT. The request was not run.", decision.Refusal);
    }

    [Fact]
    public void AfterAFailedSwitchTheTargetIsSetAgain()
    {
        var decision = WorkingContextSwitch.Decide("branch", null, null, "DMs", "DMs", currentKnown: false);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Switch, "DMs", null), decision);
    }

    [Fact]
    public void AfterAFailedSwitchAnUnknownStartRefuses()
    {
        var decision = WorkingContextSwitch.Decide("warehouse", null, null, null, null, currentKnown: false);

        Assert.Equal(WorkingContextAction.Refuse, decision.Action);
        Assert.Contains("now in an unknown warehouse", decision.Refusal);
    }

    [Fact]
    public void SymbolsCompareExactly()
    {
        var decision = WorkingContextSwitch.Decide("branch", "it", null, "DMs", "IT", currentKnown: true);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Switch, "it", null), decision);
    }

    [Fact]
    public void TheWarehouseIsRestoredTheSameWay()
    {
        var decision = WorkingContextSwitch.Decide("warehouse", null, null, "MG", "MG2", currentKnown: true);

        Assert.Equal(new WorkingContextSwitch(WorkingContextAction.Switch, "MG", null), decision);
    }

    [Fact]
    public void RequestsOfTwoKeysTakeTurnsWithoutLeaking()
    {
        // Production: Sfera:DefaultBranch empty, the connection starts in DMs; an IT key and a key without a branch alternate.
        var connection = new Connection(start: "DMs");

        Assert.Equal("IT", connection.Run("IT"));
        Assert.Equal("DMs", connection.Run(null));
        Assert.Equal("DMs", connection.Run(null));
        Assert.Equal("IT", connection.Run("IT"));
        Assert.Equal("IT", connection.Run("IT"));
        Assert.Equal("DMs", connection.Run(null));
        Assert.Equal(new[] { "IT", "DMs", "IT", "DMs" }, connection.Switches);
    }

    /// <summary>The bookkeeping of <c>SferaService.ApplyRequestContext</c> for the branch, without the SDK.</summary>
    private sealed class Connection(string? start)
    {
        private readonly string? _start = start;
        private string? _current = start;

        public List<string> Switches { get; } = new();

        public string? Run(string? keyBranch)
        {
            var decision = WorkingContextSwitch.Decide("branch", keyBranch, null, _start, _current, currentKnown: true);
            Assert.NotEqual(WorkingContextAction.Refuse, decision.Action);
            if (decision.Action == WorkingContextAction.Switch)
            {
                Switches.Add(decision.Target!);
                _current = decision.Target;
            }

            return _current;
        }
    }
}

/// <summary>HTTP contract: clients can ask whether the deployed bridge creates documents in the key's branch.</summary>
public sealed class TenantBranchContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    [Fact]
    public async Task CapabilitiesListTheEndpointThatCreatesInTheKeysBranch()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);

        var response = await client.GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var endpoints = document.RootElement.GetProperty("data").GetProperty("tenantBranch")
            .EnumerateArray().Select(element => element.GetString()).ToArray();
        Assert.Equal(new[] { "sales-invoice" }, endpoints);
    }
}
