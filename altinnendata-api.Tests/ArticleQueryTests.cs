using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The article list, lookup by slug and admin view on Postgres.</summary>
[Collection("postgres")]
public class ArticleQueryTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpContext Anonymous => MakeControllerContext().HttpContext;

    private static HttpContext Admin => MakeControllerContext(isAdmin: true).HttpContext;

    private static ArticleTranslation Tr(string locale, string title, string sections = """[{"id":"a","type":"text","visible":true,"body":"Hi"}]""") =>
        new() { Locale = locale, Title = title, Summary = $"{title} summary", SectionsJson = sections };

    private static Article Make(string slug, bool published, DateTime? publishedAt, params ArticleTranslation[] translations) =>
        new() { Slug = slug, Published = published, PublishedAt = publishedAt, Translations = [.. translations] };

    private static async Task<List<ArticleSummaryDto>> ListAsync(HttpContext http, ApplicationDbContext db, string? locale, bool all = false) =>
        Assert.IsType<Ok<List<ArticleSummaryDto>>>(await ArticleQueries.GetAll(http, db, Ct, locale, all)).Value!;

    private static async Task<ArticleLookupDto> LookupAsync(ApplicationDbContext db, string slug, string? locale) =>
        Assert.IsType<Ok<ArticleLookupDto>>(await ArticleQueries.GetBySlug(slug, db, Ct, locale)).Value!;

    private static async Task<ApplicationDbContext> SeedListAsync(PostgresDatabase postgres)
    {
        var db = await postgres.NewContextAsync();
        db.Articles.AddRange(
            Make("old", true, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), Tr("no", "Gammel"), Tr("en", "Old")),
            Make("new", true, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), Tr("no", "Ny"), Tr("en", "New")),
            Make("norsk", true, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), Tr("no", "Bare norsk")),
            Make("draft", false, null, Tr("no", "Utkast"), Tr("en", "Draft")));
        await db.SaveChangesAsync(Ct);
        return db;
    }

    [Fact]
    public async Task List_ReturnsPublishedArticlesWithTheLocale_NewestFirst()
    {
        await using var db = await SeedListAsync(postgres);

        var no = await ListAsync(Anonymous, db, "no");
        var en = await ListAsync(Anonymous, db, "en");

        Assert.Equal(["new", "norsk", "old"], no.Select(a => a.Slug));
        Assert.Equal(["Ny", "Bare norsk", "Gammel"], no.Select(a => a.Title));
        Assert.Equal(["new", "old"], en.Select(a => a.Slug));
        Assert.Equal(["New", "Old"], en.Select(a => a.Title));
        Assert.Equal("New summary", en[0].Summary);
        Assert.Equal(["no", "en"], no[0].Locales);
        Assert.Equal(["no"], no[1].Locales);
    }

    [Fact]
    public async Task List_MissingLocale_MeansNorwegian()
    {
        await using var db = await SeedListAsync(postgres);

        var list = await ListAsync(Anonymous, db, null);

        Assert.Equal(["new", "norsk", "old"], list.Select(a => a.Slug));
    }

    [Fact]
    public async Task List_AdminAll_ReturnsDraftsWithEveryLocale()
    {
        await using var db = await SeedListAsync(postgres);

        var list = await ListAsync(Admin, db, "en", all: true);

        Assert.Equal(["draft", "new", "norsk", "old"], list.Select(a => a.Slug));
        var norsk = list.Single(a => a.Slug == "norsk");
        Assert.Equal("Bare norsk", norsk.Title);
        Assert.Equal(["no"], norsk.Locales);
        var draft = list.Single(a => a.Slug == "draft");
        Assert.False(draft.Published);
        Assert.Null(draft.PublishedAt);
        Assert.Equal("Draft", draft.Title);
        Assert.Equal(["no", "en"], draft.Locales);
    }

    [Fact]
    public async Task List_AnonymousAll_IsIgnored()
    {
        await using var db = await SeedListAsync(postgres);

        var list = await ListAsync(Anonymous, db, "no", all: true);

        Assert.DoesNotContain(list, a => a.Slug == "draft");
        Assert.Equal(3, list.Count);
    }

    /// <summary>Keeps the text of every command a context sends.</summary>
    private sealed class SqlLog : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override System.Data.Common.DbCommand CommandInitialized(
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEndEventData eventData, System.Data.Common.DbCommand result)
        {
            Commands.Add(result.CommandText);
            return result;
        }
    }

    [Fact]
    public async Task List_DoesNotSelectTheBodies()
    {
        await using var seed = await SeedListAsync(postgres);
        var log = new SqlLog();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(seed.Database.GetConnectionString())
            .AddInterceptors(log)
            .Options);

        await ListAsync(Admin, db, "no", all: true);
        await ListAsync(Anonymous, db, "no");

        Assert.NotEmpty(log.Commands);
        Assert.All(log.Commands, sql => Assert.DoesNotContain("SectionsJson", sql));
    }

    [Fact]
    public async Task Lookup_ReadsOnlyTheBodyOfTheRequestedLocale()
    {
        await using var seed = await SeedListAsync(postgres);
        var log = new SqlLog();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(seed.Database.GetConnectionString())
            .AddInterceptors(log)
            .Options);

        var found = await LookupAsync(db, "new", "en");

        Assert.Equal("New", found.Article!.Title);
        Assert.NotEmpty(found.Article.Sections.EnumerateArray());
        var bodies = Assert.Single(log.Commands, sql => sql.Contains("SectionsJson"));
        Assert.Matches(@"CASE\s+WHEN\s+\S*""Locale"" = @", bodies);
    }

    [Fact]
    public async Task Locales_FollowTheSupportedOrder_WhateverOrderTheyWereSaved()
    {
        await using var db = await postgres.NewContextAsync();
        db.Articles.Add(Make("reversed", true, DateTime.UtcNow, Tr("en", "English"), Tr("no", "Norsk")));
        await db.SaveChangesAsync(Ct);

        var list = await ListAsync(Anonymous, db, "en");
        var detail = await LookupAsync(db, "reversed", "en");

        Assert.Equal(["no", "en"], list.Single().Locales);
        Assert.Equal(["no", "en"], detail.Article!.Locales);
    }

    [Fact]
    public async Task Lookup_LeavesOutHiddenSections_ButEditKeepsThem()
    {
        await using var db = await postgres.NewContextAsync();
        const string sections = """
            [{"id":"a","type":"text","visible":true,"body":"Shown"},
             {"id":"b","type":"text","visible":false,"body":"Hidden"},
             {"id":"c","type":"text","body":"No flag"}]
            """;
        var article = Make("mixed", true, DateTime.UtcNow, Tr("no", "Blandet", sections));
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        var found = await LookupAsync(db, "mixed", "no");
        var admin = Assert.IsType<Ok<ArticleAdminDto>>(await ArticleQueries.GetForEdit(article.Id, db, Ct)).Value!;

        Assert.Equal(1, found.Article!.Sections.GetArrayLength());
        Assert.Equal("Shown", found.Article.Sections[0].GetProperty("body").GetString());
        Assert.Equal(3, admin.Translations[0].Sections.GetArrayLength());
    }

    [Fact]
    public async Task Lookup_BySlug_ReturnsTheArticle()
    {
        await using var db = await postgres.NewContextAsync();
        var published = new DateTime(2026, 2, 3, 0, 0, 0, DateTimeKind.Utc);
        db.Articles.Add(Make("guide", true, published, Tr("no", "Guide"), Tr("en", "Guide en")));
        await db.SaveChangesAsync(Ct);

        var found = await LookupAsync(db, "guide", "en");

        Assert.Equal("found", found.Status);
        Assert.Equal("guide", found.Slug);
        var article = found.Article!;
        Assert.Equal("en", article.Locale);
        Assert.Equal("Guide en", article.Title);
        Assert.Equal(published, article.PublishedAt);
        Assert.Equal(["no", "en"], article.Locales);
        Assert.Equal(JsonValueKind.Array, article.Sections.ValueKind);
        Assert.Equal("Hi", article.Sections[0].GetProperty("body").GetString());
    }

    [Fact]
    public async Task Lookup_BrokenSections_ComeOutAsAnEmptyArray()
    {
        await using var db = await postgres.NewContextAsync();
        db.Articles.Add(Make("broken", true, DateTime.UtcNow, Tr("no", "Broken", "{not json")));
        await db.SaveChangesAsync(Ct);

        var found = await LookupAsync(db, "broken", "no");

        Assert.Equal(JsonValueKind.Array, found.Article!.Sections.ValueKind);
        Assert.Equal(0, found.Article.Sections.GetArrayLength());
    }

    [Fact]
    public async Task Lookup_OldSlug_ReturnsMovedWithTheCurrentSlug()
    {
        await using var db = await postgres.NewContextAsync();
        var article = Make("current", true, DateTime.UtcNow, Tr("no", "Ny"));
        article.Redirects = [new ArticleSlugRedirect { OldSlug = "former" }];
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        var moved = await LookupAsync(db, "former", "en");

        Assert.Equal("moved", moved.Status);
        Assert.Equal("current", moved.Slug);
        Assert.Null(moved.Article);
    }

    [Fact]
    public async Task Lookup_OldSlugOfADraft_IsNotFound()
    {
        await using var db = await postgres.NewContextAsync();
        var article = Make("current", false, null, Tr("no", "Ny"));
        article.Redirects = [new ArticleSlugRedirect { OldSlug = "former" }];
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        Assert.IsType<NotFound>(await ArticleQueries.GetBySlug("former", db, Ct, "no"));
    }

    [Fact]
    public async Task Lookup_MissingLocale_ReturnsOtherLocale()
    {
        await using var db = await postgres.NewContextAsync();
        db.Articles.Add(Make("norsk", true, DateTime.UtcNow, Tr("no", "Norsk")));
        await db.SaveChangesAsync(Ct);

        var other = await LookupAsync(db, "norsk", "en");

        Assert.Equal("otherLocale", other.Status);
        Assert.Null(other.Article);
    }

    [Fact]
    public async Task Lookup_Draft_IsNotFound()
    {
        await using var db = await postgres.NewContextAsync();
        db.Articles.Add(Make("draft", false, null, Tr("no", "Utkast")));
        await db.SaveChangesAsync(Ct);

        Assert.IsType<NotFound>(await ArticleQueries.GetBySlug("draft", db, Ct, "no"));
    }

    [Fact]
    public async Task Lookup_UnknownSlug_IsNotFound()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.IsType<NotFound>(await ArticleQueries.GetBySlug("nothing", db, Ct, "no"));
    }

    [Fact]
    public async Task Edit_ReturnsEveryTranslation_DraftsIncluded()
    {
        await using var db = await postgres.NewContextAsync();
        var draft = Make("draft", false, null, Tr("en", "Draft"), Tr("no", "Utkast"));
        db.Articles.Add(draft);
        await db.SaveChangesAsync(Ct);

        var admin = Assert.IsType<Ok<ArticleAdminDto>>(await ArticleQueries.GetForEdit(draft.Id, db, Ct)).Value!;

        Assert.Equal("draft", admin.Slug);
        Assert.False(admin.Published);
        Assert.Equal(["no", "en"], admin.Translations.Select(t => t.Locale));
        Assert.Equal("Utkast", admin.Translations[0].Title);
        Assert.Equal("Hi", admin.Translations[0].Sections[0].GetProperty("body").GetString());
        Assert.IsType<NotFound>(await ArticleQueries.GetForEdit(draft.Id + 1000, db, Ct));
    }

    [Fact]
    public void Endpoints_OnlyTheEditViewRequiresAdmin()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql("Host=localhost"));
        var app = builder.Build();
        new ArticleQueries.Endpoints().Map(app);

        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().ToList();

        Assert.Equal(3, endpoints.Count);
        foreach (var endpoint in endpoints)
        {
            var requiresAdmin = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == Policies.Admin);
            Assert.Equal(endpoint.RoutePattern.RawText!.EndsWith("/edit"), requiresAdmin);
        }
    }
}
