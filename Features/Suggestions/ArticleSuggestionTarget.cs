using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>
    /// Suggestions for articles. The snapshots are <see cref="ArticleSnapshot"/> JSON, and a suggestion is outdated
    /// when <see cref="ArticleSnapshotFields.Outdated"/> says so. An approval saves through <see cref="ArticleService"/>
    /// with the article row locked, and writes only the fields the suggestion changes onto the article as the save has
    /// loaded it. The slug and the published state stay as they are. A body field is outdated by any change to that
    /// locale's sections, hidden blocks included, so an applied body always carries the owner's hidden blocks.
    /// </summary>
    public sealed class ArticleSuggestionTarget(ApplicationDbContext db, ArticleService articles) : ISuggestionTarget
    {
        public string EntityType => ContentEntityTypes.Article;

        public string BusyMessage => "Artikkelen ble lagret samtidig. Prøv igjen.";

        public string OutdatedMessage(string reason) => "Artikkelen er endret etter at forslaget ble laget.";

        public async Task<TargetState?> LoadAsync(int id, CancellationToken ct)
        {
            var article = await db.Articles.AsNoTracking()
                .Include(a => a.Translations)
                .FirstOrDefaultAsync(a => a.Id == id, ct);
            if (article == null) return null;
            return new TargetState(
                article.UpdatedAt,
                article.Translations.FirstOrDefault(t => t.Locale == Locales.Default)?.Title ?? article.Slug,
                article.Slug,
                false,
                JsonSerializer.Serialize(ArticleService.Snapshot(article), ContentVersionService.SnapshotOptions),
                article);
        }

        public async Task<IReadOnlyDictionary<int, SuggestionTitle>> TitlesAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
        {
            var rows = await db.Articles.AsNoTracking()
                .Where(a => ids.Contains(a.Id))
                .Select(a => new
                {
                    a.Id,
                    a.Slug,
                    Title = a.Translations.Where(t => t.Locale == Locales.Default).Select(t => t.Title).FirstOrDefault()
                })
                .ToListAsync(ct);
            return rows.ToDictionary(r => r.Id, r => new SuggestionTitle(r.Title ?? r.Slug, r.Slug));
        }

        public string? Outdated(string baseJson, string proposedJson, TargetState current) =>
            ArticleSnapshotFields.Outdated(Parse(baseJson), Parse(proposedJson), ArticleService.Snapshot(Article(current)))
                ? ContentSuggestionOutdatedReason.Changed
                : null;

        public Task<object> ProposedAdminAsync(ContentSuggestion suggestion, TargetState current, CancellationToken ct)
        {
            var article = Article(current);
            return Task.FromResult<object>(ToAdmin(article, Proposed(suggestion, ArticleService.Snapshot(article))));
        }

        public Task<object> CurrentAdminAsync(TargetState current, CancellationToken ct)
        {
            var article = Article(current);
            return Task.FromResult<object>(ToAdmin(article, ArticleService.Snapshot(article)));
        }

        public async Task<ApproveOutcome> ApproveAsync(ContentSuggestion suggestion, ChangeSource source,
            Func<CancellationToken, Task<bool>> claim, CancellationToken ct)
        {
            var articleId = suggestion.EntityId;
            var proposed = Parse(suggestion.Snapshot);
            var baseline = suggestion.BaseSnapshot is { } json ? Parse(json) : null;
            ServiceResult<ArticleAdminDto> result;
            try
            {
                result = await articles.UpdateAsync(articleId, loaded =>
                    {
                        // The article as the save has locked and loaded it. An outdated suggestion stops the save here,
                        // before anything is written, and the transaction rolls back. This runs again on a retry.
                        if (IsOutdated(suggestion, baseline, proposed, loaded)) throw new OutdatedInLockException();
                        return ArticleService.ToInput(Applied(baseline, proposed, ArticleService.Snapshot(loaded)));
                    },
                    source, requireUnpublished: false, $"Godkjent forslag fra {suggestion.ClientName}", ct, claim);
            }
            catch (OutdatedInLockException)
            {
                db.ChangeTracker.Clear();
                return new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Changed);
            }

            if (result.Succeeded) return new ApproveOutcome.Applied();
            if (result.NotFound) return new ApproveOutcome.Gone();
            // A conflict is a save at the same moment, or another decision that claimed the suggestion first.
            if (result.Conflict != null)
            {
                db.ChangeTracker.Clear();
                var article = await db.Articles.AsNoTracking().Include(a => a.Translations).FirstOrDefaultAsync(a => a.Id == articleId, ct);
                if (article == null) return new ApproveOutcome.Gone();
                return IsOutdated(suggestion, baseline, proposed, article)
                    ? new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Changed)
                    : new ApproveOutcome.Busy();
            }
            if (result.ValidationErrors != null) return new ApproveOutcome.Invalid(result.ValidationErrors);
            return new ApproveOutcome.Failed(result.Error ?? "The suggestion could not be approved.");
        }

        /// <summary>Stops an approval inside the save when the locked article shows the suggestion is outdated.</summary>
        private sealed class OutdatedInLockException : Exception;

        /// <summary>
        /// True when the suggestion no longer fits <paramref name="article"/>. A suggestion without a base snapshot is
        /// outdated by any save after it was made.
        /// </summary>
        private static bool IsOutdated(ContentSuggestion suggestion, ArticleSnapshot? baseline, ArticleSnapshot proposed, Article article) =>
            baseline == null
                ? !BuildService.SameMillisecond(suggestion.BaseUpdatedAt, article.UpdatedAt)
                : ArticleSnapshotFields.Outdated(baseline, proposed, ArticleService.Snapshot(article));

        /// <summary><paramref name="current"/> with the fields the suggestion changes. Without a base, every field.</summary>
        private static ArticleSnapshot Applied(ArticleSnapshot? baseline, ArticleSnapshot proposed, ArticleSnapshot current) =>
            ArticleSnapshotFields.Apply(current, proposed, ArticleSnapshotFields.Changed(baseline ?? current, proposed));

        private static ArticleSnapshot Proposed(ContentSuggestion suggestion, ArticleSnapshot current) =>
            Applied(suggestion.BaseSnapshot is { } json ? Parse(json) : null, Parse(suggestion.Snapshot), current);

        private static Article Article(TargetState state) => (Article)state.Entity;

        private static ArticleSnapshot Parse(string json) =>
            JsonSerializer.Deserialize<ArticleSnapshot>(json, ContentVersionService.SnapshotOptions)!;

        /// <summary>
        /// <paramref name="snapshot"/> in the shape the admin editor reads, with the id, slug, publish state and dates
        /// of <paramref name="article"/>.
        /// </summary>
        private static ArticleAdminDto ToAdmin(Article article, ArticleSnapshot snapshot) =>
            ArticleMapping.ToAdmin(new ArticleRow(
                article.Id, article.Slug, article.Published, article.PublishedAt, article.UpdatedAt, snapshot.CoverImageId,
                snapshot.Translations
                    .Select(t => new ArticleTranslationRow(t.Locale, t.Title, t.Summary,
                        t.Sections.ValueKind == JsonValueKind.Undefined ? "[]" : t.Sections.GetRawText()))
                    .ToList()));
    }
}
