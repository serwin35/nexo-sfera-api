using System.Text.Json;
using InsERT.Moria.ModelDanych;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Dto;
using Xunit;

namespace NexoSferaApi.Tests;

/// <summary>
/// Model, group and kind of a product card come from the typed navigation properties (COD-1261). The mapper read them as
/// database columns (<c>Model_Id</c>, <c>Grupa_Id</c>, <c>Rodzaj_Id</c>), which are not members of <c>Asortyment</c>:
/// every card came back outside a model, without a group and as goods.
/// </summary>
/// <remarks>
/// The kinds are built the way the SDK checks them (<c>RodzajeAsortymentowExtensions</c>): a service keeps no stock and is
/// not an additional fee, goods have <c>Podrodzaj</c> 0 and a kit 2.
/// </remarks>
public sealed class ProductCardLinksTests
{
    private static RodzajAsortymentu GoodsKind() => new() { Id = 1, Nazwa = "Towar", StanyMagazynowe = true, Podrodzaj = 0 };

    private static RodzajAsortymentu ServiceKind() => new() { Id = 2, Nazwa = "Usługa", StanyMagazynowe = false, DodatkowaOplata = false };

    private static RodzajAsortymentu KitKind() => new() { Id = 3, Nazwa = "Komplet", StanyMagazynowe = true, Podrodzaj = 2 };

    private static Model ShirtModel() => new() { Id = 41, Nazwa = "Koszulka T-Shirt", Sygnatura = new Sygnatura { PelnaSygnatura = "DMSUDKP03820" } };

    [Fact]
    public void AGoodsCardWithAModelIsAVariantOfThatModel()
    {
        var dto = new ProductDto();

        ProductReader.Enrich(dto, new Asortyment { Id = 501, Model = ShirtModel(), Rodzaj = GoodsKind() });

        Assert.Equal(41, dto.ModelId);
        Assert.Equal("DMSUDKP03820", dto.ModelSignature);
        Assert.True(dto.IsVariant);
        Assert.Equal(ProductType.Goods, dto.Type);
        Assert.Equal("Towar", dto.KindName);
    }

    [Fact]
    public void ACardOutsideAModelIsNoVariant()
    {
        var dto = new ProductDto();

        ProductReader.Enrich(dto, new Asortyment { Id = 502, Rodzaj = GoodsKind() });

        Assert.Null(dto.ModelId);
        Assert.Null(dto.ModelSignature);
        Assert.False(dto.IsVariant);
    }

    [Fact]
    public void AGoodsCardInAGroupReportsTheGroup()
    {
        var dto = new ProductDto();

        ProductReader.Enrich(dto, new Asortyment { Id = 503, Grupa = new GrupaAsortymentu { Id = 7, Nazwa = "Odzież" }, Rodzaj = GoodsKind() });

        Assert.Equal(7, dto.GroupId);
        Assert.Equal("Odzież", dto.GroupName);
    }

    [Fact]
    public void AServiceIsReportedAsAService()
    {
        var dto = new ProductDto();
        var service = new Asortyment { Id = 504, Rodzaj = ServiceKind() };

        ProductReader.Enrich(dto, service);

        Assert.Equal(ProductType.Service, dto.Type);
        Assert.Equal("Usługa", dto.KindName);
        Assert.False(ProductReader.IsKit(service));
    }

    [Fact]
    public void AKitIsReportedAsAKit()
    {
        var dto = new ProductDto();
        var kit = new Asortyment { Id = 505, Rodzaj = KitKind() };

        ProductReader.Enrich(dto, kit);

        Assert.Equal(ProductType.Set, dto.Type);
        Assert.True(ProductReader.IsKit(kit));
        Assert.False(ProductReader.IsKit(new Asortyment { Id = 506, Rodzaj = GoodsKind() }));
    }

    [Fact]
    public void LinkedCardsFlagAndFundComeFromTheirNavigations()
    {
        var dto = new ProductDto();
        var card = new Asortyment
        {
            Id = 507,
            Rodzaj = GoodsKind(),
            AsortymentPowiazany = new Asortyment { Id = 611 },
            UslugaRec = new Asortyment { Id = 612 },
            FlagaWlasna = new FlagaWlasna { Id = 13 },
            Fundusz = new FunduszPromocji { Id = 14 },
        };
        // The SDK sets the foreign key of the linked fee (PowiazanaOplata) itself; its setter is not public.
        typeof(Asortyment).GetProperty(nameof(Asortyment.AsortymentId))!.SetValue(card, 610);

        ProductReader.Enrich(dto, card);

        Assert.Equal(610, dto.AdditionalFeeProductId);
        Assert.Equal(611, dto.RelatedProductId);
        Assert.Equal(612, dto.RecServiceId);
        Assert.Equal(13, dto.CustomFlagId);
        Assert.Equal(14, dto.FundId);
    }

    [Fact]
    public void ACardThatIsNoAsortymentIsRefusedInsteadOfComingBackWithoutModelAndGroup()
    {
        Assert.Throws<ArgumentException>(() => ProductReader.Enrich(new ProductDto(), new object()));
    }

    [Fact]
    public void AListRowCarriesModelGroupAndKind()
    {
        var kinds = new Dictionary<int, ProductReader.Kind> { [2] = ProductReader.KindOf(ServiceKind()) };
        var row = new ProductReader.ListRow
        {
            Id = 508,
            Symbol = "DMSUDKP03820_S",
            KindId = 2,
            ModelId = 41,
            ModelSignature = " DMSUDKP03820 ",
            GroupId = 7,
            GroupName = "Odzież",
        };

        var item = ProductReader.ToListItem(row, kinds);

        Assert.Equal(41, item.ModelId);
        Assert.Equal("DMSUDKP03820", item.ModelSignature);
        Assert.True(item.IsVariant);
        Assert.Equal(7, item.GroupId);
        Assert.Equal(ProductType.Service, item.Type);
        Assert.Equal("Usługa", item.KindName);
    }

    [Fact]
    public void TheAdditionalFeeIsNoLongerCalledAParentProduct()
    {
        var json = JsonSerializer.Serialize(new ProductDto { AdditionalFeeProductId = 610 }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.DoesNotContain("parentProductId", json);
        Assert.Contains("\"additionalFeeProductId\":610", json);
    }
}
