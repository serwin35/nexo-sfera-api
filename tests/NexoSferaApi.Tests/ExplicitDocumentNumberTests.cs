using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using InsERT.Moria.Numeracja;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using NexoSferaApi.Filters;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// A number stated outright (<c>documentNumber</c>) must be applied exactly or refused, never ignored or replaced by the
/// next free number: historical imports fill numbering gaps with the number the customer got.
/// </summary>
public sealed class ExplicitDocumentNumberTests
{
    [Fact]
    public void ReservesTheStatedNumberAndGivesItBackWhenTheDocumentIsNotSaved()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24" };

        using (var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test"))
        {
            Assert.Null(reservation.Reserve(numbering.Document, 24));
            Assert.True(reservation.IsReserved);
            Assert.Equal(24, reservation.Number);
            Assert.Equal(new[] { 24 }, numbering.Reserved);
            Assert.Equal(0, numbering.Released);
        }

        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void KeepsTheNumberOfASavedDocument()
    {
        var numbering = new FakeNumbering { PreviewNumber = "00024" };

        using (var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test"))
        {
            Assert.Null(reservation.Reserve(numbering.Document, 24));
            reservation.MarkSaved();
        }

        Assert.Equal(0, numbering.Released);
    }

    [Fact]
    public void KeepsTheNumberWhenTheSaveThrew()
    {
        // Zapisz() threw: the commit may have happened, so the number is not given back (outcome unknown).
        var numbering = new FakeNumbering { PreviewNumber = "24" };

        void SaveThatThrows()
        {
            using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");
            Assert.Null(reservation.Reserve(numbering.Document, 24));
            Assert.Null(reservation.CheckBeforeSave());
            reservation.MarkSaveAttempted();
            throw new TimeoutException("Zapisz() threw");
        }

        Assert.Throws<TimeoutException>(SaveThatThrows);
        Assert.Equal(0, numbering.Released);
    }

    [Fact]
    public void GivesTheNumberBackWhenNexoRefusedTheSave()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24" };

        using (var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test"))
        {
            Assert.Null(reservation.Reserve(numbering.Document, 24));
            reservation.MarkSaveAttempted();
            reservation.MarkNotSaved();
        }

        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void GivesTheNumberBackOnceWhenTheSaveThrewAndNoDocumentHasIt()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24" };

        using (var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test"))
        {
            Assert.Null(reservation.Reserve(numbering.Document, 24));
            Assert.Null(reservation.CheckBeforeSave());
            reservation.MarkSaveAttempted();
            Assert.True(reservation.ReleaseAfterFailedSave());
            Assert.False(reservation.ReleaseAfterFailedSave());
        }

        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void ReportsAFailedGiveBackAfterAThrowAndKeepsTheNumber()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24", ReleaseFailure = new TimeoutException("SQL timeout") };

        using (var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test"))
        {
            Assert.Null(reservation.Reserve(numbering.Document, 24));
            reservation.MarkSaveAttempted();
            Assert.False(reservation.ReleaseAfterFailedSave());
        }

        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void GivesNothingBackAfterAThrowWithoutAReservation()
    {
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");
        reservation.MarkSaveAttempted();

        Assert.False(reservation.ReleaseAfterFailedSave());
        Assert.Null(reservation.NumberBeforeSave);
    }

    [Fact]
    public void RefusesASeriesWithoutManualNumbersBeforeReserving()
    {
        var numbering = new FakeNumbering { ManualAllowed = false };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 24);

        Assert.NotNull(error);
        Assert.Contains("documentNumber 24", error);
        Assert.Contains("does not allow manual numbers", error);
        Assert.Empty(numbering.Reserved);
        Assert.False(reservation.IsReserved);
    }

    [Fact]
    public void RefusesADocumentWithoutANumberingSource()
    {
        var numbering = new FakeNumbering { HasSource = false };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 24);

        Assert.NotNull(error);
        Assert.Contains("no numbering source", error);
        Assert.Empty(numbering.Reserved);
    }

    [Fact]
    public void RefusesADocumentThatCannotTakeANumber()
    {
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(new object(), 24);

        Assert.NotNull(error);
        Assert.Contains("cannot take a stated number", error);
        Assert.False(reservation.IsReserved);
    }

    [Fact]
    public void ReportsTheNumberingRefusalOfNexo()
    {
        var numbering = new FakeNumbering { ReserveFailure = new NumeracjaException("Numer 24 jest już zajęty.") };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 24);

        Assert.NotNull(error);
        Assert.Contains("documentNumber 24", error);
        Assert.Contains("Numer 24 jest już zajęty.", error);
        Assert.False(reservation.IsReserved);
        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void HidesTheDetailsOfAnUnexpectedFailure()
    {
        var numbering = new FakeNumbering { ReserveFailure = new InvalidOperationException("internal SDK detail") };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 24);

        Assert.NotNull(error);
        Assert.Contains("could not be reserved", error);
        Assert.DoesNotContain("internal SDK detail", error);
        Assert.False(reservation.IsReserved);
        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void KeepsANumberInThePeriodOfTheIssueDate()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24", PreviewSuffix = "/06/2024" };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        Assert.Null(reservation.Reserve(numbering.Document, 24, new DateTime(2024, 6, 11)));
        Assert.True(reservation.IsReserved);
    }

    [Fact]
    public void RefusesAndReleasesANumberOutsideThePeriodOfTheIssueDate()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24", PreviewSuffix = "/06/2024" };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 24, new DateTime(2024, 7, 1));

        Assert.NotNull(error);
        Assert.Contains("2024-06", error);
        Assert.Contains("2024-07", error);
        Assert.False(reservation.IsReserved);
        Assert.Equal(1, numbering.Released);
    }

    [Theory]
    [InlineData("FS 2024/06/24", null)]
    [InlineData("FS 24/06/2024", null)]
    [InlineData("FS 24/06/7", null)]
    [InlineData("FS 2024/07/24", "2024-07")]
    [InlineData("FS 2025/06/24", "2025-06")]
    [InlineData("PA 24/05/000031", "2024-05")]
    [InlineData("FS 24", null)]
    [InlineData("FS 1234/06/2024", null)]
    [InlineData("FS 1234/07/2024", "2024-07")]
    [InlineData("FS 2024/06/2024", null)]
    [InlineData("FS 24/2025", "2025")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ComparesThePeriodOfTheNumberWithTheIssueDate(string? preview, string? reportedPeriod)
    {
        var error = ExplicitDocumentNumber.PeriodMismatch(preview, new DateTime(2024, 6, 11));

        if (reportedPeriod == null)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.NotNull(error);
            Assert.Contains($"belongs to {reportedPeriod}", error);
        }
    }

    [Theory]
    [InlineData("{\"documentNumber\":24}", true)]
    [InlineData("{\"type\":1,\"DocumentNumber\":24}", true)]
    [InlineData("{\"relatedDocumentNumber\":\"FZ 1/2024\"}", false)]
    [InlineData("{\"items\":[{\"documentNumber\":1}]}", false)]
    [InlineData("[{\"documentNumber\":1}]", false)]
    [InlineData("{\"documentNumber\": 24", false)]
    [InlineData("{\"type\":1}", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void FindsATopLevelDocumentNumberOnly(string? body, bool expected)
    {
        Assert.Equal(expected, DocumentNumberFieldFilter.HasDocumentNumberField(body));
    }

    [Fact]
    public void RefusesAndReleasesWhenNexoWarnsAboutTheReservation()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24", Warnings = "Numer zaburza chronologię." };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 24);

        Assert.NotNull(error);
        Assert.Contains("Numer zaburza chronologię.", error);
        Assert.False(reservation.IsReserved);
        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void RefusesAndReleasesWhenNexoReservedAnotherNumber()
    {
        var numbering = new FakeNumbering { PreviewNumber = "29" };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 24);

        Assert.NotNull(error);
        Assert.Contains("instead", error);
        Assert.Contains("29", error);
        Assert.False(reservation.IsReserved);
        Assert.Equal(1, numbering.Released);
    }

    [Theory]
    [InlineData("24", 24)]
    [InlineData("00024", 24)]
    [InlineData(" 7 ", 7)]
    [InlineData("24a", null)]
    [InlineData("-24", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ReadsTheDigitsOfThePreviewNumber(string? text, int? expected)
    {
        Assert.Equal(expected, ExplicitDocumentNumber.ParseNumber(text));
    }

    [Fact]
    public void ReservesTheNumberWithItsExtension()
    {
        // Production: FS 2025/03/2 is a DMs invoice; with the extension IT number 2 has its own counter.
        var numbering = new FakeNumbering
        {
            PreviewPrefix = "FS 2025/03/", PreviewNumber = "2", PreviewExtension = "IT", PreviewSuffix = string.Empty
        };

        using (var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test"))
        {
            Assert.Null(reservation.Reserve(numbering.Document, 2, new DateTime(2025, 3, 7), "IT"));
            Assert.Equal(2, reservation.Number);
            Assert.Equal("IT", reservation.Extension);
            Assert.Null(reservation.CheckBeforeSave());
        }

        Assert.Equal(new[] { 2 }, numbering.Reserved);
        Assert.Equal(new[] { "IT" }, numbering.ReservedExtensions);
        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void RefusesAnExtensionTheSeriesDoesNotAllowBeforeReserving()
    {
        var numbering = new FakeNumbering { ExtensionAllowed = false };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 2, null, "IT");

        Assert.Equal("documentNumber 2/IT: the numbering of this series does not allow a number extension " +
                     "(allow extending numbers for the document type in Nexo, or leave documentNumberExtension out)", error);
        Assert.Empty(numbering.Reserved);
        Assert.False(reservation.IsReserved);
    }

    [Theory]
    [InlineData("it")]
    [InlineData("I/T")]
    [InlineData(" IT")]
    [InlineData("ITXYZ")]
    [InlineData("")]
    public void NeverReservesAnExtensionNexoWouldNotKeepAsSent(string extension)
    {
        var numbering = new FakeNumbering();
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        Assert.NotNull(reservation.Reserve(numbering.Document, 2, null, extension));
        Assert.Empty(numbering.Reserved);
    }

    [Fact]
    public void RefusesAndReleasesANumberReservedWithoutTheExtension()
    {
        var numbering = new FakeNumbering { PreviewNumber = "2", PreviewExtension = string.Empty };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        var error = reservation.Reserve(numbering.Document, 2, null, "IT");

        Assert.Equal("documentNumber 2/IT: Nexo shows FS 2/06/2024, not the extension /IT", error);
        Assert.False(reservation.IsReserved);
        Assert.Equal(1, numbering.Released);
    }

    [Fact]
    public void RefusesTheSaveWhenTheExtensionIsGoneBeforeIt()
    {
        var numbering = new FakeNumbering { PreviewNumber = "2", PreviewExtension = "IT" };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");
        Assert.Null(reservation.Reserve(numbering.Document, 2, null, "IT"));

        numbering.PreviewExtension = string.Empty;

        Assert.Equal("documentNumber 2/IT: Nexo shows FS 2/06/2024, not the extension /IT before the save; nothing saved",
            reservation.CheckBeforeSave());
    }

    [Fact]
    public void ChecksNothingBeforeTheSaveWithoutAStatedNumber()
    {
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        Assert.Null(reservation.CheckBeforeSave());
    }

    [Fact]
    public void AStatedNumberWithoutAnExtensionIsReservedAsBefore()
    {
        var numbering = new FakeNumbering { PreviewNumber = "24" };
        using var reservation = new ExplicitDocumentNumber(NullLogger.Instance, "test");

        Assert.Null(reservation.Reserve(numbering.Document, 24));
        Assert.Null(reservation.Extension);
        Assert.Empty(numbering.ReservedExtensions);
        Assert.Null(reservation.CheckBeforeSave());
    }

    /// <summary>State behind fake <see cref="IObiektNumerowany"/> and <see cref="IZrodloNumerow"/> proxies.</summary>
    private sealed class FakeNumbering
    {
        public bool HasSource { get; init; } = true;
        public bool ManualAllowed { get; init; } = true;
        public Exception? ReserveFailure { get; init; }
        public string? Warnings { get; init; }
        public bool ExtensionAllowed { get; init; } = true;
        public string PreviewPrefix { get; init; } = "FS ";
        public string PreviewNumber { get; init; } = "24";
        public string PreviewExtension { get; set; } = string.Empty;
        public string PreviewSuffix { get; init; } = "/06/2024";
        public List<int> Reserved { get; } = new();
        public List<string> ReservedExtensions { get; } = new();
        public int Released { get; set; }
        public Exception? ReleaseFailure { get; init; }

        public IObiektNumerowany Document
        {
            get
            {
                var document = DispatchProxy.Create<IObiektNumerowany, NumberedDocumentProxy>();
                ((NumberedDocumentProxy)(object)document).State = this;
                return document;
            }
        }

        public IZrodloNumerow Source
        {
            get
            {
                var source = DispatchProxy.Create<IZrodloNumerow, NumberSourceProxy>();
                ((NumberSourceProxy)(object)source).State = this;
                return source;
            }
        }
    }

    public class NumberedDocumentProxy : DispatchProxy
    {
        internal object? State { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var state = (FakeNumbering)State!;
            switch (targetMethod?.Name)
            {
                case "get_ZrodloNumerowRezerwujace":
                    return state.HasSource ? state.Source : null;
                case "ZarezerwujNumer" when args is { Length: 1 }:
                    if (state.ReserveFailure != null) throw state.ReserveFailure;
                    state.Reserved.Add((int)args[0]!);
                    return null;
                case "ZarezerwujNumer" when args is { Length: 2 }:
                    if (state.ReserveFailure != null) throw state.ReserveFailure;
                    state.Reserved.Add((int)args[0]!);
                    state.ReservedExtensions.Add((string)args[1]!);
                    return null;
                case "SprawdzOstrzezeniaRezerwacji":
                    return state.Warnings;
                case "PodajPodgladNumeru":
                    return new PodgladNumeru(state.PreviewPrefix, state.PreviewNumber, '/', state.PreviewExtension, state.PreviewSuffix);
                case "ZwolnijNumer":
                    state.Released++;
                    if (state.ReleaseFailure != null) throw state.ReleaseFailure;
                    return null;
                default:
                    throw new NotSupportedException($"Unexpected call {targetMethod?.Name}");
            }
        }
    }

    public class NumberSourceProxy : DispatchProxy
    {
        internal object? State { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var state = (FakeNumbering)State!;
            return targetMethod?.Name switch
            {
                "get_MoznaNadacNumerRecznie" => state.ManualAllowed,
                "get_MoznaRozszerzycNumer" => state.ExtensionAllowed,
                _ => throw new NotSupportedException($"Unexpected call {targetMethod?.Name}")
            };
        }
    }
}

/// <summary>
/// HTTP contract of <c>documentNumber</c>: endpoints that cannot apply it refuse it, and clients can ask which apply it.
/// None of these requests reaches the SDK.
/// </summary>
public sealed class ExplicitDocumentNumberContractTests(NexoApiFactory factory) : IClassFixture<NexoApiFactory>
{
    private const string ItemsJson = "\"items\":[{\"productSymbol\":\"TEST\",\"quantity\":1}]";

    private readonly HttpClient _client = CreateAuthenticatedClient(factory);

    [Fact]
    public async Task CapabilitiesListTheEndpointsThatApplyAStatedNumber()
    {
        var response = await _client.GetAsync("/api/documents/capabilities");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(json);
        var endpoints = document.RootElement.GetProperty("data").GetProperty("explicitDocumentNumber")
            .EnumerateArray().Select(element => element.GetString()).ToArray();
        Assert.Equal(new[] { "sales-invoice", "receipt" }, endpoints);
    }

    [Theory]
    [InlineData("/api/documents/customer-order")]
    [InlineData("/api/documents/purchase-invoice")]
    [InlineData("/api/documents/vat-margin-invoice")]
    [InlineData("/api/documents/sales-invoice-correction")]
    [InlineData("/api/warehouse-documents/pz")]
    public async Task EndpointsThatCannotApplyAStatedNumberRefuseIt(string path)
    {
        var response = await PostAsync(path, "{\"type\":1,\"documentNumber\":24,\"issueDate\":\"2024-06-11\"," + ItemsJson + "}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("documentNumber is supported only by", json);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice", "{\"type\":1,\"documentNumber\":24," + ItemsJson + "}")]
    [InlineData("/api/documents/receipt", "{\"type\":0,\"documentNumber\":24," + ItemsJson + "}")]
    public async Task AStatedNumberNeedsTheIssueDate(string path, string body)
    {
        var response = await PostAsync(path, body);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("documentNumber needs issueDate", json);
    }

    [Theory]
    [InlineData("/api/documents/sales-invoice", "{\"type\":1,\"documentNumber\":0,\"issueDate\":\"2024-06-11\"," + ItemsJson + "}")]
    [InlineData("/api/documents/receipt", "{\"type\":0,\"documentNumber\":-3,\"issueDate\":\"2024-06-11\"," + ItemsJson + "}")]
    public async Task AStatedNumberMustBePositive(string path, string body)
    {
        var response = await PostAsync(path, body);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("DocumentNumber", json, StringComparison.OrdinalIgnoreCase);
    }

    private Task<HttpResponseMessage> PostAsync(string path, string json)
    {
        return _client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
    }

    private static HttpClient CreateAuthenticatedClient(NexoApiFactory factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NexoApiFactory.ApiKey);
        return client;
    }
}
