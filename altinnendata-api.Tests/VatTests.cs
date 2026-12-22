using altinnendata_api.Features.Shop;
using altinnendata_api.Models.Shop;
using Xunit;

namespace altinnendata_api.Tests;

public class VatTests
{
    [Theory]
    [InlineData(1_299_000, 2500, 259_800)]
    [InlineData(19_900, 2500, 3_980)]
    [InlineData(1, 2500, 0)]
    [InlineData(3, 2500, 1)]
    [InlineData(12_345, 2500, 2_469)]
    [InlineData(999_999, 2500, 200_000)]
    [InlineData(14, 1200, 2)]
    [InlineData(1_299_000, 0, 0)]
    [InlineData(0, 2500, 0)]
    public void PartOf_SplitsTheVatOutOfAPriceThatIncludesIt_RoundingHalfAwayFromZero(int gross, int rate, int vat) =>
        Assert.Equal(vat, Vat.PartOf(gross, rate));

    [Fact]
    public void RateFor_IsTheStandardRateOnlyWhenRegistered()
    {
        Assert.Equal(2500, Vat.StandardRateBasisPoints);
        Assert.Equal(2500, Vat.RateFor(true));
        Assert.Equal(0, Vat.RateFor(false));
    }

    [Theory]
    [InlineData(2500, 259_800, 3_980, 263_780)]
    [InlineData(0, 0, 0, 0)]
    public void Of_IsTheSumOfTheLineVat(int rate, int buildVat, int deliveryVat, int vat)
    {
        var order = new Order
        {
            Reference = "r", VippsReference = "r", PublicToken = "t", Locale = "no",
            BuyerName = "n", BuyerEmail = "e", BuyerPhone = "p", DeliveryLabel = "d", BuildTitle = "b", BuildSlug = "s",
            BuildPriceInOre = 1_299_000, DeliveryPriceInOre = 19_900, TotalInOre = 1_318_900, VatRateBasisPoints = rate
        };

        Assert.Equal(buildVat, Vat.BuildOf(order));
        Assert.Equal(deliveryVat, Vat.DeliveryOf(order));
        Assert.Equal(vat, Vat.Of(order));
    }

    [Theory]
    [InlineData(2500, true, "25 %")]
    [InlineData(2500, false, "25%")]
    [InlineData(1250, true, "12,5 %")]
    [InlineData(1250, false, "12.5%")]
    public void PercentText_ReadsAsAPercentage(int rate, bool norwegian, string text) =>
        Assert.Equal(text, Vat.PercentText(rate, norwegian));
}
