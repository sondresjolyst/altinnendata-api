using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>
/// The page sections endpoints serve the about page next to the home page, each with its own rows.
/// </summary>
public class PageSectionsTests : IClassFixture<BadRequestsTests.ApiFactory>
{
    private const string AdminEmail = "admin@altinnendata.invalid";
    private const string AdminPassword = "Password1!";

    private readonly BadRequestsTests.ApiFactory _factory;

    public PageSectionsTests(BadRequestsTests.ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task About_WithNoSections_ReturnsEmptyArray()
    {
        // A database of its own, since the other tests in this class save the about page.
        await using var factory = new BadRequestsTests.ApiFactory();
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/content/about?locale=en", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Admin_SavesAbout_AndGetReturnsIt()
    {
        var client = await SignedInAsync();
        const string about = """[{"type":"hero","title":"Om oss"}]""";

        var put = await client.SendAsync(Put("about", "no", about), TestContext.Current.CancellationToken);
        var get = await _factory.CreateClient().GetAsync("/api/content/about?locale=no", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(about, await get.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SavingAbout_LeavesHomeUnchanged()
    {
        var client = await SignedInAsync();
        const string home = """[{"type":"hero","title":"Velkommen"}]""";
        const string about = """[{"type":"text","title":"Hvem vi er"}]""";

        (await client.SendAsync(Put("home", "en", home), TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        (await client.SendAsync(Put("about", "en", about), TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var anonymous = _factory.CreateClient();
        Assert.Equal(home, await anonymous.GetStringAsync("/api/content/home?locale=en", TestContext.Current.CancellationToken));
        Assert.Equal(about, await anonymous.GetStringAsync("/api/content/about?locale=en", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnknownKey_Returns404()
    {
        var get = await _factory.CreateClient().GetAsync("/api/content/contact", TestContext.Current.CancellationToken);
        var put = await (await SignedInAsync()).SendAsync(Put("contact", "no", "[]"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
    }

    [Fact]
    public async Task SignedOut_SavingAbout_IsRejected()
    {
        var response = await _factory.CreateClient().SendAsync(Put("about", "no", "[]"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static HttpRequestMessage Put(string key, string locale, string json) => new(HttpMethod.Put, $"/api/content/{key}?locale={locale}")
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private async Task<HttpClient> SignedInAsync()
    {
        var client = _factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = AdminEmail, password = AdminPassword }, TestContext.Current.CancellationToken);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<TokenResponse>(TestContext.Current.CancellationToken))!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private sealed record TokenResponse(string Token);
}

/// <summary>
/// The migration that adds the page key keeps the home page rows the table already holds.
/// </summary>
[Collection("postgres")]
public class PageSectionsKeyMigrationTests(PostgresDatabase postgres)
{
    private const string BeforeKey = "20261220082835_AddMcpAuthorization";

    [Fact]
    public async Task ExistingRows_BecomeTheHomePage()
    {
        await using var db = await postgres.NewContextAsync();
        var ct = TestContext.Current.CancellationToken;
        await db.Database.MigrateAsync(BeforeKey, ct);
        await db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "HomePageContents" ("Locale", "SectionsJson", "UpdatedAt") VALUES ('no', '[{{"title":"Hei"}}]', '2026-12-01T00:00:00Z'), ('en', '[{{"title":"Hi"}}]', '2026-12-01T00:00:00Z')""", ct);

        await db.Database.MigrateAsync(ct);

        var rows = await db.PageSections.AsNoTracking().OrderBy(p => p.Locale).ToListAsync(ct);
        Assert.Equal(["en", "no"], rows.Select(r => r.Locale));
        Assert.All(rows, r => Assert.Equal("home", r.Key));
        Assert.Equal("""[{"title":"Hei"}]""", rows[1].SectionsJson);
    }

    [Fact]
    public async Task HomeAndAbout_ShareALocale()
    {
        await using var db = await postgres.NewContextAsync();
        var ct = TestContext.Current.CancellationToken;

        db.PageSections.Add(new() { Key = "home", Locale = "no", SectionsJson = "[]", UpdatedAt = DateTime.UtcNow });
        db.PageSections.Add(new() { Key = "about", Locale = "no", SectionsJson = "[]", UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);

        db.PageSections.Add(new() { Key = "about", Locale = "no", SectionsJson = "[]", UpdatedAt = DateTime.UtcNow });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
    }

    [Fact]
    public async Task Down_KeepsHomeAndDropsOtherPages()
    {
        await using var db = await postgres.NewContextAsync();
        var ct = TestContext.Current.CancellationToken;
        db.PageSections.Add(new() { Key = "home", Locale = "no", SectionsJson = "[1]", UpdatedAt = DateTime.UtcNow });
        db.PageSections.Add(new() { Key = "about", Locale = "no", SectionsJson = "[2]", UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);

        await db.Database.MigrateAsync(BeforeKey, ct);

        var json = await db.Database.SqlQueryRaw<string>("""SELECT "SectionsJson" AS "Value" FROM "HomePageContents" """).ToListAsync(ct);
        Assert.Equal(["[1]"], json);

        var indexes = await db.Database.SqlQueryRaw<string>("""SELECT indexname AS "Value" FROM pg_indexes WHERE tablename = 'HomePageContents' ORDER BY indexname""").ToListAsync(ct);
        Assert.Equal(["IX_HomePageContents_Locale", "PK_HomePageContents"], indexes);
        var columns = await db.Database.SqlQueryRaw<string>("""SELECT column_name AS "Value" FROM information_schema.columns WHERE table_name = 'HomePageContents' AND column_name = 'Key'""").ToListAsync(ct);
        Assert.Empty(columns);
    }
}
