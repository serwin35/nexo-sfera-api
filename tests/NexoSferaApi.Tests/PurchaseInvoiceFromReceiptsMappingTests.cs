using InsERT.Moria.ModelDanych;
using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The SDK-to-facts seam of <c>purchase-invoice/from-receipts</c>, on detached entities (no Nexo needed):
/// <c>PozycjaDokumentu.PozycjeRealizowane</c> holds <c>RealizacjaPozycji</c> records, and the realized receipt line is the
/// record's <c>PozycjaRealizowana</c>, never the record itself.
/// </summary>
public sealed class PurchaseInvoiceFromReceiptsMappingTests
{
    [Fact]
    public void AnInvoiceLineNamesTheReceiptLinesOfItsRealizationRecords()
    {
        var invoiceLine = new PozycjaDokumentu { Id = 5 };
        invoiceLine.PozycjeRealizowane.Add(new RealizacjaPozycji { Id = 99, PozycjaRealizowana = new PozycjaDokumentu { Id = 1461 } });
        invoiceLine.PozycjeRealizowane.Add(new RealizacjaPozycji { Id = 98, PozycjaRealizowana = new PozycjaDokumentu { Id = 1462 } });
        invoiceLine.PozycjeRealizowane.Add(new RealizacjaPozycji { Id = 97 });

        // 99, 98, 97 are the records' own keys; the record without a realized line (key 0) names nothing.
        Assert.Equal(new[] { 1461, 1462 }, PurchaseInvoiceFromReceipts.RealizedLineIds(invoiceLine));
    }

    [Fact]
    public void ALineWithoutRealizationRecordsNamesNone()
    {
        Assert.Empty(PurchaseInvoiceFromReceipts.RealizedLineIds(new PozycjaDokumentu { Id = 6 }));
    }
}
