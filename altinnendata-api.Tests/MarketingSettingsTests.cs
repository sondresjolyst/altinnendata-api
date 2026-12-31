using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using altinnendata_api.Constants;
using altinnendata_api.Features.Marketing;
using altinnendata_api.Features.Shop;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

public class MarketingSettingsTests : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ApplicationDbContext> SeededDb()
    {
        var db = CreateDbContext();
        await ShopSeed.EnsureAsync(db, default);
        return db;
    }

    private static UpdateMarketingSettingsDto Dto(string? id, string? tikTok = null, string? ga = null) =>
        new() { MetaPixelId = id, TikTokPixelId = tikTok, GoogleAnalyticsId = ga };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("12345678901234567890")]
    [InlineData(" 1234567890 ")]
    public void Validator_AcceptsEmptyOrFiveToTwentyDigits(string? id)
    {
        Assert.True(new UpdateMarketingSettingsValidator().Validate(Dto(id)).IsValid);
    }

    [Theory]
    [InlineData("1234")]
    [InlineData("123456789012345678901")]
    [InlineData("12a45")]
    [InlineData("123 456")]
    [InlineData("-12345")]
    [InlineData("12345.6")]
    [InlineData("١٢٣٤٥٦")]
    [InlineData("<script>")]
    public void Validator_RefusesAnythingElse_OnTheMetaPixelIdField(string id)
    {
        var result = new UpdateMarketingSettingsValidator().Validate(Dto(id));

        Assert.False(result.IsValid);
        Assert.Equal(["metaPixelId"], result.ToDictionary().Keys);
    }

    private const string TikTokId = "BRU69P41M9ALI4R4B2QG";
    private const string TikTokMessage = "The TikTok Pixel ID must be 10 to 32 capital letters and digits.";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(TikTokId)]
    [InlineData("ABCDE12345")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ012345")]
    [InlineData("0123456789")]
    [InlineData(" BRU69P41M9ALI4R4B2QG ")]
    public void Validator_AcceptsEmptyOrTenToThirtyTwoCapitalLettersAndDigits_ForTikTok(string? id)
    {
        Assert.True(new UpdateMarketingSettingsValidator().Validate(Dto(null, id)).IsValid);
    }

    [Theory]
    [InlineData("bru69p41m9ali4r4b2qg")]
    [InlineData("BRU69P41M9aLI4R4B2QG")]
    [InlineData("ABCDE1234")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456")]
    [InlineData("<script>")]
    [InlineData("<SCRIPT>ALERT(1)</SCRIPT>")]
    [InlineData("BRU69P41 M9ALI4R4B2QG")]
    [InlineData("BRU69P41\tM9ALI4R4B2QG")]
    [InlineData("BRU69P41M9ÆLI4R4B2QG")]
    [InlineData("BRU69P41M9ÀLI4R4B2QG")]
    [InlineData("ＢＲＵ69Ｐ41Ｍ9ＡＬＩ4Ｒ4Ｂ2ＱＧ")]
    [InlineData("BRU69P41M9ALI4R4B٢QG")]
    [InlineData("BRU69P41-M9ALI4R4B2QG")]
    [InlineData("BRU69P41M9ALI4R4B2QG\nX")]
    public void Validator_RefusesAnythingElse_OnTheTikTokPixelIdField(string id)
    {
        var result = new UpdateMarketingSettingsValidator().Validate(Dto("1234567890", id));

        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("tikTokPixelId", error.PropertyName);
        Assert.Equal(TikTokMessage, error.ErrorMessage);
    }

    [Fact]
    public void Validator_ReportsEachInvalidId_UnderItsOwnField()
    {
        var result = new UpdateMarketingSettingsValidator().Validate(Dto("12ab", "bad", "UA-1"));

        Assert.Equal(["googleAnalyticsId", "metaPixelId", "tikTokPixelId"], result.ToDictionary().Keys.Order());
    }

    [Fact]
    public async Task Update_StoresTheTrimmedId_AndThePublicConfigReturnsIt()
    {
        await using var db = await SeededDb();
        var before = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        (await db.ShopSettings.SingleAsync(Ct)).UpdatedAt = before;
        await db.SaveChangesAsync(Ct);

        var ok = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(Dto(" 1234567890 "), db, Ct));

        Assert.Equal("1234567890", ok.Value!.MetaPixelId);
        var stored = await db.ShopSettings.AsNoTracking().SingleAsync(Ct);
        Assert.Equal("1234567890", stored.MetaPixelId);
        Assert.True(stored.UpdatedAt > before);
        var admin = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.GetAdmin(db, Ct));
        Assert.Equal("1234567890", admin.Value!.MetaPixelId);
        var config = Assert.IsType<Ok<MarketingConfigDto>>(await MarketingSettingsEndpoints.GetPublic(db, Ct));
        Assert.Equal(new MarketingConfigDto("1234567890", null, null), config.Value);
    }

    [Theory]
    [InlineData("BRU69P41M9ALI4R4B2QG\n")]
    [InlineData(" BRU69P41M9ALI4R4B2QG ")]
    [InlineData("　BRU69P41M9ALI4R4B2QG　")]
    [InlineData(" 　BRU69P41M9ALI4R4B2QG　 ")]
    public async Task Update_TrimsSurroundingWhitespace_FromTheTikTokId(string padded)
    {
        Assert.True(new UpdateMarketingSettingsValidator().Validate(Dto(null, padded)).IsValid);
        await using var db = await SeededDb();

        var ok = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(Dto(null, padded), db, Ct));

        Assert.Equal(TikTokId, ok.Value!.TikTokPixelId);
        Assert.Equal(TikTokId, (await db.ShopSettings.AsNoTracking().SingleAsync(Ct)).TikTokPixelId);
    }

    [Fact]
    public async Task Update_LeavesTheShopSettingsAlone()
    {
        await using var db = await SeededDb();
        var shop = await db.ShopSettings.SingleAsync(Ct);
        shop.VippsTestMode = false;
        await db.SaveChangesAsync(Ct);

        await MarketingSettingsEndpoints.Update(Dto("1234567890"), db, Ct);

        var stored = await db.ShopSettings.AsNoTracking().SingleAsync(Ct);
        Assert.False(stored.VippsTestMode);
        Assert.Equal(Models.Shop.BuyButtonMode.Off, stored.BuyButton);
    }

    private sealed class TestAuth(Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Role", out var role)) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "me"), new Claim(ClaimTypes.Role, role.ToString())], "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync()
    {
        var name = Guid.NewGuid().ToString();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(name));
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", null);
        builder.Services.AddAuthorization(o => o.AddPolicy(Policies.Admin, p => p.RequireRole(RoleNames.Admin)));
        builder.Services.AddValidatorsFromAssemblyContaining<Program>();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        new MarketingSettingsEndpoints.Endpoints().Map(app);
        await using (var scope = app.Services.CreateAsyncScope())
            await ShopSeed.EnsureAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), Ct);
        await app.StartAsync(Ct);
        return (app, app.GetTestClient());
    }

    private static HttpRequestMessage Put(string? role, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/admin/marketing/settings") { Content = JsonContent.Create(body) };
        if (role != null) request.Headers.Add("X-Role", role);
        return request;
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("User", HttpStatusCode.Forbidden)]
    public async Task Http_OnlyAnAdminCanReadOrChangeTheSettings(string? role, HttpStatusCode expected)
    {
        var (app, client) = await StartAsync();
        await using var _ = app;

        Assert.Equal(expected, (await client.SendAsync(Put(role, new { metaPixelId = "1234567890" }), Ct)).StatusCode);
        var get = new HttpRequestMessage(HttpMethod.Get, "/api/admin/marketing/settings");
        if (role != null) get.Headers.Add("X-Role", role);
        Assert.Equal(expected, (await client.SendAsync(get, Ct)).StatusCode);

        Assert.Equal("{\"metaPixelId\":null,\"tikTokPixelId\":null,\"googleAnalyticsId\":null}", await client.GetStringAsync("/api/marketing/config", Ct));
    }

    [Fact]
    public async Task Http_AdminSetsTheId_ThePublicConfigShowsIt_AndAnInvalidIdIsRefused()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;

        var saved = await client.SendAsync(Put(RoleNames.Admin, new { metaPixelId = "1234567890" }), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var config = await client.GetAsync("/api/marketing/config", Ct);
        Assert.Equal("no-cache", config.Headers.CacheControl?.ToString());
        Assert.Equal("{\"metaPixelId\":\"1234567890\",\"tikTokPixelId\":null,\"googleAnalyticsId\":null}", await client.GetStringAsync("/api/marketing/config", Ct));

        var refused = await client.SendAsync(Put(RoleNames.Admin, new { metaPixelId = "12ab" }), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["metaPixelId"], problem.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Equal("{\"metaPixelId\":\"1234567890\",\"tikTokPixelId\":null,\"googleAnalyticsId\":null}", await client.GetStringAsync("/api/marketing/config", Ct));

        var cleared = await client.SendAsync(Put(RoleNames.Admin, new { metaPixelId = "" }), Ct);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal("{\"metaPixelId\":null,\"tikTokPixelId\":null,\"googleAnalyticsId\":null}", await client.GetStringAsync("/api/marketing/config", Ct));
    }

    private const string GaId = "G-XYZ123ABC4";
    private const string GaMessage = "The Google Analytics measurement ID must be G- followed by 4 to 20 capital letters and digits.";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(GaId)]
    [InlineData("G-ABCD")]
    [InlineData("G-1234")]
    [InlineData("G-ABCDEFGHIJ0123456789")]
    [InlineData(" G-XYZ123ABC4 ")]
    public void Validator_AcceptsEmptyOrGFollowedByFourToTwentyCapitalLettersAndDigits_ForGoogleAnalytics(string? id)
    {
        Assert.True(new UpdateMarketingSettingsValidator().Validate(Dto(null, null, id)).IsValid);
    }

    [Theory]
    [InlineData("g-xyz123abc4")]
    [InlineData("g-XYZ123ABC4")]
    [InlineData("G-xyz123abc4")]
    [InlineData("G-XYZ123aBC4")]
    [InlineData("UA-12345678-1")]
    [InlineData("UA-123456789")]
    [InlineData("GT-XYZ123ABC4")]
    [InlineData("AW-123456789")]
    [InlineData("XYZ123ABC4")]
    [InlineData("G-")]
    [InlineData("G-ABC")]
    [InlineData("G-ABCDEFGHIJ01234567890")]
    [InlineData("G_XYZ123ABC4")]
    [InlineData("G-XYZ123-ABC4")]
    [InlineData("<script>")]
    [InlineData("G-<SCRIPT>ALERT(1)</SCRIPT>")]
    [InlineData("G-XYZ'\"ONLOAD")]
    [InlineData("G-XYZ123 ABC4")]
    [InlineData("G-XYZ123\tABC4")]
    [InlineData("G-XYZ123ABC4\nX")]
    [InlineData("G-XYZ123ÆBC4")]
    [InlineData("Ｇ-XYZ123ABC4")]
    [InlineData("G-XYZ12٣ABC4")]
    public void Validator_RefusesAnythingElse_OnTheGoogleAnalyticsIdField(string id)
    {
        var result = new UpdateMarketingSettingsValidator().Validate(Dto("1234567890", TikTokId, id));

        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("googleAnalyticsId", error.PropertyName);
        Assert.Equal(GaMessage, error.ErrorMessage);
    }

    [Theory]
    [InlineData("G-XYZ123ABC4\n")]
    [InlineData(" G-XYZ123ABC4 ")]
    [InlineData("　G-XYZ123ABC4　")]
    [InlineData(" 　G-XYZ123ABC4　 ")]
    public async Task Update_TrimsSurroundingWhitespace_FromTheGoogleAnalyticsId(string padded)
    {
        Assert.True(new UpdateMarketingSettingsValidator().Validate(Dto(null, null, padded)).IsValid);
        await using var db = await SeededDb();

        var ok = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(Dto(null, null, padded), db, Ct));

        Assert.Equal(GaId, ok.Value!.GoogleAnalyticsId);
        Assert.Equal(GaId, (await db.ShopSettings.AsNoTracking().SingleAsync(Ct)).GoogleAnalyticsId);
    }

    [Fact]
    public async Task Update_StoresAllThreeIds_AndTheAdminViewAndPublicConfigReturnThem()
    {
        await using var db = await SeededDb();
        Assert.Null(Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.GetAdmin(db, Ct)).Value!.GoogleAnalyticsId);

        var ok = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(Dto("1234567890", TikTokId, $" {GaId} "), db, Ct));

        Assert.Equal(new MarketingSettingsDto("1234567890", TikTokId, GaId, false, false, false), ok.Value);
        Assert.Equal(GaId, (await db.ShopSettings.AsNoTracking().SingleAsync(Ct)).GoogleAnalyticsId);
        Assert.Equal(new MarketingSettingsDto("1234567890", TikTokId, GaId, false, false, false),
            Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.GetAdmin(db, Ct)).Value);
        Assert.Equal(new MarketingConfigDto("1234567890", TikTokId, GaId),
            Assert.IsType<Ok<MarketingConfigDto>>(await MarketingSettingsEndpoints.GetPublic(db, Ct)).Value);
    }

    [Theory]
    [InlineData("meta", null)]
    [InlineData("meta", "  ")]
    [InlineData("tikTok", null)]
    [InlineData("tikTok", "  ")]
    [InlineData("ga", null)]
    [InlineData("ga", "  ")]
    public async Task Update_WithAMissingOrEmptyId_TurnsThatToolOff_AndKeepsTheOthers(string field, string? empty)
    {
        await using var db = await SeededDb();
        await MarketingSettingsEndpoints.Update(Dto("1234567890", TikTokId, GaId), db, Ct);
        var expected = new MarketingConfigDto(
            field == "meta" ? null : "1234567890", field == "tikTok" ? null : TikTokId, field == "ga" ? null : GaId);

        var ok = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(Dto(
            field == "meta" ? empty : "1234567890", field == "tikTok" ? empty : TikTokId, field == "ga" ? empty : GaId), db, Ct));

        Assert.Equal(new MarketingSettingsDto(expected.MetaPixelId, expected.TikTokPixelId, expected.GoogleAnalyticsId, false, false, false), ok.Value);
        var stored = await db.ShopSettings.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(expected, new MarketingConfigDto(stored.MetaPixelId, stored.TikTokPixelId, stored.GoogleAnalyticsId));
        Assert.Equal(expected, Assert.IsType<Ok<MarketingConfigDto>>(await MarketingSettingsEndpoints.GetPublic(db, Ct)).Value);
    }

    private const string MetaToken = "EAAGm0PX4ZCpsBAMetaTokenForTests0123456789";
    private const string TikTokToken = "tt-events-token-for-tests-0123456789abcdef";
    private const string GaSecret = "Pv0sAFxDQ_-ECIZMZY5zkw";

    [Theory]
    [InlineData("abcdefghij0123456789")]
    [InlineData(" abcdefghij0123456789 ")]
    [InlineData(MetaToken)]
    public void Validator_AcceptsATokenOf20To512PrintableCharacters(string token)
    {
        Assert.True(new UpdateMarketingSettingsValidator().Validate(new UpdateMarketingSettingsDto { MetaCapiToken = token, TikTokEventsToken = token, GoogleAnalyticsApiSecret = token }).IsValid);
        Assert.True(new UpdateMarketingSettingsValidator().Validate(new UpdateMarketingSettingsDto { GoogleAnalyticsApiSecret = GaSecret }).IsValid);
        Assert.True(new UpdateMarketingSettingsValidator().Validate(new UpdateMarketingSettingsDto { MetaCapiToken = new string('a', 512) }).IsValid);
    }

    [Theory]
    [InlineData("abcdefghij012345678")]
    [InlineData("   ")]
    [InlineData("abcdefghij 0123456789")]
    [InlineData("abcdefghij\t0123456789")]
    [InlineData("abcdefghijæ0123456789")]
    [InlineData("abcdefghij\00123456789")]
    public void Validator_RefusesAnInvalidToken_UnderItsField_WithoutEchoingIt(string token)
    {
        var result = new UpdateMarketingSettingsValidator().Validate(new UpdateMarketingSettingsDto { MetaCapiToken = token, TikTokEventsToken = token, GoogleAnalyticsApiSecret = token });

        Assert.Equal(["googleAnalyticsApiSecret", "metaCapiToken", "tikTokEventsToken"], result.ToDictionary().Keys.Order());
        if (token.Trim().Length > 0) Assert.All(result.Errors, e => Assert.DoesNotContain(token.Trim(), e.ErrorMessage));
        Assert.False(new UpdateMarketingSettingsValidator().Validate(new UpdateMarketingSettingsDto { TikTokEventsToken = new string('a', 513) }).IsValid);
    }

    [Fact]
    public async Task Update_StoresTheTrimmedTokens_KeepsThemWhenMissing_AndClearsThemWhenEmpty()
    {
        await using var db = await SeededDb();

        var set = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(
            new UpdateMarketingSettingsDto { MetaPixelId = "1234567890", MetaCapiToken = $" {MetaToken} ", TikTokEventsToken = TikTokToken, GoogleAnalyticsApiSecret = $" {GaSecret} " }, db, Ct));
        Assert.Equal(new MarketingSettingsDto("1234567890", null, null, true, true, true), set.Value);
        var stored = await db.ShopSettings.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(MetaToken, stored.MetaCapiToken);
        Assert.Equal(TikTokToken, stored.TikTokEventsToken);
        Assert.Equal(GaSecret, stored.GoogleAnalyticsApiSecret);

        // The IDs keep their full-replace meaning, the tokens stay.
        var kept = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(new UpdateMarketingSettingsDto(), db, Ct));
        Assert.Equal(new MarketingSettingsDto(null, null, null, true, true, true), kept.Value);
        stored = await db.ShopSettings.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(MetaToken, stored.MetaCapiToken);
        Assert.Equal(TikTokToken, stored.TikTokEventsToken);
        Assert.Equal(GaSecret, stored.GoogleAnalyticsApiSecret);

        var cleared = Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.Update(new UpdateMarketingSettingsDto { MetaCapiToken = "", GoogleAnalyticsApiSecret = "" }, db, Ct));
        Assert.Equal(new MarketingSettingsDto(null, null, null, false, true, false), cleared.Value);
        stored = await db.ShopSettings.AsNoTracking().SingleAsync(Ct);
        Assert.Null(stored.MetaCapiToken);
        Assert.Null(stored.GoogleAnalyticsApiSecret);
        Assert.Equal(TikTokToken, stored.TikTokEventsToken);
        Assert.Equal(new MarketingSettingsDto(null, null, null, false, true, false),
            Assert.IsType<Ok<MarketingSettingsDto>>(await MarketingSettingsEndpoints.GetAdmin(db, Ct)).Value);
    }

    [Fact]
    public async Task Http_TheTokensAreWriteOnly_AndNeverInAnyAnswer()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;

        var saved = await client.SendAsync(Put(RoleNames.Admin, new { metaPixelId = "1234567890", metaCapiToken = MetaToken, tikTokEventsToken = TikTokToken, googleAnalyticsApiSecret = GaSecret }), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        const string adminBoth = "{\"metaPixelId\":\"1234567890\",\"tikTokPixelId\":null,\"googleAnalyticsId\":null,\"metaCapiTokenSet\":true,\"tikTokEventsTokenSet\":true,\"googleAnalyticsApiSecretSet\":true}";
        Assert.Equal(adminBoth, await saved.Content.ReadAsStringAsync(Ct));

        var get = new HttpRequestMessage(HttpMethod.Get, "/api/admin/marketing/settings");
        get.Headers.Add("X-Role", RoleNames.Admin);
        var read = await (await client.SendAsync(get, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Equal(adminBoth, read);
        Assert.DoesNotContain(GaSecret, read);
        Assert.Equal("{\"metaPixelId\":\"1234567890\",\"tikTokPixelId\":null,\"googleAnalyticsId\":null}", await client.GetStringAsync("/api/marketing/config", Ct));

        const string bad = "short token value";
        var refused = await client.SendAsync(Put(RoleNames.Admin, new { metaPixelId = "1234567890", tikTokEventsToken = bad }), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var refusedBody = await refused.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(bad, refusedBody);
        using (var problem = JsonDocument.Parse(refusedBody))
            Assert.Equal(["tikTokEventsToken"], problem.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name));

        var kept = await client.SendAsync(Put(RoleNames.Admin, new { metaPixelId = "1234567890" }), Ct);
        Assert.Equal(adminBoth, await kept.Content.ReadAsStringAsync(Ct));

        var cleared = await client.SendAsync(Put(RoleNames.Admin, new { metaPixelId = "1234567890", metaCapiToken = "", tikTokEventsToken = (string?)null }), Ct);
        Assert.Equal("{\"metaPixelId\":\"1234567890\",\"tikTokPixelId\":null,\"googleAnalyticsId\":null,\"metaCapiTokenSet\":false,\"tikTokEventsTokenSet\":true,\"googleAnalyticsApiSecretSet\":true}",
            await cleared.Content.ReadAsStringAsync(Ct));
    }
}
