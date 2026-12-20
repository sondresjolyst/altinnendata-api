using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Models;
using SjolystInnovation.AppKit.Storage.Images;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The admin endpoints for version history, a version's snapshot, restore and recent changes.</summary>
[Collection("postgres")]
public class ContentVersionEndpointTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChangeSource Admin = ChangeSource.Admin("admin-1");
    private static readonly ChangeSource Claude = ChangeSource.Mcp("admin-1", "Claude");

    private static ArticleInput Article(string title, bool published = false) =>
        new(null, published, null, [new ArticleTranslationInput("no", title, "Sammendrag", JsonDocument.Parse("[{\"id\":\"a\",\"type\":\"text\",\"visible\":true,\"body\":\"Hei\"}]").RootElement.Clone())]);

    private static FaqInput Faq(string anchor, string question, bool published = false) =>
        new(anchor, published, [new FaqTranslationInput("no", question, "Svar")]);

    private static JsonElement Serialize(IResult result)
    {
        var value = result.GetType().GetProperty("Value")!.GetValue(result);
        return JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static T Ok<T>(ServiceResult<T> result)
    {
        Assert.True(result.Succeeded, $"conflict={result.Conflict} error={result.Error} notFound={result.NotFound} errors={string.Join(",", result.ValidationErrors?.Select(e => e.Key + ":" + string.Join("|", e.Value)) ?? [])}");
        return result.Value!;
    }

    private static string UniqueAnchor() => $"a-{Guid.NewGuid():N}"[..20];

    private async Task<(ApplicationDbContext Db, ArticleAdminDto Article)> ArticleWithThreeVersionsAsync()
    {
        var db = await postgres.NewContextAsync();
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Article("Første"), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Article("Andre"), Claude, requireUnpublished: true, Ct));
        Ok(await service.UpdateAsync(created.Id, Article("Tredje"), Admin, requireUnpublished: false, Ct));
        return (db, created);
    }

    [Fact]
    public async Task Article_versions_list_newest_first_with_the_documented_shape()
    {
        var (db, article) = await ArticleWithThreeVersionsAsync();
        await using var scope = db;

        var json = Serialize(await ContentVersionEndpoints.ListVersions(ContentEntityTypes.Article, article.Id, db, Ct));

        Assert.Equal(3, json.GetArrayLength());
        Assert.Equal(new[] { 3, 2, 1 }, json.EnumerateArray().Select(v => v.GetProperty("number").GetInt32()));
        var newest = json[0];
        Assert.Equal(["number", "action", "source", "clientName", "createdAt", "summary"],
            newest.EnumerateObject().Select(p => p.Name));
        Assert.Equal("update", newest.GetProperty("action").GetString());
        Assert.Equal("admin", newest.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, newest.GetProperty("clientName").ValueKind);
        Assert.True(DateTime.TryParse(newest.GetProperty("createdAt").GetString(), out _));
        Assert.Equal("mcp", json[1].GetProperty("source").GetString());
        Assert.Equal("Claude", json[1].GetProperty("clientName").GetString());
        Assert.Equal("create", json[2].GetProperty("action").GetString());
    }

    [Fact]
    public async Task Article_version_detail_adds_the_snapshot_as_an_object()
    {
        var (db, article) = await ArticleWithThreeVersionsAsync();
        await using var scope = db;

        var json = Serialize(await ContentVersionEndpoints.GetVersion(ContentEntityTypes.Article, article.Id, 1, db, Ct));

        Assert.Equal(1, json.GetProperty("number").GetInt32());
        Assert.Equal("create", json.GetProperty("action").GetString());
        Assert.Equal(["number", "action", "source", "clientName", "createdAt", "summary", "snapshot"],
            json.EnumerateObject().Select(p => p.Name));
        var snapshot = json.GetProperty("snapshot");
        Assert.Equal(JsonValueKind.Object, snapshot.ValueKind);
        Assert.Equal("Første", snapshot.GetProperty("translations")[0].GetProperty("title").GetString());
    }

    [Fact]
    public async Task Faq_versions_list_and_detail()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateFaqService(db);
        var anchor = UniqueAnchor();
        var created = Ok(await service.CreateAsync(Faq(anchor, "Hvor?"), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Faq(anchor, "Hvordan?"), Claude, requireUnpublished: true, Ct));

        var list = Serialize(await ContentVersionEndpoints.ListVersions(ContentEntityTypes.Faq, created.Id, db, Ct));
        var detail = Serialize(await ContentVersionEndpoints.GetVersion(ContentEntityTypes.Faq, created.Id, 1, db, Ct));

        Assert.Equal(new[] { 2, 1 }, list.EnumerateArray().Select(v => v.GetProperty("number").GetInt32()));
        Assert.Equal("Hvor?", detail.GetProperty("snapshot").GetProperty("translations")[0].GetProperty("question").GetString());
    }

    [Theory]
    [InlineData(ContentEntityTypes.Article)]
    [InlineData(ContentEntityTypes.Faq)]
    public async Task Unknown_items_answer_404(string type)
    {
        await using var db = await postgres.NewContextAsync();

        Assert.IsType<NotFound>(await ContentVersionEndpoints.ListVersions(type, 999999, db, Ct));
        Assert.IsType<NotFound>(await ContentVersionEndpoints.GetVersion(type, 999999, 1, db, Ct));
    }

    [Fact]
    public async Task An_unknown_version_number_answers_404()
    {
        var (db, article) = await ArticleWithThreeVersionsAsync();
        await using var scope = db;

        Assert.IsType<NotFound>(await ContentVersionEndpoints.GetVersion(ContentEntityTypes.Article, article.Id, 99, db, Ct));
    }

    [Fact]
    public async Task Restoring_an_article_returns_the_admin_dto_and_records_a_restore()
    {
        var (db, article) = await ArticleWithThreeVersionsAsync();
        await using var scope = db;

        var result = await ContentVersionEndpoints.RestoreArticle(article.Id, 1, CreateArticleService(db), AdminUser, Ct);

        var dto = Assert.IsType<Ok<ArticleAdminDto>>(result).Value!;
        Assert.Equal("Første", dto.Translations[0].Title);
        var json = Serialize(await ContentVersionEndpoints.ListVersions(ContentEntityTypes.Article, article.Id, db, Ct));
        Assert.Equal("restore", json[0].GetProperty("action").GetString());
        Assert.Equal(4, json[0].GetProperty("number").GetInt32());
    }

    [Fact]
    public async Task Restoring_a_faq_item_returns_the_admin_dto()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateFaqService(db);
        var anchor = UniqueAnchor();
        var created = Ok(await service.CreateAsync(Faq(anchor, "Hvor?"), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Faq(anchor, "Hvordan?"), Admin, requireUnpublished: false, Ct));

        var result = await ContentVersionEndpoints.RestoreFaq(created.Id, 1, service, AdminUser, Ct);

        Assert.Equal("Hvor?", Assert.IsType<Ok<FaqAdminDto>>(result).Value!.Translations[0].Question);
    }

    [Fact]
    public async Task Restore_of_unknown_item_or_version_answers_404()
    {
        var (db, article) = await ArticleWithThreeVersionsAsync();
        await using var scope = db;

        Assert.IsType<NotFound>(await ContentVersionEndpoints.RestoreArticle(article.Id, 99, CreateArticleService(db), AdminUser, Ct));
        Assert.IsType<NotFound>(await ContentVersionEndpoints.RestoreArticle(999999, 1, CreateArticleService(db), AdminUser, Ct));
        Assert.IsType<NotFound>(await ContentVersionEndpoints.RestoreFaq(999999, 1, CreateFaqService(db), AdminUser, Ct));
    }

    [Fact]
    public async Task Changes_list_recent_versions_across_items_newest_first_with_titles()
    {
        await using var db = await postgres.NewContextAsync();
        var article = Ok(await CreateArticleService(db).CreateAsync(Article("Artikkelen"), Admin, Ct));
        var faq = Ok(await CreateFaqService(db).CreateAsync(Faq(UniqueAnchor(), "Spørsmålet?"), Claude, Ct));

        var json = Serialize(await ContentVersionEndpoints.ListChanges(null, 50, db, Ct));

        var items = json.EnumerateArray().ToList();
        Assert.Equal(["entityType", "entityId", "title", "number", "action", "source", "clientName", "createdAt", "summary"],
            items[0].EnumerateObject().Select(p => p.Name));
        var faqRow = items.First(i => i.GetProperty("entityType").GetString() == "faq" && i.GetProperty("entityId").GetInt32() == faq.Id);
        var articleRow = items.First(i => i.GetProperty("entityType").GetString() == "article" && i.GetProperty("entityId").GetInt32() == article.Id);
        Assert.Equal("Spørsmålet?", faqRow.GetProperty("title").GetString());
        Assert.Equal("Artikkelen", articleRow.GetProperty("title").GetString());
        Assert.Equal("mcp", faqRow.GetProperty("source").GetString());
        Assert.True(items.IndexOf(faqRow) < items.IndexOf(articleRow));
        var dates = items.Select(i => i.GetProperty("createdAt").GetDateTime()).ToList();
        Assert.Equal(dates.OrderByDescending(d => d), dates);
    }

    [Fact]
    public async Task Changes_filter_by_type_and_title_is_null_for_a_deleted_item()
    {
        await using var db = await postgres.NewContextAsync();
        var article = Ok(await CreateArticleService(db).CreateAsync(Article("Slettes ikke"), Admin, Ct));
        var faq = Ok(await CreateFaqService(db).CreateAsync(Faq(UniqueAnchor(), "Blir igjen?"), Admin, Ct));
        // Versions go with the item, so a version with no item is made by hand.
        db.ContentVersions.Add(new ContentVersion
        {
            EntityType = ContentEntityTypes.Article, EntityId = 987654, Number = 1, Action = ContentActions.Create,
            Source = ContentSources.Admin, CreatedAt = DateTime.UtcNow.AddMinutes(1), Summary = "Opprettet", Snapshot = "{}"
        });
        await db.SaveChangesAsync(Ct);

        var faqOnly = Serialize(await ContentVersionEndpoints.ListChanges("faq", 50, db, Ct));
        var articles = Serialize(await ContentVersionEndpoints.ListChanges("article", 50, db, Ct));

        Assert.All(faqOnly.EnumerateArray(), i => Assert.Equal("faq", i.GetProperty("entityType").GetString()));
        Assert.Contains(faqOnly.EnumerateArray(), i => i.GetProperty("entityId").GetInt32() == faq.Id);
        var dangling = articles.EnumerateArray().First(i => i.GetProperty("entityId").GetInt32() == 987654);
        Assert.Equal(JsonValueKind.Null, dangling.GetProperty("title").ValueKind);
        Assert.Contains(articles.EnumerateArray(), i => i.GetProperty("entityId").GetInt32() == article.Id && i.GetProperty("title").GetString() == "Slettes ikke");
    }

    [Fact]
    public async Task Build_versions_list_restore_and_show_in_the_changes()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var build = Ok(await service.CreateAsync(new CreateBuildDto { Translations = [new BuildTranslationInput { Locale = "no", Title = "Første PC" }] }, Admin, Ct));
        Ok(await service.UpdateAsync(build.Id, _ => new CreateBuildDto { Translations = [new BuildTranslationInput { Locale = "no", Title = "Andre PC" }] },
            null, Admin, BuildWriteRule.Any, null, Ct));

        var list = Serialize(await ContentVersionEndpoints.ListVersions(ContentEntityTypes.Build, build.Id, db, Ct));
        var restored = Assert.IsType<Ok<BuildAdminDto>>(await ContentVersionEndpoints.RestoreBuild(build.Id, 1, CreateBuildService(db), AdminUser, Ct));
        var changes = Serialize(await ContentVersionEndpoints.ListChanges(ContentEntityTypes.Build, 50, db, Ct));

        Assert.Equal([2, 1], list.EnumerateArray().Select(v => v.GetProperty("number").GetInt32()));
        Assert.Equal("Første PC", restored.Value!.Translations.Single().Title);
        Assert.All(changes.EnumerateArray(), c => Assert.Equal(("build", "Første PC"), (c.GetProperty("entityType").GetString(), c.GetProperty("title").GetString())));
        Assert.IsType<NotFound>(await ContentVersionEndpoints.ListVersions(ContentEntityTypes.Build, 999999, db, Ct));
    }

    [Fact]
    public async Task Build_restore_with_a_stale_updated_at_is_409_build_changed_and_restores_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateBuildService(db);
        var build = Ok(await service.CreateAsync(new CreateBuildDto { Translations = [new BuildTranslationInput { Locale = "no", Title = "Første PC" }] }, Admin, Ct));
        var updated = Ok(await service.UpdateAsync(build.Id, _ => new CreateBuildDto { Translations = [new BuildTranslationInput { Locale = "no", Title = "Andre PC" }] },
            null, Admin, BuildWriteRule.Any, null, Ct));

        var stale = await ContentVersionEndpoints.RestoreBuild(build.Id, 1, CreateBuildService(db), AdminUser, Ct, build.UpdatedAt);

        var problem = Assert.IsType<ProblemHttpResult>(stale);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Equal("buildChanged", problem.ProblemDetails.Extensions["code"]);
        Assert.Equal(2, Serialize(await ContentVersionEndpoints.ListVersions(ContentEntityTypes.Build, build.Id, db, Ct)).GetArrayLength());

        var restored = Assert.IsType<Ok<BuildAdminDto>>(
            await ContentVersionEndpoints.RestoreBuild(build.Id, 1, CreateBuildService(db), AdminUser, Ct, updated.UpdatedAt));
        Assert.Equal("Første PC", restored.Value!.Translations.Single().Title);
    }

    [Fact]
    public async Task Changes_take_is_capped_and_an_unknown_type_is_400()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateFaqService(db);
        for (var i = 0; i < 3; i++) Ok(await service.CreateAsync(Faq(UniqueAnchor(), "Q"), Admin, Ct));

        var two = Serialize(await ContentVersionEndpoints.ListChanges("faq", 2, db, Ct));
        var huge = Serialize(await ContentVersionEndpoints.ListChanges("faq", 100000, db, Ct));
        var bad = await ContentVersionEndpoints.ListChanges("page", 50, db, Ct);

        Assert.Equal(2, two.GetArrayLength());
        Assert.InRange(huge.GetArrayLength(), 3, ContentVersionEndpoints.MaxTake);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ProblemHttpResult>(bad).StatusCode);
    }

    [Fact]
    public async Task Public_article_and_faq_responses_leave_out_the_change_source()
    {
        var (db, article) = await ArticleWithThreeVersionsAsync();
        await using var scope = db;
        var cover = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(cover);
        await db.SaveChangesAsync(Ct);
        Ok(await CreateArticleService(db).UpdateAsync(article.Id, Article("Tredje", published: true) with { CoverImageId = cover.Id }, Admin, false, Ct));
        var anchor = UniqueAnchor();
        Ok(await CreateFaqService(db).CreateAsync(Faq(anchor, "Åpent?", published: true), Admin, Ct));
        var http = new DefaultHttpContext();

        var list = Serialize(await ArticleQueries.GetAll(http, db, Ct, "no", false)).GetRawText();
        var detail = Serialize(await ArticleQueries.GetBySlug(article.Slug, db, Ct, "no")).GetRawText();
        var faqList = Serialize(await FaqQueries.GetPublished(db, Ct, "no")).GetRawText();

        foreach (var text in new[] { list, detail, faqList })
        {
            Assert.DoesNotContain("source", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("clientName", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("versions", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Claude", text);
        }
        Assert.Contains("Tredje", detail);
        Assert.Contains(anchor, faqList);
    }
}
