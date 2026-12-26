using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using altinnendata_api.Constants;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Suggestions;
using altinnendata_api.Helpers;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Articles
{
    /// <summary>An article as a version stores it. Restore reads it back into an <see cref="ArticleInput"/>.</summary>
    public sealed record ArticleSnapshot(
        string Slug, bool Published, string? CoverImageId, IReadOnlyList<ArticleSnapshotTranslation> Translations);

    /// <summary>One translation in an <see cref="ArticleSnapshot"/>. <c>Sections</c> is the JSON array the editor saves.</summary>
    public sealed record ArticleSnapshotTranslation(string Locale, string Title, string Summary, JsonElement Sections);

    /// <summary>
    /// Every article write, for the admin endpoints and the MCP tools. <c>ArticleImages</c> holds every image the
    /// sections and the cover use, so an image is only cleaned up once nothing uses it. Each create, update and
    /// restore records a version in the same transaction. A version holds the article as it was before the change,
    /// and the create version holds the new article, so there is always a version to restore.
    /// The article is saved before the version lock is taken, so the lock order is always the article row first.
    /// </summary>
    public class ArticleService(ApplicationDbContext db, ContentVersionService versions, IValidator<ArticleInput> validator)
    {
        private const int MaxSaveAttempts = 3;

        /// <summary>Restore and delete are admin actions. The MCP tools never call them.</summary>
        private const string AdminOnly = "Only an admin can restore or delete content.";
        private const string DefaultSlug = "artikkel";

        /// <summary>The 409 for a save from a form loaded before the article was last saved. The admin form knows the code.</summary>
        private const string ChangedCode = "articleChanged";
        private const string ChangedMessage = "The article was changed by someone else. Reload the page and try again.";

        /// <summary>Leaves room for a numbered suffix inside the slug column.</summary>
        private const int MaxBaseSlug = ArticleInputValidator.MaxSlug - 10;

        public async Task<ServiceResult<ArticleAdminDto>> CreateAsync(ArticleInput input, ChangeSource source, CancellationToken ct)
        {
            input = ForSource(input, source);
            if (await ValidateAsync(input, ct) is { } invalid) return invalid;

            var sections = ParseSections(input);
            if (await UnknownImagesAsync(input, sections, ct) is { } unknown) return ServiceResult<ArticleAdminDto>.Invalid(unknown);

            var explicitSlug = ExplicitSlug(input);
            if (explicitSlug != null && await SlugTakenAsync(explicitSlug, null, ct)) return SlugTaken();

            var now = DateTime.UtcNow;
            for (var attempt = 1; ; attempt++)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var article = new Article
                {
                    Slug = explicitSlug ?? await UniqueSlugAsync(DefaultTitle(input), ct),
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

                var snapshot = Snapshot(article);
                await versions.LockAsync(ContentEntityTypes.Article, article.Id, ct);
                await versions.AddAsync(ContentEntityTypes.Article, article.Id, ContentActions.Create,
                    snapshot, ImageIds(snapshot), source, "Opprettet", ct);
                await db.SaveChangesAsync(ct);
                // Read inside the transaction, so a delete that lands after the commit cannot hide the new row.
                var created = await ArticleQueries.FindForEditAsync(article.Id, db, ct);
                await transaction.CommitAsync(ct);

                return ServiceResult<ArticleAdminDto>.Ok(ArticleMapping.ToAdmin(created!));
            }
        }

        /// <summary>
        /// Saves <paramref name="input"/> over the article. With <paramref name="requireUnpublished"/> a published
        /// article is refused and nothing is written.
        /// </summary>
        public async Task<ServiceResult<ArticleAdminDto>> UpdateAsync(
            int id, ArticleInput input, ChangeSource source, bool requireUnpublished, CancellationToken ct)
        {
            input = ForSource(input, source);
            if (await ValidateAsync(input, ct) is { } invalid) return invalid;

            return await SaveWithRetryAsync(id, _ => input, input.ExpectedUpdatedAt, source, requireUnpublished, restoring: null, validate: false, lockRow: false, summary: null, claim: null, ct);
        }

        /// <summary>
        /// Saves the input <paramref name="inputFor"/> makes from the article as it is inside the save, after the row
        /// lock. A caller that merges with the current content uses this, so a change committed after its own read is
        /// not overwritten. <paramref name="inputFor"/> can run more than once and must not have side effects.
        /// </summary>
        public Task<ServiceResult<ArticleAdminDto>> UpdateAsync(
            int id, Func<Article, ArticleInput> inputFor, ChangeSource source, bool requireUnpublished, CancellationToken ct) =>
            SaveWithRetryAsync(id, current => ForSource(inputFor(current), source), null, source, requireUnpublished,
                restoring: null, validate: true, lockRow: false, summary: null, claim: null, ct);

        /// <summary>
        /// Like the overload above, with the article row locked before it is read, so <paramref name="inputFor"/>
        /// decides from the same state the save writes over. <paramref name="inputFor"/> can run more than once and
        /// must not have side effects. <paramref name="summary"/> replaces the summary the history list shows.
        /// <paramref name="claim"/> runs inside the save's transaction, after the article and its version are written
        /// and before the commit. When it returns false the save is rolled back and the result is a conflict.
        /// </summary>
        public Task<ServiceResult<ArticleAdminDto>> UpdateAsync(
            int id, Func<Article, ArticleInput> inputFor, ChangeSource source, bool requireUnpublished, string? summary,
            CancellationToken ct, Func<CancellationToken, Task<bool>>? claim = null) =>
            SaveWithRetryAsync(id, current => ForSource(inputFor(current), source), null, source, requireUnpublished,
                restoring: null, validate: true, lockRow: true, summary, claim, ct);

        /// <summary>
        /// Puts back the content of version <paramref name="number"/>. The article keeps its current publish state,
        /// and the restore is itself a new version.
        /// </summary>
        public async Task<ServiceResult<ArticleAdminDto>> RestoreAsync(int id, int number, ChangeSource source, CancellationToken ct)
        {
            if (source.Kind != ChangeSource.AdminKind) return ServiceResult<ArticleAdminDto>.Failed(AdminOnly);
            var version = await db.ContentVersions.AsNoTracking()
                .FirstOrDefaultAsync(v => v.EntityType == ContentEntityTypes.Article && v.EntityId == id && v.Number == number, ct);
            if (version == null) return ServiceResult<ArticleAdminDto>.Missing();

            var snapshot = JsonSerializer.Deserialize<ArticleSnapshot>(version.Snapshot, ContentVersionService.SnapshotOptions)!;
            return await SaveWithRetryAsync(id, current => ToInput(snapshot) with { Published = current.Published }, null, source,
                requireUnpublished: false, restoring: number, validate: true, lockRow: false, summary: null, claim: null, ct);
        }

        /// <summary>Deletes the article with its versions and suggestions, then the images nothing else uses.</summary>
        public async Task<ServiceResult<bool>> DeleteAsync(int id, ChangeSource source, CancellationToken ct)
        {
            if (source.Kind != ChangeSource.AdminKind) return ServiceResult<bool>.Failed(AdminOnly);
            List<string> imageIds;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // An approval locks the row before it claims the suggestion, so the delete takes the row first too.
                if (db.Database.IsRelational())
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Articles\" WHERE \"Id\" = {id} FOR UPDATE", ct);
                var article = await db.Articles.Include(a => a.Images).FirstOrDefaultAsync(a => a.Id == id, ct);
                if (article == null) return ServiceResult<bool>.Missing();

                imageIds = article.Images.Select(i => i.ContentImageId).ToList();
                if (article.CoverImageId != null) imageIds.Add(article.CoverImageId);
                // The suggestions go with the article, so their images are checked too.
                imageIds.AddRange(await SuggestionService.DeleteForAsync(db, ContentEntityTypes.Article, id, ct));

                db.Articles.Remove(article);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
                {
                    // Another request deleted the article after it was read.
                    return ServiceResult<bool>.Missing();
                }

                // The history goes with the article. Reading it after the article row is gone means a save that
                // committed meanwhile has its version in the list, and no later save can add one.
                var history = await db.ContentVersions.Include(v => v.Images)
                    .Where(v => v.EntityType == ContentEntityTypes.Article && v.EntityId == id).ToListAsync(ct);
                imageIds.AddRange(history.SelectMany(v => v.Images).Select(i => i.ContentImageId));
                db.ContentVersions.RemoveRange(history);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            await versions.CleanUpImagesAsync(ContentEntityTypes.Article, id, imageIds);
            return ServiceResult<bool>.Ok(true);
        }

        /// <summary>
        /// Runs <see cref="SaveAsync"/> again when Postgres ends it with a deadlock or a serialization failure, or when
        /// another writer committed while it ran. Either way the stopped attempt has saved nothing.
        /// </summary>
        private async Task<ServiceResult<ArticleAdminDto>> SaveWithRetryAsync(
            int id, Func<Article, ArticleInput> inputFor, DateTime? expectedUpdatedAt, ChangeSource source, bool requireUnpublished, int? restoring,
            bool validate, bool lockRow, string? summary, Func<CancellationToken, Task<bool>>? claim, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await SaveAsync(id, inputFor, expectedUpdatedAt, source, requireUnpublished, restoring, validate, lockRow, summary, claim, ct);
                }
                catch (Exception ex) when (DatabaseAbort.Is(ex) && attempt < MaxSaveAttempts)
                {
                    db.ChangeTracker.Clear();
                }
                catch (StaleReadException)
                {
                    db.ChangeTracker.Clear();
                    if (attempt == MaxSaveAttempts) return ArticleChanged();
                }
            }
        }

        /// <summary>Another writer committed a version between this save's read and its lock. Nothing was saved.</summary>
        private sealed class StaleReadException : Exception;

        /// <summary>
        /// The shared update: loads the article, applies the input <paramref name="inputFor"/> makes from it, and
        /// records the version. <paramref name="restoring"/> is the version number a restore puts back.
        /// </summary>
        private async Task<ServiceResult<ArticleAdminDto>> SaveAsync(
            int id, Func<Article, ArticleInput> inputFor, DateTime? expectedUpdatedAt, ChangeSource source, bool requireUnpublished, int? restoring,
            bool validate, bool lockRow, string? summary, Func<CancellationToken, Task<bool>>? claim, CancellationToken ct)
        {
            List<string> dropped;
            IReadOnlyList<string> pruned;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // A guarded write, a restore and a locked update decide from the current state, so they hold the row
                // while they read it.
                if ((requireUnpublished || restoring != null || lockRow || expectedUpdatedAt != null) && db.Database.IsRelational())
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Articles\" WHERE \"Id\" = {id} FOR UPDATE", ct);

                // Read before the article, so a writer that commits after the read is seen by the check below.
                var latest = await versions.LatestNumberAsync(ContentEntityTypes.Article, id, ct);

                var article = await db.Articles
                    .Include(a => a.Translations)
                    .Include(a => a.Images)
                    .Include(a => a.Redirects)
                    .AsSplitQuery()
                    .FirstOrDefaultAsync(a => a.Id == id, ct);
                if (article == null) return ServiceResult<ArticleAdminDto>.Missing();
                // A form opened before another save, such as an approved suggestion, would otherwise undo it.
                if (expectedUpdatedAt is { } expected && !Timestamps.SameMillisecond(expected, article.UpdatedAt))
                    return ServiceResult<ArticleAdminDto>.Conflicted(ChangedMessage, ChangedCode);
                if (requireUnpublished && article.Published) return ServiceResult<ArticleAdminDto>.Refused();

                var input = inputFor(article);
                var sections = ParseSections(input);
                if (restoring != null && await MissingImagesAsync(ImageIds(input, sections), ct) is { Count: > 0 } missing)
                    return ServiceResult<ArticleAdminDto>.Failed(
                        $"This version uses images that no longer exist: {string.Join(", ", missing)}. Edit the article instead.");
                if (validate && await ValidateAsync(input, ct) is { } invalid) return invalid;
                if (await UnknownImagesAsync(input, sections, ct) is { } unknown) return ServiceResult<ArticleAdminDto>.Invalid(unknown);

                var before = Snapshot(article);

                var slug = ExplicitSlug(input);
                if (slug != null && slug != article.Slug)
                {
                    if (await SlugTakenAsync(slug, article.Id, ct)) return SlugTaken();
                    ChangeSlug(article, slug);
                }

                var now = DateTime.UtcNow;
                article.Published = input.Published;
                if (input.Published && article.PublishedAt == null) article.PublishedAt = now;
                article.UpdatedAt = now;

                var beforeImages = article.Images.Select(i => i.ContentImageId).ToHashSet(StringComparer.Ordinal);
                if (article.CoverImageId != null) beforeImages.Add(article.CoverImageId);
                article.CoverImageId = Cover(input);

                var after = ImageIds(input, sections);
                dropped = beforeImages.Except(after, StringComparer.Ordinal).ToList();

                UpdateTranslations(article, input);
                UpdateImages(article, after);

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

                var (action, described) = restoring is { } number
                    ? (ContentActions.Restore, $"Gjenopprettet versjon {number}")
                    : Describe(before, Snapshot(article));
                await versions.LockAsync(ContentEntityTypes.Article, article.Id, ct);
                if (await versions.LatestNumberAsync(ContentEntityTypes.Article, article.Id, ct) != latest)
                    throw new StaleReadException();
                pruned = await versions.AddAsync(ContentEntityTypes.Article, article.Id, action,
                    before, ImageIds(before), source, summary ?? described, ct);
                await db.SaveChangesAsync(ct);
                if (claim != null && !await claim(ct))
                {
                    // Leaving without a commit rolls the article and its version back.
                    db.ChangeTracker.Clear();
                    return ArticleChanged();
                }
                await transaction.CommitAsync(ct);
            }

            await versions.CleanUpImagesAsync(ContentEntityTypes.Article, id, dropped.Concat(pruned));

            return ReadBack(await ArticleQueries.FindForEditAsync(id, db, ct));
        }

        /// <summary>The saved article as admin sees it. A delete that committed after the save leaves nothing to read.</summary>
        private static ServiceResult<ArticleAdminDto> ReadBack(ArticleRow? saved) =>
            saved == null ? ServiceResult<ArticleAdminDto>.Missing() : ServiceResult<ArticleAdminDto>.Ok(ArticleMapping.ToAdmin(saved));

        /// <summary>An MCP write never publishes, whatever the input says.</summary>
        private static ArticleInput ForSource(ArticleInput input, ChangeSource source) =>
            source.Kind == ChangeSource.McpKind ? input with { Published = false } : input;

        private async Task<ServiceResult<ArticleAdminDto>?> ValidateAsync(ArticleInput input, CancellationToken ct)
        {
            var result = await validator.ValidateAsync(input, ct);
            return result.IsValid ? null : ServiceResult<ArticleAdminDto>.Invalid(result.ToDictionary());
        }

        /// <summary>The article as it is now, in the shape a version stores.</summary>
        internal static ArticleSnapshot Snapshot(Article article) => new(
            article.Slug,
            article.Published,
            article.CoverImageId,
            article.Translations
                .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                .Select(t => new ArticleSnapshotTranslation(t.Locale, t.Title, t.Summary, JsonDocument.Parse(t.SectionsJson).RootElement.Clone()))
                .ToList());

        /// <summary>The snapshot as a save takes it.</summary>
        internal static ArticleInput ToInput(ArticleSnapshot snapshot) => new(
            snapshot.Slug,
            snapshot.Published,
            snapshot.CoverImageId,
            snapshot.Translations.Select(t => new ArticleTranslationInput(t.Locale, t.Title, t.Summary, t.Sections)).ToList());

        /// <summary>The images a snapshot uses, worked out the same way as for a save.</summary>
        internal static List<string> ImageIds(ArticleSnapshot snapshot)
        {
            var input = ToInput(snapshot);
            return ImageIds(input, ParseSections(input));
        }

        /// <summary>The action of an update and a short Norwegian summary of what it changed, for the history list.</summary>
        private static (string Action, string Summary) Describe(ArticleSnapshot before, ArticleSnapshot after)
        {
            var changed = new List<string>();
            var old = before.Translations.ToDictionary(t => t.Locale);
            var now = after.Translations.ToDictionary(t => t.Locale);
            var shared = now.Keys.Where(old.ContainsKey).ToList();

            if (shared.Any(l => old[l].Title != now[l].Title)) changed.Add("tittel");
            if (shared.Any(l => old[l].Summary != now[l].Summary)) changed.Add("sammendrag");
            if (shared.Any(l => !JsonElement.DeepEquals(old[l].Sections, now[l].Sections))) changed.Add("innhold");
            if (old.Count != now.Count || shared.Count != now.Count) changed.Add("språk");
            if (before.CoverImageId != after.CoverImageId) changed.Add("forsidebilde");
            if (before.Slug != after.Slug) changed.Add("slug");

            if (changed.Count == 0 && before.Published != after.Published)
                return after.Published ? (ContentActions.Publish, "Publisert") : (ContentActions.Unpublish, "Avpublisert");

            var summary = changed.Count == 0 ? "Lagret uten endringer" : "Endret " + string.Join(", ", changed);
            if (before.Published != after.Published) summary += after.Published ? ", publisert" : ", avpublisert";
            return (ContentActions.Update, summary);
        }

        /// <summary>
        /// Moves the article to <paramref name="slug"/>. The old slug of an article that has been public keeps
        /// leading to it. A slug the article had before is live again, so its redirect goes.
        /// </summary>
        private void ChangeSlug(Article article, string slug)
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
        private void UpdateTranslations(Article article, ArticleInput input)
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

        private void UpdateImages(Article article, IReadOnlyList<string> imageIds)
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

        private async Task<List<string>> MissingImagesAsync(List<string> ids, CancellationToken ct)
        {
            if (ids.Count == 0) return [];
            var known = await db.ContentImages.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
            return ids.Except(known, StringComparer.Ordinal).ToList();
        }

        /// <summary>The errors naming the field of every image id that is not in the image store, or null when all exist.</summary>
        private async Task<Dictionary<string, string[]>?> UnknownImagesAsync(
            ArticleInput input, List<ArticleSectionsResult> sections, CancellationToken ct)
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

            return errors.Count == 0 ? null : errors;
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
        private async Task<bool> SlugTakenAsync(string slug, int? articleId, CancellationToken ct) =>
            await db.Articles.AnyAsync(a => a.Slug == slug && a.Id != articleId, ct)
            || await db.ArticleSlugRedirects.AnyAsync(r => r.OldSlug == slug && r.ArticleId != articleId, ct);

        private async Task<string> UniqueSlugAsync(string title, CancellationToken ct)
        {
            var baseSlug = Slugify.Create(title);
            if (baseSlug.Length > MaxBaseSlug) baseSlug = baseSlug[..MaxBaseSlug].TrimEnd('-');
            if (string.IsNullOrEmpty(baseSlug)) baseSlug = DefaultSlug;

            var slug = baseSlug;
            var suffix = 2;
            while (await SlugTakenAsync(slug, null, ct))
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

        private static ServiceResult<ArticleAdminDto> SlugTaken() =>
            ServiceResult<ArticleAdminDto>.Conflicted("Another article already uses that slug, or used it before.");

        private static ServiceResult<ArticleAdminDto> ArticleChanged() =>
            ServiceResult<ArticleAdminDto>.Conflicted("The article changed while saving. Reload and try again.");

        private static ServiceResult<ArticleAdminDto> ImageGone() =>
            ServiceResult<ArticleAdminDto>.Failed("An image was deleted while the article was saved. Choose the images again.");
    }
}
