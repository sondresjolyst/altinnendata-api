using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The input rules for an article: locales, sections, slugs and what publishing needs.</summary>
public class ArticleValidatorTests
{
    private static readonly ArticleInputValidator Validator = new();

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static ArticleTranslationInput Translation(string locale = "no", string title = "Tittel", string summary = "Sammendrag", string sections = "[]") =>
        new(locale, title, summary, Json(sections));

    private static ArticleInput Input(params ArticleTranslationInput[] translations) =>
        new(null, false, null, translations.ToList());

    private static IDictionary<string, string[]> Errors(ArticleInput input) =>
        Validator.Validate(input).ToDictionary();

    [Fact]
    public void A_draft_with_a_norwegian_translation_is_valid() =>
        Assert.True(Validator.Validate(Input(Translation(summary: ""))).IsValid);

    [Fact]
    public void Missing_norwegian_translation_is_refused() =>
        Assert.Contains("Translations", Errors(Input(Translation("en"))).Keys);

    [Fact]
    public void Duplicate_locale_is_refused() =>
        Assert.Contains("Translations", Errors(Input(Translation(), Translation("NO"))).Keys);

    [Fact]
    public void Unsupported_locale_is_refused() =>
        Assert.Contains("Translations[1].Locale", Errors(Input(Translation(), Translation("de"))).Keys);

    [Fact]
    public void Blank_title_is_refused() =>
        Assert.Contains("Translations[0].Title", Errors(Input(Translation(title: "  "))).Keys);

    [Fact]
    public void Invalid_sections_come_back_with_the_section_errors()
    {
        var errors = Errors(Input(Translation(), Translation("en", sections: "[{\"id\":\"a\",\"type\":\"video\",\"visible\":true}]")));

        var messages = Assert.Contains("Translations[1].Sections[0].Type", errors);
        Assert.Equal(["sections[0].type must be text or image"], messages);
        Assert.DoesNotContain("Translations[1].Sections", errors.Keys);
    }

    [Fact]
    public void A_section_field_error_is_keyed_by_its_full_path()
    {
        var errors = Errors(Input(Translation(sections:
            "[{\"id\":\"a\",\"type\":\"text\",\"visible\":true},{\"id\":\"b\",\"type\":\"image\",\"visible\":true,\"imageId\":\"i\",\"alt\":\"\",\"layout\":\"full\"}]")));

        Assert.Equal(["sections[1].alt is required"], Assert.Contains("Translations[0].Sections[1].Alt", errors));
    }

    [Fact]
    public void Sections_that_are_not_an_array_are_refused() =>
        Assert.Equal(["sections must be an array"], Assert.Contains("Translations[0].Sections", Errors(Input(Translation(sections: "{}")))));

    [Fact]
    public void Missing_sections_are_refused() =>
        Assert.Contains("Translations[0].Sections", Errors(Input(new ArticleTranslationInput("no", "Tittel", "", default))).Keys);

    [Fact]
    public void Publishing_without_a_cover_is_refused()
    {
        var input = Input(Translation()) with { Published = true };

        Assert.Contains("CoverImageId", Errors(input).Keys);
        Assert.True(Validator.Validate(input with { CoverImageId = "img" }).IsValid);
    }

    [Fact]
    public void Publishing_with_a_blank_summary_in_any_translation_is_refused()
    {
        var input = Input(Translation(), Translation("en", summary: " ")) with { Published = true, CoverImageId = "img" };

        Assert.Contains("Translations[1].Summary", Errors(input).Keys);
    }

    [Fact]
    public void A_slug_with_nothing_left_after_normalising_is_refused() =>
        Assert.Contains("Slug", Errors(Input(Translation()) with { Slug = "!!!" }).Keys);

    [Fact]
    public void A_blank_slug_means_no_slug() =>
        Assert.True(Validator.Validate(Input(Translation()) with { Slug = " " }).IsValid);
}

/// <summary>Creating, editing and deleting articles on Postgres: slugs, redirects, publishing and image cleanup.</summary>
[Collection("postgres")]
public class ArticleCommandTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string ImageSection(string imageId, string id = "s") =>
        "{\"id\":\"" + id + "\",\"type\":\"image\",\"visible\":true,\"imageId\":\"" + imageId + "\",\"alt\":\"Alt\",\"layout\":\"standard\"}";

    private static string Sections(params string[] imageIds) =>
        "[" + string.Join(",", imageIds.Select((id, i) => ImageSection(id, $"s{i}"))) + "]";

    private static ArticleTranslationInput No(string title = "Min første artikkel", string summary = "Sammendrag", string sections = "[]") =>
        new("no", title, summary, Json(sections));

    private static ArticleTranslationInput En(string title = "My first article", string summary = "Summary", string sections = "[]") =>
        new("en", title, summary, Json(sections));

    private static ArticleInput Draft(params ArticleTranslationInput[] translations) =>
        new(null, false, null, translations.Length == 0 ? [No()] : translations.ToList());

    private static async Task<string> NewImageAsync(ApplicationDbContext db)
    {
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    private static async Task<ArticleAdminDto> CreateAsync(ApplicationDbContext db, ArticleInput input)
    {
        var result = await ArticleCommands.Create(input, CreateArticleService(db), AdminUser, Ct);
        var created = Assert.IsType<Created<ArticleAdminDto>>(result);
        return created.Value!;
    }

    private static async Task<ArticleAdminDto> UpdateAsync(ApplicationDbContext db, int id, ArticleInput input)
    {
        var result = await ArticleCommands.Update(id, input, CreateArticleService(db), AdminUser, Ct);
        var ok = Assert.IsType<Ok<ArticleAdminDto>>(result);
        return ok.Value!;
    }

    private static async Task<List<string>> RedirectsOf(ApplicationDbContext db, int id) =>
        await db.ArticleSlugRedirects.AsNoTracking().Where(r => r.ArticleId == id).Select(r => r.OldSlug).OrderBy(s => s).ToListAsync(Ct);

    private static async Task<List<string>> ImagesOf(ApplicationDbContext db, int id) =>
        await db.ArticleImages.AsNoTracking().Where(i => i.ArticleId == id).Select(i => i.ContentImageId).OrderBy(s => s).ToListAsync(Ct);

    private static int StatusOf(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value;

    [Fact]
    public async Task Create_of_an_article_deleted_right_after_its_commit_still_answers_with_it()
    {
        await using var db = await postgres.NewContextAsync();
        await using var creating = AfterCommit.On(db, async () =>
        {
            await using var deleting = postgres.NewContextOn(db);
            var id = await deleting.Articles.MaxAsync(a => a.Id, Ct);
            Assert.True((await CreateArticleService(deleting).DeleteAsync(id, ChangeSource.FromAdmin(AdminUser), Ct)).Succeeded);
        });

        var result = await ArticleCommands.Create(Draft(), CreateArticleService(creating), AdminUser, Ct);

        var created = Assert.IsType<Created<ArticleAdminDto>>(result).Value!;
        Assert.Equal("Min første artikkel", created.Translations[0].Title);
        Assert.False(await db.Articles.AnyAsync(a => a.Id == created.Id, Ct));
    }

    [Fact]
    public async Task Create_returns_what_the_editor_loads()
    {
        await using var db = await postgres.NewContextAsync();

        var created = await CreateAsync(db, Draft(No(title: "  Min første artikkel  ", summary: "  Kort  "), En()));

        var edit = Assert.IsType<Ok<ArticleAdminDto>>(await ArticleQueries.GetForEdit(created.Id, db, Ct)).Value!;
        Assert.Equal(edit.Slug, created.Slug);
        Assert.Equal(edit.UpdatedAt, created.UpdatedAt);
        Assert.Equal(["no", "en"], created.Translations.Select(t => t.Locale));
        Assert.Equal("Min første artikkel", created.Translations[0].Title);
        Assert.Equal("Kort", created.Translations[0].Summary);
        Assert.Null(created.PublishedAt);
    }

    [Fact]
    public async Task Create_takes_the_slug_from_the_norwegian_title()
    {
        await using var db = await postgres.NewContextAsync();

        var created = await CreateAsync(db, Draft(En(title: "English"), No(title: "Min første artikkel")));

        Assert.Equal("min-forste-artikkel", created.Slug);
    }

    [Fact]
    public async Task Create_falls_back_to_artikkel_when_the_title_has_no_letters()
    {
        await using var db = await postgres.NewContextAsync();

        var created = await CreateAsync(db, Draft(No(title: "!!!")));

        Assert.Equal("artikkel", created.Slug);
    }

    [Fact]
    public async Task Create_adds_a_suffix_when_the_slug_is_live_on_another_article()
    {
        await using var db = await postgres.NewContextAsync();
        await CreateAsync(db, Draft());

        var second = await CreateAsync(db, Draft());
        var third = await CreateAsync(db, Draft());

        Assert.Equal("min-forste-artikkel-2", second.Slug);
        Assert.Equal("min-forste-artikkel-3", third.Slug);
    }

    [Fact]
    public async Task Create_adds_a_suffix_when_the_slug_is_a_redirect_of_another_article()
    {
        await using var db = await postgres.NewContextAsync();
        var first = await CreateAsync(db, Draft());
        db.ArticleSlugRedirects.Add(new ArticleSlugRedirect { OldSlug = "annen-tittel", ArticleId = first.Id });
        await db.SaveChangesAsync(Ct);

        var second = await CreateAsync(db, Draft(No(title: "Annen tittel")));

        Assert.Equal("annen-tittel-2", second.Slug);
    }

    [Fact]
    public async Task An_explicit_slug_is_normalised()
    {
        await using var db = await postgres.NewContextAsync();

        var created = await CreateAsync(db, Draft() with { Slug = "Min PC æøå" });

        Assert.Equal("min-pc-aeoa", created.Slug);
    }

    [Fact]
    public async Task An_explicit_slug_taken_live_by_another_article_is_a_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        await CreateAsync(db, Draft() with { Slug = "tatt" });

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(await ArticleCommands.Create(Draft() with { Slug = "tatt" }, CreateArticleService(db), AdminUser, Ct)));
    }

    [Fact]
    public async Task An_explicit_slug_taken_as_a_redirect_by_another_article_is_a_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var first = await CreateAsync(db, Draft());
        db.ArticleSlugRedirects.Add(new ArticleSlugRedirect { OldSlug = "gammel", ArticleId = first.Id });
        await db.SaveChangesAsync(Ct);
        var second = await CreateAsync(db, Draft());

        var result = await ArticleCommands.Update(second.Id, Draft() with { Slug = "gammel" }, CreateArticleService(db), AdminUser, Ct);

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(result));
        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(await ArticleCommands.Create(Draft() with { Slug = "gammel" }, CreateArticleService(db), AdminUser, Ct)));
    }

    [Fact]
    public async Task A_title_change_keeps_the_slug()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Draft());

        var updated = await UpdateAsync(db, created.Id, Draft(No(title: "Helt ny tittel")));

        Assert.Equal("min-forste-artikkel", updated.Slug);
        Assert.Equal("Helt ny tittel", updated.Translations[0].Title);
    }

    [Fact]
    public async Task An_update_from_a_form_loaded_before_another_save_is_refused_and_changes_nothing()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Draft());
        // An approved suggestion or another tab saves after the form was loaded.
        await UpdateAsync(db, created.Id, Draft(No(title: "Godkjent forslag")));

        var result = await ArticleCommands.Update(created.Id,
            Draft(No(title: "Gammelt skjema")) with { ExpectedUpdatedAt = created.UpdatedAt }, CreateArticleService(db), AdminUser, Ct);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Equal("articleChanged", problem.ProblemDetails.Extensions["code"]);
        Assert.Equal("The article was changed by someone else. Reload the page and try again.", problem.ProblemDetails.Detail);
        db.ChangeTracker.Clear();
        var title = await db.ArticleTranslations.AsNoTracking().Where(t => t.ArticleId == created.Id).Select(t => t.Title).SingleAsync(Ct);
        Assert.Equal("Godkjent forslag", title);
    }

    [Fact]
    public async Task An_update_from_a_form_loaded_after_the_last_save_succeeds()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Draft());
        var saved = await UpdateAsync(db, created.Id, Draft(No(title: "Andre")));

        var updated = await UpdateAsync(db, created.Id, Draft(No(title: "Tredje")) with { ExpectedUpdatedAt = saved.UpdatedAt });

        Assert.Equal("Tredje", updated.Translations[0].Title);
    }

    [Fact]
    public async Task A_slug_edit_on_a_published_article_keeps_a_redirect_from_the_old_slug()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft() with { Published = true, CoverImageId = cover });

        var updated = await UpdateAsync(db, created.Id, Draft() with { Published = true, CoverImageId = cover, Slug = "ny-slug" });

        Assert.Equal("ny-slug", updated.Slug);
        Assert.Equal(["min-forste-artikkel"], await RedirectsOf(db, created.Id));
    }

    [Fact]
    public async Task A_slug_edit_on_an_unpublished_article_that_was_once_published_keeps_a_redirect()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft() with { Published = true, CoverImageId = cover });
        await UpdateAsync(db, created.Id, Draft() with { CoverImageId = cover });

        await UpdateAsync(db, created.Id, Draft() with { CoverImageId = cover, Slug = "ny-slug" });

        Assert.Equal(["min-forste-artikkel"], await RedirectsOf(db, created.Id));
    }

    [Fact]
    public async Task A_slug_edit_on_a_never_published_article_keeps_no_redirect()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Draft());

        var updated = await UpdateAsync(db, created.Id, Draft() with { Slug = "ny-slug" });

        Assert.Equal("ny-slug", updated.Slug);
        Assert.Empty(await RedirectsOf(db, created.Id));
    }

    [Fact]
    public async Task Editing_back_to_its_own_old_slug_removes_that_redirect()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft() with { Published = true, CoverImageId = cover });
        await UpdateAsync(db, created.Id, Draft() with { Published = true, CoverImageId = cover, Slug = "ny-slug" });

        var back = await UpdateAsync(db, created.Id, Draft() with { Published = true, CoverImageId = cover, Slug = "min-forste-artikkel" });

        Assert.Equal("min-forste-artikkel", back.Slug);
        Assert.Equal(["ny-slug"], await RedirectsOf(db, created.Id));
    }

    [Fact]
    public async Task A_slug_held_live_by_another_article_is_a_conflict_on_update()
    {
        await using var db = await postgres.NewContextAsync();
        await CreateAsync(db, Draft() with { Slug = "tatt" });
        var second = await CreateAsync(db, Draft());

        var result = await ArticleCommands.Update(second.Id, Draft() with { Slug = "tatt" }, CreateArticleService(db), AdminUser, Ct);

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(result));
    }

    [Fact]
    public async Task PublishedAt_is_set_on_the_first_publish_and_kept_after()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft() with { CoverImageId = cover });
        Assert.Null(created.PublishedAt);

        var published = await UpdateAsync(db, created.Id, Draft() with { Published = true, CoverImageId = cover });
        Assert.NotNull(published.PublishedAt);

        var unpublished = await UpdateAsync(db, created.Id, Draft() with { CoverImageId = cover });
        Assert.False(unpublished.Published);
        Assert.Equal(published.PublishedAt, unpublished.PublishedAt);

        var republished = await UpdateAsync(db, created.Id, Draft() with { Published = true, CoverImageId = cover });
        Assert.True(republished.Published);
        Assert.Equal(published.PublishedAt, republished.PublishedAt);
        Assert.True(republished.UpdatedAt >= published.UpdatedAt);
    }

    [Fact]
    public async Task Unknown_cover_image_is_refused()
    {
        await using var db = await postgres.NewContextAsync();

        var result = await ArticleCommands.Create(Draft() with { CoverImageId = "missing" }, CreateArticleService(db), AdminUser, Ct);

        var problem = Assert.IsType<ValidationProblem>(result);
        Assert.Contains("CoverImageId", problem.ProblemDetails.Errors.Keys);
        Assert.Empty(await db.Articles.ToListAsync(Ct));
    }

    [Fact]
    public async Task Unknown_section_image_is_refused()
    {
        await using var db = await postgres.NewContextAsync();
        var known = await NewImageAsync(db);

        var result = await ArticleCommands.Create(Draft(No(), En(sections: Sections(known, "missing"))), CreateArticleService(db), AdminUser, Ct);

        var problem = Assert.IsType<ValidationProblem>(result);
        Assert.Equal(["Translations[1].Sections[1].ImageId"], problem.ProblemDetails.Errors.Keys);
        Assert.Equal(["Image missing does not exist."], problem.ProblemDetails.Errors["Translations[1].Sections[1].ImageId"]);
    }

    [Fact]
    public async Task Images_are_the_distinct_section_images_and_the_cover()
    {
        await using var db = await postgres.NewContextAsync();
        var a = await NewImageAsync(db);
        var b = await NewImageAsync(db);
        var c = await NewImageAsync(db);
        var cover = await NewImageAsync(db);

        var created = await CreateAsync(db, Draft(No(sections: Sections(a, b, a)), En(sections: Sections(b))) with { CoverImageId = cover });
        Assert.Equal(new[] { a, b, cover }.Order(), await ImagesOf(db, created.Id));

        await UpdateAsync(db, created.Id, Draft(No(sections: Sections(c)), En(sections: Sections(b, c))) with { CoverImageId = a });
        Assert.Equal(new[] { a, b, c }.Order(), await ImagesOf(db, created.Id));
    }

    [Fact]
    public async Task An_update_that_drops_an_image_keeps_it_for_the_history_until_the_article_is_deleted()
    {
        await using var db = await postgres.NewContextAsync();
        var kept = await NewImageAsync(db);
        var dropped = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft(No(sections: Sections(kept, dropped))));

        await UpdateAsync(db, created.Id, Draft(No(sections: Sections(kept))));

        Assert.Equal([kept], await ImagesOf(db, created.Id));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == dropped, Ct));

        db.ChangeTracker.Clear();
        Assert.IsType<NoContent>(await ArticleCommands.Delete(created.Id, CreateArticleService(db), AdminUser, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == kept, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == dropped, Ct));
    }

    [Fact]
    public async Task An_update_that_drops_the_cover_keeps_it_for_the_history_until_the_article_is_deleted()
    {
        await using var db = await postgres.NewContextAsync();
        var cover = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft() with { CoverImageId = cover });

        await UpdateAsync(db, created.Id, Draft());

        Assert.Empty(await ImagesOf(db, created.Id));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == cover, Ct));

        db.ChangeTracker.Clear();
        Assert.IsType<NoContent>(await ArticleCommands.Delete(created.Id, CreateArticleService(db), AdminUser, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == cover, Ct));
    }

    [Fact]
    public async Task An_update_keeps_a_dropped_image_another_article_or_a_build_uses()
    {
        await using var db = await postgres.NewContextAsync();
        var shared = await NewImageAsync(db);
        var onBuild = await NewImageAsync(db);
        db.PcBuilds.Add(new PcBuild { Slug = "bygg", Images = [new PcBuildImage { ContentImageId = onBuild }] });
        await db.SaveChangesAsync(Ct);
        await CreateAsync(db, Draft(No(title: "Annen", sections: Sections(shared))));
        var created = await CreateAsync(db, Draft(No(sections: Sections(shared, onBuild))));

        await UpdateAsync(db, created.Id, Draft());

        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == shared, Ct));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == onBuild, Ct));
    }

    [Fact]
    public async Task Delete_removes_the_article_and_its_unused_images()
    {
        await using var db = await postgres.NewContextAsync();
        var own = await NewImageAsync(db);
        var cover = await NewImageAsync(db);
        var shared = await NewImageAsync(db);
        await CreateAsync(db, Draft(No(title: "Annen", sections: Sections(shared))));
        var created = await CreateAsync(db, Draft(No(sections: Sections(own, shared))) with { CoverImageId = cover });
        db.ArticleSlugRedirects.Add(new ArticleSlugRedirect { OldSlug = "gammel", ArticleId = created.Id });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        var result = await ArticleCommands.Delete(created.Id, CreateArticleService(db), AdminUser, Ct);

        Assert.IsType<NoContent>(result);
        Assert.False(await db.Articles.AnyAsync(a => a.Id == created.Id, Ct));
        Assert.Empty(await RedirectsOf(db, created.Id));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == own, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == cover, Ct));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == shared, Ct));
    }

    [Fact]
    public async Task Update_and_delete_of_a_missing_article_are_not_found()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.IsType<NotFound>(await ArticleCommands.Update(999, Draft(), CreateArticleService(db), AdminUser, Ct));
        Assert.IsType<NotFound>(await ArticleCommands.Delete(999, CreateArticleService(db), AdminUser, Ct));
    }

    [Fact]
    public async Task Concurrent_creates_with_the_same_title_both_succeed_with_different_slugs()
    {
        await using var db = await postgres.NewContextAsync();
        await using var other = postgres.NewContextOn(db);
        // The other create runs to the end between this one's slug check and its insert.
        await using var racing = RaceBeforeFirstSave.On(db, () => CreateAsync(other, Draft()));

        var first = await CreateAsync(racing, Draft());

        var slugs = await db.Articles.AsNoTracking().Select(a => a.Slug).OrderBy(s => s).ToListAsync(Ct);
        Assert.Equal(["min-forste-artikkel", "min-forste-artikkel-2"], slugs);
        Assert.Equal("min-forste-artikkel-2", first.Slug);
    }

    [Fact]
    public async Task Concurrent_creates_with_the_same_explicit_slug_give_a_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        await using var other = postgres.NewContextOn(db);
        await using var racing = RaceBeforeFirstSave.On(db, () => CreateAsync(other, Draft() with { Slug = "samme" }));

        var result = await ArticleCommands.Create(Draft() with { Slug = "samme" }, CreateArticleService(racing), AdminUser, Ct);

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(result));
        Assert.Single(await db.Articles.AsNoTracking().ToListAsync(Ct));
    }

    [Fact]
    public async Task Concurrent_updates_adding_the_same_translation_give_a_neutral_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var created = await CreateAsync(db, Draft());
        await using var other = postgres.NewContextOn(db);
        await using var racing = RaceBeforeFirstSave.On(db, () => UpdateAsync(other, created.Id, Draft(No(), En())));

        var result = await ArticleCommands.Update(created.Id, Draft(No(), En()), CreateArticleService(racing), AdminUser, Ct);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Contains("changed while saving", problem.ProblemDetails.Detail);
    }

    [Fact]
    public async Task Concurrent_updates_adding_the_same_image_give_a_neutral_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft());
        await using var other = postgres.NewContextOn(db);
        await using var racing = RaceBeforeFirstSave.On(db, () => UpdateAsync(other, created.Id, Draft(No(sections: Sections(image)))));

        var result = await ArticleCommands.Update(created.Id, Draft(No(sections: Sections(image))), CreateArticleService(racing), AdminUser, Ct);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Contains("changed while saving", problem.ProblemDetails.Detail);
    }

    [Fact]
    public async Task A_slug_taken_by_another_article_during_an_update_gives_the_slug_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var first = await CreateAsync(db, Draft());
        var second = await CreateAsync(db, Draft());
        await using var other = postgres.NewContextOn(db);
        await using var racing = RaceBeforeFirstSave.On(db, () => UpdateAsync(other, first.Id, Draft() with { Slug = "samme" }));

        var result = await ArticleCommands.Update(second.Id, Draft() with { Slug = "samme" }, CreateArticleService(racing), AdminUser, Ct);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
        Assert.Contains("slug", problem.ProblemDetails.Detail);
    }

    [Fact]
    public async Task Deleting_an_article_another_request_just_deleted_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var created = await CreateAsync(db, Draft(No(sections: Sections(image))));
        await using var other = postgres.NewContextOn(db);
        // The delete locks the article row first, so the other delete runs just before that lock.
        await using var racing = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(db.Database.GetConnectionString())
            .AddInterceptors(new RaceBeforeRowLock(async () =>
                Assert.IsType<NoContent>(await ArticleCommands.Delete(created.Id, CreateArticleService(other), AdminUser, Ct))))
            .Options);

        var result = await ArticleCommands.Delete(created.Id, CreateArticleService(racing), AdminUser, Ct);

        Assert.IsType<NotFound>(result);
        Assert.False(await db.Articles.AnyAsync(a => a.Id == created.Id, Ct));
    }

    /// <summary>Runs <paramref name="race"/> to the end just before the first row lock of the context goes to the database.</summary>
    private sealed class RaceBeforeRowLock(Func<Task> race) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int _ran;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal) && Interlocked.Exchange(ref _ran, 1) == 0)
                await race();
            return result;
        }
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
}
