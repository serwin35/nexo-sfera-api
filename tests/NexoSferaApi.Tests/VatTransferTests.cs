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
using NexoSferaApi.Models.Responses;
using NexoSferaApi.Services;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>The checks and names of a transfer between a main bank account and its VAT account.</summary>
public sealed class VatTransferRulesTests
{
    private static CreateVatTransferRequest Request() => new()
    {
        Direction = "to_vat",
        Amount = 23.45m,
        PaymentDate = new DateTime(2027, 1, 5),
        ExternalReference = "WF-VAT-1",
        BankAccountId = 7,
    };

    private static VatTransferRules.AccountFacts Account(
        bool active = true, bool manual = true, bool isVat = false, bool vatActive = true, bool vatManual = true, bool linked = true) =>
        new(7, "mBank PLN", active, manual, isVat,
            linked ? new VatTransferRules.VatAccountFacts(8, "mBank VAT", "11 1140", vatActive, vatManual) : null);

    [Theory]
    [InlineData("to_vat")]
    [InlineData("from_vat")]
    public void ACompleteRequestPasses(string direction)
    {
        var request = Request();
        request.Direction = direction;

        Assert.Empty(VatTransferRules.CheckRequest(request));
    }

    [Fact]
    public void AnEmptyRequestNamesEveryRequiredField()
    {
        var errors = VatTransferRules.CheckRequest(new CreateVatTransferRequest());

        Assert.Equal(
            new[] { "direction", "amount", "paymentDate", "bankAccountId", "externalReference" },
            errors.Select(e => e[..e.IndexOf(':')]));
    }

    [Theory]
    [InlineData("0", "amount: must be greater than 0.")]
    [InlineData("-5", "amount: must be greater than 0.")]
    [InlineData("1.005", "amount: at most 2 decimal places.")]
    public void AnAmountThatIsNoMoneyIsRefused(string amount, string error)
    {
        var request = Request();
        request.Amount = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(error, Assert.Single(VatTransferRules.CheckRequest(request)));
    }

    [Theory]
    [InlineData("TO_VAT")]
    [InlineData("in")]
    [InlineData("")]
    public void AnUnknownDirectionIsRefused(string direction)
    {
        var request = Request();
        request.Direction = direction;

        Assert.Equal("direction: required, to_vat or from_vat.", Assert.Single(VatTransferRules.CheckRequest(request)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" WF-VAT-1")]
    [InlineData("WF-VAT-1 ")]
    public void AReferenceThatNexoWouldNotKeepAsSentIsRefused(string reference)
    {
        var request = Request();
        request.ExternalReference = reference;

        Assert.StartsWith("externalReference: must not be empty", Assert.Single(VatTransferRules.CheckRequest(request)));
    }

    [Fact]
    public void TextsLongerThanNexoKeepsAreRefused()
    {
        var request = Request();
        request.ExternalReference = new string('x', 101);
        request.Title = new string('x', 501);

        Assert.Equal(
            new[] { "title: at most 500 characters.", "externalReference: at most 100 characters." },
            VatTransferRules.CheckRequest(request));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankTitleIsRefusedInsteadOfIgnored(string title)
    {
        var request = Request();
        request.Title = title;

        Assert.Equal("title: must not be blank; leave it out instead.", Assert.Single(VatTransferRules.CheckRequest(request)));
    }

    [Fact]
    public void AnAccountWithALinkedVatAccountPasses()
    {
        Assert.Null(VatTransferRules.CheckAccount(7, Account(), toWrite: true));
        Assert.Null(VatTransferRules.CheckAccount(7, Account(), toWrite: false));
    }

    [Fact]
    public void EachAccountThatCannotTakeATransferHasItsCode()
    {
        Assert.Equal("bank_account_not_found", VatTransferRules.CheckAccount(7, null, toWrite: true)!.Code);
        Assert.Equal("vat_account_missing", VatTransferRules.CheckAccount(7, Account(linked: false), toWrite: true)!.Code);
        Assert.Equal("bank_account_unusable", VatTransferRules.CheckAccount(7, Account(isVat: true), toWrite: true)!.Code);
        Assert.Equal("bank_account_unusable", VatTransferRules.CheckAccount(7, Account(active: false), toWrite: true)!.Code);
        Assert.Equal("bank_account_unusable", VatTransferRules.CheckAccount(7, Account(manual: false), toWrite: true)!.Code);
        Assert.Contains("bank account 8", VatTransferRules.CheckAccount(7, Account(vatActive: false), toWrite: true)!.Error);
        Assert.Contains("bank account 8", VatTransferRules.CheckAccount(7, Account(vatManual: false), toWrite: true)!.Error);
    }

    [Fact]
    public void AnAccountThatTakesNoOperationsIsStillRead()
    {
        Assert.Null(VatTransferRules.CheckAccount(7, Account(active: false, manual: false, vatActive: false, vatManual: false), toWrite: false));
        Assert.Equal("bank_account_unusable", VatTransferRules.CheckAccount(7, Account(isVat: true), toWrite: false)!.Code);
    }

    [Fact]
    public void OnlyTheParameterSetToNoLetsATransferThrough()
    {
        Assert.Null(VatTransferRules.CheckParameter((byte)TworzOperacjeBankowaNaWartoscVATDlaPP.NieTworzOperacjiBankowej));
        foreach (var value in new byte[]
                 {
                     (byte)TworzOperacjeBankowaNaWartoscVATDlaPP.TworzOperacjeBankowa,
                     (byte)TworzOperacjeBankowaNaWartoscVATDlaPP.Pytaj,
                     9,
                 })
        {
            Assert.Equal("vat_transfers_created_by_nexo", VatTransferRules.CheckParameter(value)!.Code);
        }
    }

    [Fact]
    public void TheParameterAndTheSidesHaveStableNames()
    {
        Assert.Equal("off", VatTransferRules.ParameterName((byte)TworzOperacjeBankowaNaWartoscVATDlaPP.NieTworzOperacjiBankowej));
        Assert.Equal("on", VatTransferRules.ParameterName((byte)TworzOperacjeBankowaNaWartoscVATDlaPP.TworzOperacjeBankowa));
        Assert.Equal("ask", VatTransferRules.ParameterName((byte)TworzOperacjeBankowaNaWartoscVATDlaPP.Pytaj));

        Assert.Null(VatTransferRules.TransferTypeName(null));
        Assert.Equal("main_account_side", VatTransferRules.TransferTypeName((byte)TypTransferuVAT.TransferZRRNaVAT));
        Assert.Equal("vat_account_side", VatTransferRules.TransferTypeName((byte)TypTransferuVAT.TransferZVATNaRR));
        Assert.Equal("own_transfer", VatTransferRules.TransferTypeName((byte)TypTransferuVAT.PrzekazanieWlasne));
        Assert.Equal("7", VatTransferRules.TransferTypeName(7));
    }
}

/// <summary>What <c>vat-account</c> makes of the operations Nexo holds.</summary>
public sealed class VatAccountReaderTests
{
    private const int Main = 7;
    private const int Vat = 8;
    private static readonly DateTime Start = new(2027, 1, 1);

    private static OperacjaBankowa Operation(
        int id, int account, bool income, decimal amount, int day, string? reference = null,
        StatusOperacjiBankowej status = StatusOperacjiBankowej.Uzgodniona) => new()
    {
        Id = id,
        Rachunek = new RachunekBankowy { Id = account },
        Wplyw = income,
        Kwota = amount,
        Data = Start.AddDays(day),
        TNR = reference,
        Status = (byte)status,
        TypTransferuVAT = (byte)(account == Vat ? TypTransferuVAT.TransferZVATNaRR : TypTransferuVAT.TransferZRRNaVAT),
        ElementTransferu = new ElementTransferu { Id = id * 10 },
    };

    /// <summary>Links the two sides the way Nexo does: the outgoing one to the incoming one and back.</summary>
    private static void Link(OperacjaBankowa outgoing, OperacjaBankowa incoming)
    {
        outgoing.ElementTransferu.PowiazanePrzyjecie = incoming.ElementTransferu;
        incoming.ElementTransferu.PowiazaneWydanie = outgoing.ElementTransferu;
    }

    [Fact]
    public void EachOperationHasItsDirectionTheOtherSideAndTheReferenceOfThePair()
    {
        var toVatMain = Operation(1, Main, income: false, 100m, day: 3, reference: "WF-1");
        var toVat = Operation(2, Vat, income: true, 100m, day: 3);
        var fromVat = Operation(3, Vat, income: false, 40m, day: 4);
        var fromVatMain = Operation(4, Main, income: true, 40m, day: 4, reference: "WF-2");
        Link(toVatMain, toVat);
        Link(fromVat, fromVatMain);

        var read = VatAccountReader.Operations(new[] { fromVatMain, fromVat, toVat, toVatMain }.AsQueryable(), Vat, Start);

        Assert.Equal(new[] { 2, 3 }, read.Select(o => o.Id));
        Assert.Equal(new[] { "to_vat", "from_vat" }, read.Select(o => o.Direction));
        Assert.Equal(new int?[] { 1, 4 }, read.Select(o => o.CounterpartOperationId));
        Assert.Equal(new[] { "WF-1", "WF-2" }, read.Select(o => o.PairReference));
        Assert.All(read, o => Assert.Equal("vat_account_side", o.VatTransferType));
    }

    [Fact]
    public void AnOperationWhoseOtherSideIsGoneHasNoCounterpart()
    {
        var left = Operation(2, Vat, income: true, 100m, day: 3, reference: "BANK-TNR");
        // The link still there, the operation not: what a half-finished deletion would leave.
        var halfLinked = Operation(5, Vat, income: true, 50m, day: 4);
        Link(Operation(6, Main, income: false, 50m, day: 4, reference: "WF-3"), halfLinked);

        var read = VatAccountReader.Operations(new[] { left, halfLinked }.AsQueryable(), Vat, Start);

        Assert.Equal(new[] { 2, 5 }, read.Select(o => o.Id));
        Assert.All(read, o => Assert.Null(o.CounterpartOperationId));
        // Its own TNR is the bank's number, not the reference of a pair.
        Assert.All(read, o => Assert.Null(o.PairReference));
    }

    [Fact]
    public void AnOperationLinkedBothWaysHasOnlyTheOtherSideOfItsDirection()
    {
        var incoming = Operation(2, Vat, income: true, 100m, day: 3);
        var outgoing = Operation(1, Main, income: false, 100m, day: 3, reference: "WF-1");
        Link(outgoing, incoming);
        var stray = Operation(9, Main, income: true, 100m, day: 3);
        incoming.ElementTransferu.PowiazanePrzyjecie = stray.ElementTransferu;

        var read = VatAccountReader.Operations(new[] { outgoing, incoming, stray }.AsQueryable(), Vat, Start);

        Assert.Equal(1, Assert.Single(read).CounterpartOperationId);
    }

    [Fact]
    public void TheBalanceIsNexosOwnSum()
    {
        var operations = new[]
        {
            Operation(1, Vat, income: true, 500m, day: -10),
            Operation(2, Vat, income: false, 120.50m, day: -1),
            Operation(3, Vat, income: true, 999m, day: -2, status: StatusOperacjiBankowej.Nieuzgodniona),
            Operation(4, Main, income: true, 777m, day: -3),
            Operation(5, Vat, income: true, 30m, day: 0),
            Operation(6, Vat, income: false, 10m, day: 9),
            Operation(7, Vat, income: true, 888m, day: 9, status: StatusOperacjiBankowej.Nieuzgodniona),
        }.AsQueryable();

        Assert.Equal(379.50m, VatAccountReader.BalanceBefore(operations, Vat, Start));
        var read = VatAccountReader.Operations(operations, Vat, Start);
        Assert.Equal(new[] { 5, 6, 7 }, read.Select(o => o.Id));
        Assert.Equal(new[] { true, true, false }, read.Select(o => o.Reconciled));
        Assert.Equal(20m, VatAccountReader.Change(read));
    }

    [Fact]
    public void AnAccountWithoutOperationsHasABalanceOfZero()
    {
        var none = Array.Empty<OperacjaBankowa>().AsQueryable();

        Assert.Equal(0m, VatAccountReader.BalanceBefore(none, Vat, Start));
        Assert.Empty(VatAccountReader.Operations(none, Vat, Start));
    }
}

/// <summary>
/// Both sides or neither, seen in the source: the SDK runs only on Windows with a Nexo database, so the writer itself is
/// tried on a test company.
/// </summary>
public sealed class VatTransferWriterSourceTests
{
    [Fact]
    public void OneUnitOfWorkIsOpenedAndSavedOnce()
    {
        var code = Code();

        Assert.Equal(1, Count(code, ".Utworz()"));
        Assert.Equal(1, Count(code, ".Zapisz()"));
        Assert.Contains("main.Zapisz()", code);
    }

    [Fact]
    public void TheReferenceThenTheParameterAreCheckedBeforeADryRunAndASave()
    {
        var code = Code();
        var steps = new[] { "FindByReference(", "VatTransferRules.CheckParameter(", ".Utworz()", "if (request.DryRun)", ".Zapisz()" };

        Assert.All(steps, step => Assert.Equal(1, Count(code, step)));
        var positions = steps.Select(step => code.IndexOf(step, StringComparison.Ordinal)).ToList();
        Assert.Equal(positions.Order(), positions);
    }

    /// <summary>The writer without its comment lines.</summary>
    private static string Code() =>
        string.Join('\n', File.ReadAllLines(Path.Combine(SourceRoot(), "Helpers", "VatTransferWriter.cs"))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static int Count(string code, string text) => code.Split(text).Length - 1;

    private static string SourceRoot()
    {
        if (Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT") is { Length: > 0 } root) return root;

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current != null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, "src");
            if (File.Exists(Path.Combine(candidate, "NexoSferaApi.csproj"))) return candidate;
        }

        throw new DirectoryNotFoundException("Could not find the NexoSferaApi source directory.");
    }
}

/// <summary>
/// HTTP contract of <c>vat-transfers</c>, <c>vat-account</c> and the two fields of the bank operation reads. The SDK thread
/// answers with a prepared result.
/// </summary>
public sealed class VatTransferContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string Transfers = "/api/payments/bank/vat-transfers";
    private const string Valid =
        "\"direction\":\"to_vat\",\"amount\":23.45,\"paymentDate\":\"2027-01-05\",\"externalReference\":\"WF-VAT-1\",\"bankAccountId\":7";

    [Fact]
    public async Task AnInvalidTransferIsRefusedWithItsCodeBeforeNexo()
    {
        var (status, body) = await Post("{\"direction\":\"to_vat\",\"amount\":0,\"bankAccountId\":7,\"vatAccountId\":8}", null, null);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_request", body.GetProperty("code").GetString());
        var errors = body.GetProperty("errors").ToString();
        Assert.Contains("vatAccountId: not applied by this endpoint", errors);
        Assert.Contains("amount: must be greater than 0.", errors);
        Assert.Contains("externalReference: required", errors);
    }

    [Theory]
    [InlineData("{\"paymentDate\":\"14.05.2024\"}", "paymentDate")]
    [InlineData("{\"dryRun\":null}", "dryRun")]
    [InlineData("{\"amount\":", "")]
    [InlineData("{\"branchSymbol\":\"IT\"}", "branchSymbol")]
    [InlineData("{\"documentNumber\":\"BP 1\"}", "documentNumber")]
    public async Task ARequestRefusedBeforeTheActionHasTheCodeToo(string json, string field)
    {
        var (status, body) = await Post(json, null, null);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_request", body.GetProperty("code").GetString());
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Contains(body.GetProperty("errors").EnumerateArray(), error => error.GetString()!.Contains(field));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATransferNexoWouldCreateItselfIsRefusedWithItsCode(bool dryRun)
    {
        var refusal = VatTransferRules.CheckParameter((byte)TworzOperacjeBankowaNaWartoscVATDlaPP.Pytaj)!;
        var refused = new VatTransferWriter.Outcome { Code = refusal.Code, Message = "not saved", Errors = { refusal.Error } };

        var (status, body) = await Post($"{{{Valid},\"dryRun\":{(dryRun ? "true" : "false")}}}", refused, null);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("vat_transfers_created_by_nexo", body.GetProperty("code").GetString());
        Assert.False(body.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task ASavedTransferReturnsBothOperationsAndNexosWarnings()
    {
        var outcome = new VatTransferWriter.Outcome { OperationId = 11, VatOperationId = 12, Message = "created" };
        var pair = new VatTransferDto
        {
            OperationId = 11,
            VatOperationId = 12,
            Operation = new PaymentDto { Id = 11, ExternalReference = "WF-VAT-1", VatTransferType = "main_account_side", CounterpartOperationId = 12 },
            VatOperation = new PaymentDto { Id = 12, VatTransferType = "vat_account_side", CounterpartOperationId = 11 },
            NexoMessages = { "Saldo rachunku VAT jest ujemne." },
        };

        var (status, body) = await Post($"{{{Valid}}}", outcome, pair);

        Assert.Equal(HttpStatusCode.Created, status);
        var data = body.GetProperty("data");
        Assert.Equal(11, data.GetProperty("operationId").GetInt32());
        Assert.Equal(12, data.GetProperty("vatOperationId").GetInt32());
        Assert.Equal("WF-VAT-1", data.GetProperty("operation").GetProperty("externalReference").GetString());
        Assert.Equal(12, data.GetProperty("operation").GetProperty("counterpartOperationId").GetInt32());
        Assert.Equal("vat_account_side", data.GetProperty("vatOperation").GetProperty("vatTransferType").GetString());
        Assert.Equal("Saldo rachunku VAT jest ujemne.", data.GetProperty("nexoMessages")[0].GetString());
        Assert.Equal("created", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task ASavedTransferThatCannotBeReadBackIsStillCreated()
    {
        var outcome = new VatTransferWriter.Outcome { OperationId = 11, VatOperationId = 12, Message = "created" };

        var (status, body) = await Post($"{{{Valid}}}", outcome, new VatTransferDto { OperationId = 11, VatOperationId = 12 });

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(12, body.GetProperty("data").GetProperty("vatOperationId").GetInt32());
        Assert.Contains("reading it back failed", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task AReferenceAlreadyInNexoIsA409WithTheExistingPair()
    {
        var outcome = new VatTransferWriter.Outcome { ExistingOperationIds = new[] { 11 }, Message = "already there" };
        var pair = new VatTransferDto
        {
            OperationId = 11,
            VatOperationId = 12,
            Operation = new PaymentDto { Id = 11 },
            VatOperation = new PaymentDto { Id = 12 },
        };

        var (status, body) = await Post($"{{{Valid}}}", outcome, pair);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal(11, body.GetProperty("data").GetProperty("operation").GetProperty("id").GetInt32());
        Assert.Equal(12, body.GetProperty("data").GetProperty("vatOperation").GetProperty("id").GetInt32());
        Assert.Contains("externalReference: already on bank operation 11.", body.GetProperty("errors").ToString());
    }

    [Fact]
    public async Task ADryRunReturns200WithoutIds()
    {
        var outcome = new VatTransferWriter.Outcome
        {
            DryRun = true,
            Preview = new VatTransferDto { Operation = new PaymentDto { Amount = 23.45m }, VatOperation = new PaymentDto { Amount = 23.45m } },
        };

        var (status, body) = await Post($"{{{Valid},\"dryRun\":true}}", outcome, null);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").GetProperty("operationId").ValueKind);
        Assert.Equal(23.45m, body.GetProperty("data").GetProperty("vatOperation").GetProperty("amount").GetDecimal());
    }

    [Theory]
    [InlineData("", "bankAccountId: required")]
    [InlineData("?bankAccountId=7", "dateFrom: required")]
    [InlineData("?dateFrom=2027-01-01", "bankAccountId: required")]
    [InlineData("?bankAccountId=7&dateFrom=abc", "dateFrom: ")]
    [InlineData("?bankAccountId=x&dateFrom=2027-01-01", "bankAccountId: ")]
    public async Task TheVatAccountNeedsBothParameters(string query, string error)
    {
        var (status, body) = await Get("/api/payments/bank/vat-account" + query, new VatSferaProxy.Results());

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("invalid_request", body.GetProperty("code").GetString());
        Assert.Contains(error, body.GetProperty("errors").ToString());
    }

    [Fact]
    public async Task AMainAccountWithoutAVatAccountIsRefusedWithItsCode()
    {
        var refusal = new VatTransferRules.Refusal(VatTransferRules.VatAccountMissing, "bankAccountId: no VAT account.");

        var (status, body) = await Get("/api/payments/bank/vat-account?bankAccountId=7&dateFrom=2027-01-01", new() { Account = (refusal, null) });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("vat_account_missing", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task TheVatAccountHasTheParameterBothBalancesAndEveryOperation()
    {
        var account = new VatAccountDto
        {
            BankAccountId = 7,
            VatAccountId = 8,
            AutomaticVatTransfers = "off",
            DateFrom = new DateTime(2027, 1, 1),
            BalanceBefore = 100m,
            Balance = 90m,
            Operations = { new VatAccountOperationDto { Id = 12, Amount = 10m, Direction = "from_vat", VatTransferType = "vat_account_side" } },
        };

        var (status, body) = await Get("/api/payments/bank/vat-account?bankAccountId=7&dateFrom=2027-01-01", new() { Account = (null, account) });

        Assert.Equal(HttpStatusCode.OK, status);
        var data = body.GetProperty("data");
        Assert.Equal("off", data.GetProperty("automaticVatTransfers").GetString());
        Assert.Equal(100m, data.GetProperty("balanceBefore").GetDecimal());
        Assert.Equal(90m, data.GetProperty("balance").GetDecimal());
        var operation = Assert.Single(data.GetProperty("operations").EnumerateArray());
        Assert.Equal(
            new[] { "id", "date", "amount", "direction", "vatTransferType", "counterpartOperationId", "pairReference", "reconciled" },
            operation.EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, operation.GetProperty("counterpartOperationId").ValueKind);
    }

    /// <summary>The fields a bank operation had before VAT transfers, in order; clients read them as they are.</summary>
    private static readonly string[] BankOperationFields =
    {
        "id", "number", "fullNumber", "type", "paymentDate", "contractorId", "contractorName", "contractorNIP", "amount", "currency",
        "cashRegisterSymbol", "cashRegisterName", "bankAccountId", "bankAccountSymbol", "bankAccountName", "bankAccountNumber", "title",
        "notes", "createdAt", "externalReference", "unsettledAmount", "source", "reconciled", "importedContractorName",
        "counterpartyAccountNumber", "settledDocuments",
    };

    [Fact]
    public async Task OnlyAVatTransferHasTheTwoNewFieldsInTheBankList()
    {
        var page = new PagedResponse<PaymentDto>
        {
            Data =
            {
                new PaymentDto { Id = 1 },
                new PaymentDto { Id = 2, VatTransferType = "main_account_side", CounterpartOperationId = 3 },
            },
            Page = 1,
            PageSize = 50,
            TotalCount = 2,
        };

        var (status, body) = await Get("/api/payments/bank", new() { Page = page });

        Assert.Equal(HttpStatusCode.OK, status);
        var operations = body.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(BankOperationFields, operations[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            new[] { "vatTransferType", "counterpartOperationId" },
            operations[1].EnumerateObject().Select(p => p.Name).Except(BankOperationFields));
        Assert.Equal(3, operations[1].GetProperty("counterpartOperationId").GetInt32());
    }

    [Fact]
    public async Task CapabilitiesListBothEndpoints()
    {
        var (_, body) = await Get("/api/documents/capabilities", new());

        Assert.Equal(
            new[] { "/api/payments/bank/vat-transfers", "/api/payments/bank/vat-account" },
            body.GetProperty("data").GetProperty("bankVatTransfers").EnumerateArray().Select(e => e.GetString()));
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> Post(string json, VatTransferWriter.Outcome? outcome, VatTransferDto? dto) =>
        Send(new() { Transfer = (outcome, dto) },
            client => client.PostAsync(Transfers, new StringContent(json, Encoding.UTF8, "application/json")));

    private Task<(HttpStatusCode Status, JsonElement Body)> Get(string path, VatSferaProxy.Results results) =>
        Send(results, client => client.GetAsync(path));

    private async Task<(HttpStatusCode Status, JsonElement Body)> Send(
        VatSferaProxy.Results results, Func<HttpClient, Task<HttpResponseMessage>> send)
    {
        var sfera = DispatchProxy.Create<ISferaService, VatSferaProxy>();
        ((VatSferaProxy)(object)sfera).Prepared = results;
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISferaService>();
            services.AddSingleton(sfera);
        }));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);

        var response = await send(client);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, document.RootElement.Clone());
    }
}

/// <summary><see cref="SferaServiceProxy"/> that answers the VAT transfer endpoints and the bank list with <see cref="Prepared"/>.</summary>
public class VatSferaProxy : SferaServiceProxy
{
    public sealed class Results
    {
        public (VatTransferWriter.Outcome? Outcome, VatTransferDto? Dto) Transfer { get; init; }
        public (VatTransferRules.Refusal? Refusal, VatAccountDto? Dto) Account { get; init; }
        public PagedResponse<PaymentDto>? Page { get; init; }
    }

    public Results Prepared { get; set; } = new();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.ReturnType switch
    {
        { } type when type == typeof(Task<(VatTransferWriter.Outcome?, VatTransferDto?)>) => Task.FromResult(Prepared.Transfer),
        { } type when type == typeof(Task<(VatTransferRules.Refusal?, VatAccountDto?)>) => Task.FromResult(Prepared.Account),
        { } type when type == typeof(Task<PagedResponse<PaymentDto>>) => Task.FromResult(Prepared.Page),
        _ => base.Invoke(targetMethod, args),
    };
}
