using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Builds
{
    /// <summary>
    /// Deletes approved, rejected and outdated suggestions <see cref="KeepFor"/> after they were decided, then the
    /// images they held that nothing else uses. A pending suggestion is kept however old it is.
    /// </summary>
    public static class BuildSuggestionPrune
    {
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

        /// <summary>The most suggestions one run deletes. The rest go in the next run.</summary>
        public const int BatchSize = 500;

        /// <summary>Deletes one batch of expired suggestions and returns how many were deleted.</summary>
        public static async Task<int> PruneAsync(ApplicationDbContext db, IContentImageService images, DateTime now, CancellationToken ct)
        {
            var cutoff = now - KeepFor;
            var expired = await db.BuildSuggestions
                .Include(s => s.Images)
                .Where(s => s.Status != BuildSuggestionStatus.Pending && s.DecidedAt != null && s.DecidedAt < cutoff)
                .OrderBy(s => s.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (expired.Count == 0) return 0;

            var imageIds = expired.SelectMany(s => s.Images).Select(i => i.ContentImageId).Distinct(StringComparer.Ordinal).ToList();
            db.BuildSuggestions.RemoveRange(expired);
            await db.SaveChangesAsync(ct);

            if (imageIds.Count > 0) await images.DeleteOrphansAsync(imageIds, ct);
            return expired.Count;
        }
    }

    /// <summary>Runs <see cref="BuildSuggestionPrune"/> at start and then once a day.</summary>
    public sealed class BuildSuggestionPruneService(
        IServiceScopeFactory scopes,
        TimeProvider time,
        ILogger<BuildSuggestionPruneService> log) : BackgroundService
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
                var deleted = await BuildSuggestionPrune.PruneAsync(db, images, time.GetUtcNow().UtcDateTime, ct);
                if (deleted > 0)
                    log.LogInformation("Deleted {Count} decided build suggestions older than {Days} days", deleted, BuildSuggestionPrune.KeepFor.TotalDays);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Deleting old build suggestions failed, it is tried again tomorrow");
            }
        }
    }
}
