using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Models;

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>Stores a version of an article or FAQ item and keeps the newest <see cref="KeepPerItem"/> of each.</summary>
    public class ContentVersionService(ApplicationDbContext db, IContentImageService images, TimeProvider time)
    {
        public const int KeepPerItem = 50;
        private const int MaxAttempts = 5;

        /// <summary>
        /// Records <paramref name="snapshot"/> as the next version of the item and returns it.
        /// Two writers that pick the same number collide on the unique index, and the loser retries with the next one.
        /// </summary>
        public async Task<ContentVersion> RecordAsync(
            string entityType, int entityId, string action, object snapshot, IEnumerable<string> imageIds,
            ChangeSource source, string summary, CancellationToken ct)
        {
            var json = JsonSerializer.Serialize(snapshot);
            var ids = imageIds.Distinct(StringComparer.Ordinal).ToList();

            for (var attempt = 1; ; attempt++)
            {
                var last = await db.ContentVersions
                    .Where(v => v.EntityType == entityType && v.EntityId == entityId)
                    .MaxAsync(v => (int?)v.Number, ct);

                var version = new ContentVersion
                {
                    EntityType = entityType,
                    EntityId = entityId,
                    Number = (last ?? 0) + 1,
                    Action = action,
                    Source = source.Kind,
                    UserId = source.UserId,
                    ClientName = source.ClientName,
                    CreatedAt = time.GetUtcNow().UtcDateTime,
                    Summary = summary.Length > 500 ? summary[..500] : summary,
                    Snapshot = json,
                    Images = ids.Select(id => new ContentVersionImage { ContentImageId = id }).ToList()
                };
                db.ContentVersions.Add(version);

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (IsUniqueViolation(ex) && attempt < MaxAttempts)
                {
                    foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
                        entry.State = EntityState.Detached;
                    continue;
                }

                await PruneAsync(entityType, entityId, ct);
                return version;
            }
        }

        private async Task PruneAsync(string entityType, int entityId, CancellationToken ct)
        {
            var old = await db.ContentVersions
                .Include(v => v.Images)
                .Where(v => v.EntityType == entityType && v.EntityId == entityId)
                .OrderByDescending(v => v.Number)
                .Skip(KeepPerItem)
                .ToListAsync(ct);
            if (old.Count == 0)
                return;

            var imageIds = old.SelectMany(v => v.Images).Select(i => i.ContentImageId).Distinct(StringComparer.Ordinal).ToList();
            db.ContentVersionImages.RemoveRange(old.SelectMany(v => v.Images));
            db.ContentVersions.RemoveRange(old);
            await db.SaveChangesAsync(ct);

            if (imageIds.Count > 0)
                await images.DeleteOrphansAsync(imageIds, ct);
        }

        private static bool IsUniqueViolation(DbUpdateException ex) =>
            ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
    }
}
