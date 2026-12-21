using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>
    /// Deletes approved, rejected and outdated suggestions of every kind <see cref="KeepFor"/> after they were decided,
    /// then the images they held that nothing else uses. A pending suggestion is kept however old it is.
    /// </summary>
    public static class SuggestionPrune
    {
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

        /// <summary>The most suggestions one run deletes. The rest go in the next run.</summary>
        public const int BatchSize = 500;

        /// <summary>Deletes one batch of expired suggestions and returns how many were deleted.</summary>
        public static async Task<int> PruneAsync(ApplicationDbContext db, IContentImageService images, DateTime now, CancellationToken ct)
        {
            var cutoff = now - KeepFor;
            var expired = await db.ContentSuggestions
                .Include(s => s.Images)
                .Where(s => s.Status != ContentSuggestionStatus.Pending && s.DecidedAt != null && s.DecidedAt < cutoff)
                .OrderBy(s => s.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (expired.Count == 0) return 0;

            var imageIds = expired.SelectMany(s => s.Images).Select(i => i.ContentImageId).Distinct(StringComparer.Ordinal).ToList();
            db.ContentSuggestions.RemoveRange(expired);
            await db.SaveChangesAsync(ct);

            if (imageIds.Count > 0) await images.DeleteOrphansAsync(imageIds, ct);
            return expired.Count;
        }
    }

    /// <summary>
    /// Marks the pending suggestions that can no longer be approved as outdated, then runs <see cref="SuggestionPrune"/>,
    /// at start and then once a day.
    /// </summary>
    public sealed class SuggestionPruneService(
        IServiceScopeFactory scopes,
        TimeProvider time,
        ILogger<SuggestionPruneService> log) : BackgroundService
    {
        public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Interval, time);
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }

        /// <summary>One run. A failure is logged and the next run tries again.</summary>
        public async Task RunOnceAsync(CancellationToken ct)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var images = scope.ServiceProvider.GetRequiredService<IContentImageService>();
                // A pending suggestion whose item is gone is marked outdated here, so a later run can prune it.
                await scope.ServiceProvider.GetRequiredService<SuggestionService>().MarkStaleAsync(null, null, ct);
                var deleted = await SuggestionPrune.PruneAsync(db, images, time.GetUtcNow().UtcDateTime, ct);
                if (deleted > 0)
                    log.LogInformation("Deleted {Count} decided suggestions older than {Days} days", deleted, SuggestionPrune.KeepFor.TotalDays);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Deleting old suggestions failed, it is tried again tomorrow");
            }
        }
    }
}
