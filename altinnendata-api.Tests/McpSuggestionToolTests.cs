using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Features.Mcp;
using altinnendata_api.Features.Suggestions;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>suggest_article_change and suggest_faq_change through <c>/mcp</c> with real access tokens.</summary>
[Collection("postgres")]
public class McpSuggestionToolTests(McpToolHost host) : TestBase, IClassFixture<McpToolHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Reason = "Teksten er utdatert.";

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private static JsonElement Json(CallToolResult result)
    {
        Assert.True(result.IsError != true, "Tool error: " + Text(result));
        return JsonDocument.Parse(Text(result)).RootElement.Clone();
    }

    private static string Error(CallToolResult result)
    {
        Assert.True(result.IsError == true, "Expected a tool error, got: " + Text(result));
        return Text(result);
    }

    private async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> args)
    {
        await using var client = await host.ClientAsync(host.WriteToken);
        return await client.CallToolAsync(tool, args, cancellationToken: Ct);
    }

    private async Task<string> NewImageAsync()
    {
        await using var db = host.NewDb();
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    private static string SectionsJson(params object[] sections) => JsonSerializer.Serialize(sections);

    private static readonly string PlainBody = SectionsJson(
        new { id = "t0", type = "text", visible = true, heading = "Innledning", body = "Første tekst." });

    /// <summary>An article written straight to the database, with a cover, the Norwegian sections and an optional English translation.</summary>
    private async Task<int> SeedArticleAsync(string sectionsJson, bool published = true, string? englishSections = null, params string[] imageIds)
    {
        var cover = await NewImageAsync();
        await using var db = host.NewDb();
        var article = new Article
        {
            Slug = $"artikkel-{Guid.NewGuid():N}",
            Published = published,
            PublishedAt = published ? DateTime.UtcNow : null,
            CoverImageId = cover,
            Translations = [new ArticleTranslation { Locale = "no", Title = "Tittel", Summary = "Kort", SectionsJson = sectionsJson }],
            Images = imageIds.Append(cover).Select(i => new ArticleImage { ContentImageId = i }).ToList(),
        };
        if (englishSections != null)
            article.Translations.Add(new ArticleTranslation { Locale = "en", Title = "Title", Summary = "Short", SectionsJson = englishSections });
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);
        return article.Id;
    }

    /// <summary>A published article with a hidden text block and a hidden image. Returns the id and the hidden image id.</summary>
    private async Task<(int Id, string HiddenImage)> SeedHiddenAsync()
    {
        var hidden = await NewImageAsync();
        var sections = SectionsJson(
            new { id = "t0", type = "text", visible = true, heading = (string?)null, body = "Intro." },
            new { id = "t1", type = "text", visible = false, heading = "Skjult", body = "Hemmelig tekst." },
            new { id = "t2", type = "text", visible = true, heading = "Del", body = "Synlig." },
            new { id = "i3", type = "image", visible = false, imageId = hidden, alt = "Skjult bilde", caption = "Hemmelig bildetekst", layout = "full" });
        return (await SeedArticleAsync(sections, imageIds: hidden), hidden);
    }

    private async Task<JsonElement> GetArticleAsync(int id) => Json(await CallAsync("get_article", new() { ["id"] = id }));

    private async Task<string> UpdatedAtAsync(int id) => (await GetArticleAsync(id)).GetProperty("updatedAt").GetString()!;

    private static string MarkdownOf(JsonElement article, string locale = "no") =>
        article.GetProperty("translations").EnumerateArray()
            .Single(t => t.GetProperty("locale").GetString() == locale).GetProperty("markdown").GetString()!;

    private async Task<CallToolResult> SuggestArticleAsync(int id, Dictionary<string, object?> fields, string? updatedAt = null)
    {
        var args = new Dictionary<string, object?>
        {
            ["id"] = id, ["updatedAt"] = updatedAt ?? await UpdatedAtAsync(id), ["reason"] = Reason,
        };
        foreach (var (key, value) in fields) args[key] = value;
        return await CallAsync("suggest_article_change", args);
    }

    private async Task<List<ContentSuggestion>> SuggestionsAsync(string type, int id)
    {
        await using var db = host.NewDb();
        return await db.ContentSuggestions.Include(s => s.Images)
            .Where(s => s.EntityType == type && s.EntityId == id).OrderBy(s => s.Id).ToListAsync(Ct);
    }

    private async Task<Article> ArticleAsync(int id)
    {
        await using var db = host.NewDb();
        return await db.Articles.AsNoTracking().Include(a => a.Translations).SingleAsync(a => a.Id == id, Ct);
    }

    private static ArticleSnapshot ArticleSnapshotOf(string json) =>
        JsonSerializer.Deserialize<ArticleSnapshot>(json, ContentVersionService.SnapshotOptions)!;

    private static JsonElement[] SectionsOf(ArticleSnapshot snapshot, string locale = "no") =>
        snapshot.Translations.Single(t => t.Locale == locale).Sections.EnumerateArray().Select(e => e.Clone()).ToArray();

    private static JsonElement[] SectionsOf(Article article, string locale = "no") =>
        JsonDocument.Parse(article.Translations.Single(t => t.Locale == locale).SectionsJson).RootElement
            .EnumerateArray().Select(e => e.Clone()).ToArray();

    private static bool Hidden(JsonElement section) => !section.GetProperty("visible").GetBoolean();

    /// <summary>Asserts the same sections by JSON value, since Postgres stores them with its own key order and spacing.</summary>
    private static void SameSections(IEnumerable<JsonElement> expected, IEnumerable<JsonElement> actual)
    {
        var left = expected.ToList();
        var right = actual.ToList();
        Assert.Equal(left.Count, right.Count);
        for (var i = 0; i < left.Count; i++)
            Assert.True(JsonElement.DeepEquals(left[i], right[i]), $"Section {i}: {left[i].GetRawText()} is not {right[i].GetRawText()}");
    }

    private async Task<SuggestionResult> ApproveAsync(int suggestionId)
    {
        await using var db = host.NewDb();
        return await CreateSuggestionService(db).ApproveAsync(suggestionId, AdminUser, Ct);
    }

    /// <summary>Changes the article in the database as an owner save would, with a new updatedAt.</summary>
    private async Task EditArticleAsync(int id, Action<Article> edit)
    {
        await using var db = host.NewDb();
        var article = await db.Articles.Include(a => a.Translations).SingleAsync(a => a.Id == id, Ct);
        edit(article);
        article.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(Ct);
    }

    private static void SetSections(Article article, string locale, Func<JsonElement[], object[]> change)
    {
        var translation = article.Translations.Single(t => t.Locale == locale);
        var sections = JsonDocument.Parse(translation.SectionsJson).RootElement.EnumerateArray().Select(e => e.Clone()).ToArray();
        translation.SectionsJson = JsonSerializer.Serialize(change(sections));
    }

    [Fact]
    public async Task An_article_title_suggestion_is_stored_and_the_article_is_unchanged()
    {
        var id = await SeedArticleAsync(PlainBody);
        var before = await ArticleAsync(id);
        var read = await GetArticleAsync(id);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", read.GetProperty("updatedAt").GetString());
        Assert.Equal(0, read.GetProperty("pendingSuggestions").GetInt32());

        var result = Json(await SuggestArticleAsync(id, new() { ["title"] = "Ny tittel" }));

        Assert.Equal(id, result.GetProperty("articleId").GetInt32());
        Assert.Equal(ContentSuggestionStatus.Pending, result.GetProperty("status").GetString());
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Article, id));
        Assert.Equal(result.GetProperty("id").GetInt32(), suggestion.Id);
        Assert.Equal((Reason, "Claude"), (suggestion.Reason, suggestion.ClientName));
        var baseline = ArticleSnapshotOf(suggestion.BaseSnapshot!);
        var proposed = ArticleSnapshotOf(suggestion.Snapshot);
        Assert.Equal("Tittel", baseline.Translations.Single().Title);
        Assert.Equal(["title:no"], ArticleSnapshotFields.Changed(baseline, proposed));

        var after = await ArticleAsync(id);
        Assert.Equal("Tittel", after.Translations.Single().Title);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        await using (var db = host.NewDb())
            Assert.False(await db.ContentVersions.AnyAsync(v => v.EntityType == ContentEntityTypes.Article && v.EntityId == id, Ct));
        Assert.Equal(1, (await GetArticleAsync(id)).GetProperty("pendingSuggestions").GetInt32());
    }

    [Fact]
    public async Task A_draft_article_is_refused_and_points_at_update_article_draft()
    {
        var id = await SeedArticleAsync(PlainBody, published: false);

        Assert.Equal(ContentWriteTools.ArticleDraftMessage, Error(await SuggestArticleAsync(id, new() { ["title"] = "Ny" })));
        Assert.Equal("No article with id 999999.", Error(await CallAsync("suggest_article_change", new()
        {
            ["id"] = 999999, ["updatedAt"] = "2026-01-01T00:00:00.000Z", ["reason"] = Reason, ["title"] = "Ny",
        })));
        Assert.Empty(await SuggestionsAsync(ContentEntityTypes.Article, id));
    }

    [Fact]
    public async Task A_stale_or_missing_updated_at_and_a_missing_reason_are_refused()
    {
        var id = await SeedArticleAsync(PlainBody);
        var updatedAt = await UpdatedAtAsync(id);
        await EditArticleAsync(id, a => a.Translations.Single().Summary = "Eierens sammendrag");

        Assert.Equal(ToolErrors.Changed, Error(await SuggestArticleAsync(id, new() { ["title"] = "Ny" }, updatedAt)));
        Assert.Equal(ContentWriteTools.ArticleUpdatedAtMissing,
            Error(await CallAsync("suggest_article_change", new() { ["id"] = id, ["reason"] = Reason, ["title"] = "Ny" })));
        Assert.Equal(SuggestionToolText.ReasonMissing, Error(await CallAsync("suggest_article_change", new()
        {
            ["id"] = id, ["updatedAt"] = await UpdatedAtAsync(id), ["title"] = "Ny",
        })));
        Assert.Empty(await SuggestionsAsync(ContentEntityTypes.Article, id));
    }

    [Fact]
    public async Task A_body_suggestion_keeps_the_hidden_blocks_as_they_are_and_approval_keeps_them()
    {
        var (id, hiddenImage) = await SeedHiddenAsync();
        var before = SectionsOf(await ArticleAsync(id));
        var markdown = MarkdownOf(await GetArticleAsync(id));
        Assert.Contains("<!-- hidden block 1 -->", markdown);
        Assert.Contains("<!-- hidden block 3 -->", markdown);

        // The assistant also tries to make a new hidden block from the hidden image.
        var result = Json(await SuggestArticleAsync(id, new()
        {
            ["markdown"] = markdown.Replace("Intro.", "Ny intro.")
                + $"\n\n![Prøver å vise]({McpToolHost.SiteBase}/content-images/{hiddenImage})",
        }));

        var failure = Assert.Single(result.GetProperty("imageFailures").EnumerateArray()).GetString()!;
        Assert.Equal($"{McpToolHost.SiteBase}/content-images/{hiddenImage}: {ContentWriteTools.HiddenImageLeftOut}", failure);
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Article, id));
        Assert.DoesNotContain("Prøver å vise", suggestion.Snapshot);
        var proposed = SectionsOf(ArticleSnapshotOf(suggestion.Snapshot));
        SameSections(before.Where(Hidden), proposed.Where(Hidden));
        Assert.Equal("Ny intro.", proposed[0].GetProperty("body").GetString());

        Assert.Equal(SuggestionOutcome.Done, (await ApproveAsync(suggestion.Id)).Outcome);
        var after = SectionsOf(await ArticleAsync(id));
        Assert.Equal("Ny intro.", after[0].GetProperty("body").GetString());
        SameSections(before.Where(Hidden), after.Where(Hidden));
        Assert.Equal([1, 3], Enumerable.Range(0, after.Length).Where(i => Hidden(after[i])));
    }

    /// <summary>
    /// Suggests the seeded article's body after <paramref name="change"/>, with the visible text changed too, and returns
    /// the result, the base sections and the stored proposal's sections.
    /// </summary>
    private async Task<(JsonElement Result, JsonElement[] Base, JsonElement[] Proposed)> SuggestBodyAsync(Func<string, string> change)
    {
        var (id, _) = await SeedHiddenAsync();
        var before = SectionsOf(await ArticleAsync(id));
        var markdown = change(MarkdownOf(await GetArticleAsync(id)).Replace("Synlig.", "Endret."));
        var result = Json(await SuggestArticleAsync(id, new() { ["markdown"] = markdown }));
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Article, id));
        SameSections(before, SectionsOf(ArticleSnapshotOf(suggestion.BaseSnapshot!)));
        return (result, before, SectionsOf(ArticleSnapshotOf(suggestion.Snapshot)));
    }

    private static int[] Ints(JsonElement result, string name) =>
        result.GetProperty(name).EnumerateArray().Select(e => e.GetInt32()).ToArray();

    [Fact]
    public async Task A_placeholder_for_no_hidden_block_is_ignored_and_the_hidden_blocks_stay()
    {
        var (result, before, proposed) = await SuggestBodyAsync(m => m.Replace("Intro.", "Intro.\n\n<!-- hidden block 99 -->\n\n<!-- hidden block 0 -->"));

        Assert.Equal([99, 0], Ints(result, "ignoredPlaceholders"));
        Assert.Empty(Ints(result, "keptHiddenBlocks"));
        SameSections(before.Where(Hidden), proposed.Where(Hidden));
        Assert.Equal([1, 3], Enumerable.Range(0, proposed.Length).Where(i => Hidden(proposed[i])));
    }

    [Fact]
    public async Task A_duplicated_placeholder_puts_the_hidden_block_back_once()
    {
        var (result, before, proposed) = await SuggestBodyAsync(m => m + "\n\n<!-- hidden block 1 -->");

        Assert.Equal([1], Ints(result, "ignoredPlaceholders"));
        Assert.Empty(Ints(result, "keptHiddenBlocks"));
        SameSections(before.Where(Hidden), proposed.Where(Hidden));
        Assert.Equal(4, proposed.Length);
    }

    [Fact]
    public async Task A_moved_placeholder_moves_the_hidden_block_unchanged()
    {
        var (result, before, proposed) = await SuggestBodyAsync(m =>
            m.Replace("<!-- hidden block 1 -->\n\n", "") + "\n\n<!-- hidden block 1 -->");

        Assert.Empty(Ints(result, "ignoredPlaceholders"));
        Assert.Empty(Ints(result, "keptHiddenBlocks"));
        SameSections([before[3], before[1]], proposed.Where(Hidden));
        Assert.Equal("t1", proposed[^1].GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_body_suggestion_is_outdated_when_the_owner_changed_a_hidden_block_and_the_hidden_block_stays_his()
    {
        var (id, _) = await SeedHiddenAsync();
        var markdown = MarkdownOf(await GetArticleAsync(id));
        Json(await SuggestArticleAsync(id, new() { ["markdown"] = markdown.Replace("Synlig.", "Endret.") }));
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Article, id));

        await EditArticleAsync(id, a => SetSections(a, "no", s =>
        [
            s[0], new { id = "t1", type = "text", visible = false, heading = "Skjult", body = "Eierens nye tekst." }, s[2], s[3],
        ]));
        var owners = SectionsOf(await ArticleAsync(id));

        var approval = await ApproveAsync(suggestion.Id);

        Assert.Equal(SuggestionOutcome.Outdated, approval.Outcome);
        SameSections(owners, SectionsOf(await ArticleAsync(id)));
        Assert.Equal("Eierens nye tekst.", SectionsOf(await ArticleAsync(id))[1].GetProperty("body").GetString());
    }

    [Fact]
    public async Task An_english_title_suggestion_applies_while_the_owner_changed_the_norwegian_body()
    {
        var english = SectionsJson(new { id = "e0", type = "text", visible = true, heading = "Intro", body = "English text." });
        var id = await SeedArticleAsync(PlainBody, englishSections: english);

        Json(await SuggestArticleAsync(id, new() { ["titleEn"] = "New title" }));
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Article, id));
        Assert.Equal(["title:en"],
            ArticleSnapshotFields.Changed(ArticleSnapshotOf(suggestion.BaseSnapshot!), ArticleSnapshotOf(suggestion.Snapshot)));

        await EditArticleAsync(id, a => SetSections(a, "no", _ =>
            [new { id = "t9", type = "text", visible = true, heading = "Eier", body = "Eierens tekst." }]));
        var owners = SectionsOf(await ArticleAsync(id));

        Assert.Equal(SuggestionOutcome.Done, (await ApproveAsync(suggestion.Id)).Outcome);
        var after = await ArticleAsync(id);
        var en = after.Translations.Single(t => t.Locale == "en");
        Assert.Equal(("New title", "Short"), (en.Title, en.Summary));
        Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(english).RootElement, JsonDocument.Parse(en.SectionsJson).RootElement));
        SameSections(owners, SectionsOf(after));
        Assert.Equal("Tittel", after.Translations.Single(t => t.Locale == "no").Title);
    }

    [Fact]
    public async Task A_long_article_refuses_a_body_suggestion_and_takes_a_title_suggestion()
    {
        // The same article get_article cuts in McpToolTests.
        var body = new string('"', 19_000);
        var sections = JsonSerializer.Serialize(Enumerable.Range(0, 5)
            .Select(i => new { id = $"t{i}", type = "text", visible = true, heading = $"Del {i}", body }));
        var id = await SeedArticleAsync(sections);
        var article = await GetArticleAsync(id);
        Assert.True(article.GetProperty("truncated").GetBoolean());

        Assert.Equal(ContentWriteTools.ArticleTooLongMessage,
            Error(await SuggestArticleAsync(id, new() { ["markdown"] = MarkdownOf(article) })));
        Assert.Equal(ContentWriteTools.ArticleTooLongMessage,
            Error(await SuggestArticleAsync(id, new() { ["title"] = "Ny", ["markdownEn"] = "Text.", ["titleEn"] = "New" })));
        Assert.Empty(await SuggestionsAsync(ContentEntityTypes.Article, id));

        Json(await SuggestArticleAsync(id, new() { ["title"] = "Kortere tittel" }));
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Article, id));
        Assert.Equal(["title:no"],
            ArticleSnapshotFields.Changed(ArticleSnapshotOf(suggestion.BaseSnapshot!), ArticleSnapshotOf(suggestion.Snapshot)));
    }

    [Fact]
    public async Task A_suggestion_that_changes_nothing_is_refused()
    {
        var (id, _) = await SeedHiddenAsync();
        var markdown = MarkdownOf(await GetArticleAsync(id));

        Assert.Equal(SuggestionToolText.NothingChanged, Error(await SuggestArticleAsync(id, new() { ["title"] = "Tittel" })));
        // The body as get_article gave it is the same body, though text blocks get new ids.
        Assert.Equal(SuggestionToolText.NothingChanged, Error(await SuggestArticleAsync(id, new() { ["markdown"] = markdown })));
        Assert.Equal(SuggestionToolText.NothingChanged, Error(await SuggestArticleAsync(id, new())));
        Assert.Empty(await SuggestionsAsync(ContentEntityTypes.Article, id));
    }

    [Fact]
    public async Task The_eleventh_pending_suggestion_is_refused_before_any_download()
    {
        var id = await SeedArticleAsync(PlainBody);
        var current = await ArticleAsync(id);
        var baseline = ArticleService.Snapshot(current);
        await using (var db = host.NewDb())
        {
            for (var i = 0; i < SuggestionService.MaxPendingPerItem; i++)
            {
                var proposed = baseline with
                {
                    Translations = [baseline.Translations.Single() with { Title = $"Forslag {i}" }],
                };
                db.ContentSuggestions.Add(new ContentSuggestion
                {
                    EntityType = ContentEntityTypes.Article, EntityId = id, BaseUpdatedAt = current.UpdatedAt,
                    BaseSnapshot = JsonSerializer.Serialize(baseline, ContentVersionService.SnapshotOptions),
                    Snapshot = JsonSerializer.Serialize(proposed, ContentVersionService.SnapshotOptions),
                    Reason = "Eldre", ClientName = "Claude",
                });
            }
            await db.SaveChangesAsync(Ct);
        }
        var requests = host.ImageRequests.Count;

        Assert.Equal(ContentWriteTools.TooManyArticleSuggestions, Error(await SuggestArticleAsync(id, new()
        {
            ["title"] = "Ny", ["coverImageUrl"] = "https://images.test/ok.png",
        })));
        Assert.Equal(requests, host.ImageRequests.Count);
        Assert.Equal(SuggestionService.MaxPendingPerItem, (await SuggestionsAsync(ContentEntityTypes.Article, id)).Count);
    }

    [Fact]
    public async Task A_new_cover_is_stored_with_the_suggestion_and_removed_when_the_suggestion_is_refused()
    {
        var id = await SeedArticleAsync(PlainBody);
        int images;
        await using (var db = host.NewDb()) images = await db.ContentImages.CountAsync(Ct);

        // A title over the limit fails validation after the download.
        Assert.Contains("title", Error(await SuggestArticleAsync(id, new()
        {
            ["title"] = new string('x', 201), ["coverImageUrl"] = "https://images.test/refused/ok.png",
        })), StringComparison.OrdinalIgnoreCase);
        await using (var db = host.NewDb()) Assert.Equal(images, await db.ContentImages.CountAsync(Ct));

        Json(await SuggestArticleAsync(id, new() { ["coverImageUrl"] = "https://images.test/cover/ok.png" }));
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Article, id));
        var cover = ArticleSnapshotOf(suggestion.Snapshot).CoverImageId!;
        Assert.NotEqual((await ArticleAsync(id)).CoverImageId, cover);
        Assert.Contains(suggestion.Images, i => i.ContentImageId == cover);
    }

    private async Task<int> SeedFaqAsync(bool published = true)
    {
        await using var db = host.NewDb();
        var item = new FaqItem
        {
            Anchor = $"faq-{Guid.NewGuid():N}",
            IsPublished = published,
            Translations =
            [
                new FaqItemTranslation { Locale = "no", Question = "Har dere garanti?", Answer = "Ja." },
                new FaqItemTranslation { Locale = "en", Question = "Warranty?", Answer = "Yes." },
            ],
        };
        db.FaqItems.Add(item);
        await db.SaveChangesAsync(Ct);
        return item.Id;
    }

    private async Task<JsonElement> FaqFromListAsync(int id)
    {
        var list = Json(await CallAsync("list_faq", new() { ["limit"] = 100 })).GetProperty("items");
        return list.EnumerateArray().Single(f => f.GetProperty("id").GetInt32() == id);
    }

    [Fact]
    public async Task A_faq_answer_suggestion_is_stored_and_the_item_is_unchanged()
    {
        var id = await SeedFaqAsync();
        var item = await FaqFromListAsync(id);
        Assert.Equal(0, item.GetProperty("pendingSuggestions").GetInt32());
        var updatedAt = item.GetProperty("updatedAt").GetString()!;
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", updatedAt);

        var result = Json(await CallAsync("suggest_faq_change", new()
        {
            ["id"] = id, ["updatedAt"] = updatedAt, ["reason"] = Reason, ["answer"] = "Ja, i to år.",
        }));

        Assert.Equal((id, ContentSuggestionStatus.Pending),
            (result.GetProperty("faqItemId").GetInt32(), result.GetProperty("status").GetString()));
        var suggestion = Assert.Single(await SuggestionsAsync(ContentEntityTypes.Faq, id));
        var baseline = JsonSerializer.Deserialize<FaqSnapshot>(suggestion.BaseSnapshot!, ContentVersionService.SnapshotOptions)!;
        var proposed = JsonSerializer.Deserialize<FaqSnapshot>(suggestion.Snapshot, ContentVersionService.SnapshotOptions)!;
        Assert.Equal(["no:Har dere garanti?:Ja, i to år.", "en:Warranty?:Yes."],
            proposed.Translations.Select(t => $"{t.Locale}:{t.Question}:{t.Answer}"));
        Assert.Equal(["no:Har dere garanti?:Ja.", "en:Warranty?:Yes."],
            baseline.Translations.Select(t => $"{t.Locale}:{t.Question}:{t.Answer}"));

        var after = await FaqFromListAsync(id);
        Assert.Equal("Ja.", after.GetProperty("translations")[0].GetProperty("answer").GetString());
        Assert.Equal(updatedAt, after.GetProperty("updatedAt").GetString());
        Assert.Equal(1, after.GetProperty("pendingSuggestions").GetInt32());

        Assert.Equal(SuggestionToolText.NothingChanged, Error(await CallAsync("suggest_faq_change", new()
        {
            ["id"] = id, ["updatedAt"] = updatedAt, ["reason"] = Reason, ["questionEn"] = "Warranty?",
        })));
    }

    [Fact]
    public async Task A_draft_or_stale_faq_item_is_refused()
    {
        var draft = await SeedFaqAsync(published: false);
        var updatedAt = (await FaqFromListAsync(draft)).GetProperty("updatedAt").GetString()!;
        Assert.Equal(ContentWriteTools.FaqDraftMessage, Error(await CallAsync("suggest_faq_change", new()
        {
            ["id"] = draft, ["updatedAt"] = updatedAt, ["reason"] = Reason, ["answer"] = "Nei.",
        })));

        var id = await SeedFaqAsync();
        Assert.Equal(ToolErrors.Changed, Error(await CallAsync("suggest_faq_change", new()
        {
            ["id"] = id, ["updatedAt"] = "2020-01-01T00:00:00.000Z", ["reason"] = Reason, ["answer"] = "Nei.",
        })));
        Assert.Empty(await SuggestionsAsync(ContentEntityTypes.Faq, draft));
        Assert.Empty(await SuggestionsAsync(ContentEntityTypes.Faq, id));
    }
}
