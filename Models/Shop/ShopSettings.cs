namespace altinnendata_api.Models.Shop
{
    public enum BuyButtonMode { Off, AdminsOnly, Everyone }

    /// <summary>The single settings row of the shop. <see cref="CreatedAt"/> is the baseline the terms pages are compared against.</summary>
    public class ShopSettings
    {
        public int Id { get; set; } = 1;
        public BuyButtonMode BuyButton { get; set; } = BuyButtonMode.Off;
        public bool VippsTestMode { get; set; } = true;

        /// <summary>The Meta Pixel ID, 5 to 20 digits. Null while the Pixel is off.</summary>
        public string? MetaPixelId { get; set; }

        /// <summary>The TikTok Pixel ID, 10 to 32 capital letters and digits. Null while the Pixel is off.</summary>
        public string? TikTokPixelId { get; set; }

        /// <summary>The Google Analytics 4 measurement ID, G- and 4 to 20 capital letters and digits. Null while Google Analytics is off.</summary>
        public string? GoogleAnalyticsId { get; set; }

        /// <summary>The access token for the Meta Conversions API. Write-only: no endpoint returns it.</summary>
        public string? MetaCapiToken { get; set; }

        /// <summary>The access token for the TikTok Events API. Write-only: no endpoint returns it.</summary>
        public string? TikTokEventsToken { get; set; }

        /// <summary>The API secret for the Google Analytics Measurement Protocol. Write-only: no endpoint returns it.</summary>
        public string? GoogleAnalyticsApiSecret { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
