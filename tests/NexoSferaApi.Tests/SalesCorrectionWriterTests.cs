using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A correction of an existing FS or PA corrects named positions of that document, all or nothing; a field the bridge
/// cannot apply is refused with its name.
/// </summary>
public sealed class SalesCorrectionWriterTests
{
    private static readonly SalesCorrectionWriter.OriginalLine Boots = new(74166, 1m, "RBPUDBS01375_43");
    private static readonly SalesCorrectionWriter.OriginalLine Patches = new(74167, 4m, "DMSUDKS00023_01GL");

    private static CreateCorrectionRequest Request(params CreateCorrectionItemRequest[] items) => new()
    {
        OriginalDocumentId = 1001,
        IssueDate = new DateTime(2024, 10, 16),
        Items = items.ToList(),
    };

    private static CreateCorrectionItemRequest Line(int? position, decimal change, string? symbol = null) => new()
    {
        OriginalPositionId = position,
        QuantityCorrection = change,
        ProductSymbol = symbol,
    };

    [Fact]
    public void AFullReturnTakesThePositionToZero()
    {
        var (plan, errors) = SalesCorrectionWriter.Plan(new[] { Boots, Patches }, new[] { Line(74166, -1m, "RBPUDBS01375_43") });

        Assert.Empty(errors);
        Assert.Equal(new[] { new SalesCorrectionWriter.PlannedLine(74166, 0m) }, plan);
    }

    [Fact]
    public void APartialReturnKeepsTheRest()
    {
        var (plan, errors) = SalesCorrectionWriter.Plan(new[] { Boots, Patches }, new[] { Line(74167, -3m) });

        Assert.Empty(errors);
        Assert.Equal(1m, Assert.Single(plan).QuantityAfter);
    }

    [Fact]
    public void ALineMustNameAPositionOfTheCorrectedDocument()
    {
        var (plan, errors) = SalesCorrectionWriter.Plan(new[] { Boots }, new[] { Line(99999, -1m) });

        Assert.Empty(plan);
        Assert.Contains("99999 is not a position of the corrected document", Assert.Single(errors));
    }

    [Fact]
    public void AStatedProductMustBeTheProductOfThePosition()
    {
        var (_, errors) = SalesCorrectionWriter.Plan(new[] { Boots }, new[] { Line(74166, -1m, "RBPUDBS01375_44") });

        Assert.Contains("differs from position 74166 (RBPUDBS01375_43)", Assert.Single(errors));
    }

    [Fact]
    public void AQuantityCannotGoBelowZero()
    {
        var (_, errors) = SalesCorrectionWriter.Plan(new[] { Boots }, new[] { Line(74166, -2m) });

        Assert.Contains("goes below zero", Assert.Single(errors));
    }

    [Fact]
    public void TheRequestNeedsLinesThatNamePositionsOnce()
    {
        Assert.Contains("at least one corrected line", Assert.Single(SalesCorrectionWriter.CheckRequest(Request())));

        var errors = SalesCorrectionWriter.CheckRequest(Request(Line(null, -1m), Line(74166, -1m), Line(74166, -1m), Line(74167, 0m)));

        Assert.Contains(errors, e => e.Contains("items[0].originalPositionId is required"));
        Assert.Contains(errors, e => e.Contains("items[2].originalPositionId 74166 is corrected twice"));
        Assert.Contains(errors, e => e.Contains("items[3].quantityCorrection is 0"));
    }

    [Fact]
    public void FieldsThisPathCannotApplyAreRefusedByName()
    {
        var request = Request(new CreateCorrectionItemRequest
        {
            OriginalPositionId = 74166, QuantityCorrection = -1m, PriceNetCorrection = 10m, Unit = "kpl", ItemCorrectionReason = "zwrot",
        });
        request.CorrectionReason = "Zwrot towaru";

        var errors = SalesCorrectionWriter.CheckRequest(request);

        Assert.Contains(errors, e => e.StartsWith("correctionReason"));
        Assert.Contains(errors, e => e.StartsWith("items[0].priceNetCorrection"));
        Assert.Contains(errors, e => e.StartsWith("items[0].unit"));
        Assert.Contains(errors, e => e.StartsWith("items[0].itemCorrectionReason"));
    }

    [Fact]
    public void AValidRequestPassesTheChecks()
    {
        Assert.Empty(SalesCorrectionWriter.CheckRequest(Request(Line(74166, -1m), Line(74167, -4m))));
    }

    [Fact]
    public void ARequestWithoutAReasonPassesModelValidation()
    {
        // Model validation runs before the action: a required reason refused every correction of an existing document,
        // since that path refuses a non-empty reason (found on the deployed bridge, 2026-11-19).
        var request = Request(Line(74166, -1m));
        var results = new List<System.ComponentModel.DataAnnotations.ValidationResult>();

        var valid = System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
            request, new System.ComponentModel.DataAnnotations.ValidationContext(request), results, validateAllProperties: true);

        Assert.True(valid, string.Join("; ", results.Select(r => r.ErrorMessage)));
        Assert.Empty(SalesCorrectionWriter.CheckRequest(request));
    }

    [Theory]
    [InlineData(typeof(CreateCorrectionRequest))]
    [InlineData(typeof(CreateCorrectionItemRequest))]
    public void EveryOptionalReferencePropertyIsNullable(Type model)
    {
        // MVC treats a non-nullable reference property as [Required] (Nullable is enabled), which DataAnnotations'
        // Validator does not: `string CorrectionReason = string.Empty` would pass the test above and still refuse every
        // typed correction with "The CorrectionReason field is required" (found on the deployed bridge, 2026-11-19).
        var context = new NullabilityInfoContext();
        var notNullable = model.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => !p.PropertyType.IsValueType && p.Name != nameof(CreateCorrectionRequest.Items))
            .Where(p => context.Create(p) is var info &&
                        (info.ReadState != NullabilityState.Nullable || info.WriteState != NullabilityState.Nullable))
            .Select(p => p.Name)
            .ToList();

        Assert.Empty(notNullable);
    }

    [Fact]
    public void FieldsTheCorrectedDocumentSetsAreRefusedByName()
    {
        var request = Request(Line(74166, -1m));
        request.OriginalDocumentNumber = "PA 2024/06/10";
        request.CustomerId = 7;
        request.CustomerNIP = "9512473321";
        request.WarehouseSymbol = "MG";
        request.ReserveNumber = true;

        var errors = SalesCorrectionWriter.CheckRequest(request);

        foreach (var field in new[] { "originalDocumentNumber", "customerId", "customerNIP", "warehouseSymbol", "reserveNumber" })
        {
            Assert.Contains(errors, e => e.StartsWith(field + ":"));
        }

        Assert.Equal(5, errors.Count);
    }

    [Fact]
    public void AStatedProductIdMustBeTheProductOfThePosition()
    {
        var boots = Boots with { ProductId = 501 };
        var line = new CreateCorrectionItemRequest { OriginalPositionId = 74166, QuantityCorrection = -1m, ProductId = 502 };

        var (plan, errors) = SalesCorrectionWriter.Plan(new[] { boots }, new[] { line });

        Assert.Empty(plan);
        Assert.Contains("items[0].productId 502 differs from position 74166 (product 501)", Assert.Single(errors));

        line.ProductId = 501;
        Assert.Empty(SalesCorrectionWriter.Plan(new[] { boots }, new[] { line }).Errors);
    }

    [Fact]
    public void AStatedProductIdCannotMatchAPositionWithoutAProduct()
    {
        var line = new CreateCorrectionItemRequest { OriginalPositionId = 74166, QuantityCorrection = -1m, ProductId = 501 };

        var (_, errors) = SalesCorrectionWriter.Plan(new[] { Boots }, new[] { line });

        Assert.Contains("(no product)", Assert.Single(errors));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("Zwrot towaru", false)]
    public void TheOldPathStillNeedsAReason(string? reason, bool refused)
    {
        var request = new CreateCorrectionRequest { CorrectionReason = reason, Items = { Line(null, -1m, "SYM") } };

        Assert.Equal(refused ? SalesCorrectionWriter.ReasonRequired : null, SalesCorrectionWriter.MissingReason(request));
    }

    [Theory]
    [InlineData(SalesCorrectionWriter.Kind.InvoiceCorrection, "FS")]
    [InlineData(SalesCorrectionWriter.Kind.ReceiptReturn, "PA")]
    public void EachKindCorrectsItsOwnDocumentType(SalesCorrectionWriter.Kind kind, string symbol)
    {
        Assert.Equal(symbol, SalesCorrectionWriter.CorrectedSymbol(kind));
    }

    [Fact]
    public void ARefundGoesBackByTheFormTheReceiptWasPaidWith()
    {
        // ZPA 24/06/000001 returns PA 2024/04/30, paid by Przelewy24 / PayNow (100001).
        Assert.Equal((100001, (string?)null), SalesCorrectionWriter.RefundForm(new[] { 100001 }, null));
        Assert.Equal((100001, (string?)null), SalesCorrectionWriter.RefundForm(new[] { 100001, 100001 }, null));
    }

    [Fact]
    public void AStatedRefundFormWins()
    {
        Assert.Equal((1, (string?)null), SalesCorrectionWriter.RefundForm(new[] { 100001 }, 1));
    }

    [Theory]
    [InlineData(new int[0], "no payment form")]
    [InlineData(new[] { 1, 100001 }, "2 payment forms")]
    public void WithoutOneFormTheRefundFormMustBeStated(int[] forms, string reason)
    {
        var (formId, error) = SalesCorrectionWriter.RefundForm(forms, null);

        Assert.Null(formId);
        Assert.Contains(reason, error);
        Assert.StartsWith("refundPaymentMethodId:", error);
    }

    [Theory]
    [InlineData(199.73, 199.73, true)]
    [InlineData(-199.73, 199.73, true)]
    [InlineData(199.73, -199.73, true)]
    [InlineData(0, 199.73, false)]
    [InlineData(100, 199.73, false)]
    [InlineData(0, 0, false)]
    public void TheRefundMustCoverTheAmountToRefund(double paid, double toRefund, bool covered)
    {
        var mismatch = SalesCorrectionWriter.RefundMismatch((decimal)paid, (decimal)toRefund);

        Assert.Equal(covered, mismatch == null);
    }

    // ILUO ZPA 24/08/000003 returns one of three positions of PA 24/07/000024 (INSERT positions 148349-148351).
    private static readonly SalesCorrectionWriter.PlannedLine VestBack = new(148350, 0m);

    [Fact]
    public void APositionTheRequestDidNotNameMustNotChange()
    {
        // ZW 2024/08/3 as Nexo saved it: the whole receipt returned.
        var wholeReceipt = new[]
        {
            new SalesCorrectionWriter.CorrectionLine(148349, 1m, 0m),
            new SalesCorrectionWriter.CorrectionLine(148350, 1m, 0m),
            new SalesCorrectionWriter.CorrectionLine(148351, 1m, 0m),
        };

        var errors = SalesCorrectionWriter.LineErrors(new[] { VestBack }, wholeReceipt);

        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.StartsWith("position 148349: not in the request") && e.Contains("from 1 to 0"));
        Assert.Contains(errors, e => e.StartsWith("position 148351: not in the request"));
    }

    [Fact]
    public void OnlyThePlannedPositionChanges()
    {
        var unchangedListed = new[]
        {
            new SalesCorrectionWriter.CorrectionLine(148349, 1m, 1.000000m),
            new SalesCorrectionWriter.CorrectionLine(148350, 1m, 0m),
            new SalesCorrectionWriter.CorrectionLine(148351, 1m, 1m),
        };

        Assert.Empty(SalesCorrectionWriter.LineErrors(new[] { VestBack }, unchangedListed));
        Assert.Empty(SalesCorrectionWriter.LineErrors(new[] { VestBack }, new[] { new SalesCorrectionWriter.CorrectionLine(148350, 1m, 0m) }));
    }

    [Fact]
    public void AHeldLineEndsAtTheRequestedQuantityElseUnchanged()
    {
        var planned = new Dictionary<int, decimal> { [148350] = 0m };

        Assert.Equal(0m, SalesCorrectionWriter.TargetQuantity(148350, 1m, planned));
        Assert.Equal(1m, SalesCorrectionWriter.TargetQuantity(148349, 1m, planned));
        Assert.Equal(2.5m, SalesCorrectionWriter.TargetQuantity(null, 2.5m, planned));
    }

    [Fact]
    public void APlannedPositionMustBeHeldAtItsQuantity()
    {
        Assert.Contains(SalesCorrectionWriter.LineErrors(new[] { VestBack }, Array.Empty<SalesCorrectionWriter.CorrectionLine>()),
            e => e == "position 148350: Nexo holds no correction line for it");
        Assert.Contains(SalesCorrectionWriter.LineErrors(new[] { VestBack }, new[] { new SalesCorrectionWriter.CorrectionLine(148350, 1m, 1m) }),
            e => e.Contains("Nexo has 1 after the correction, the request 0"));
        Assert.Contains(SalesCorrectionWriter.LineErrors(new[] { VestBack }, new[]
            {
                new SalesCorrectionWriter.CorrectionLine(148350, 1m, 0m),
                new SalesCorrectionWriter.CorrectionLine(148350, 1m, 0m),
            }),
            e => e.Contains("2 correction lines"));
        Assert.Contains(SalesCorrectionWriter.LineErrors(new[] { VestBack }, new[]
            {
                new SalesCorrectionWriter.CorrectionLine(148350, 1m, 0m),
                new SalesCorrectionWriter.CorrectionLine(null, 1m, 1m),
            }),
            e => e.Contains("names no corrected position"));
    }

    [Fact]
    public void EveryDateMustStayOnTheStatedDay()
    {
        var day = new DateTime(2024, 6, 17);

        Assert.Empty(SalesCorrectionWriter.DateErrors(day, day, day.AddHours(11), day));
        Assert.Contains(SalesCorrectionWriter.DateErrors(day, day, new DateTime(2026, 12, 4), day), e => e.Contains("entry date to 2026-12-04"));
        Assert.Contains(SalesCorrectionWriter.DateErrors(day, null, day, day), e => e.Contains("issue date"));
        Assert.Contains(SalesCorrectionWriter.DateErrors(day, day, day, new DateTime(2024, 4, 18)), e => e.Contains("warehouse date to 2024-04-18"));
    }

    [Fact]
    public void AnInvoiceCorrectionRefusesARefundForm()
    {
        var request = Request(Line(Boots.Id, -1m));
        request.RefundPaymentMethodId = 1;

        Assert.Contains(SalesCorrectionWriter.CheckRequest(request, SalesCorrectionWriter.Kind.InvoiceCorrection),
            e => e.StartsWith("refundPaymentMethodId:"));
        Assert.Empty(SalesCorrectionWriter.CheckRequest(request, SalesCorrectionWriter.Kind.ReceiptReturn));
    }
}

/// <summary>The request checks of a correction of an existing document run before the SDK is touched.</summary>
public sealed class SalesCorrectionContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private readonly HttpClient _client = CreateAuthenticatedClient(factory);

    [Theory]
    [InlineData("/api/documents/sales-invoice-correction")]
    [InlineData("/api/documents/receipt-return")]
    public async Task ALineWithoutAPositionIsRefusedWithItsName(string path)
    {
        var response = await _client.PostAsync(path, Json(
            "{\"originalDocumentId\":1001,\"issueDate\":\"2024-10-16\",\"items\":[{\"productSymbol\":\"SYM\",\"quantityCorrection\":-1}]}"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("items[0].originalPositionId is required", body);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice-correction")]
    [InlineData("/api/documents/receipt-return")]
    [InlineData("/api/documents/purchase-invoice-correction")]
    public async Task ADryRunWithoutAnOriginalDocumentIsRefusedNotSaved(string path)
    {
        // The paths without an original document have no dry run; ignoring the flag would save the correction.
        var response = await _client.PostAsync(path, Json(
            "{\"dryRun\":true,\"correctionReason\":\"zwrot\",\"items\":[{\"productSymbol\":\"SYM\",\"quantityCorrection\":-1}]}"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("dryRun: applies to a correction of an existing document", body);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice-correction")]
    [InlineData("/api/documents/receipt-return")]
    [InlineData("/api/documents/purchase-invoice-correction")]
    public async Task WithoutAnOriginalDocumentTheReasonIsStillRequired(string path)
    {
        // The contract before #67: the old dynamic path refuses a correction without a reason before Nexo sees it.
        var response = await _client.PostAsync(path, Json(
            "{\"correctionReason\":\"  \",\"items\":[{\"productSymbol\":\"SYM\",\"quantityCorrection\":-1}]}"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(SalesCorrectionWriter.ReasonRequired, body);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice-correction")]
    [InlineData("/api/documents/receipt-return")]
    public async Task APriceCorrectionIsRefusedNotIgnored(string path)
    {
        var response = await _client.PostAsync(path, Json(
            "{\"originalDocumentId\":1001,\"items\":[{\"originalPositionId\":7,\"quantityCorrection\":-1,\"priceNetCorrection\":5}]}"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("priceNetCorrection", body);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static HttpClient CreateAuthenticatedClient(NexoApiFactory factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }

    private static readonly SalesCorrectionWriter.OriginalPayment DeferredTransfer = new(2, true);

    [Fact]
    public void AnInvoiceCorrectionWithoutPaymentsDefersTheRefundByTheInvoicesForm()
    {
        // KFS 24/10/000001 of FS 2024/01/9: Przelew (2), deferred, 2500.00 back, Nexo added no payment.
        var (formId, error) = SalesCorrectionWriter.InvoiceRefundForm(-2500m, 0m, new[] { DeferredTransfer });

        Assert.Null(error);
        Assert.Equal(2, formId);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-2500, -2500)]
    [InlineData(-2500, 2500)]
    public void ACorrectionNexoAlreadyCoversNeedsNoRefund(double toRefund, double paid)
    {
        var (formId, error) = SalesCorrectionWriter.InvoiceRefundForm((decimal)toRefund, (decimal)paid, new[] { DeferredTransfer });

        Assert.Null(error);
        Assert.Null(formId);
    }

    [Fact]
    public void APartlyCoveredRefundIsRefusedNotCompleted()
    {
        var (formId, error) = SalesCorrectionWriter.InvoiceRefundForm(-2500m, -1000m, new[] { DeferredTransfer });

        Assert.Null(formId);
        Assert.StartsWith("refund: Nexo set payments of 1000", error);
        Assert.EndsWith("not completed by the bridge", error);
    }

    [Fact]
    public void AnInvoicePaidAtOnceOrByTwoFormsIsRefused()
    {
        var atOnce = SalesCorrectionWriter.InvoiceRefundForm(-2500m, 0m, new[] { new SalesCorrectionWriter.OriginalPayment(1, false) });
        var twoForms = SalesCorrectionWriter.InvoiceRefundForm(-2500m, 0m,
            new[] { DeferredTransfer, new SalesCorrectionWriter.OriginalPayment(5, true) });
        var none = SalesCorrectionWriter.InvoiceRefundForm(-2500m, 0m, Array.Empty<SalesCorrectionWriter.OriginalPayment>());

        Assert.Null(atOnce.FormId);
        Assert.Contains("not paid by a deferred payment", atOnce.Error);
        Assert.Equal("refund: the corrected invoice has 2 payment forms; the refund's cannot be chosen", twoForms.Error);
        Assert.Equal("refund: the corrected invoice has 0 payment forms; the refund's cannot be chosen", none.Error);
    }
}
