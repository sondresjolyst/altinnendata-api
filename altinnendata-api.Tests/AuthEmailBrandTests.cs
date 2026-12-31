using altinnendata_api.Models.Admin;
using altinnendata_api.Services;
using Xunit;

namespace altinnendata_api.Tests;

public class AuthEmailBrandTests : TestBase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetBrandAsync_PassesTheRawOrgNumberAndTheVatFlag(bool vatRegistered)
    {
        await using var db = CreateDbContext();
        db.AppSettings.Add(new AppSettings
        {
            Id = 1,
            CompanyName = "Altinnendata",
            CompanyLegalName = "Altinnendata AS",
            OrgNumber = "923202374",
            VatRegistered = vatRegistered,
            StreetAddress = "Gate 1",
            PostalCode = "0150",
            AddressLocality = "Oslo",
            PublicEmail = "post@example.com",
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var brand = await new AuthEmailBrand(db).GetBrandAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Altinnendata", brand.Name);
        Assert.Equal("Altinnendata AS", brand.LegalName);
        Assert.Equal("923202374", brand.OrgNumber);
        Assert.Equal(vatRegistered, brand.VatRegistered);
        Assert.Equal("post@example.com", brand.Email);
        Assert.Equal(new AppSettings { StreetAddress = "Gate 1", PostalCode = "0150", AddressLocality = "Oslo" }.FormattedAddress, brand.Address);
    }
}
