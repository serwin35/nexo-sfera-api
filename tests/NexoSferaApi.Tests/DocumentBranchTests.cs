using System.Text.Json;
using InsERT.Moria.ModelDanych;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// The organisational unit of a document (<c>branchId</c> / <c>branchSymbol</c>, <c>Dokument.MiejsceWprowadzenia</c>)
/// and the units themselves (<c>GET /api/organization/branches</c>). Production: the head office is DMs, the branch IT
/// (id 100001); the old endpoint listed only IT, with <c>isActive</c> false and an entity's ToString() as the address.
/// </summary>
public sealed class DocumentBranchTests
{
    private const int HeadOfficeId = 1;
    private const int ItBranchId = 100001;

    /// <summary>
    /// A document as Nexo loads it: <c>MiejsceWprowadzeniaId</c> is a mapped column (<c>EdmScalarProperty</c>) whose
    /// setter is internal to the SDK, filled when the row is read.
    /// </summary>
    private static DokumentDS Loaded(int? unitId)
    {
        var document = new DokumentDS();
        typeof(Dokument).GetProperty(nameof(Dokument.MiejsceWprowadzeniaId))!.GetSetMethod(nonPublic: true)!
            .Invoke(document, new object?[] { unitId });
        return document;
    }

    [Fact]
    public void ListRowsTakeTheUnitIdFromTheDocumentsForeignKey()
    {
        Assert.Equal(ItBranchId, DocumentBranch.Id(Loaded(ItBranchId)));
    }

    [Fact]
    public void ADocumentWithoutAUnitHasNoBranchId()
    {
        Assert.Null(DocumentBranch.Id(new DokumentDS()));
        Assert.Null(DocumentBranch.Id(Loaded(0)));
        Assert.Null(DocumentBranch.Id(null));
        Assert.Null(DocumentBranch.Id("FS 2026/02/1/IT"));
    }

    [Fact]
    public void OneDocumentReadsItsUnitThroughTheNavigation()
    {
        var invoice = new DokumentDS { MiejsceWprowadzenia = new Oddzial { Id = ItBranchId, Symbol = "IT" } };

        Assert.Equal(((int?)ItBranchId, (string?)"IT"), DocumentBranch.Read(invoice));
    }

    [Fact]
    public void OneDocumentKeepsTheForeignKeyWhenTheUnitCannotBeRead()
    {
        Assert.Equal(((int?)ItBranchId, (string?)null), DocumentBranch.Read(Loaded(ItBranchId)));
    }

    [Fact]
    public void HeadOfficeDocumentsCarryTheHeadOfficeSymbol()
    {
        var invoice = new DokumentDS { MiejsceWprowadzenia = new Centrala { Id = HeadOfficeId, Symbol = "DMs" } };

        Assert.Equal(((int?)HeadOfficeId, (string?)"DMs"), DocumentBranch.Read(invoice));
    }

    [Fact]
    public void ReadsNoUnitFromWhatIsNotADocument()
    {
        Assert.Equal(((int?)null, (string?)null), DocumentBranch.Read(null));
        Assert.Equal(((int?)null, (string?)null), DocumentBranch.Read(new Oddzial { Id = ItBranchId, Symbol = "IT" }));
    }

    [Fact]
    public void ListRowsResolveSymbolsFromOneDictionary()
    {
        var symbols = OrganizationUnits.SymbolMap(new (int, string?)[] { (HeadOfficeId, "DMs"), (ItBranchId, "IT") });
        var rows = new List<DocumentListItemDto>
        {
            new() { Id = 10, BranchId = ItBranchId },
            new() { Id = 11, BranchId = HeadOfficeId },
            new() { Id = 12, BranchId = 999, BranchSymbol = "stale" },
            new() { Id = 13, BranchId = null, BranchSymbol = "stale" },
        };

        DocumentBranch.ApplySymbols(rows, symbols);

        Assert.Equal(new[] { "IT", "DMs", null, null }, rows.Select(r => r.BranchSymbol));
        Assert.Equal(new int?[] { ItBranchId, HeadOfficeId, 999, null }, rows.Select(r => r.BranchId));
    }

    [Fact]
    public void TheSymbolDictionaryLeavesOutUnitsWithoutASymbolAndKeepsTheFirstOfAnId()
    {
        var symbols = OrganizationUnits.SymbolMap(new (int, string?)[] { (1, "DMs"), (2, ""), (3, null), (1, "OTHER") });

        Assert.Equal(new Dictionary<int, string> { [1] = "DMs" }, symbols);
    }

    [Fact]
    public void TheHeadOfficeIsListedWithMyCompanysNameAndAddress()
    {
        var headOffice = new Centrala
        {
            Id = HeadOfficeId,
            Symbol = "DMs",
            MojaFirma = new MojaFirma
            {
                Nazwa = "DMservice spółka z ograniczoną odpowiedzialnością",
                Podmiot = new Podmiot
                {
                    NazwaSkrocona = "DMservice sp. z o.o.",
                    AdresPodstawowy = new AdresPodmiotu { LiniaCalosc = "ul. Przykładowa 1, 90-001 Łódź" }
                }
            }
        };

        var unit = OrganizationUnits.MapHeadOffice(headOffice);

        Assert.Equal(HeadOfficeId, unit.Id);
        Assert.Equal("DMs", unit.Symbol);
        Assert.Equal("DMservice sp. z o.o.", unit.Name);
        Assert.Equal("ul. Przykładowa 1, 90-001 Łódź", unit.Address);
        Assert.True(unit.IsHeadOffice);
        Assert.True(unit.IsActive);
        Assert.Null(unit.ParentId);
    }

    [Fact]
    public void TheHeadOfficeTakesMyCompanysFullNameWithoutAShortOne()
    {
        var headOffice = new Centrala { Id = HeadOfficeId, Symbol = "DMs", MojaFirma = new MojaFirma { Nazwa = "DMservice" } };

        var unit = OrganizationUnits.MapHeadOffice(headOffice);

        Assert.Equal("DMservice", unit.Name);
        Assert.Null(unit.Address);
    }

    [Fact]
    public void ABranchIsListedWithItsHeadOfficeAndAReadableAddress()
    {
        var branch = new Oddzial
        {
            Id = ItBranchId,
            Symbol = "IT",
            Nazwa = "[DMS] DMservice sp. z o.o. - IT",
            Centrala = new Centrala { Id = HeadOfficeId, Symbol = "DMs" },
            Adres = new AdresOddzialu { LiniaCalosc = "ul. Przykładowa 1, 90-001 Łódź" }
        };

        var unit = OrganizationUnits.MapBranch(branch);

        Assert.Equal(ItBranchId, unit.Id);
        Assert.Equal("IT", unit.Symbol);
        Assert.Equal("[DMS] DMservice sp. z o.o. - IT", unit.Name);
        Assert.Equal("ul. Przykładowa 1, 90-001 Łódź", unit.Address);
        Assert.DoesNotContain("Entity", unit.Address);
        Assert.False(unit.IsHeadOffice);
        Assert.True(unit.IsActive);
        Assert.Equal(HeadOfficeId, unit.ParentId);
    }

    [Fact]
    public void ABranchNexoMarksDeletedIsNotActive()
    {
        var branch = new Oddzial
        {
            Id = 100002,
            Symbol = "OLD",
            Nazwa = "Closed",
            Naglowek = new NaglowekEncji { Usunieto = new DateTimeOffset(2026, 1, 31, 12, 0, 0, TimeSpan.FromHours(1)) }
        };

        Assert.False(OrganizationUnits.MapBranch(branch).IsActive);
        Assert.True(OrganizationUnits.MapBranch(new Oddzial { Id = 100003, Symbol = "NEW", Naglowek = new NaglowekEncji() }).IsActive);
    }

    [Fact]
    public void ABranchWithoutAnAddressHasANullAddress()
    {
        Assert.Null(OrganizationUnits.MapBranch(new Oddzial { Id = ItBranchId, Symbol = "IT" }).Address);
    }

    [Fact]
    public void TheHeadOfficeComesFirstThenTheBranchesBySymbol()
    {
        var ordered = OrganizationUnits.Order(new[]
        {
            new BranchDto { Id = 100002, Symbol = "WAW" },
            new BranchDto { Id = ItBranchId, Symbol = "IT" },
            new BranchDto { Id = HeadOfficeId, Symbol = "DMs", IsHeadOffice = true },
        });

        Assert.Equal(new[] { "DMs", "IT", "WAW" }, ordered.Select(u => u.Symbol));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("2026-01-31T12:00:00+01:00", false)]
    public void AUnitIsActiveUnlessItsHeaderHasADeletionTime(string? deletedAt, bool active)
    {
        Assert.Equal(active, OrganizationUnits.IsActive(deletedAt == null ? null : DateTimeOffset.Parse(deletedAt)));
    }

    [Fact]
    public void TheAddressIsNexosOwnOneLineFormFirst()
    {
        var parts = new OrganizationUnits.AddressParts(
            FullLine: "  ul. Piotrkowska  10,  90-001 Łódź ", Street: "ignored", City: "ignored", Line1: "ignored");

        Assert.Equal("ul. Piotrkowska 10, 90-001 Łódź", OrganizationUnits.FormatAddress(parts));
    }

    [Theory]
    [InlineData("ul. Piotrkowska", "10", "5", "90-001", "Łódź", null, "ul. Piotrkowska 10/5, 90-001 Łódź")]
    [InlineData("ul. Piotrkowska", "10", null, "90-001", "Łódź", null, "ul. Piotrkowska 10, 90-001 Łódź")]
    [InlineData("ul. Piotrkowska", null, null, null, "Łódź", null, "ul. Piotrkowska, Łódź")]
    [InlineData(null, "12", null, "95-001", "Nowa Wieś", "Stara Wieś", "Nowa Wieś 12, 95-001 Stara Wieś")]
    [InlineData(null, "12", null, "95-001", "Nowa Wieś", null, "Nowa Wieś 12, 95-001 Nowa Wieś")]
    [InlineData(null, null, null, "90-001", "Łódź", null, "90-001 Łódź")]
    public void WithoutTheOneLineFormTheDetailsMakeAPolishAddress(
        string? street, string? building, string? apartment, string? postalCode, string? city, string? postOffice, string expected)
    {
        var parts = new OrganizationUnits.AddressParts(
            Street: street, BuildingNumber: building, ApartmentNumber: apartment, PostalCode: postalCode, City: city,
            PostOffice: postOffice);

        Assert.Equal(expected, OrganizationUnits.FormatAddress(parts));
    }

    [Fact]
    public void TheLinesAreUsedWhenNexoMarksTheLinearViewCurrent()
    {
        var parts = new OrganizationUnits.AddressParts(
            LinearCurrent: true, Street: "ul. Stara", BuildingNumber: "1", City: "Łódź",
            Line1: "ul. Piotrkowska 10", Line2: " ", Line3: "90-001 Łódź");

        Assert.Equal("ul. Piotrkowska 10, 90-001 Łódź", OrganizationUnits.FormatAddress(parts));
    }

    [Fact]
    public void EachViewFallsBackToTheOther()
    {
        Assert.Equal("ul. Stara 1, Łódź", OrganizationUnits.FormatAddress(
            new OrganizationUnits.AddressParts(LinearCurrent: true, Street: "ul. Stara", BuildingNumber: "1", City: "Łódź")));
        Assert.Equal("ul. Piotrkowska 10, 90-001 Łódź", OrganizationUnits.FormatAddress(
            new OrganizationUnits.AddressParts(Line1: "ul. Piotrkowska 10", Line2: "90-001 Łódź")));
    }

    [Fact]
    public void AnEmptyAddressIsNull()
    {
        Assert.Null(OrganizationUnits.FormatAddress(new OrganizationUnits.AddressParts(FullLine: " ", Line1: "", City: "  ")));
        Assert.Null(OrganizationUnits.FormatAddress((Adres?)null));
    }

    [Fact]
    public void TheDocumentFieldsAreAlwaysInTheJsonAndNullWhenUnknown()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        using var row = JsonDocument.Parse(JsonSerializer.Serialize(new DocumentListItemDto(), web));
        using var detail = JsonDocument.Parse(JsonSerializer.Serialize(new DocumentDto(), web));

        foreach (var name in new[] { "branchId", "branchSymbol", "numberExtension" })
        {
            Assert.Equal(JsonValueKind.Null, row.RootElement.GetProperty(name).ValueKind);
            Assert.Equal(JsonValueKind.Null, detail.RootElement.GetProperty(name).ValueKind);
        }
    }

    [Fact]
    public void TheUnitJsonHasTheContractFields()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var unit = new BranchDto { Id = ItBranchId, Symbol = "IT", Name = "IT", Address = "Łódź", IsActive = true, ParentId = HeadOfficeId };

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(unit, web));

        Assert.Equal(
            new[] { "address", "id", "isActive", "isHeadOffice", "name", "parentId", "symbol" },
            json.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
    }
}
