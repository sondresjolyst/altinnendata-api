using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using altinnendata_api.Constants;
using altinnendata_api.Helpers;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Features.Articles
{
    /// <summary>
    /// Admin create, update and delete for articles. <c>ArticleImages</c> holds every image the sections and the
    /// cover use, so an image is only cleaned up once nothing uses it.
    /// </summary>
    public static class ArticleCommands
    {
        private const int MaxSaveAttempts = 3;
        private const string DefaultSlug = "artikkel";

        /// <summary>Leaves room for a numbered suffix inside the slug column.</summary>
        private const int MaxBaseSlug = ArticleInputValidator.MaxSlug - 10;

        public static async Task<IResult> Create(ArticleInput input, ApplicationDbContext db, CancellationToken ct)
        {
            var sections = ParseSections(input);
            if (await UnknownImagesAsync(input, sections, db, ct) is { } unknown) return unknown;

            var explicitSlug = ExplicitSlug(input);
            if (explicitSlug != null && await SlugTakenAsync(explicitSlug, null, db, ct)) return SlugTaken();

            var now = DateTime.UtcNow;
            for (var attempt = 1; ; attempt++)
            {
                var article = new Article
                {
                    Slug = explicitSlug ?? await UniqueSlugAsync(DefaultTitle(input), db, ct),
                    Published = input.Published,
                    PublishedAt = input.Published ? now : null,
                    CoverImageId = Cover(input),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                foreach (var translation in input.Translations)
                    article.Translations.Add(NewTranslation(translation));
                foreach (var imageId in ImageIds(input, sections))
                    article.Images.Add(new ArticleImage { ContentImageId = imageId });
                db.Articles.Add(article);

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (IsSlugConflict(ex))
                {
                    db.ChangeTracker.Clear();
                    // Another save took the slug after it was checked. A generated slug is worked out again.
                    if (explicitSlug != null || attempt == MaxSaveAttempts) return SlugTaken();
                    continue;
                }
                catch (DbUpdateException ex) when (IsUniqueViolation(ex))
                {
                    db.ChangeTracker.Clear();
                    return ArticleChanged();
                }
                catch (DbUpdateException ex) when (IsForeignKeyViolation(ex))
                {
                    db.ChangeTracker.Clear();
                    return ImageGone();
                }

                var created = await ArticleQueries.FindForEditAsync(article.Id, db, ct);
                return TypedResults.Created($"/api/articles/{article.Id}/edit", ArticleMapping.ToAdmin(created!));
            }
        }

        public static async Task<IResult> Update(int id, ArticleInput input, ApplicationDbContext db, IContentImageService images, CancellationToken ct)
        {
            var article = await db.Articles
                .Include(a => a.Translations)
                .Include(a => a.Images)
                .Include(a => a.Redirects)
                .AsSplitQuery()
                .FirstOrDefaultAsync(a => a.Id == id, ct);
            if (article == null) return TypedResults.NotFound();

            var sections = ParseSections(input);
            if (await UnknownImagesAsync(input, sections, db, ct) is { } unknown) return unknown;

            var slug = ExplicitSlug(input);
            if (slug != null && slug != article.Slug)
            {
                if (await SlugTakenAsync(slug, article.Id, db, ct)) return SlugTaken();
                ChangeSlug(article, slug, db);
            }

            var now = DateTime.UtcNow;
            article.Published = input.Published;
            if (input.Published && article.PublishedAt == null) article.PublishedAt = now;
            article.UpdatedAt = now;

            var before = article.Images.Select(i => i.ContentImageId).ToHashSet(StringComparer.Ordinal);
            if (article.CoverImageId != null) before.Add(article.CoverImageId);
            article.CoverImageId = Cover(input);

            var after = ImageIds(input, sections);
            var dropped = before.Except(after, StringComparer.Ordinal).ToList();

            UpdateTranslations(article, input, db);
            UpdateImages(article, after, db);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsSlugConflict(ex))
            {
                return SlugTaken();
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                return ArticleChanged();
            }
            catch (DbUpdateException ex) when (IsForeignKeyViolation(ex))
            {
                return ImageGone();
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                // Another save deleted or replaced a row this one read.
                return ArticleChanged();
            }

            await images.DeleteOrphansAsync(dropped, ct);

            var updated = await ArticleQueries.FindForEditAsync(article.Id, db, ct);
            return TypedResults.Ok(ArticleMapping.ToAdmin(updated!));
        }

        public static async Task<IResult> Delete(int id, ApplicationDbContext db, IContentImageService images, CancellationToken ct)
        {
            var article = await db.Articles.Include(a => a.Images).FirstOrDefaultAsync(a => a.Id == id, ct);
            if (article == null) return TypedResults.NotFound();

            var imageIds = article.Images.Select(i => i.ContentImageId).ToHashSet(StringComparer.Ordinal);
            if (article.CoverImageId != null) imageIds.Add(article.CoverImageId);

            db.Articles.Remove(article);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                // Another request deleted the article after it was read.
                return TypedResults.NotFound();
            }
            await images.DeleteOrphansAsync(imageIds.ToList(), ct);
            return TypedResults.NoContent();
        }

        /// <summary>
        /// Moves the article to <paramref name="slug"/>. The old slug of an article that has been public keeps
        /// leading to it. A slug the article had before is live again, so its redirect goes.
        /// </summary>
        private static void ChangeSlug(Article article, string slug, ApplicationDbContext db)
        {
            var own = article.Redirects.FirstOrDefault(r => r.OldSlug == slug);
            if (own != null)
            {
                article.Redirects.Remove(own);
                db.ArticleSlugRedirects.Remove(own);
            }

            if (article.PublishedAt != null)
                article.Redirects.Add(new ArticleSlugRedirect { OldSlug = article.Slug });

            article.Slug = slug;
        }

        /// <summary>Updates the translations in place by locale, so the unique locale key is never hit by a save.</summary>
        private static void UpdateTranslations(Article article, ArticleInput input, ApplicationDbContext db)
        {
            var wanted = input.Translations.ToDictionary(t => Locales.Normalize(t.Locale));

            foreach (var existing in article.Translations.Where(t => !wanted.ContainsKey(t.Locale)).ToList())
            {
                article.Translations.Remove(existing);
                db.ArticleTranslations.Remove(existing);
            }

            foreach (var (locale, translation) in wanted)
            {
                var existing = article.Translations.FirstOrDefault(t => t.Locale == locale);
                if (existing == null)
                {
                    article.Translations.Add(NewTranslation(translation));
                    continue;
                }
                existing.Title = translation.Title.Trim();
                existing.Summary = translation.Summary?.Trim() ?? "";
                existing.SectionsJson = translation.Sections.GetRawText();
            }
        }

        private static void UpdateImages(Article article, IReadOnlyList<string> imageIds, ApplicationDbContext db)
        {
            foreach (var existing in article.Images.Where(i => !imageIds.Contains(i.ContentImageId)).ToList())
            {
                article.Images.Remove(existing);
                db.ArticleImages.Remove(existing);
            }

            foreach (var imageId in imageIds.Where(id => article.Images.All(i => i.ContentImageId != id)))
                article.Images.Add(new ArticleImage { ContentImageId = imageId });
        }

        private static ArticleTranslation NewTranslation(ArticleTranslationInput input) => new()
        {
            Locale = Locales.Normalize(input.Locale),
            Title = input.Title.Trim(),
            Summary = input.Summary?.Trim() ?? "",
            SectionsJson = input.Sections.GetRawText()
        };

        /// <summary>The checked sections of each translation, in the order of the input.</summary>
        private static List<ArticleSectionsResult> ParseSections(ArticleInput input) =>
            input.Translations.Select(t => ArticleSections.Parse(t.Sections.GetRawText())).ToList();

        /// <summary>Every image the article uses: the section images of all translations, then the cover.</summary>
        private static List<string> ImageIds(ArticleInput input, List<ArticleSectionsResult> sections)
        {
            var ids = sections.SelectMany(s => s.ImageIds).ToList();
            if (Cover(input) is { } cover) ids.Add(cover);
            return ids.Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>A 400 naming the field of every image id that is not in the image store, or null when all exist.</summary>
        private static async Task<IResult?> UnknownImagesAsync(
            ArticleInput input, List<ArticleSectionsResult> sections, ApplicationDbContext db, CancellationToken ct)
        {
            var ids = ImageIds(input, sections);
            if (ids.Count == 0) return null;

            var known = (await db.ContentImages.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            var errors = new Dictionary<string, string[]>();

            if (Cover(input) is { } cover && !known.Contains(cover))
                errors[nameof(ArticleInput.CoverImageId)] = ["That image does not exist."];

            for (var i = 0; i < input.Translations.Count; i++)
            {
                foreach (var (index, imageId) in SectionImages(input.Translations[i].Sections))
                {
                    if (!known.Contains(imageId))
                        errors[$"{nameof(ArticleInput.Translations)}[{i}].{ArticleSections.RootPath}[{index}].ImageId"] =
                            [$"Image {imageId} does not exist."];
                }
            }

            return errors.Count == 0 ? null : TypedResults.ValidationProblem(errors);
        }

        /// <summary>The image id of every image section, with the index of its section.</summary>
        private static IEnumerable<(int Index, string ImageId)> SectionImages(JsonElement sections)
        {
            if (sections.ValueKind != JsonValueKind.Array) yield break;
            var index = 0;
            foreach (var section in sections.EnumerateArray())
            {
                if (section.ValueKind == JsonValueKind.Object
                    && section.TryGetProperty("imageId", out var id)
                    && id.ValueKind == JsonValueKind.String
                    && id.GetString() is { Length: > 0 } imageId)
                    yield return (index, imageId);
                index++;
            }
        }

                private static string? Cover(ArticleInput input) =>
            string.IsNullOrWhiteSpace(input.CoverImageId) ? null : input.CoverImageId.Trim();

        private static string? ExplicitSlug(ArticleInput input) =>
            string.IsNullOrWhiteSpace(input.Slug) ? null : Slugify.Create(input.Slug);

        private static string DefaultTitle(ArticleInput input) =>
            input.Translations.First(t => string.Equals(t.Locale, Locales.Default, StringComparison.OrdinalIgnoreCase)).Title;

        /// <summary>True when another article has the slug, live or as one of its old slugs.</summary>
        private static async Task<bool> SlugTakenAsync(string slug, int? articleId, ApplicationDbContext db, CancellationToken ct) =>
            await db.Articles.AnyAsync(a => a.Slug == slug && a.Id != articleId, ct)
            || await db.ArticleSlugRedirects.AnyAsync(r => r.OldSlug == slug && r.ArticleId != articleId, ct);

        private static async Task<string> UniqueSlugAsync(string title, ApplicationDbContext db, CancellationToken ct)
        {
            var baseSlug = Slugify.Create(title);
            if (baseSlug.Length > MaxBaseSlug) baseSlug = baseSlug[..MaxBaseSlug].TrimEnd('-');
            if (string.IsNullOrEmpty(baseSlug)) baseSlug = DefaultSlug;

            var slug = baseSlug;
            var suffix = 2;
            while (await SlugTakenAsync(slug, null, db, ct))
            {
                slug = $"{baseSlug}-{suffix}";
                suffix++;
            }
            return slug;
        }

        /// <summary>The keys that hold a slug: the live slug of an article and the old slugs that redirect.</summary>
        private static readonly HashSet<string> SlugConstraints = ["IX_Articles_Slug", "PK_ArticleSlugRedirects"];

        private static bool IsSlugConflict(Exception ex) =>
            Postgres(ex) is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: { } name } && SlugConstraints.Contains(name);

        private static bool IsUniqueViolation(Exception ex) => Postgres(ex)?.SqlState == PostgresErrorCodes.UniqueViolation;

        private static bool IsForeignKeyViolation(Exception ex) => Postgres(ex)?.SqlState == PostgresErrorCodes.ForeignKeyViolation;

        private static PostgresException? Postgres(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is PostgresException postgres) return postgres;
            }
            return null;
        }

        private static IResult SlugTaken() =>
            TypedResults.Problem("Another article already uses that slug, or used it before.", statusCode: StatusCodes.Status409Conflict);

        private static IResult ArticleChanged() =>
            TypedResults.Problem("The article changed while saving. Reload and try again.", statusCode: StatusCodes.Status409Conflict);

        private static IResult ImageGone() =>
            TypedResults.Problem("An image was deleted while the article was saved. Choose the images again.", statusCode: StatusCodes.Status400BadRequest);

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/articles").RequireAuthorization(Policies.Admin);
                group.MapPost("", Create).WithValidation<ArticleInput>();
                group.MapPut("{id:int}", Update).WithValidation<ArticleInput>();
                group.MapDelete("{id:int}", Delete);
            }
        }
    }
}
