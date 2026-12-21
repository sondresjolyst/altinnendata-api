using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The article and FAQ services: every write records a version, the MCP guards, and restore.</summary>
[Collection("postgres")]
public class ContentServiceVersionTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChangeSource Admin = ChangeSource.Admin("admin-1");
    private static readonly ChangeSource Claude = ChangeSource.Mcp("admin-1", "Claude");

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string ImageSection(string imageId, string id = "s") =>
        "{\"id\":\"" + id + "\",\"type\":\"image\",\"visible\":true,\"imageId\":\"" + imageId + "\",\"alt\":\"Alt\",\"layout\":\"standard\"}";

    private static string Sections(params string[] imageIds) =>
        "[" + string.Join(",", imageIds.Select((id, i) => ImageSection(id, $"s{i}"))) + "]";

    private static ArticleTranslationInput No(string title = "Tittel", string summary = "Sammendrag", string sections = "[]") =>
        new("no", title, summary, Json(sections));

    private static ArticleInput Draft(params ArticleTranslationInput[] translations) =>
        new(null, false, null, translations.Length == 0 ? [No()] : translations.ToList());

    private static FaqInput Question(string anchor = "frakt", bool published = false, string question = "Hvor?", string answer = "Hele Norge.") =>
        new(anchor, published, [new FaqTranslationInput("no", question, answer)]);

    private static async Task<string> NewImageAsync(ApplicationDbContext db)
    {
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    private static T Ok<T>(ServiceResult<T> result)
    {
        Assert.True(result.Succeeded, $"Expected success, got conflict={result.Conflict} error={result.Error} notFound={result.NotFound} refused={result.PublishedRefused} errors={string.Join(",", result.ValidationErrors?.Keys ?? [])}");
        return result.Value!;
    }

    private static async Task<List<ContentVersion>> VersionsOf(ApplicationDbContext db, string type, int id)
    {
        await using var read = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(db.Database.GetConnectionString()).Options);
        return await read.ContentVersions.Include(v => v.Images)
            .Where(v => v.EntityType == type && v.EntityId == id)
            .OrderBy(v => v.Number).ToListAsync(Ct);
    }

    private static ArticleSnapshot ArticleSnapshotOf(ContentVersion version) =>
        JsonSerializer.Deserialize<ArticleSnapshot>(version.Snapshot, ContentVersionService.SnapshotOptions)!;

    private static FaqSnapshot FaqSnapshotOf(ContentVersion version) =>
        JsonSerializer.Deserialize<FaqSnapshot>(version.Snapshot, ContentVersionService.SnapshotOptions)!;

    [Fact]
    public async Task An_update_built_from_the_locked_article_is_validated_and_lands_unpublished()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateArticleService(db).CreateAsync(Draft(), Admin, Ct));

        string? seen = null;
        var updated = Ok(await CreateArticleService(db).UpdateAsync(created.Id, article =>
        {
            seen = article.Translations.Single().Title;
            return Draft(No(title: "Ny")) with { Published = true };
        }, Claude, requireUnpublished: true, Ct));
        Assert.Equal("Tittel", seen);
        Assert.False(updated.Published);
        Assert.Equal("Ny", updated.Translations.Single().Title);

        var invalid = await CreateArticleService(db).UpdateAsync(created.Id, _ => Draft(No(title: " ")), Claude, requireUnpublished: true, Ct);
        Assert.NotNull(invalid.ValidationErrors);
        Assert.Equal(2, (await VersionsOf(db, ContentEntityTypes.Article, created.Id)).Count);
    }

    [Fact]
    public async Task A_faq_update_built_from_the_locked_item_is_validated_and_lands_unpublished()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateFaqService(db).CreateAsync(Question(), Admin, Ct));

        var updated = Ok(await CreateFaqService(db).UpdateAsync(created.Id,
            item => Question(anchor: item.Anchor, published: true, answer: "Ny."), Claude, requireUnpublished: true, Ct));
        Assert.False(updated.IsPublished);
        Assert.Equal("Ny.", updated.Translations.Single().Answer);

        var invalid = await CreateFaqService(db).UpdateAsync(created.Id, item => Question(anchor: item.Anchor, answer: " "), Claude, requireUnpublished: true, Ct);
        Assert.NotNull(invalid.ValidationErrors);
        Assert.Equal(2, (await VersionsOf(db, ContentEntityTypes.Faq, created.Id)).Count);
    }

    [Fact]
    public async Task Article_create_records_version_1_with_the_new_state()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var inSection = await NewImageAsync(db);

        var created = Ok(await CreateArticleService(db).CreateAsync(
            Draft(No(sections: Sections(inSection))) with { CoverImageId = cover }, Admin, Ct));

        var version = Assert.Single(await VersionsOf(db, ContentEntityTypes.Article, created.Id));
        Assert.Equal(1, version.Number);
        Assert.Equal(ContentActions.Create, version.Action);
        Assert.Equal(ContentSources.Admin, version.Source);
        Assert.Equal("admin-1", version.UserId);
        Assert.Null(version.ClientName);
        Assert.Equal(new[] { cover, inSection }.Order(), version.Images.Select(i => i.ContentImageId).Order());

        var snapshot = ArticleSnapshotOf(version);
        Assert.Equal(created.Slug, snapshot.Slug);
        Assert.False(snapshot.Published);
        Assert.Equal(cover, snapshot.CoverImageId);
        var translation = Assert.Single(snapshot.Translations);
        Assert.Equal(("no", "Tittel", "Sammendrag"), (translation.Locale, translation.Title, translation.Summary));
        Assert.Equal(inSection, translation.Sections[0].GetProperty("imageId").GetString());
    }

    [Fact]
    public async Task Article_snapshot_json_has_the_shape_the_admin_preview_reads()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateArticleService(db).CreateAsync(Draft(), Admin, Ct));

        var version = Assert.Single(await VersionsOf(db, ContentEntityTypes.Article, created.Id));
        var json = Json(version.Snapshot);

        Assert.Equal(created.Slug, json.GetProperty("slug").GetString());
        Assert.False(json.GetProperty("published").GetBoolean());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("coverImageId").ValueKind);
        var translation = json.GetProperty("translations")[0];
        Assert.Equal("no", translation.GetProperty("locale").GetString());
        Assert.Equal("Tittel", translation.GetProperty("title").GetString());
        Assert.Equal("Sammendrag", translation.GetProperty("summary").GetString());
        Assert.Equal(JsonValueKind.Array, translation.GetProperty("sections").ValueKind);
    }

    [Fact]
    public async Task Article_update_records_the_state_before_the_change()
    {
        await using var db = await postgres.NewContextAsync();
        var oldImage = await NewImageAsync(db);
        var newImage = await NewImageAsync(db);
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft(No(title: "Gammel", sections: Sections(oldImage))), Admin, Ct));

        Ok(await service.UpdateAsync(created.Id, Draft(No(title: "Ny", sections: Sections(newImage))), Admin, false, Ct));

        var versions = await VersionsOf(db, ContentEntityTypes.Article, created.Id);
        Assert.Equal([1, 2], versions.Select(v => v.Number));
        var update = versions[1];
        Assert.Equal(ContentActions.Update, update.Action);
        Assert.Equal("Gammel", ArticleSnapshotOf(update).Translations[0].Title);
        Assert.Equal([oldImage], update.Images.Select(i => i.ContentImageId));
        Assert.Contains("tittel", update.Summary);
    }

    [Fact]
    public async Task Changing_only_the_publish_flag_records_publish_and_unpublish()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var service = CreateArticleService(db);
        var draft = Draft() with { CoverImageId = cover };
        var created = Ok(await service.CreateAsync(draft, Admin, Ct));

        Ok(await service.UpdateAsync(created.Id, draft with { Published = true }, Admin, false, Ct));
        Ok(await service.UpdateAsync(created.Id, draft, Admin, false, Ct));
        Ok(await service.UpdateAsync(created.Id, draft with { Published = true, Translations = [No(title: "Annen")] }, Admin, false, Ct));

        var versions = await VersionsOf(db, ContentEntityTypes.Article, created.Id);
        Assert.Equal(
            [ContentActions.Create, ContentActions.Publish, ContentActions.Unpublish, ContentActions.Update],
            versions.Select(v => v.Action));
        Assert.False(ArticleSnapshotOf(versions[1]).Published);
        Assert.True(ArticleSnapshotOf(versions[2]).Published);
    }

    [Fact]
    public async Task Publish_is_detected_when_the_editor_sends_the_sections_with_other_spacing_and_key_order()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft(No(sections: Sections(image))) with { CoverImageId = image }, Admin, Ct));
        var reordered = "[ { \"layout\":\"standard\", \"alt\":\"Alt\", \"imageId\":\"" + image + "\", \"visible\":true, \"type\":\"image\", \"id\":\"s0\" } ]";

        Ok(await service.UpdateAsync(created.Id, Draft(No(sections: reordered)) with { CoverImageId = image, Published = true }, Admin, false, Ct));

        Assert.Equal(ContentActions.Publish, (await VersionsOf(db, ContentEntityTypes.Article, created.Id))[1].Action);
    }

    [Fact]
    public async Task Mcp_writes_land_unpublished_and_name_the_client()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var service = CreateArticleService(db);

        var created = Ok(await service.CreateAsync(Draft() with { CoverImageId = cover, Published = true }, Claude, Ct));
        Assert.False(created.Published);
        Assert.Null(created.PublishedAt);

        var updated = Ok(await service.UpdateAsync(created.Id, Draft(No(title: "Ny")) with { CoverImageId = cover, Published = true }, Claude, true, Ct));
        Assert.False(updated.Published);

        var versions = await VersionsOf(db, ContentEntityTypes.Article, created.Id);
        Assert.All(versions, v => Assert.Equal((ContentSources.Mcp, "admin-1", "Claude"), (v.Source, v.UserId, v.ClientName)));
        Assert.Equal([ContentActions.Create, ContentActions.Update], versions.Select(v => v.Action));
    }

    [Fact]
    public async Task Require_unpublished_refuses_a_published_article_and_records_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft() with { CoverImageId = cover, Published = true }, Admin, Ct));

        var result = await service.UpdateAsync(created.Id, Draft(No(title: "Fra Claude")) with { CoverImageId = cover }, Claude, true, Ct);

        Assert.True(result.PublishedRefused);
        Assert.False(result.Succeeded);
        Assert.Single(await VersionsOf(db, ContentEntityTypes.Article, created.Id));
        await using var read = postgres.NewContextOn(db);
        var article = await read.Articles.Include(a => a.Translations).SingleAsync(a => a.Id == created.Id, Ct);
        Assert.True(article.Published);
        Assert.Equal("Tittel", article.Translations.Single().Title);
    }

    [Fact]
    public async Task Invalid_input_returns_the_validator_keys_and_records_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateArticleService(db);

        var result = await service.CreateAsync(Draft(new ArticleTranslationInput("en", "T", "S", Json("[]"))), Claude, Ct);

        Assert.Contains("Translations", result.ValidationErrors!.Keys);
        Assert.Empty(await db.Articles.ToListAsync(Ct));
        Assert.Empty(await db.ContentVersions.ToListAsync(Ct));
    }

    [Fact]
    public async Task Restore_puts_back_the_content_keeps_the_publish_state_and_records_restore()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft(No(title: "Første")) with { CoverImageId = cover }, Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Draft(No(title: "Andre")) with { CoverImageId = cover, Published = true }, Admin, false, Ct));

        var restored = Ok(await service.RestoreAsync(created.Id, 1, Admin, Ct));

        Assert.Equal("Første", restored.Translations[0].Title);
        Assert.True(restored.Published);
        var versions = await VersionsOf(db, ContentEntityTypes.Article, created.Id);
        var last = versions[^1];
        Assert.Equal((3, ContentActions.Restore), (last.Number, last.Action));
        Assert.Equal("Andre", ArticleSnapshotOf(last).Translations[0].Title);
        Assert.Contains("1", last.Summary);
    }

    [Fact]
    public async Task Restore_brings_back_an_image_the_article_no_longer_uses()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft(No(sections: Sections(image))), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Draft(), Admin, false, Ct));
        Assert.Empty(await db.ArticleImages.Where(i => i.ArticleId == created.Id).ToListAsync(Ct));

        var restored = Ok(await service.RestoreAsync(created.Id, 1, Admin, Ct));

        Assert.Equal(image, restored.Translations[0].Sections[0].GetProperty("imageId").GetString());
        Assert.Equal([image], await db.ArticleImages.AsNoTracking().Where(i => i.ArticleId == created.Id).Select(i => i.ContentImageId).ToListAsync(Ct));
    }

    [Fact]
    public async Task Restore_of_a_version_whose_image_is_gone_gives_a_clear_error()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft(No(sections: Sections(image))), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Draft(), Admin, false, Ct));
        await db.Database.ExecuteSqlAsync($"DELETE FROM \"ContentVersionImages\" WHERE \"ContentImageId\" = {image}", Ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM \"ContentImages\" WHERE \"Id\" = {image}", Ct);

        var result = await CreateArticleService(postgres.NewContextOn(db)).RestoreAsync(created.Id, 1, Admin, Ct);

        Assert.Contains(image, result.Error);
        Assert.Equal(2, (await VersionsOf(db, ContentEntityTypes.Article, created.Id)).Count);
    }

    [Fact]
    public async Task Restore_to_a_slug_another_article_now_uses_is_the_slug_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft() with { Slug = "forste" }, Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Draft() with { Slug = "andre" }, Admin, false, Ct));
        Ok(await service.CreateAsync(Draft() with { Slug = "forste" }, Admin, Ct));

        var result = await service.RestoreAsync(created.Id, 1, Admin, Ct);

        Assert.Contains("slug", result.Conflict);
        Assert.Equal(2, (await VersionsOf(db, ContentEntityTypes.Article, created.Id)).Count);
    }

    [Fact]
    public async Task Restore_of_an_unknown_version_or_article_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft(), Admin, Ct));

        Assert.True((await service.RestoreAsync(created.Id, 9, Admin, Ct)).NotFound);
        Assert.True((await service.RestoreAsync(999, 1, Admin, Ct)).NotFound);
    }

    [Fact]
    public async Task An_admin_save_and_an_mcp_update_at_the_same_moment_both_record_versions()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateArticleService(db).CreateAsync(Draft(), Admin, Ct));
        await using var adminDb = postgres.NewContextOn(db);
        await using var mcpDb = postgres.NewContextOn(db);

        var results = await Task.WhenAll(
            CreateArticleService(adminDb).UpdateAsync(created.Id, Draft(No(title: "Admin")), Admin, false, Ct),
            CreateArticleService(mcpDb).UpdateAsync(created.Id, Draft(No(title: "Claude")), Claude, true, Ct));

        Assert.All(results, r => Assert.True(r.Succeeded));
        var versions = await VersionsOf(db, ContentEntityTypes.Article, created.Id);
        Assert.Equal([1, 2, 3], versions.Select(v => v.Number));
        Assert.Equal([ContentSources.Admin, ContentSources.Mcp], versions.Skip(1).Select(v => v.Source).Order());
        // The later version holds what the earlier writer saved, so neither save is missing from the history.
        var earlierTitle = versions[1].Source == ContentSources.Admin ? "Admin" : "Claude";
        Assert.Equal("Tittel", ArticleSnapshotOf(versions[1]).Translations[0].Title);
        Assert.Equal(earlierTitle, ArticleSnapshotOf(versions[2]).Translations[0].Title);
    }

    [Fact]
    public async Task An_mcp_update_that_commits_inside_an_admin_save_is_kept_in_the_history()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateArticleService(db).CreateAsync(Draft(), Admin, Ct));
        await using var mcpDb = postgres.NewContextOn(db);
        // The MCP update runs to the end after the admin save has read the article and before it writes.
        await using var adminDb = RaceBeforeFirstSave.On(db, async () =>
            Ok(await CreateArticleService(mcpDb).UpdateAsync(created.Id, Draft(No(title: "Claude")), Claude, true, Ct)));

        var saved = Ok(await CreateArticleService(adminDb).UpdateAsync(created.Id, Draft(No(title: "Admin")), Admin, false, Ct));

        Assert.Equal("Admin", saved.Translations[0].Title);
        var versions = await VersionsOf(db, ContentEntityTypes.Article, created.Id);
        Assert.Equal([ContentSources.Admin, ContentSources.Mcp, ContentSources.Admin], versions.Select(v => v.Source));
        Assert.Equal("Tittel", ArticleSnapshotOf(versions[1]).Translations[0].Title);
        Assert.Equal("Claude", ArticleSnapshotOf(versions[2]).Translations[0].Title);
    }

    [Fact]
    public async Task A_faq_update_that_commits_inside_another_save_is_kept_in_the_history()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateFaqService(db).CreateAsync(Question(question: "Første?"), Admin, Ct));
        await using var mcpDb = postgres.NewContextOn(db);
        await using var adminDb = RaceBeforeFirstSave.On(db, async () =>
            Ok(await CreateFaqService(mcpDb).UpdateAsync(created.Id, Question(question: "Fra Claude?"), Claude, true, Ct)));

        Ok(await CreateFaqService(adminDb).UpdateAsync(created.Id, Question(question: "Fra admin?"), Admin, false, Ct));

        var versions = await VersionsOf(db, ContentEntityTypes.Faq, created.Id);
        Assert.Equal("Fra Claude?", FaqSnapshotOf(versions[2]).Translations[0].Question);
    }

    [Fact]
    public async Task Restore_and_delete_from_mcp_are_refused_and_change_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var articles = CreateArticleService(db);
        var faq = CreateFaqService(db);
        var article = Ok(await articles.CreateAsync(Draft(), Admin, Ct));
        Ok(await articles.UpdateAsync(article.Id, Draft(No(title: "Ny")), Admin, false, Ct));
        var item = Ok(await faq.CreateAsync(Question(), Admin, Ct));

        Assert.Contains("admin", (await articles.RestoreAsync(article.Id, 1, Claude, Ct)).Error);
        Assert.Contains("admin", (await articles.DeleteAsync(article.Id, Claude, Ct)).Error);
        Assert.Contains("admin", (await faq.RestoreAsync(item.Id, 1, Claude, Ct)).Error);
        Assert.Contains("admin", (await faq.DeleteAsync(item.Id, Claude, Ct)).Error);

        await using var read = postgres.NewContextOn(db);
        Assert.Equal("Ny", (await read.ArticleTranslations.SingleAsync(t => t.ArticleId == article.Id, Ct)).Title);
        Assert.True(await read.FaqItems.AnyAsync(f => f.Id == item.Id, Ct));
        Assert.Equal(2, (await VersionsOf(db, ContentEntityTypes.Article, article.Id)).Count);
    }

    [Fact]
    public async Task Deleting_an_article_removes_its_versions()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateArticleService(db);
        var created = Ok(await service.CreateAsync(Draft(), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Draft(No(title: "Ny")), Admin, false, Ct));

        Ok(await service.DeleteAsync(created.Id, Admin, Ct));

        Assert.Empty(await VersionsOf(db, ContentEntityTypes.Article, created.Id));
    }

    [Fact]
    public async Task Faq_create_update_publish_and_restore_record_versions()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateFaqService(db);

        var created = Ok(await service.CreateAsync(Question(question: "Første?"), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Question(question: "Andre?"), Admin, false, Ct));
        Ok(await service.UpdateAsync(created.Id, Question(question: "Andre?", published: true), Admin, false, Ct));
        var restored = Ok(await service.RestoreAsync(created.Id, 1, Admin, Ct));

        Assert.Equal("Første?", restored.Translations[0].Question);
        Assert.True(restored.IsPublished);
        var versions = await VersionsOf(db, ContentEntityTypes.Faq, created.Id);
        Assert.Equal(
            [ContentActions.Create, ContentActions.Update, ContentActions.Publish, ContentActions.Restore],
            versions.Select(v => v.Action));
        Assert.Equal("Første?", FaqSnapshotOf(versions[1]).Translations[0].Question);
        var beforeRestore = FaqSnapshotOf(versions[3]);
        Assert.Equal(("frakt", true, "Andre?"), (beforeRestore.Anchor, beforeRestore.IsPublished, beforeRestore.Translations[0].Question));
        Assert.Equal((ContentSources.Admin, "admin-1"), (versions[3].Source, versions[3].UserId));
    }

    [Fact]
    public async Task Faq_snapshot_json_has_the_shape_the_admin_preview_reads()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateFaqService(db).CreateAsync(Question(), Admin, Ct));

        var json = Json(Assert.Single(await VersionsOf(db, ContentEntityTypes.Faq, created.Id)).Snapshot);

        Assert.Equal("frakt", json.GetProperty("anchor").GetString());
        Assert.False(json.GetProperty("isPublished").GetBoolean());
        var translation = json.GetProperty("translations")[0];
        Assert.Equal(("no", "Hvor?", "Hele Norge."),
            (translation.GetProperty("locale").GetString(), translation.GetProperty("question").GetString(), translation.GetProperty("answer").GetString()));
    }

    [Fact]
    public async Task Faq_mcp_writes_land_unpublished_and_a_published_item_is_refused()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateFaqService(db);

        var draft = Ok(await service.CreateAsync(Question(published: true), Claude, Ct));
        Assert.False(draft.IsPublished);

        var published = Ok(await service.CreateAsync(Question("retur", published: true), Admin, Ct));
        var refused = await service.UpdateAsync(published.Id, Question("retur", question: "Endret?"), Claude, true, Ct);

        Assert.True(refused.PublishedRefused);
        Assert.Single(await VersionsOf(db, ContentEntityTypes.Faq, published.Id));
        await using var read = postgres.NewContextOn(db);
        Assert.Equal("Hvor?", (await read.FaqItemTranslations.SingleAsync(t => t.FaqItemId == published.Id, Ct)).Question);
    }

    [Fact]
    public async Task Faq_restore_to_an_anchor_another_item_now_uses_is_the_anchor_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateFaqService(db);
        var created = Ok(await service.CreateAsync(Question("frakt"), Admin, Ct));
        Ok(await service.UpdateAsync(created.Id, Question("levering"), Admin, false, Ct));
        Ok(await service.CreateAsync(Question("frakt"), Admin, Ct));

        var result = await service.RestoreAsync(created.Id, 1, Admin, Ct);

        Assert.Contains("anchor", result.Conflict);
    }

    [Fact]
    public async Task Deleting_a_faq_item_removes_its_versions()
    {
        await using var db = await postgres.NewContextAsync();
        var service = CreateFaqService(db);
        var created = Ok(await service.CreateAsync(Question(), Admin, Ct));

        Ok(await service.DeleteAsync(created.Id, Admin, Ct));

        Assert.Empty(await VersionsOf(db, ContentEntityTypes.Faq, created.Id));
    }

    /// <summary>Runs <paramref name="race"/> to the end just before the first save of the context goes to the database.</summary>
    private sealed class RaceBeforeFirstSave(Func<Task> race) : SaveChangesInterceptor
    {
        private int _saves;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _saves) == 1) await race();
            return result;
        }

        public static ApplicationDbContext On(ApplicationDbContext existing, Func<Task> race) =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(existing.Database.GetConnectionString())
                .AddInterceptors(new RaceBeforeFirstSave(race))
                .Options);
    }

    [Fact]
    public async Task A_locked_article_update_records_its_summary_and_a_lost_claim_saves_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateArticleService(db).CreateAsync(Draft(), Admin, Ct));

        var lost = await CreateArticleService(db).UpdateAsync(created.Id, _ => Draft(No(title: "Tapt")), Admin,
            requireUnpublished: false, "Godkjent forslag fra Claude", Ct, _ => Task.FromResult(false));
        Assert.NotNull(lost.Conflict);
        db.ChangeTracker.Clear();
        Assert.Single(await VersionsOf(db, ContentEntityTypes.Article, created.Id));

        var saved = Ok(await CreateArticleService(db).UpdateAsync(created.Id, _ => Draft(No(title: "Ny")), Admin,
            requireUnpublished: false, "Godkjent forslag fra Claude", Ct, _ => Task.FromResult(true)));
        Assert.Equal("Ny", saved.Translations.Single().Title);
        Assert.Equal("Godkjent forslag fra Claude", (await VersionsOf(db, ContentEntityTypes.Article, created.Id)).Last().Summary);
    }

    [Fact]
    public async Task A_locked_faq_update_records_its_summary_and_a_lost_claim_saves_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Ok(await CreateFaqService(db).CreateAsync(Question(), Admin, Ct));

        var lost = await CreateFaqService(db).UpdateAsync(created.Id, item => Question(anchor: item.Anchor, answer: "Tapt."), Admin,
            requireUnpublished: false, "Godkjent forslag fra Claude", Ct, _ => Task.FromResult(false));
        Assert.NotNull(lost.Conflict);
        db.ChangeTracker.Clear();
        Assert.Single(await VersionsOf(db, ContentEntityTypes.Faq, created.Id));

        var saved = Ok(await CreateFaqService(db).UpdateAsync(created.Id, item => Question(anchor: item.Anchor, answer: "Ny."), Admin,
            requireUnpublished: false, "Godkjent forslag fra Claude", Ct, _ => Task.FromResult(true)));
        Assert.Equal("Ny.", saved.Translations.Single().Answer);
        Assert.Equal("Godkjent forslag fra Claude", (await VersionsOf(db, ContentEntityTypes.Faq, created.Id)).Last().Summary);
    }
}
