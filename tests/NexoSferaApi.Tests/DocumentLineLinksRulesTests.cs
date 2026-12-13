using System.Text.Json;
using InsERT.Moria.Dokumenty.Logistyka;
using NexoSferaApi.Models.Dto;
using Xunit;
using Rules = NexoSferaApi.Helpers.DocumentLineLinksRules;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>GET /api/documents/{id}/line-links</c> shapes the rows read in SQL into one answer per line: what it realizes and
/// what realizes it, its warehouse ↔ commercial pair, its corrections and the deliveries it brought in or took from. A
/// linked document in a branch the key was not granted keeps its link but not its id or number.
/// </summary>
public sealed class DocumentLineLinksRulesTests
{
    private static readonly string[] NoBranches = Array.Empty<string>();
    private static readonly string[] OnlyDms = { "DMs" };

    /// <summary>PZ MG/2024/08/31 (seed 2): line 4 is 4 × MBCUDRH02960_10 at 99.44, invoiced by FZ 2024/08/28.</summary>
    private static readonly Rules.DocumentFacts Receipt = new(31, "PZ", "PZ MG/2024/08/31", "DMs", 4);

    private static readonly Rules.LineRef InvoiceLine = new(9104, 2828, "FZ", "FZ 2024/08/28", "DMs");

    private static Rules.LineFacts Line(int id, int number, decimal quantity = 4m, bool receives = true) =>
        new(id, number, 500 + number, $"MBCUDRH0296{number}_10", "KONG PRO", quantity, quantity, "szt.", null, null, receives);

    private static Rules.PageFacts Page(
        IReadOnlyList<Rules.LineFacts> lines,
        Rules.DocumentFacts? document = null,
        IReadOnlyList<Rules.RealizationFacts>? realizes = null,
        IReadOnlyList<Rules.RealizationFacts>? realizedBy = null,
        IReadOnlyList<Rules.CorrectionFacts>? corrections = null,
        IReadOnlyList<Rules.CorrectedFacts>? corrected = null,
        IReadOnlyList<Rules.DeliveryInFacts>? deliveriesIn = null,
        IReadOnlyList<Rules.DeliveryTakenFacts>? deliveriesTaken = null) =>
        new(document ?? Receipt,
            lines,
            realizes ?? Array.Empty<Rules.RealizationFacts>(),
            realizedBy ?? Array.Empty<Rules.RealizationFacts>(),
            corrections ?? Array.Empty<Rules.CorrectionFacts>(),
            corrected ?? Array.Empty<Rules.CorrectedFacts>(),
            deliveriesIn ?? Array.Empty<Rules.DeliveryInFacts>(),
            deliveriesTaken ?? Array.Empty<Rules.DeliveryTakenFacts>());

    [Fact]
    public void ADefaultRequestIsValid()
    {
        Assert.Empty(Rules.CheckRequest(null, 1, Rules.DefaultPageSize));
        Assert.Empty(Rules.CheckRequest(9004, 1, Rules.MaxPageSize));
    }

    [Theory]
    [InlineData(0, 1, 100, "lineId must be a positive line id (PozycjaDokumentu.Id)")]
    [InlineData(-4, 1, 100, "lineId must be a positive line id (PozycjaDokumentu.Id)")]
    [InlineData(null, 0, 100, "page must be at least 1")]
    [InlineData(null, 1, 0, "pageSize must be between 1 and 500")]
    [InlineData(null, 1, 501, "pageSize must be between 1 and 500")]
    [InlineData(null, int.MaxValue, 500, "page is past any document's last line")]
    public void ABadRequestIsRefusedBeforeNexoIsAsked(int? lineId, int page, int pageSize, string error)
    {
        Assert.Equal(new[] { error }, Rules.CheckRequest(lineId, page, pageSize));
    }

    [Fact]
    public void EveryRealizationKindOfTheSdkHasAName()
    {
        // Compile-time bound to the SDK enum: a renamed member breaks the build, a new value reads unknown-N.
        Assert.Equal("realization", Rules.RealizationKind((byte)TypRealizacjiPozycji.Realizacja));
        Assert.Equal("loose-link", Rules.RealizationKind((byte)TypRealizacjiPozycji.LuznePowiazanie));
        Assert.Equal("advance-order-issue", Rules.RealizationKind((byte)TypRealizacjiPozycji.WydanieZamowionejZaliczka));
        Assert.Equal("kit-component", Rules.RealizationKind((byte)TypRealizacjiPozycji.SkladnikKompletu));
        Assert.Equal("realization-or-kit-component", Rules.RealizationKind((byte)TypRealizacjiPozycji.RealizacjaLubSkladnikKompletu));
        Assert.Equal("discrepancy-settlement", Rules.RealizationKind((byte)TypRealizacjiPozycji.RozliczenieRozbieznosci));
        Assert.Equal("advance-invoice-chain", Rules.RealizationKind((byte)TypRealizacjiPozycji.DolnyLancuchZaliczek));
        Assert.Equal("unknown-9", Rules.RealizationKind(9));
        Assert.Equal(0, (int)TypRealizacjiPozycji.Realizacja);
    }

    [Fact]
    public void AReferenceWithoutLineAndDocumentIsNoReference()
    {
        Assert.Null(Rules.Ref(null, null, "FZ", "FZ 1/2024", "DMs"));
        Assert.Equal(new Rules.LineRef(1, 2, "FZ", "FZ 1/2024", null), Rules.Ref(1, 2, " FZ ", "FZ 1/2024", ""));
        Assert.Equal(new Rules.LineRef(1, null, null, null, "IT"), Rules.Ref(1, null, " ", null, "IT"));
        Assert.True(Rules.Ref(1, 2, "FZ", null, "DMs", true)!.Cancelled);
        Assert.Equal(new Rules.LineRef(1, 2, "KFZ", null, null, false), Rules.Link(1, 2, " KFZ ", " ", null, false));
    }

    [Fact]
    public void ALinkInAGrantedBranchOrForAnUnlimitedKeyIsNamed()
    {
        foreach (var granted in new[] { NoBranches, OnlyDms })
        {
            var named = Rules.Redact(new DocumentLineRefDto(), InvoiceLine, granted);
            Assert.True(named.Accessible);
            Assert.Equal((int?)2828, named.DocumentId);
            Assert.Equal("FZ 2024/08/28", named.Number);
            Assert.Equal("FZ", named.Symbol);
            Assert.Equal((int?)9104, named.LineId);
        }
    }

    [Fact]
    public void ALinkToADocumentWithoutAUnitIsNamedForEveryKey()
    {
        // No unit (MiejsceWprowadzeniaId null): no branch owns it, so a limited key reads it whole, as GET /api/documents/{id}.
        var named = Rules.Redact(new DocumentLineRefDto(), InvoiceLine with { Branch = null, HasUnit = false }, OnlyDms);

        Assert.True(named.Accessible);
        Assert.Equal(InvoiceLine.DocumentId, named.DocumentId);
        Assert.Equal(InvoiceLine.Number, named.Number);
        Assert.True(Rules.Readable(Rules.Link(1, 2, "FZ", "FZ 1", null, hasUnit: false), OnlyDms));
        // A unit without a symbol is not "no unit": closed.
        Assert.False(Rules.Readable(Rules.Link(1, 2, "FZ", "FZ 1", "", hasUnit: true), OnlyDms));
        Assert.False(Rules.Readable(Rules.Link(1, 2, "FZ", "FZ 1", null), OnlyDms));
    }

    [Theory]
    [InlineData("IT")]
    [InlineData(null)]
    public void ALinkOutsideTheKeysBranchesKeepsOnlyItsTypeSymbol(string? branch)
    {
        var hidden = Rules.Redact(new DocumentLineRefDto(), InvoiceLine with { Branch = branch, Cancelled = true }, OnlyDms);

        Assert.False(hidden.Accessible);
        Assert.Null(hidden.DocumentId);
        Assert.Null(hidden.Number);
        Assert.Null(hidden.LineId);
        Assert.Equal("FZ", hidden.Symbol);
        // Whether the document is cancelled names nothing, so it stays.
        Assert.True(hidden.Cancelled);
    }

    [Fact]
    public void AnInvoicedReceiptLineNamesItsInvoiceLineAndWhatIsLeftOfItsDelivery()
    {
        // Seed 2: is PZ line 4 invoiced, by which FZ line, and has its stock left? Yes, FZ line 9104; 1 of 4 issued.
        // Nexo leaves RealizacjaPozycji.Ilosc at 0 on PZ -> FZ (#118): the FZ line's base quantity is what it covers.
        var result = Rules.Build(
            Page(
                new[] { Line(9004, 4) },
                realizedBy: new[] { new Rules.RealizationFacts(9004, InvoiceLine, 0m, true, (byte)TypRealizacjiPozycji.Realizacja, 4m) },
                deliveriesIn: new[] { new Rules.DeliveryInFacts(9004, 70004, 60004, null, new DateTime(2024, 8, 31), "MG", 4m, 1m, false, null) }),
            null, 1, 100, NoBranches);

        var line = Assert.Single(result.Lines);
        Assert.Equal(9004, line.LineId);
        Assert.Equal(4, line.LineNumber);
        Assert.Equal("MBCUDRH02964_10", line.ProductSymbol);
        Assert.Empty(line.Realizes);
        var invoice = Assert.Single(line.RealizedBy);
        Assert.Equal((2828, "FZ 2024/08/28", "FZ", 9104, 0m, 4m, "realization", true, true),
            (invoice.DocumentId!.Value, invoice.Number, invoice.Symbol, invoice.LineId!.Value, invoice.Quantity, invoice.LineBaseQuantity!.Value, invoice.Kind, invoice.Active, invoice.Accessible));
        var delivery = Assert.Single(line.DeliveriesIn);
        Assert.Equal((70004, 60004, 4m, 1m, 3m, "MG", false), (delivery.ReceiptId, delivery.LotId!.Value, delivery.Quantity, delivery.Taken, delivery.Remaining, delivery.WarehouseSymbol, delivery.IsReturn));
        Assert.Null(line.SourceLine);
        Assert.Null(line.Corrects);
    }

    [Fact]
    public void AnInvoiceLineInAnotherBranchStillShowsTheReceiptLineIsInvoiced()
    {
        // Leaving the link out would answer "not invoiced", and a migration would invoice the PZ a second time.
        var result = Rules.Build(
            Page(
                new[] { Line(9004, 4) },
                realizedBy: new[] { new Rules.RealizationFacts(9004, InvoiceLine with { Branch = "IT", Cancelled = false }, 0m, true, 0, 4m) }),
            null, 1, 100, OnlyDms);

        var invoice = Assert.Single(Assert.Single(result.Lines).RealizedBy);
        Assert.False(invoice.Accessible);
        Assert.Equal(("FZ", "realization", true, false), (invoice.Symbol, invoice.Kind, invoice.Active, invoice.Cancelled!.Value));
        Assert.Equal(0m, invoice.Quantity);
        Assert.Null(invoice.LineBaseQuantity);
        Assert.Null(invoice.DocumentId);
        Assert.Null(invoice.Number);
        Assert.Null(invoice.LineId);
    }

    [Fact]
    public void AnInactiveRealizationIsReportedAsInactive()
    {
        var result = Rules.Build(
            Page(new[] { Line(9004, 4) }, realizedBy: new[] { new Rules.RealizationFacts(9004, InvoiceLine, 4m, false, 1) }),
            null, 1, 100, NoBranches);

        var record = Assert.Single(Assert.Single(result.Lines).RealizedBy);
        Assert.False(record.Active);
        Assert.Equal("loose-link", record.Kind);
    }

    [Fact]
    public void EachRowGoesToItsOwnLineAndTheLinesComeInLineNumberOrder()
    {
        var other = new Rules.LineRef(9200, 2900, "ZD", "ZD 5/2024", "DMs");
        var result = Rules.Build(
            Page(
                new[] { Line(9003, 3), Line(9001, 1), Line(9002, 2) },
                realizes: new[]
                {
                    new Rules.RealizationFacts(9002, other with { LineId = 9202 }, 2m, true, 0),
                    new Rules.RealizationFacts(9001, other with { LineId = 9201 }, 1m, true, 0),
                    new Rules.RealizationFacts(9002, other with { DocumentId = 2800, LineId = 9100 }, 2m, true, 0),
                }),
            null, 1, 100, NoBranches);

        Assert.Equal(new[] { 9001, 9002, 9003 }, result.Lines.Select(l => l.LineId));
        Assert.Equal(new int?[] { 9201 }, result.Lines[0].Realizes.Select(r => r.LineId));
        // By document, then line: the ZD with the lower id first.
        Assert.Equal(new int?[] { 9100, 9202 }, result.Lines[1].Realizes.Select(r => r.LineId));
        Assert.Empty(result.Lines[2].Realizes);
    }

    [Fact]
    public void AnIssueLineNamesTheDeliveriesItTookAndTheReceiptLinesThatBroughtThemIn()
    {
        // WZ line 9301 issued 3 pcs: 2 from the PZ delivery of 31.08, 1 from goods a customer returned on 2.09.
        var wz = new Rules.DocumentFacts(41, "WZ", "WZ MG/2024/09/1", "DMs", 1);
        var receiptLine = new Rules.LineRef(9004, 31, "PZ", "PZ MG/2024/08/31", "DMs");
        var result = Rules.Build(
            Page(
                new[] { Line(9301, 1, 3m, receives: false) with { Issues = true } },
                document: wz,
                deliveriesTaken: new[]
                {
                    new Rules.DeliveryTakenFacts(9301, 80002, new DateTime(2024, 9, 3), 1m, 70010, new DateTime(2024, 9, 2), 60004, null, true, receiptLine),
                    new Rules.DeliveryTakenFacts(9301, 80001, new DateTime(2024, 9, 3), 2m, 70004, new DateTime(2024, 8, 31), 60004, null, false, receiptLine),
                }),
            null, 1, 100, NoBranches);

        var taken = Assert.Single(result.Lines).DeliveriesTaken;
        Assert.Equal(new[] { 80001, 80002 }, taken.Select(t => t.IssueId));
        Assert.Equal((70004, 2m, false), (taken[0].ReceiptId!.Value, taken[0].Quantity, taken[0].FromReturn));
        Assert.Equal((70010, 1m, true), (taken[1].ReceiptId!.Value, taken[1].Quantity, taken[1].FromReturn));
        Assert.All(taken, t => Assert.Equal((int?)9004, t.SourceLine!.LineId));
        Assert.Equal("PZ MG/2024/08/31", taken[0].SourceLine!.Number);
    }

    [Fact]
    public void AReturnIsADeliveryOfItsOwnThatNamesTheIssueItReturns()
    {
        var kwz = new Rules.DocumentFacts(51, "KWZ", "KWZ MG/2024/09/1", "DMs", 1);
        var result = Rules.Build(
            Page(
                new[] { Line(9401, 1, -1m, receives: false) with { Returns = true } },
                document: kwz,
                deliveriesIn: new[]
                {
                    new Rules.DeliveryInFacts(9401, 70010, 60004, "L-7", new DateTime(2024, 9, 2), "MG", 1m, 1m, true, 80099,
                        new Rules.LineRef(9401, 51, "KWZ", "KWZ MG/2024/09/1", "DMs")),
                }),
            null, 1, 100, NoBranches);

        var delivery = Assert.Single(Assert.Single(result.Lines).DeliveriesIn);
        Assert.True(delivery.IsReturn);
        Assert.Null(delivery.ReturnLine);
        Assert.Equal((int?)80099, delivery.ReturnOfIssueId);
        Assert.Equal(0m, delivery.Remaining);
        Assert.Equal("L-7", delivery.LotNumber);
    }

    [Fact]
    public void ACorrectionLineNamesWhatItCorrectsAndTheCorrectedLineNamesItsCorrections()
    {
        var original = new Rules.LineRef(9104, 2828, "FZ", "FZ 2024/08/28", "DMs");
        var firstCorrection = new Rules.LineRef(9501, 2950, "KFZ", "KFZ 2024/09/1", "DMs");
        var secondCorrection = new Rules.LineRef(9601, 2960, "KFZ", "KFZ 2024/10/1", "IT");

        var invoice = Rules.Build(
            Page(
                new[] { Line(9104, 1, receives: false) },
                document: new Rules.DocumentFacts(2828, "FZ", "FZ 2024/08/28", "DMs", 1),
                corrections: new[]
                {
                    new Rules.CorrectionFacts(9104, secondCorrection, 1m),
                    new Rules.CorrectionFacts(9104, firstCorrection, -2m),
                }),
            null, 1, 100, OnlyDms);
        var corrections = Assert.Single(invoice.Lines).Corrections;
        Assert.Equal(new int?[] { 9501, null }, corrections.Select(c => c.LineId));
        Assert.Equal(new[] { -2m, 1m }, corrections.Select(c => c.QuantityDifference));
        Assert.False(corrections[1].Accessible);

        var correction = Rules.Build(
            Page(
                new[] { Line(9601, 1, 3m, receives: false) },
                document: new Rules.DocumentFacts(2960, "KFZ", "KFZ 2024/10/1", "DMs", 1),
                corrected: new[] { new Rules.CorrectedFacts(9601, original, firstCorrection, 2m, 1m) }),
            null, 1, 100, NoBranches);
        var corrects = Assert.Single(correction.Lines).Corrects!;
        Assert.Equal((int?)9104, corrects.OriginalLine!.LineId);
        Assert.Equal((int?)9501, corrects.PreviousLine!.LineId);
        Assert.Equal((2m, 1m), (corrects.QuantityBefore, corrects.QuantityDifference));
    }

    [Fact]
    public void AnAutomaticWarehouseLineAndItsCommercialLineNameEachOther()
    {
        var fsLine = new Rules.LineRef(9701, 3001, "FS", "FS 2024/09/1", "DMs");
        var wzLine = new Rules.LineRef(9801, 3002, "WZ", "WZ MG/2024/09/2", "DMs");
        var wz = Rules.Build(
            Page(new[] { Line(9801, 1, receives: false) with { Source = fsLine } }), null, 1, 100, NoBranches);
        var fs = Rules.Build(
            Page(new[] { Line(9701, 1, receives: false) with { Automatic = wzLine } }), null, 1, 100, NoBranches);

        Assert.Equal((int?)9701, Assert.Single(wz.Lines).SourceLine!.LineId);
        Assert.Null(wz.Lines[0].AutomaticLine);
        Assert.Equal((int?)9801, Assert.Single(fs.Lines).AutomaticLine!.LineId);
        Assert.Null(fs.Lines[0].SourceLine);
    }

    [Theory]
    [InlineData(1, 2, 4, true)]
    [InlineData(2, 2, 4, false)]
    [InlineData(1, 100, 4, false)]
    [InlineData(3, 2, 4, false)]
    [InlineData(1, 500, 0, false)]
    public void TheNextPageIsThereWhileLinesRemain(int page, int pageSize, int lineCount, bool hasNext)
    {
        var result = Rules.Build(Page(Array.Empty<Rules.LineFacts>(), Receipt with { LineCount = lineCount }), null, page, pageSize, NoBranches);

        Assert.Equal(hasNext, result.HasNextPage);
        Assert.Equal(lineCount, result.TotalLines);
        Assert.Equal((page, pageSize), (result.Page, result.PageSize));
    }

    [Fact]
    public void TheHeaderNamesTheDocumentAndTheLineFilter()
    {
        var result = Rules.Build(Page(new[] { Line(9004, 4) }, Receipt with { LineCount = 1, Cancelled = false }), 9004, 1, 100, NoBranches);

        Assert.Equal((31, "PZ MG/2024/08/31", "PZ", "DMs", (int?)9004, 1), (result.DocumentId, result.Number, result.Symbol, result.BranchSymbol, result.LineId, result.TotalLines));
        Assert.False(result.Cancelled);
        Assert.Equal("lineId 9005 is not a line of document 31.", Rules.LineNotOnDocument(9005, 31));
    }

    [Fact]
    public void TheResponseUsesTheDocumentedJsonNames()
    {
        var result = Rules.Build(
            Page(
                new[] { Line(9004, 4) },
                realizedBy: new[] { new Rules.RealizationFacts(9004, InvoiceLine, 0m, true, 0, 4m) },
                deliveriesIn: new[] { new Rules.DeliveryInFacts(9004, 70004, 60004, null, new DateTime(2024, 8, 31), "MG", 4m, 4m, false, null) }),
            null, 1, 100, NoBranches);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var line = json.RootElement.GetProperty("lines")[0];
        foreach (var name in new[] { "lineId", "lineNumber", "productId", "productSymbol", "quantity", "unit", "baseQuantity", "realizes", "realizedBy", "sourceLine", "automaticLine", "corrects", "corrections", "deliveriesIn", "deliveriesTaken" })
        {
            Assert.True(line.TryGetProperty(name, out _), $"line has no {name}");
        }

        var invoice = line.GetProperty("realizedBy")[0];
        foreach (var name in new[] { "documentId", "number", "symbol", "lineId", "cancelled", "purchaseInvoice", "quantity", "lineBaseQuantity", "kind", "active", "accessible" })
        {
            Assert.True(invoice.TryGetProperty(name, out _), $"realizedBy has no {name}");
        }

        var delivery = line.GetProperty("deliveriesIn")[0];
        Assert.Equal(0m, delivery.GetProperty("remaining").GetDecimal());
        Assert.True(delivery.TryGetProperty("returnLine", out _));
        Assert.True(json.RootElement.TryGetProperty("hasNextPage", out _));
        Assert.True(json.RootElement.TryGetProperty("cancelled", out _));
    }

    [Fact]
    public void ALinkWithQuantityZeroIsStillReportedAndTheOtherLinesQuantityIsWhatItCovers()
    {
        // FZ line 9104 consolidates PZ lines 9004 (4 pcs) and 9005 (2 pcs); Nexo wrote both records with Ilosc 0.
        var fz = new Rules.DocumentFacts(2828, "FZ", "FZ 2024/08/28", "DMs", 1);
        var pzLine = new Rules.LineRef(9004, 31, "PZ", "PZ MG/2024/08/31", "DMs");
        var result = Rules.Build(
            Page(
                new[] { Line(9104, 1, 6m, receives: false) },
                document: fz,
                realizes: new[]
                {
                    new Rules.RealizationFacts(9104, pzLine with { LineId = 9005 }, 0m, true, 0, 2m),
                    new Rules.RealizationFacts(9104, pzLine, 0m, true, 0, 4m),
                }),
            null, 1, 100, NoBranches);

        var invoiced = Assert.Single(result.Lines).Realizes;
        Assert.Equal(new int?[] { 9004, 9005 }, invoiced.Select(r => r.LineId));
        Assert.All(invoiced, r => Assert.Equal((0m, "realization", true), (r.Quantity, r.Kind, r.Active)));
        Assert.Equal(6m, invoiced.Sum(r => r.LineBaseQuantity!.Value));
    }

    [Fact]
    public void TheAutomaticReceiptOfAnInvoiceIsInvoicedThroughItsSourceLineWithoutARecord()
    {
        // An FZ that created its own PZ: the PZ line names the FZ line in PozycjaZrodlowa, no RealizacjaPozycji needed.
        var pz = new Rules.DocumentFacts(32, "PZ", "PZ MG/2024/09/2", "DMs", 1);
        var fzLine = new Rules.LineRef(9105, 2829, "FZ", "FZ 2024/09/2", "DMs", false);
        var result = Rules.Build(Page(new[] { Line(9006, 1) with { Source = fzLine } }, document: pz), null, 1, 100, NoBranches);

        var line = Assert.Single(result.Lines);
        Assert.Empty(line.RealizedBy);
        Assert.Equal(("FZ", (int?)9105, (int?)2829, true), (line.SourceLine!.Symbol, line.SourceLine.LineId, line.SourceLine.DocumentId, line.SourceLine.Accessible));
        Assert.False(line.SourceLine.Cancelled);
    }

    [Theory]
    [InlineData((int)TypDokumentu.DokumentZakupu, "VAT RR", true)]
    [InlineData((int)TypDokumentu.DokumentZakupu, "FZ", true)]
    [InlineData((int)TypDokumentu.KorektaDokumentuZakupu, "KFZ", true)]
    [InlineData((int)TypDokumentu.FakturaWewnetrzna, "FZ", false)]
    [InlineData((int)TypDokumentu.PrzyjecieZewnetrzne, "PZ", false)]
    [InlineData((int)TypDokumentu.Zakup, "FZ", false)]
    [InlineData((int)(TypDokumentu.DokumentZakupu | TypDokumentu.PrzyjecieZewnetrzne), "FZ", false)]
    [InlineData(null, "FZ", null)]
    public void ASourceLineIsAPurchaseInvoiceByItsDocumentTypeNotItsSymbol(int? documentType, string symbol, bool? purchaseInvoice)
    {
        // The invoiced rule must not hard-code FZ/KFZ: a VAT RR invoice (its own symbol) is a purchase document too, and
        // a symbol a user renamed to "FZ" on another document type is not.
        var pz = new Rules.DocumentFacts(32, "PZ", "PZ MG/2024/09/2", "DMs", 1);
        var source = new Rules.LineRef(9105, 2829, symbol, $"{symbol} 2024/09/2", "DMs", false, documentType);

        var visible = Assert.Single(Rules.Build(Page(new[] { Line(9006, 1) with { Source = source } }, document: pz), null, 1, 100, NoBranches).Lines);
        var hidden = Assert.Single(Rules.Build(Page(new[] { Line(9006, 1) with { Source = source with { Branch = "IT" } } }, document: pz), null, 1, 100, OnlyDms).Lines);

        Assert.Equal(purchaseInvoice, visible.SourceLine!.PurchaseInvoice);
        Assert.Equal((purchaseInvoice, false, (int?)null), (hidden.SourceLine!.PurchaseInvoice, hidden.SourceLine.Accessible, hidden.SourceLine.DocumentId));
        Assert.Equal(purchaseInvoice, Rules.IsPurchaseInvoice(documentType));
    }

    [Fact]
    public void AReceiptLineListsTheReturnsOfItsLotSoGoodsBackInStockAreNotLost()
    {
        // PZ line 9004: WZ took all 4 pcs, a KWZ returned 1. Without the return the line would show nothing left.
        var kwzLine = new Rules.LineRef(9401, 51, "KWZ", "KWZ MG/2024/09/1", "DMs");
        var result = Rules.Build(
            Page(
                new[] { Line(9004, 4) },
                deliveriesIn: new[]
                {
                    new Rules.DeliveryInFacts(9004, 70010, 60004, null, new DateTime(2024, 9, 2), "MG", 1m, 0m, true, 80001, kwzLine),
                    new Rules.DeliveryInFacts(9004, 70004, 60004, null, new DateTime(2024, 8, 31), "MG", 4m, 4m, false, null),
                }),
            null, 1, 100, NoBranches);

        var deliveries = Assert.Single(result.Lines).DeliveriesIn;
        Assert.Equal(new int?[] { 70004, 70010 }, deliveries.Select(d => d.ReceiptId));
        Assert.Equal((false, 0m), (deliveries[0].IsReturn, deliveries[0].Remaining));
        Assert.Equal((true, 1m, (int?)80001, (int?)9401), (deliveries[1].IsReturn, deliveries[1].Remaining, deliveries[1].ReturnOfIssueId, deliveries[1].ReturnLine!.LineId));
        Assert.Equal(1m, deliveries.Sum(d => d.Remaining));
    }

    [Fact]
    public void StockIdsThatLeadToAHiddenDocumentAreWithheldButTheQuantitiesStay()
    {
        var hiddenReceipt = new Rules.LineRef(9004, 31, "PZ", "PZ MG/2024/08/31", "IT");
        var hiddenReturn = new Rules.LineRef(9401, 51, "KWZ", "KWZ MG/2024/09/1", "IT");
        var result = Rules.Build(
            Page(
                new[] { Line(9301, 1, 3m) with { Issues = true } },
                document: new Rules.DocumentFacts(41, "WZ", "WZ MG/2024/09/1", "DMs", 1),
                deliveriesIn: new[]
                {
                    new Rules.DeliveryInFacts(9301, 70010, 60004, "L-7", new DateTime(2024, 9, 2), "MG", 1m, 0m, true, 80001, hiddenReturn),
                },
                deliveriesTaken: new[]
                {
                    new Rules.DeliveryTakenFacts(9301, 80003, new DateTime(2024, 9, 3), 3m, 70004, new DateTime(2024, 8, 31), 60004, "L-7", false, hiddenReceipt),
                }),
            null, 1, 100, OnlyDms);

        var line = Assert.Single(result.Lines);
        var taken = Assert.Single(line.DeliveriesTaken);
        Assert.Equal((80003, 3m, false), (taken.IssueId, taken.Quantity, taken.SourceLine!.Accessible));
        Assert.Null(taken.ReceiptId);
        Assert.Null(taken.ReceiptDate);
        Assert.Null(taken.LotId);
        Assert.Null(taken.LotNumber);
        Assert.Equal("PZ", taken.SourceLine.Symbol);

        // The return's own receipt id leads to the hidden KWZ (lot-trace names its document): withheld with the issue it returns.
        var back = Assert.Single(line.DeliveriesIn);
        Assert.Equal((1m, 1m, false), (back.Quantity, back.Remaining, back.ReturnLine!.Accessible));
        Assert.Null(back.ReceiptId);
        Assert.Null(back.ReturnOfIssueId);
        Assert.Equal((int?)60004, back.LotId);
    }

    [Fact]
    public void AReturnWhoseLineIsVisibleOrIsThisLineKeepsItsReceiptId()
    {
        var visibleReturn = new Rules.LineRef(9401, 51, "KWZ", "KWZ MG/2024/09/1", "DMs");
        var result = Rules.Build(
            Page(
                new[] { Line(9004, 4), Line(9401, 5, 1m, receives: false) with { Returns = true } },
                deliveriesIn: new[]
                {
                    new Rules.DeliveryInFacts(9004, 70010, 60004, null, new DateTime(2024, 9, 2), "MG", 1m, 0m, true, 80001, visibleReturn),
                    new Rules.DeliveryInFacts(9401, 70011, 60004, null, new DateTime(2024, 9, 2), "MG", 1m, 0m, true, 80001),
                }),
            null, 1, 100, OnlyDms);

        Assert.Equal(new int?[] { 70010, 70011 }, result.Lines.SelectMany(l => l.DeliveriesIn).Select(d => d.ReceiptId));
    }

    [Fact]
    public void AnUnambiguousPageHasNoAmbiguities()
    {
        var receiptLine = new Rules.LineRef(9004, 31, "PZ", "PZ MG/2024/08/31", "DMs");
        var facts = Page(
            new[] { Line(9301, 1, 3m) with { Issues = true } },
            deliveriesTaken: new[]
            {
                new Rules.DeliveryTakenFacts(9301, 80001, new DateTime(2024, 9, 3), 2m, 70004, null, 60004, null, false, receiptLine),
                new Rules.DeliveryTakenFacts(9301, 80002, new DateTime(2024, 9, 3), 1m, 70010, null, 60004, null, true, receiptLine),
            });

        Assert.Empty(Rules.Ambiguities(facts, NoBranches));
    }

    [Fact]
    public void ARowReadTwiceWhereTheModelHasOneIsNamedNeverPicked()
    {
        // Each case is the far end of a key the database documents no unique constraint for.
        var wzLine = new Rules.LineRef(9801, 3002, "WZ", "WZ MG/2024/09/2", "DMs");
        var problems = Rules.Ambiguities(
            Page(
                new[]
                {
                    Line(9701, 1, receives: false) with { Automatic = wzLine },
                    Line(9701, 1, receives: false) with { Automatic = wzLine with { LineId = 9802, Branch = "IT" } },
                    Line(9702, 2, receives: false) with { Issues = true },
                },
                corrected: new[]
                {
                    new Rules.CorrectedFacts(9702, null, wzLine with { LineId = 9803 }, 2m, 1m),
                    new Rules.CorrectedFacts(9702, null, wzLine with { LineId = 9804 }, 2m, 1m),
                },
                deliveriesTaken: new[]
                {
                    new Rules.DeliveryTakenFacts(9702, 80001, new DateTime(2024, 9, 3), 2m, 70004, null, 60004, null, false, new Rules.LineRef(9004, 31, "PZ", null, "DMs")),
                    new Rules.DeliveryTakenFacts(9702, 80001, new DateTime(2024, 9, 3), 2m, 70004, null, 60004, null, false, new Rules.LineRef(9005, 31, "PZ", null, "DMs")),
                }),
            OnlyDms);

        Assert.Equal(new[]
        {
            "line 9701 has 2 automatic lines (PozycjaAutomatyczna): line 9801 of document 3002, 1 in a branch this API key was not granted",
            "correction line 9702 has 2 previous forms (PozycjaKorygowana): line 9803 of document 3002, line 9804 of document 3002",
            "issue 80001 of line 9702 took a lot whose stock receipt has 2 lines (Przyjecie.PozycjaDokumentu): line 9004 of document 31, line 9005 of document 31",
        }, problems);
        Assert.Equal(
            "Document 31: Nexo holds more than one row where one is expected, and the bridge does not pick one: a; b.",
            Rules.Ambiguous(31, new[] { "a", "b" }));
    }

    [Fact]
    public void TheReaderOnlyReads()
    {
        // Read only by construction: no business object is opened, nothing is saved, nothing is late-bound (comments aside).
        foreach (var file in new[] { Path.Combine("Helpers", "DocumentLineLinks.cs"), Path.Combine("Controllers", "DocumentLineLinksController.cs") })
        {
            var code = string.Join("\n", File.ReadAllLines(Path.Combine(SourceRoot(), file))
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            foreach (var forbidden in new[] { "dynamic", "DynamicPropertyHelper", "Zapisz", "Usun", "Dodaj", "Znajdz", "SaveChanges", ".Add(", ".Remove(", "GetManager" })
            {
                Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"{file} mentions {forbidden}");
            }
        }
    }

    private static string SourceRoot()
    {
        var configured = Environment.GetEnvironmentVariable("NEXO_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "NexoSferaApi.csproj")))
            {
                return Path.Combine(current.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("src/NexoSferaApi.csproj not found above the test binaries; set NEXO_SOURCE_ROOT.");
    }
}
