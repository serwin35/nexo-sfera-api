using InsERT.Moria.ModelDanych;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// <c>ksefStatus.ksefNumber</c> of a document comes from where Subiekt itself takes the KSeF number. The projection runs
/// here on real SDK entities in memory; in the bridge it is one SQL query.
/// </summary>
public sealed class DocumentKsefNumberTests
{
    private const string Sent = "5260001246-20261215-0100C0D1E2F3-4A";
    private const string ByHand = "5260001246-20261216-0100C0D1E2F3-5B";
    private const string Typed = "5260001246-20261217-0100C0D1E2F3-6C";
    private const string Deleted = "5260001246-20261218-0100C0D1E2F3-7D";

    private static readonly Func<Dokument, DocumentKsefNumber.Sources> Project = DocumentKsefNumber.Projection.Compile();

    private static string? NumberOf(Dokument document) => DocumentKsefNumber.Pick(Project(document));

    [Fact]
    public void ASalesInvoiceSentFromSubiektHasTheNumberOfItsElectronicDocument()
    {
        var invoice = new DokumentDS();
        invoice.DokumentyElektroniczne.Add(new DokumentElektroniczny { NumerKSeF = Sent });

        Assert.Null(invoice.NumerKSeFDokumentu);
        Assert.Equal(Sent, NumberOf(invoice));
    }

    [Fact]
    public void APurchaseInvoiceHasTheNumberOfTheReceivedElectronicDocument()
    {
        var invoice = new DokumentDZ();
        invoice.DokumentyElektroniczne.Add(new DokumentElektroniczny { NumerKSeF = Sent });

        Assert.Equal(Sent, NumberOf(invoice));
    }

    [Fact]
    public void APurchaseInvoiceHasTheNumberOfTheElectronicDocumentLinkedByHand()
    {
        var invoice = new DokumentDZ
        {
            ReczniePowiazanyDokumentElektroniczny = new DokumentElektroniczny { NumerKSeF = ByHand },
        };

        Assert.Equal(ByHand, NumberOf(invoice));
    }

    [Fact]
    public void APurchaseInvoiceHasTheNumberTypedOnIt()
    {
        var invoice = new DokumentDZ { NumerKSeFDokumentu = new NumerKSeFDokumentu { Numer = Typed } };

        Assert.Equal(Typed, NumberOf(invoice));
    }

    [Fact]
    public void AnInvoiceWhoseElectronicDocumentWasDeletedKeepsItsNumber()
    {
        var invoice = new DokumentDS();
        invoice.DaneUsunietychDokumentowElektronicznych.Add(new DaneUsunietegoDokumentuElektronicznego { NumerKSeF = Deleted });

        Assert.Equal(Deleted, NumberOf(invoice));
    }

    [Fact]
    public void AnInvoiceNotInKsefHasNoNumber()
    {
        var waiting = new DokumentDS();
        waiting.DokumentyElektroniczne.Add(new DokumentElektroniczny { NumerKSeF = null });
        var cleared = new DokumentDS();
        cleared.DokumentyElektroniczne.Add(new DokumentElektroniczny { NumerKSeF = string.Empty });

        Assert.Null(NumberOf(new DokumentDS()));
        Assert.Null(NumberOf(waiting));
        Assert.Null(NumberOf(cleared));
        Assert.Null(DocumentKsefNumber.Pick(null)); // no such document
    }

    [Theory]
    [InlineData(Sent, ByHand, Typed, Deleted, Sent)]
    [InlineData(null, ByHand, Typed, Deleted, ByHand)]
    [InlineData("", " ", Typed, Deleted, Typed)]
    [InlineData(null, null, null, Deleted, Deleted)]
    [InlineData(" " + Sent + " ", null, null, null, Sent)]
    [InlineData(null, "", " ", null, null)]
    public void TakesTheFirstNumberInNexosOrder(string? electronic, string? byHand, string? typed, string? deleted, string? expected)
    {
        Assert.Equal(expected, DocumentKsefNumber.Pick(new DocumentKsefNumber.Sources
        {
            Electronic = electronic,
            LinkedByHand = byHand,
            Typed = typed,
            DeletedElectronic = deleted,
        }));
    }

    [Fact]
    public void ANumberIsAddedToTheStatus()
    {
        var dto = new DocumentDto { KsefStatus = new KsefStatusDto { Status = "PobranoUPO" } };

        DocumentKsefNumber.Fill(dto, Sent);

        Assert.Equal(Sent, dto.KsefStatus.KsefNumber);
        Assert.Equal("PobranoUPO", dto.KsefStatus.Status);
    }

    [Fact]
    public void ANumberWithoutAStatusIsStillAnswered()
    {
        var dto = new DocumentDto();

        DocumentKsefNumber.Fill(dto, Typed);

        Assert.Equal(Typed, dto.KsefStatus?.KsefNumber);
        Assert.Null(dto.KsefStatus?.Status);
    }

    [Fact]
    public void AStatusWithoutANumberStaysAsItWas()
    {
        var dto = new DocumentDto { KsefStatus = new KsefStatusDto { Status = "DoWyslaniaNieWygenerowano" } };

        DocumentKsefNumber.Fill(dto, null);

        Assert.Equal("DoWyslaniaNieWygenerowano", dto.KsefStatus.Status);
        Assert.Null(dto.KsefStatus.KsefNumber);
    }

    [Fact]
    public void WithoutANumberAndAStatusThereIsNoKsefBlock()
    {
        var dto = new DocumentDto();

        DocumentKsefNumber.Fill(dto, null);

        Assert.Null(dto.KsefStatus);
    }
}
