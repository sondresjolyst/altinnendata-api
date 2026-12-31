using Microsoft.Extensions.Configuration;
using altinnendata_api.Services;
using Xunit;

namespace altinnendata_api.Tests;

public class SiteLinksTests
{
    private static IConfiguration Config(string? baseUrl) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Site:BaseUrl"] = baseUrl })
            .Build();

    [Theory]
    [InlineData("https://dev.altinnendata.no", "https://dev.altinnendata.no/no/reset-password")]
    [InlineData("https://www.altinnendata.no/", "https://www.altinnendata.no/no/reset-password")]
    [InlineData(null, "https://www.altinnendata.no/no/reset-password")]
    public void SetPassword_PointsAtTheConfiguredSiteOrProduction(string? baseUrl, string expected) =>
        Assert.Equal(expected, SiteLinks.SetPasswordPage(Config(baseUrl)));
}
