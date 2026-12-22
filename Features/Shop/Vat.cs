using altinnendata_api.Models.Shop;

namespace altinnendata_api.Features.Shop
{
    /// <summary>
    /// Norwegian VAT on the shop's prices. Prices include VAT, so the VAT is the part of a price above the price
    /// without it. Amounts are øre and rates are basis points, 2500 for 25 %.
    /// </summary>
    public static class Vat
    {
        /// <summary>The standard rate, 25 %, on new goods and on the delivery that goes with them.</summary>
        public const int StandardRateBasisPoints = 2500;

        /// <summary>The rate a new order gets: the standard rate while the business is VAT registered, otherwise none.</summary>
        public static int RateFor(bool vatRegistered) => vatRegistered ? StandardRateBasisPoints : 0;

        /// <summary>The VAT in a price that includes it, rounded half away from zero to whole øre.</summary>
        public static int PartOf(int grossInOre, int rateBasisPoints) =>
            rateBasisPoints == 0
                ? 0
                : (int)Math.Round(grossInOre * (decimal)rateBasisPoints / (10_000 + rateBasisPoints), MidpointRounding.AwayFromZero);

        /// <summary>The VAT on the order's build line.</summary>
        public static int BuildOf(Order o) => PartOf(o.BuildPriceInOre, o.VatRateBasisPoints);

        /// <summary>The VAT on the order's delivery line.</summary>
        public static int DeliveryOf(Order o) => PartOf(o.DeliveryPriceInOre, o.VatRateBasisPoints);

        /// <summary>The VAT on the order, the sum of the VAT on each line.</summary>
        public static int Of(Order o) => BuildOf(o) + DeliveryOf(o);

        /// <summary>The rate as a percentage, <c>25 %</c> and <c>12,5 %</c> in Norwegian, <c>25%</c> and <c>12.5%</c> in English.</summary>
        public static string PercentText(int rateBasisPoints, bool norwegian)
        {
            var text = (rateBasisPoints / 100m).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            return norwegian ? $"{text.Replace('.', ',')} %" : $"{text}%";
        }
    }
}
