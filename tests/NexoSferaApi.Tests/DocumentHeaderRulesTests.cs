using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.DocumentHeaderRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>PATCH /api/documents/{id}</c> and <c>PATCH /api/warehouse-documents/{id}</c> without the SDK
/// (<see cref="DocumentHeaderRules"/>): every field that cannot be written is refused up front with its reason, a status of
/// another document type, a cancel status or one that changes stock is refused, and what Nexo did not keep is reported.
/// </summary>
public sealed class DocumentHeaderRulesTests
{
    private const int SalesInvoiceType = 64;   // TypDokumentu.DokumentSprzedazy
    private const int CustomerOrderType = 1;   // TypDokumentu.ZK

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static UpdateDocumentRequest Document(string json) => JsonSerializer.Deserialize<UpdateDocumentRequest>(json, Web)!;

    private static UpdateWarehouseDocumentRequest Warehouse(string json) =>
        JsonSerializer.Deserialize<UpdateWarehouseDocumentRequest>(json, Web)!;

    private static Rules.StatusFacts Status(
        int id,
        string name = "Bez rezerwacji",
        int types = SalesInvoiceType,
        bool cancels = false,
        bool? automatic = false,
        byte? issue = 0,
        byte? receipt = 0,
        byte? reservation = 0) =>
        new(id, name, types, cancels, automatic, issue, receipt, reservation);

    [Fact]
    public void NotesAloneAreAValidChange()
    {
        // data/iluo-numbering-20261130/notes_shop_ref_apply.py sends exactly this and reads the notes back.
        Assert.Empty(Rules.CheckRequest(Document("""{"notes":"Sklep: 2024/07/123"}""")));
    }

    [Fact]
    public void TheWrittenFieldsAreListed()
    {
        Assert.Equal(new[] { "wystawil", "odebral", "notes", "externalNumber", "saleDate", "statusId", "validateOnly" }, Rules.DocumentFields);
        Assert.Equal(new[] { "wystawil", "odebral", "notes", "externalNumber", "validateOnly" }, Rules.WarehouseFields);
    }

    [Fact]
    public void ADueDateIsRefusedWithTheEndpointsThatWriteIt()
    {
        var errors = Rules.CheckRequest(Document("""{"notes":"x","dueDate":"2024-07-31"}"""));

        var error = Assert.Single(errors);
        Assert.StartsWith("dueDate: not written by PATCH", error);
        Assert.Contains("PUT /api/documents/{id}/payment-terms", error);
        Assert.Contains("PUT /api/documents/{id}/dates", error);
    }

    [Fact]
    public void ADescriptionIsRefusedInsteadOfOverwritingTheTitle()
    {
        var error = Assert.Single(Rules.CheckRequest(Document("""{"description":"Zamówienie sklepu"}""")));
        Assert.StartsWith("description: not written: a Nexo document has no description", error);
    }

    [Fact]
    public void AnIssuingPersonIdIsRefused()
    {
        var error = Assert.Single(Rules.CheckRequest(Document("""{"wystawilaOsobaId":5}""")));
        Assert.StartsWith("wystawilaOsobaId: not written", error);
    }

    [Fact]
    public void AnUnknownFieldIsRefusedNotIgnored()
    {
        var errors = Rules.CheckRequest(Document("""{"notes":"x","title":"T","paymentMethod":"Przelew"}"""));

        Assert.Equal(2, errors.Count);
        Assert.StartsWith("paymentMethod: not applied by PATCH /api/documents/{id}", errors[0]);
        Assert.StartsWith("title: not applied by PATCH /api/documents/{id}", errors[1]);
    }

    [Fact]
    public void ARequestWithNothingToChangeIsRefused()
    {
        var error = Assert.Single(Rules.CheckRequest(Document("""{"validateOnly":true}""")));
        Assert.StartsWith("Nothing to change", error);
    }

    [Theory]
    [InlineData("""{"statusId":0}""", "statusId: must be greater than 0.")]
    [InlineData("""{"saleDate":"1999-12-31"}""", "saleDate: must be a date between 2000 and 2099.")]
    public void OutOfRangeValuesAreRefused(string json, string expected)
    {
        Assert.Equal(new[] { expected }, Rules.CheckRequest(Document(json)));
    }

    [Fact]
    public void AnEmptyStringClearsAField()
    {
        Assert.Empty(Rules.CheckRequest(Document("""{"externalNumber":""}""")));
    }

    [Fact]
    public void AWarehouseDocumentRefusesTheFieldsSdk62CannotWrite()
    {
        var errors = Rules.CheckRequest(Warehouse("""{"notes":"x","externalDocumentDate":"2024-07-01","description":"d","wystawilaOsobaId":3}"""));

        Assert.Equal(3, errors.Count);
        Assert.StartsWith("externalDocumentDate: not written", errors[0]);
        Assert.StartsWith("description: not written", errors[1]);
        Assert.StartsWith("wystawilaOsobaId: not written", errors[2]);
    }

    [Fact]
    public void AWarehouseDocumentTakesItsTextFields()
    {
        Assert.Empty(Rules.CheckRequest(Warehouse("""{"wystawil":"Jan","odebral":"Anna","notes":"","externalNumber":"WZ 7/2024"}""")));
        Assert.StartsWith("statusId: not applied by PATCH /api/warehouse-documents/{id}",
            Assert.Single(Rules.CheckRequest(Warehouse("""{"notes":"x","statusId":4}"""))));
    }

    [Fact]
    public void TheSaleDateOfAnFzGoesThroughItsGuardedEndpoint()
    {
        var error = Assert.Single(Rules.CheckSaleDate("FZ 2024/07/3", "FZ", hasSaleDate: true));
        Assert.Contains("PUT /api/documents/{id}/dates", error);

        Assert.Empty(Rules.CheckSaleDate("FS 2024/07/3", "FS", hasSaleDate: true));
        Assert.Empty(Rules.CheckSaleDate("ZK 3/2024", "ZK", hasSaleDate: true));
        Assert.StartsWith("saleDate: not written on PZ 2024/07/3", Assert.Single(Rules.CheckSaleDate("PZ 2024/07/3", "PZ", hasSaleDate: false)));
    }

    [Fact]
    public void AStatusOfTheDocumentsTypeThatChangesNothingElseIsAllowed()
    {
        var current = Status(4, "Bez rezerwacji");
        var target = Status(7, "Do wysłania");

        Assert.Empty(Rules.CheckStatus(7, target, current, SalesInvoiceType, "FS 2024/07/7"));
    }

    [Fact]
    public void TheCurrentStatusIsAllowedAsIs()
    {
        var current = Status(9, "Anulowany", cancels: true);
        Assert.Empty(Rules.CheckStatus(9, current, current, SalesInvoiceType, "FS 2024/07/7"));
    }

    [Fact]
    public void AnUnknownStatusIsRefused()
    {
        Assert.Equal(new[] { "statusId 99: no such document status." },
            Rules.CheckStatus(99, null, Status(4), SalesInvoiceType, "FS 2024/07/7"));
    }

    [Fact]
    public void AStatusOfOtherDocumentTypesIsRefused()
    {
        var orderStatus = Status(21, "Zrealizowane", types: CustomerOrderType | 2);

        var error = Assert.Single(Rules.CheckStatus(21, orderStatus, Status(4), SalesInvoiceType, "FS 2024/07/7"));
        Assert.Equal("statusId 21 'Zrealizowane': a status of other document types, not of FS 2024/07/7.", error);
    }

    [Fact]
    public void ACancelStatusIsRefused()
    {
        var cancel = Status(9, "Anulowany", cancels: true);

        var error = Assert.Single(Rules.CheckStatus(9, cancel, Status(4), SalesInvoiceType, "FS 2024/07/7"));
        Assert.Contains("cancels the document (StatusDokumentu.Uniewazniony); PATCH does not cancel documents.", error);
    }

    [Fact]
    public void ACancelledDocumentKeepsItsStatus()
    {
        var error = Assert.Single(Rules.CheckStatus(4, Status(4), Status(9, "Anulowany", cancels: true), SalesInvoiceType, "FS 2024/07/7"));
        Assert.StartsWith("statusId: FS 2024/07/7 is cancelled", error);
    }

    [Fact]
    public void AStatusThatChangesStockIsRefusedWithTheEndpointsThatDoIt()
    {
        var issuing = Status(15, "Wydany towar i wykonane usługi", automatic: true, issue: 1);

        var error = Assert.Single(Rules.CheckStatus(15, issuing, Status(4), SalesInvoiceType, "FS 2024/07/7"));
        Assert.Contains("changes what FS 2024/07/7 does to stock", error);
        Assert.Contains("issue-stock", error);
        Assert.Contains("reservations", error);

        var reserving = Status(5, "Z rezerwacją", reservation: 1);
        Assert.Single(Rules.CheckStatus(5, reserving, Status(4), SalesInvoiceType, "FS 2024/07/7"));
    }

    [Fact]
    public void AStatusIsNotCheckedBlind()
    {
        Assert.StartsWith("statusId: the document type of FS 2024/07/7 cannot be read",
            Assert.Single(Rules.CheckStatus(7, Status(7), Status(4), null, "FS 2024/07/7")));
        Assert.StartsWith("statusId: the current status of FS 2024/07/7 cannot be read",
            Assert.Single(Rules.CheckStatus(7, Status(7), null, SalesInvoiceType, "FS 2024/07/7")));
    }

    [Fact]
    public void WhatNexoKeptIsComparedFieldByField()
    {
        var requested = new Rules.HeaderValues("Jan Kowalski", null, "linia 1\r\nlinia 2 ", "", new DateTime(2024, 7, 3), 7);
        var kept = new Rules.HeaderValues("Jan Kowalski", "ktoś", "linia 1\nlinia 2", null, new DateTime(2024, 7, 3), 7);

        Assert.Empty(Rules.NotKept(requested, kept));

        var notKept = Rules.NotKept(requested, new Rules.HeaderValues("Jan", "ktoś", "linia 1\nlinia 2", "X", new DateTime(2024, 7, 4), 4));
        Assert.Equal(new[]
        {
            "wystawil: sent 'Jan Kowalski', Nexo has 'Jan'.",
            "externalNumber: sent '', Nexo has 'X'.",
            "saleDate: sent 2024-07-03, Nexo has 2024-07-04.",
            "statusId: sent 7, Nexo has 4.",
        }, notKept);
    }
}
