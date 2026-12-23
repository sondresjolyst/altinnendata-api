using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Pages;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Finding the image ids in page sections.</summary>
public class PageSectionImageIdsTests
{
    [Fact]
    public void Finds_image_and_hero_background_ids_in_order()
    {
        var ids = PageSectionImageIds.Parse("""
            [{"type":"hero","backgroundImageId":"b"},{"type":"image","imageId":"a"},{"type":"image","imageId":"b"}]
            """);

        Assert.Equal(["b", "a"], ids);
    }

    [Fact]
    public void Finds_nested_ids_and_skips_empty_null_and_non_string_values()
    {
        var ids = PageSectionImageIds.Parse("""
            [{"type":"gallery","items":[{"imageId":"a"},{"imageId":null},{"imageId":""},{"imageId":7}]},{"type":"text","body":"imageId"},1]
            """);

        Assert.Equal(["a"], ids);
    }

    [Fact]
    public void Finds_content_image_urls_in_markdown_but_not_bare_ids_in_text()
    {
        const string a = "a0000000000000000000000000000000";
        const string b = "b0000000000000000000000000000000";
        const string c = "c0000000000000000000000000000000";
        var ids = PageSectionImageIds.Parse(
            "[{\"type\":\"text\",\"body\":\"![Verksted](/content-images/" + a + ") og ![](https://api.altinnendata.no/api/content-images/" + b + "?w=640)\"}," +
            "{\"type\":\"text\",\"body\":\"" + c + "\"}]");

        Assert.Equal([a, b], ids);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"imageId\":\"a\"}")]
    [InlineData("")]
    public void Anything_but_an_array_is_unreadable(string json) =>
        Assert.Null(PageSectionImageIds.Parse(json));
}

/// <summary>
/// The image rows of the home and about pages follow their saved sections per locale, and the orphan cleanup
/// keeps a page image that a build or article dropped.
/// </summary>
[Collection("postgres")]
public class PageSectionImagesTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChangeSource Admin = ChangeSource.Admin("admin-1");

    private static string ImageSection(string imageId) =>
        "{\"id\":\"s-" + imageId + "\",\"type\":\"image\",\"visible\":true,\"imageId\":\"" + imageId + "\",\"alt\":\"Alt\",\"layout\":\"standard\"}";

    private static string Sections(params string[] imageIds) => "[" + string.Join(",", imageIds.Select(ImageSection)) + "]";

    private static async Task<string> NewImageAsync(ApplicationDbContext db)
    {
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    private static PageSectionImageService Service(ApplicationDbContext db, ILogger<PageSectionImageService>? logger = null) =>
        new(db, CreateImageService(db), logger ?? new ListLogger<PageSectionImageService>());

    /// <summary>Saves the sections as the package's PUT does, then runs the save hook.</summary>
    private static async Task SaveAsync(ApplicationDbContext db, string key, string locale, string json)
    {
        var page = await db.PageSections.FirstOrDefaultAsync(p => p.Key == key && p.Locale == locale, Ct);
        if (page == null)
        {
            page = new() { Key = key, Locale = locale };
            db.PageSections.Add(page);
        }
        page.SectionsJson = json;
        page.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(Ct);
        await Service(db).SyncAsync(key, locale, Ct);
    }

    private async Task<bool> ExistsAsync(ApplicationDbContext db, string imageId)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.ContentImages.AnyAsync(i => i.Id == imageId, Ct);
    }

    private async Task<List<string>> RowsAsync(ApplicationDbContext db, string key, string locale)
    {
        await using var read = postgres.NewContextOn(db);
        return await read.PageSectionImages.Where(r => r.PageKey == key && r.Locale == locale)
            .Select(r => r.ContentImageId).OrderBy(i => i).ToListAsync(Ct);
    }

    private static T Ok<T>(ServiceResult<T> result)
    {
        Assert.True(result.Succeeded, $"Expected success, got error={result.Error}");
        return result.Value!;
    }

    private static CreateBuildDto Build(params string[] imageIds) => new()
    {
        Category = "gaming",
        Availability = "Available",
        PriceNok = 18990,
        Translations = [new BuildTranslationInput { Locale = "no", Title = "Gaming-PC", Summary = "Rask", Description = "Norsk" }],
        Components = [new BuildComponentInput { Name = "Ryzen 7", SortOrder = 0 }],
        ImageIds = [.. imageIds]
    };

    private static ArticleInput Article(string sections) =>
        new(null, false, null, [new ArticleTranslationInput("no", "Tittel", "Sammendrag", JsonDocument.Parse(sections).RootElement.Clone())]);

    [Theory]
    [InlineData("home")]
    [InlineData("about")]
    public async Task An_image_dropped_from_a_page_is_deleted(string key)
    {
        await using var db = await postgres.NewContextAsync();
        var kept = await NewImageAsync(db);
        var dropped = await NewImageAsync(db);

        await SaveAsync(db, key, "no", Sections(kept, dropped));
        Assert.Equal(new[] { kept, dropped }.Order(), await RowsAsync(db, key, "no"));

        await SaveAsync(db, key, "no", Sections(kept));

        Assert.Equal([kept], await RowsAsync(db, key, "no"));
        Assert.False(await ExistsAsync(db, dropped));
        Assert.True(await ExistsAsync(db, kept));
    }

    [Fact]
    public async Task A_hero_background_counts_as_use()
    {
        await using var db = await postgres.NewContextAsync();
        var background = await NewImageAsync(db);

        await SaveAsync(db, "home", "no", "[{\"id\":\"h\",\"type\":\"hero\",\"visible\":true,\"backgroundImageId\":\"" + background + "\"}]");
        await CreateImageService(db).DeleteOrphansAsync([background], Ct);

        Assert.Equal([background], await RowsAsync(db, "home", "no"));
        Assert.True(await ExistsAsync(db, background));
    }

    [Fact]
    public async Task An_image_dropped_from_one_locale_stays_while_the_other_uses_it()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        await SaveAsync(db, "about", "no", Sections(image));
        await SaveAsync(db, "about", "en", Sections(image));

        await SaveAsync(db, "about", "en", "[]");
        Assert.True(await ExistsAsync(db, image));
        Assert.Equal([image], await RowsAsync(db, "about", "no"));

        await SaveAsync(db, "about", "no", "[]");
        Assert.False(await ExistsAsync(db, image));
    }

    [Fact]
    public async Task An_image_dropped_from_one_page_stays_while_the_other_uses_it()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        await SaveAsync(db, "home", "no", Sections(image));
        await SaveAsync(db, "about", "no", Sections(image));

        await SaveAsync(db, "home", "no", "[]");
        Assert.True(await ExistsAsync(db, image));

        await SaveAsync(db, "about", "no", "[]");
        Assert.False(await ExistsAsync(db, image));
    }

    [Theory]
    [InlineData("home")]
    [InlineData("about")]
    public async Task An_image_dropped_from_a_page_stays_while_a_build_uses_it(string key)
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        Ok(await CreateBuildService(db).CreateAsync(Build(image), Admin, Ct));
        await SaveAsync(db, key, "no", Sections(image));

        await SaveAsync(db, key, "no", "[]");

        Assert.Empty(await RowsAsync(db, key, "no"));
        Assert.True(await ExistsAsync(db, image));
    }

    [Theory]
    [InlineData("home")]
    [InlineData("about")]
    public async Task An_image_dropped_from_a_page_stays_while_an_article_uses_it(string key)
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        Ok(await CreateArticleService(db).CreateAsync(Article(Sections(image)), Admin, Ct));
        await SaveAsync(db, key, "en", Sections(image));

        await SaveAsync(db, key, "en", "[]");

        Assert.True(await ExistsAsync(db, image));
    }

    [Theory]
    [InlineData("home", "no")]
    [InlineData("about", "en")]
    public async Task A_page_image_survives_the_cleanup_after_a_build_is_deleted(string key, string locale)
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var build = Ok(await CreateBuildService(db).CreateAsync(Build(image), Admin, Ct));
        await SaveAsync(db, key, locale, Sections(image));

        Ok(await CreateBuildService(db).DeleteAsync(build.Id, Admin, Ct));

        Assert.True(await ExistsAsync(db, image));
    }

    [Theory]
    [InlineData("home", "en")]
    [InlineData("about", "no")]
    public async Task A_page_image_survives_the_cleanup_after_an_article_is_deleted(string key, string locale)
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var article = Ok(await CreateArticleService(db).CreateAsync(Article(Sections(image)), Admin, Ct));
        await SaveAsync(db, key, locale, Sections(image));

        Ok(await CreateArticleService(db).DeleteAsync(article.Id, Admin, Ct));

        Assert.True(await ExistsAsync(db, image));
    }

    [Fact]
    public async Task An_id_that_is_not_an_image_is_ignored()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);

        await SaveAsync(db, "home", "no", Sections(image, "missing"));

        Assert.Equal([image], await RowsAsync(db, "home", "no"));
    }

    [Fact]
    public async Task Unreadable_sections_keep_every_image_and_log_a_warning()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        await SaveAsync(db, "home", "no", Sections(image));
        await db.Database.ExecuteSqlRawAsync("""UPDATE "HomePageContents" SET "SectionsJson" = 'not json' WHERE "Key" = 'home' AND "Locale" = 'no'""", Ct);
        var logger = new ListLogger<PageSectionImageService>();

        await Service(db, logger).SyncAsync("home", "no", Ct);

        Assert.Equal([image], await RowsAsync(db, "home", "no"));
        Assert.True(await ExistsAsync(db, image));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task An_image_in_the_markdown_of_a_text_section_is_tracked_and_deleted_when_dropped()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var markdown = "[{\"id\":\"t\",\"type\":\"text\",\"visible\":true,\"heading\":\"Om oss\",\"body\":\"![Verksted](/content-images/" + image + ")\"}]";

        await SaveAsync(db, "about", "no", markdown);
        Assert.Equal([image], await RowsAsync(db, "about", "no"));

        await SaveAsync(db, "about", "no", "[]");
        Assert.False(await ExistsAsync(db, image));
    }

    [Fact]
    public async Task Reconcile_puts_back_rows_deleted_by_hand_and_deletes_no_images()
    {
        await using var db = await postgres.NewContextAsync();
        var home = await NewImageAsync(db);
        var about = await NewImageAsync(db);
        var stale = await NewImageAsync(db);
        await SaveAsync(db, "home", "no", Sections(home));
        await SaveAsync(db, "about", "en", Sections(about, stale));
        // Rows lost by hand, and a save that dropped the stale image while its hook failed.
        db.ChangeTracker.Clear();
        await db.PageSectionImages.Where(r => r.ContentImageId != stale).ExecuteDeleteAsync(Ct);
        await db.Database.ExecuteSqlRawAsync("""UPDATE "HomePageContents" SET "SectionsJson" = {0} WHERE "Key" = 'about'""", [Sections(about)], Ct);

        await Service(db).ReconcileAsync(Ct);

        Assert.Equal([home], await RowsAsync(db, "home", "no"));
        Assert.Equal([about], await RowsAsync(db, "about", "en"));
        Assert.True(await ExistsAsync(db, home));
        Assert.True(await ExistsAsync(db, about));
        Assert.True(await ExistsAsync(db, stale));
    }

    [Fact]
    public async Task The_startup_reconcile_logs_a_failure_instead_of_throwing()
    {
        var db = await postgres.NewContextAsync();
        await db.DisposeAsync();
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(CreateImageService(db));
        services.AddSingleton<ILogger<PageSectionImageService>>(new ListLogger<PageSectionImageService>());
        services.AddScoped<PageSectionImageService>();
        using var provider = services.BuildServiceProvider();
        var logger = new ListLogger<PageSectionImageReconcileService>();

        await new PageSectionImageReconcileService(provider.GetRequiredService<IServiceScopeFactory>(), logger).RunOnceAsync(Ct);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error);
    }
}

/// <summary>The migration that adds the page image rows fills them from the sections already saved.</summary>
[Collection("postgres")]
public class PageSectionImagesMigrationTests(PostgresDatabase postgres) : TestBase
{
    private const string BeforeImages = "20261222091558_AddOrderVatRate";

    [Fact]
    public async Task Existing_page_images_count_as_used()
    {
        await using var db = await postgres.NewContextAsync(BeforeImages);
        var ct = TestContext.Current.CancellationToken;
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "ContentImages" ("Id", "FileName", "ContentType", "SizeBytes", "Width", "Height", "StoredPath", "CreatedAt") VALUES
                ('a0000000000000000000000000000000', 'a.png', 'image/png', 1, 0, 0, 'a.png', now()),
                ('b0000000000000000000000000000000', 'b.png', 'image/png', 1, 0, 0, 'b.png', now()),
                ('c0000000000000000000000000000000', 'c.png', 'image/png', 1, 0, 0, 'c.png', now()),
                ('d0000000000000000000000000000000', 'd.png', 'image/png', 1, 0, 0, 'd.png', now()),
                ('e0000000000000000000000000000000', 'e.png', 'image/png', 1, 0, 0, 'e.png', now()),
                ('f0000000000000000000000000000000', 'f.png', 'image/png', 1, 0, 0, 'f.png', now()),
                ('g0000000000000000000000000000000', 'g.png', 'image/png', 1, 0, 0, 'g.png', now());
            INSERT INTO "HomePageContents" ("Key", "Locale", "SectionsJson", "UpdatedAt") VALUES
                ('home', 'no', '[{{"type":"hero","backgroundImageId":"a0000000000000000000000000000000"}},{{"type":"image","imageId":"b0000000000000000000000000000000"}},{{"type":"image","imageId":"missing"}},{{"type":"text","body":"![](https://api.altinnendata.no/api/content-images/f0000000000000000000000000000000?w=640)"}}]', now()),
                ('home', 'en', '[{{"type":"image","imageId":"b0000000000000000000000000000000"}},{{"type":"image","imageId":"b0000000000000000000000000000000"}}]', now()),
                ('about', 'no', '[{{"type":"gallery","items":[{{"imageId":"c0000000000000000000000000000000"}}]}},{{"type":"text","body":"d0000000000000000000000000000000 ![Verksted](/content-images/e0000000000000000000000000000000)"}}]', now()),
                ('about', 'en', 'not json', now()),
                ('extra', 'no', '[{{"type":"image","imageId":"g0000000000000000000000000000000"}},{{"type":"text","body":"a\u0000b"}}]', now());
            """, ct);

        await db.Database.MigrateAsync(ct);

        var rows = await db.PageSectionImages.AsNoTracking()
            .OrderBy(r => r.PageKey).ThenBy(r => r.Locale).ThenBy(r => r.ContentImageId)
            .Select(r => r.PageKey + "/" + r.Locale + "/" + r.ContentImageId.Substring(0, 1)).ToListAsync(ct);
        Assert.Equal(["about/no/c", "about/no/e", "home/en/b", "home/no/a", "home/no/b", "home/no/f"], rows);

        string[] all =
        [
            "a0000000000000000000000000000000", "b0000000000000000000000000000000", "c0000000000000000000000000000000",
            "d0000000000000000000000000000000", "e0000000000000000000000000000000", "f0000000000000000000000000000000",
            "g0000000000000000000000000000000"
        ];
        await CreateImageService(db).DeleteOrphansAsync(all, ct);
        var left = await db.ContentImages.AsNoTracking().Select(i => i.Id).OrderBy(i => i).ToListAsync(ct);
        // d is only a bare id in text. g is only in the row Postgres cannot read as jsonb, which the migration skips.
        Assert.Equal(["a0000000000000000000000000000000", "b0000000000000000000000000000000", "c0000000000000000000000000000000",
            "e0000000000000000000000000000000", "f0000000000000000000000000000000"], left);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Down_drops_the_table()
    {
        await using var db = await postgres.NewContextAsync();
        var ct = TestContext.Current.CancellationToken;

        await db.Database.MigrateAsync(BeforeImages, ct);

        var tables = await db.Database.SqlQueryRaw<string>(
            """SELECT table_name AS "Value" FROM information_schema.tables WHERE table_name = 'PageSectionImages'""").ToListAsync(ct);
        Assert.Empty(tables);
    }
}

/// <summary>The page sections PUT runs the save hook that rebuilds the image rows.</summary>
public class PageSectionImagesEndpointTests
{
    private const string AdminEmail = "admin@altinnendata.invalid";
    private const string AdminPassword = "Password1!";

    [Fact]
    public async Task Saving_a_page_tracks_its_images_and_deletes_the_dropped_one()
    {
        await using var factory = new BadRequestsTests.ApiFactory();
        var ct = TestContext.Current.CancellationToken;
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = AdminEmail, password = AdminPassword }, ct);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<TokenResponse>(ct))!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ContentImages.Add(image);
            await db.SaveChangesAsync(ct);
        }

        var withImage = "[{\"id\":\"s\",\"type\":\"image\",\"visible\":true,\"imageId\":\"" + image.Id + "\"}]";
        (await client.PutAsync("/api/content/about?locale=en", new StringContent(withImage, Encoding.UTF8, "application/json"), ct)).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = Assert.Single(await db.PageSectionImages.ToListAsync(ct));
            Assert.Equal(("about", "en", image.Id), (row.PageKey, row.Locale, row.ContentImageId));
        }

        (await client.PutAsync("/api/content/about?locale=en", new StringContent("[]", Encoding.UTF8, "application/json"), ct)).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(await db.PageSectionImages.ToListAsync(ct));
            Assert.False(await db.ContentImages.AnyAsync(i => i.Id == image.Id, ct));
        }
    }

    private sealed record TokenResponse(string Token);
}
