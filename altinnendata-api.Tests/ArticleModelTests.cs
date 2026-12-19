using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The article tables on Postgres: unique keys, cascades and the image usage that keeps files from being cleaned up.</summary>
[Collection("postgres")]
public class ArticleModelTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Article NewArticle(string slug) => new() { Slug = slug };

    private static ArticleTranslation NewTranslation(string locale) =>
        new() { Locale = locale, Title = "Title", Summary = "Summary", SectionsJson = "[]" };

    [Fact]
    public async Task Slug_is_unique()
    {
        await using var db = await postgres.NewContextAsync();
        db.Articles.Add(NewArticle("same"));
        await db.SaveChangesAsync(Ct);

        db.Articles.Add(NewArticle("same"));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Translation_locale_is_unique_per_article()
    {
        await using var db = await postgres.NewContextAsync();
        var article = NewArticle("a");
        article.Translations = [NewTranslation("no"), NewTranslation("en")];
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        db.ArticleTranslations.Add(new ArticleTranslation
        {
            ArticleId = article.Id, Locale = "no", Title = "Again", Summary = "", SectionsJson = "[]"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Deleting_article_cascades_translations_images_and_redirects()
    {
        await using var db = await postgres.NewContextAsync();
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = "a.png" };
        db.ContentImages.Add(image);
        var article = NewArticle("a");
        article.Translations = [NewTranslation("no")];
        article.Images = [new ArticleImage { ContentImageId = image.Id }];
        article.Redirects = [new ArticleSlugRedirect { OldSlug = "old" }];
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        await db.Articles.Where(a => a.Id == article.Id).ExecuteDeleteAsync(Ct);

        Assert.Empty(await db.ArticleTranslations.ToListAsync(Ct));
        Assert.Empty(await db.ArticleImages.ToListAsync(Ct));
        Assert.Empty(await db.ArticleSlugRedirects.ToListAsync(Ct));
        Assert.Single(await db.ContentImages.ToListAsync(Ct));
    }

    [Fact]
    public async Task Deleting_cover_image_clears_the_cover()
    {
        await using var db = await postgres.NewContextAsync();
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = "a.png" };
        db.ContentImages.Add(image);
        var article = NewArticle("a");
        article.CoverImageId = image.Id;
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        await db.ContentImages.Where(i => i.Id == image.Id).ExecuteDeleteAsync(Ct);

        Assert.Null(await db.Articles.Select(a => a.CoverImageId).SingleAsync(Ct));
    }

    [Fact]
    public async Task Image_row_counts_as_use_for_orphan_cleanup()
    {
        await using var db = await postgres.NewContextAsync();
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = "a.png" };
        db.ContentImages.Add(image);
        var article = NewArticle("a");
        article.Images = [new ArticleImage { ContentImageId = image.Id }];
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        await CreateImageService(db).DeleteOrphansAsync([image.Id], Ct);

        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == image.Id, Ct));
    }

    [Fact]
    public async Task Cover_image_counts_as_use_for_orphan_cleanup()
    {
        await using var db = await postgres.NewContextAsync();
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = "a.png" };
        db.ContentImages.Add(image);
        var article = NewArticle("a");
        article.CoverImageId = image.Id;
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);

        await CreateImageService(db).DeleteOrphansAsync([image.Id], Ct);

        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == image.Id, Ct));
    }
}
