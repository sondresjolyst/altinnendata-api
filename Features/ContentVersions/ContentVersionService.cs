using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Models;

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>
    /// Stores versions of an article or FAQ item and keeps the newest <see cref="KeepPerItem"/> of each.
    /// A version lives in the same transaction as the change it belongs to. The article and FAQ services use this sequence:
    /// begin a transaction, change the item and save it (row first), then <see cref="LockAsync"/> (the advisory lock),
    /// <see cref="AddAsync"/>, save again and commit. After the commit, <see cref="CleanUpImagesAsync"/> deletes the
    /// pruned and dropped images that nothing uses any more.
    /// Two writers of one item can still deadlock on its rows, because the order of the row writes inside a save is
    /// not fixed. Postgres stops one of them, and the services run it again.
    /// </summary>
    public class ContentVersionService(
        ApplicationDbContext db, IContentImageService images, TimeProvider time, ILogger<ContentVersionService> logger)
    {
        public const int KeepPerItem = 50;
        private const int MaxSummaryLength = 500;

        /// <summary>The options every snapshot is written and read with, so a restore reads what was stored.</summary>
        public static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

        /// <summary>
        /// The newest version number of the item, or 0 when it has none. A writer reads it before it loads the item
        /// and again after <see cref="LockAsync"/>. A different number means another writer committed in between,
        /// so the loaded state is not the state before this change.
        /// </summary>
        public async Task<int> LatestNumberAsync(string entityType, int entityId, CancellationToken ct) =>
            await db.ContentVersions
                .Where(v => v.EntityType == entityType && v.EntityId == entityId)
                .MaxAsync(v => (int?)v.Number, ct) ?? 0;

        /// <summary>
        /// Takes a transaction scoped lock for the item, so only one writer at a time numbers its versions.
        /// It needs an open transaction and waits until any other writer of the item commits or rolls back.
        /// </summary>
        public async Task LockAsync(string entityType, int entityId, CancellationToken ct)
        {
            // A provider without transactions, such as the in-memory test database, has nothing to lock.
            if (!db.Database.IsRelational())
                return;
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("LockAsync needs an open transaction.");

            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({entityType}), {entityId})", ct);
        }

        /// <summary>
        /// Adds the next version of the item to the context without saving, and marks versions beyond the newest
        /// <see cref="KeepPerItem"/> for deletion. Call it after <see cref="LockAsync"/>.
        /// Returns the image ids of the pruned versions, for <c>DeleteOrphansAsync</c> after the commit.
        /// Call it once per item per transaction.
        /// </summary>
        public async Task<IReadOnlyList<string>> AddAsync(
            string entityType, int entityId, string action, object snapshot, IEnumerable<string> imageIds,
            ChangeSource source, string summary, CancellationToken ct)
        {
            if (db.Database.IsRelational() && db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("AddAsync needs an open transaction.");

            var stored = await db.ContentVersions
                .Where(v => v.EntityType == entityType && v.EntityId == entityId)
                .MaxAsync(v => (int?)v.Number, ct) ?? 0;
            var pending = db.ContentVersions.Local
                .Where(v => v.EntityType == entityType && v.EntityId == entityId)
                .Select(v => v.Number)
                .DefaultIfEmpty(0)
                .Max();

            db.ContentVersions.Add(new ContentVersion
            {
                EntityType = entityType,
                EntityId = entityId,
                Number = Math.Max(stored, pending) + 1,
                Action = action,
                Source = source.Kind,
                UserId = source.UserId,
                ClientName = source.ClientName,
                CreatedAt = time.GetUtcNow().UtcDateTime,
                Summary = Trim(summary),
                Snapshot = JsonSerializer.Serialize(snapshot, SnapshotOptions),
                Images = imageIds.Distinct(StringComparer.Ordinal)
                    .Select(id => new ContentVersionImage { ContentImageId = id }).ToList()
            });

            var old = await db.ContentVersions
                .Include(v => v.Images)
                .Where(v => v.EntityType == entityType && v.EntityId == entityId)
                .OrderByDescending(v => v.Number)
                .Skip(KeepPerItem - 1)
                .ToListAsync(ct);

            var pruned = old.SelectMany(v => v.Images).Select(i => i.ContentImageId)
                .Distinct(StringComparer.Ordinal).ToList();
            db.ContentVersionImages.RemoveRange(old.SelectMany(v => v.Images));
            db.ContentVersions.RemoveRange(old);
            return pruned;
        }

        /// <summary>
        /// Deletes the images among <paramref name="imageIds"/> that nothing uses any more. Call it after the commit.
        /// A failure is logged and not thrown, because the change it follows is already committed.
        /// </summary>
        public async Task CleanUpImagesAsync(string entityType, int entityId, IEnumerable<string> imageIds)
        {
            var orphans = imageIds.Distinct(StringComparer.Ordinal).ToList();
            if (orphans.Count == 0)
                return;

            // The orphans stay until the next cleanup when this fails.
            try
            {
                await images.DeleteOrphansAsync(orphans, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Image cleanup failed after a committed {EntityType} {EntityId} version", entityType, entityId);
            }
        }

        private static string Trim(string summary)
        {
            if (summary.Length <= MaxSummaryLength)
                return summary;

            var end = 0;
            var elements = StringInfo.GetTextElementEnumerator(summary);
            while (elements.MoveNext())
            {
                var next = elements.ElementIndex + ((string)elements.Current).Length;
                if (next > MaxSummaryLength)
                    break;
                end = next;
            }
            return summary[..end];
        }
    }
}
