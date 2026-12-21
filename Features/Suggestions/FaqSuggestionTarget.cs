using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>
    /// Suggestions for FAQ items. The snapshots are <see cref="FaqSnapshot"/> JSON, and a suggestion is outdated when
    /// <see cref="FaqSnapshotFields.Outdated"/> says so. An approval saves through <see cref="FaqService"/> with the
    /// item row locked, and writes only the translations the suggestion changes onto the item as the save has loaded
    /// it. The anchor and the published state stay as they are.
    /// </summary>
    public sealed class FaqSuggestionTarget(ApplicationDbContext db, FaqService faqs) : ISuggestionTarget
    {
        public string EntityType => ContentEntityTypes.Faq;

        public string BusyMessage => "Spørsmålet ble lagret samtidig. Prøv igjen.";

        public string OutdatedMessage(string reason) => "Spørsmålet er endret etter at forslaget ble laget.";

        public async Task<TargetState?> LoadAsync(int id, CancellationToken ct)
        {
            var item = await db.FaqItems.AsNoTracking().Include(f => f.Translations).FirstOrDefaultAsync(f => f.Id == id, ct);
            if (item == null) return null;
            return new TargetState(
                item.UpdatedAt,
                item.Translations.FirstOrDefault(t => t.Locale == Locales.Default)?.Question ?? item.Anchor,
                item.Anchor,
                false,
                JsonSerializer.Serialize(FaqService.Snapshot(item), ContentVersionService.SnapshotOptions),
                item);
        }

        public async Task<IReadOnlyDictionary<int, SuggestionTitle>> TitlesAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
        {
            var rows = await db.FaqItems.AsNoTracking()
                .Where(f => ids.Contains(f.Id))
                .Select(f => new
                {
                    f.Id,
                    f.Anchor,
                    Question = f.Translations.Where(t => t.Locale == Locales.Default).Select(t => t.Question).FirstOrDefault()
                })
                .ToListAsync(ct);
            return rows.ToDictionary(r => r.Id, r => new SuggestionTitle(r.Question ?? r.Anchor, r.Anchor));
        }

        public string? Outdated(string baseJson, string proposedJson, TargetState current) =>
            FaqSnapshotFields.Outdated(Parse(baseJson), Parse(proposedJson), FaqService.Snapshot(Item(current)))
                ? ContentSuggestionOutdatedReason.Changed
                : null;

        public Task<object> ProposedAdminAsync(ContentSuggestion suggestion, TargetState current, CancellationToken ct)
        {
            var item = Item(current);
            return Task.FromResult<object>(ToAdmin(item, Proposed(suggestion, FaqService.Snapshot(item))));
        }

        public Task<object> CurrentAdminAsync(TargetState current, CancellationToken ct) =>
            Task.FromResult<object>(FaqQueries.ToAdmin(Item(current)));

        public async Task<ApproveOutcome> ApproveAsync(ContentSuggestion suggestion, ChangeSource source,
            Func<CancellationToken, Task<bool>> claim, CancellationToken ct)
        {
            var itemId = suggestion.EntityId;
            var proposed = Parse(suggestion.Snapshot);
            var baseline = suggestion.BaseSnapshot is { } json ? Parse(json) : null;
            ServiceResult<FaqAdminDto> result;
            try
            {
                result = await faqs.UpdateAsync(itemId, loaded =>
                    {
                        // The item as the save has locked and loaded it. An outdated suggestion stops the save here,
                        // before anything is written, and the transaction rolls back. This runs again on a retry.
                        if (IsOutdated(suggestion, baseline, proposed, loaded)) throw new OutdatedInLockException();
                        return FaqService.ToInput(Applied(baseline, proposed, FaqService.Snapshot(loaded)));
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
                var item = await db.FaqItems.AsNoTracking().Include(f => f.Translations).FirstOrDefaultAsync(f => f.Id == itemId, ct);
                if (item == null) return new ApproveOutcome.Gone();
                return IsOutdated(suggestion, baseline, proposed, item)
                    ? new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Changed)
                    : new ApproveOutcome.Busy();
            }
            if (result.ValidationErrors != null) return new ApproveOutcome.Invalid(result.ValidationErrors);
            return new ApproveOutcome.Failed(result.Error ?? "The suggestion could not be approved.");
        }

        /// <summary>Stops an approval inside the save when the locked item shows the suggestion is outdated.</summary>
        private sealed class OutdatedInLockException : Exception;

        /// <summary>
        /// True when the suggestion no longer fits <paramref name="item"/>. A suggestion without a base snapshot is
        /// outdated by any save after it was made.
        /// </summary>
        private static bool IsOutdated(ContentSuggestion suggestion, FaqSnapshot? baseline, FaqSnapshot proposed, FaqItem item) =>
            baseline == null
                ? !BuildService.SameMillisecond(suggestion.BaseUpdatedAt, item.UpdatedAt)
                : FaqSnapshotFields.Outdated(baseline, proposed, FaqService.Snapshot(item));

        /// <summary><paramref name="current"/> with the fields the suggestion changes. Without a base, every field.</summary>
        private static FaqSnapshot Applied(FaqSnapshot? baseline, FaqSnapshot proposed, FaqSnapshot current) =>
            FaqSnapshotFields.Apply(current, proposed, FaqSnapshotFields.Changed(baseline ?? current, proposed));

        private static FaqSnapshot Proposed(ContentSuggestion suggestion, FaqSnapshot current) =>
            Applied(suggestion.BaseSnapshot is { } json ? Parse(json) : null, Parse(suggestion.Snapshot), current);

        private static FaqItem Item(TargetState state) => (FaqItem)state.Entity;

        private static FaqSnapshot Parse(string json) =>
            JsonSerializer.Deserialize<FaqSnapshot>(json, ContentVersionService.SnapshotOptions)!;

        /// <summary>
        /// <paramref name="snapshot"/> in the shape the admin editor reads, with the id, anchor, order, publish state
        /// and dates of <paramref name="item"/>.
        /// </summary>
        private static FaqAdminDto ToAdmin(FaqItem item, FaqSnapshot snapshot) =>
            FaqQueries.ToAdmin(new FaqItem
            {
                Id = item.Id,
                Anchor = item.Anchor,
                SortOrder = item.SortOrder,
                IsPublished = item.IsPublished,
                CreatedAt = item.CreatedAt,
                UpdatedAt = item.UpdatedAt,
                Translations = snapshot.Translations
                    .Select(t => new FaqItemTranslation { Locale = t.Locale, Question = t.Question, Answer = t.Answer })
                    .ToList()
            });
    }
}
