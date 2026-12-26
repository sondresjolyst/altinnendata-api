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

namespace altinnendata_api.Features.Faq
{
    /// <summary>A FAQ item as a version stores it. Restore reads it back into a <see cref="FaqInput"/>.</summary>
    public sealed record FaqSnapshot(string Anchor, bool IsPublished, IReadOnlyList<FaqSnapshotTranslation> Translations);

    /// <summary>One translation in a <see cref="FaqSnapshot"/>.</summary>
    public sealed record FaqSnapshotTranslation(string Locale, string Question, string Answer);

    /// <summary>
    /// Every FAQ item write, for the admin endpoints and the MCP tools. Each create, update and restore records a
    /// version in the same transaction. A version holds the item as it was before the change, and the create version
    /// holds the new item, so there is always a version to restore.
    /// The item is saved before the version lock is taken, so the lock order is always the item row first.
    /// </summary>
    public class FaqService(ApplicationDbContext db, ContentVersionService versions, IValidator<FaqInput> validator)
    {
        private const string AnchorIndex = "IX_FaqItems_Anchor";

        /// <summary>The 409 for a save from a form loaded before the item was last saved. The admin form knows the code.</summary>
        private const string ChangedCode = "faqChanged";
        private const string ChangedMessage = "The question was changed by someone else. Reload the page and try again.";
        private const int MaxSaveAttempts = 3;

        /// <summary>Restore and delete are admin actions. The MCP tools never call them.</summary>
        private const string AdminOnly = "Only an admin can restore or delete content.";

        public async Task<ServiceResult<FaqAdminDto>> CreateAsync(FaqInput input, ChangeSource source, CancellationToken ct)
        {
            input = ForSource(input, source);
            if (await ValidateAsync(input, ct) is { } invalid) return invalid;

            var anchor = input.Anchor.Trim();
            if (await db.FaqItems.AnyAsync(f => f.Anchor == anchor, ct)) return AnchorTaken();

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = DateTime.UtcNow;
            var item = new FaqItem
            {
                Anchor = anchor,
                IsPublished = input.IsPublished,
                SortOrder = (await db.FaqItems.MaxAsync(f => (int?)f.SortOrder, ct) ?? -1) + 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            foreach (var translation in input.Translations)
                item.Translations.Add(NewTranslation(translation));
            db.FaqItems.Add(item);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsAnchorConflict(ex))
            {
                db.ChangeTracker.Clear();
                // Another save took the anchor after it was checked.
                return AnchorTaken();
            }

            await versions.LockAsync(ContentEntityTypes.Faq, item.Id, ct);
            await versions.AddAsync(ContentEntityTypes.Faq, item.Id, ContentActions.Create, Snapshot(item), [], source, "Opprettet", ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return ServiceResult<FaqAdminDto>.Ok(FaqQueries.ToAdmin(item));
        }

        /// <summary>
        /// Saves <paramref name="input"/> over the item. With <paramref name="requireUnpublished"/> a published
        /// item is refused and nothing is written.
        /// </summary>
        public async Task<ServiceResult<FaqAdminDto>> UpdateAsync(
            int id, FaqInput input, ChangeSource source, bool requireUnpublished, CancellationToken ct)
        {
            input = ForSource(input, source);
            if (await ValidateAsync(input, ct) is { } invalid) return invalid;

            return await SaveWithRetryAsync(id, _ => input, input.ExpectedUpdatedAt, source, requireUnpublished, restoring: null, validate: false, lockRow: false, summary: null, claim: null, ct);
        }

        /// <summary>
        /// Saves the input <paramref name="inputFor"/> makes from the item as it is inside the save, after the row
        /// lock. A caller that merges with the current content uses this, so a change committed after its own read is
        /// not overwritten. <paramref name="inputFor"/> can run more than once and must not have side effects.
        /// </summary>
        public Task<ServiceResult<FaqAdminDto>> UpdateAsync(
            int id, Func<FaqItem, FaqInput> inputFor, ChangeSource source, bool requireUnpublished, CancellationToken ct) =>
            SaveWithRetryAsync(id, current => ForSource(inputFor(current), source), null, source, requireUnpublished,
                restoring: null, validate: true, lockRow: false, summary: null, claim: null, ct);

        /// <summary>
        /// Like the overload above, with the item row locked before it is read, so <paramref name="inputFor"/>
        /// decides from the same state the save writes over. <paramref name="inputFor"/> can run more than once and
        /// must not have side effects. <paramref name="summary"/> replaces the summary the history list shows.
        /// <paramref name="claim"/> runs inside the save's transaction, after the item and its version are written
        /// and before the commit. When it returns false the save is rolled back and the result is a conflict.
        /// </summary>
        public Task<ServiceResult<FaqAdminDto>> UpdateAsync(
            int id, Func<FaqItem, FaqInput> inputFor, ChangeSource source, bool requireUnpublished, string? summary,
            CancellationToken ct, Func<CancellationToken, Task<bool>>? claim = null) =>
            SaveWithRetryAsync(id, current => ForSource(inputFor(current), source), null, source, requireUnpublished,
                restoring: null, validate: true, lockRow: true, summary, claim, ct);

        /// <summary>
        /// Puts back the content of version <paramref name="number"/>. The item keeps its current publish state,
        /// and the restore is itself a new version.
        /// </summary>
        public async Task<ServiceResult<FaqAdminDto>> RestoreAsync(int id, int number, ChangeSource source, CancellationToken ct)
        {
            if (source.Kind != ChangeSource.AdminKind) return ServiceResult<FaqAdminDto>.Failed(AdminOnly);
            var version = await db.ContentVersions.AsNoTracking()
                .FirstOrDefaultAsync(v => v.EntityType == ContentEntityTypes.Faq && v.EntityId == id && v.Number == number, ct);
            if (version == null) return ServiceResult<FaqAdminDto>.Missing();

            var snapshot = JsonSerializer.Deserialize<FaqSnapshot>(version.Snapshot, ContentVersionService.SnapshotOptions)!;
            return await SaveWithRetryAsync(id, current => ToInput(snapshot) with { IsPublished = current.IsPublished }, null, source,
                requireUnpublished: false, restoring: number, validate: true, lockRow: false, summary: null, claim: null, ct);
        }

        /// <summary>Deletes the item with its versions and suggestions, then the suggestion images nothing else uses.</summary>
        public async Task<ServiceResult<bool>> DeleteAsync(int id, ChangeSource source, CancellationToken ct)
        {
            if (source.Kind != ChangeSource.AdminKind) return ServiceResult<bool>.Failed(AdminOnly);
            IReadOnlyList<string> imageIds;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // An approval locks the row before it claims the suggestion, so the delete takes the row first too.
                if (db.Database.IsRelational())
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"FaqItems\" WHERE \"Id\" = {id} FOR UPDATE", ct);
                var item = await db.FaqItems.FirstOrDefaultAsync(f => f.Id == id, ct);
                if (item == null) return ServiceResult<bool>.Missing();

                // The suggestions go with the item, so their images are checked too.
                imageIds = await SuggestionService.DeleteForAsync(db, ContentEntityTypes.Faq, id, ct);
                db.FaqItems.Remove(item);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
                {
                    // Another request deleted the item after it was read.
                    return ServiceResult<bool>.Missing();
                }

                // The history goes with the item. Reading it after the item row is gone means a save that
                // committed meanwhile has its version in the list, and no later save can add one.
                db.ContentVersions.RemoveRange(await db.ContentVersions
                    .Where(v => v.EntityType == ContentEntityTypes.Faq && v.EntityId == id).ToListAsync(ct));
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            await versions.CleanUpImagesAsync(ContentEntityTypes.Faq, id, imageIds);
            return ServiceResult<bool>.Ok(true);
        }

        /// <summary>
        /// Runs <see cref="SaveAsync"/> again when Postgres ends it with a deadlock or a serialization failure, or when
        /// another writer committed while it ran. Either way the stopped attempt has saved nothing.
        /// </summary>
        private async Task<ServiceResult<FaqAdminDto>> SaveWithRetryAsync(
            int id, Func<FaqItem, FaqInput> inputFor, DateTime? expectedUpdatedAt, ChangeSource source, bool requireUnpublished, int? restoring,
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
                    if (attempt == MaxSaveAttempts) return ItemChanged();
                }
            }
        }

        /// <summary>Another writer committed a version between this save's read and its lock. Nothing was saved.</summary>
        private sealed class StaleReadException : Exception;

        /// <summary>
        /// The shared update: loads the item, applies the input <paramref name="inputFor"/> makes from it, and
        /// records the version. <paramref name="restoring"/> is the version number a restore puts back.
        /// </summary>
        private async Task<ServiceResult<FaqAdminDto>> SaveAsync(
            int id, Func<FaqItem, FaqInput> inputFor, DateTime? expectedUpdatedAt, ChangeSource source, bool requireUnpublished, int? restoring,
            bool validate, bool lockRow, string? summary, Func<CancellationToken, Task<bool>>? claim, CancellationToken ct)
        {
            IReadOnlyList<string> pruned;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // A guarded write, a restore and a locked update decide from the current state, so they hold the row
                // while they read it.
                if ((requireUnpublished || restoring != null || lockRow || expectedUpdatedAt != null) && db.Database.IsRelational())
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"FaqItems\" WHERE \"Id\" = {id} FOR UPDATE", ct);

                // Read before the item, so a writer that commits after the read is seen by the check below.
                var latest = await versions.LatestNumberAsync(ContentEntityTypes.Faq, id, ct);

                var item = await db.FaqItems.Include(f => f.Translations).FirstOrDefaultAsync(f => f.Id == id, ct);
                if (item == null) return ServiceResult<FaqAdminDto>.Missing();
                // A form opened before another save, such as an approved suggestion, would otherwise undo it.
                if (expectedUpdatedAt is { } expected && !Timestamps.SameMillisecond(expected, item.UpdatedAt))
                    return ServiceResult<FaqAdminDto>.Conflicted(ChangedMessage, ChangedCode);
                if (requireUnpublished && item.IsPublished) return ServiceResult<FaqAdminDto>.Refused();

                var input = inputFor(item);
                if (validate && await ValidateAsync(input, ct) is { } invalid) return invalid;

                var anchor = input.Anchor.Trim();
                if (anchor != item.Anchor && await db.FaqItems.AnyAsync(f => f.Anchor == anchor && f.Id != id, ct))
                    return AnchorTaken();

                var before = Snapshot(item);
                item.Anchor = anchor;
                item.IsPublished = input.IsPublished;
                item.UpdatedAt = DateTime.UtcNow;
                UpdateTranslations(item, input);

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (IsAnchorConflict(ex))
                {
                    return AnchorTaken();
                }
                catch (DbUpdateException ex) when (Postgres(ex)?.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    return ItemChanged();
                }
                catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
                {
                    // Another save deleted or replaced a row this one read.
                    return ItemChanged();
                }

                var (action, described) = restoring is { } number
                    ? (ContentActions.Restore, $"Gjenopprettet versjon {number}")
                    : Describe(before, Snapshot(item));
                await versions.LockAsync(ContentEntityTypes.Faq, item.Id, ct);
                if (await versions.LatestNumberAsync(ContentEntityTypes.Faq, item.Id, ct) != latest)
                    throw new StaleReadException();
                pruned = await versions.AddAsync(ContentEntityTypes.Faq, item.Id, action, before, [], source, summary ?? described, ct);
                await db.SaveChangesAsync(ct);
                if (claim != null && !await claim(ct))
                {
                    // Leaving without a commit rolls the item and its version back.
                    db.ChangeTracker.Clear();
                    return ItemChanged();
                }
                await transaction.CommitAsync(ct);
            }

            // FAQ versions hold no images, so this is empty unless that changes.
            await versions.CleanUpImagesAsync(ContentEntityTypes.Faq, id, pruned);
            // A delete that committed after the save leaves nothing to read.
            return await FaqQueries.FindAdminAsync(id, db, ct) is { } saved
                ? ServiceResult<FaqAdminDto>.Ok(saved)
                : ServiceResult<FaqAdminDto>.Missing();
        }

        /// <summary>An MCP write never publishes, whatever the input says.</summary>
        private static FaqInput ForSource(FaqInput input, ChangeSource source) =>
            source.Kind == ChangeSource.McpKind ? input with { IsPublished = false } : input;

        private async Task<ServiceResult<FaqAdminDto>?> ValidateAsync(FaqInput input, CancellationToken ct)
        {
            var result = await validator.ValidateAsync(input, ct);
            return result.IsValid ? null : ServiceResult<FaqAdminDto>.Invalid(result.ToDictionary());
        }

        /// <summary>The item as it is now, in the shape a version stores.</summary>
        internal static FaqSnapshot Snapshot(FaqItem item) => new(
            item.Anchor,
            item.IsPublished,
            item.Translations
                .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                .Select(t => new FaqSnapshotTranslation(t.Locale, t.Question, t.Answer))
                .ToList());

        /// <summary>The snapshot as a save takes it.</summary>
        internal static FaqInput ToInput(FaqSnapshot snapshot) => new(
            snapshot.Anchor,
            snapshot.IsPublished,
            snapshot.Translations.Select(t => new FaqTranslationInput(t.Locale, t.Question, t.Answer)).ToList());

        /// <summary>The action of an update and a short Norwegian summary of what it changed, for the history list.</summary>
        private static (string Action, string Summary) Describe(FaqSnapshot before, FaqSnapshot after)
        {
            var changed = new List<string>();
            var old = before.Translations.ToDictionary(t => t.Locale);
            var now = after.Translations.ToDictionary(t => t.Locale);
            var shared = now.Keys.Where(old.ContainsKey).ToList();

            if (shared.Any(l => old[l].Question != now[l].Question)) changed.Add("spørsmål");
            if (shared.Any(l => old[l].Answer != now[l].Answer)) changed.Add("svar");
            if (old.Count != now.Count || shared.Count != now.Count) changed.Add("språk");
            if (before.Anchor != after.Anchor) changed.Add("anker");

            if (changed.Count == 0 && before.IsPublished != after.IsPublished)
                return after.IsPublished ? (ContentActions.Publish, "Publisert") : (ContentActions.Unpublish, "Avpublisert");

            var summary = changed.Count == 0 ? "Lagret uten endringer" : "Endret " + string.Join(", ", changed);
            if (before.IsPublished != after.IsPublished) summary += after.IsPublished ? ", publisert" : ", avpublisert";
            return (ContentActions.Update, summary);
        }

        /// <summary>Updates the translations in place by locale, so the unique locale key is never hit by a save.</summary>
        private void UpdateTranslations(FaqItem item, FaqInput input)
        {
            var wanted = input.Translations.ToDictionary(t => Locales.Normalize(t.Locale));

            foreach (var existing in item.Translations.Where(t => !wanted.ContainsKey(t.Locale)).ToList())
            {
                item.Translations.Remove(existing);
                db.FaqItemTranslations.Remove(existing);
            }

            foreach (var (locale, translation) in wanted)
            {
                var existing = item.Translations.FirstOrDefault(t => t.Locale == locale);
                if (existing == null)
                {
                    item.Translations.Add(NewTranslation(translation));
                    continue;
                }
                existing.Question = translation.Question.Trim();
                existing.Answer = CleanAnswer(translation.Answer);
            }
        }

        private static FaqItemTranslation NewTranslation(FaqTranslationInput input) => new()
        {
            Locale = Locales.Normalize(input.Locale),
            Question = input.Question.Trim(),
            Answer = CleanAnswer(input.Answer)
        };

        /// <summary>Trims the answer and stores line breaks as <c>\n</c>, so a blank line is always <c>\n\n</c>.</summary>
        private static string CleanAnswer(string answer) => answer.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        private static bool IsAnchorConflict(Exception ex) =>
            Postgres(ex) is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: AnchorIndex };

        private static PostgresException? Postgres(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is PostgresException postgres) return postgres;
            }
            return null;
        }

        private static ServiceResult<FaqAdminDto> AnchorTaken() =>
            ServiceResult<FaqAdminDto>.Conflicted("Another question already uses that anchor.");

        private static ServiceResult<FaqAdminDto> ItemChanged() =>
            ServiceResult<FaqAdminDto>.Conflicted("The FAQ changed while saving. Reload and try again.");
    }
}
