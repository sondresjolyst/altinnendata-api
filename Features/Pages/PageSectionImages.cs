using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.SiteSettings;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Pages
{
    /// <summary>Finds the image ids in the sections JSON of a page.</summary>
    public static class PageSectionImageIds
    {
        // A content image URL, such as one typed into the Markdown of a text section. Ids are GUIDs in the N format.
        private static readonly Regex ImageUrl = new("content-images/([0-9a-f]{32})", RegexOptions.CultureInvariant);

        /// <summary>
        /// The distinct image ids in <paramref name="json"/>, in order. Any string property named <c>imageId</c> or
        /// ending in <c>ImageId</c> counts, at any depth, and so does a content image URL in any string. Returns null
        /// when the JSON is not an array of sections.
        /// </summary>
        public static IReadOnlyList<string>? Parse(string? json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json ?? "");
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return null;
                var ids = new List<string>();
                Collect(doc.RootElement, ids);
                return ids;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static void Collect(JsonElement element, List<string> ids)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                    Collect(item, ids);
                return;
            }
            if (element.ValueKind == JsonValueKind.String)
            {
                foreach (Match match in ImageUrl.Matches(element.GetString()!))
                    Add(match.Groups[1].Value, ids);
                return;
            }
            if (element.ValueKind != JsonValueKind.Object)
                return;

            foreach (var property in element.EnumerateObject())
            {
                if (IsImageField(property.Name) && property.Value.ValueKind == JsonValueKind.String)
                    Add(property.Value.GetString(), ids);
                Collect(property.Value, ids);
            }
        }

        private static void Add(string? id, List<string> ids)
        {
            if (!string.IsNullOrEmpty(id) && !ids.Contains(id))
                ids.Add(id);
        }

        private static bool IsImageField(string name) =>
            name == "imageId" || name.EndsWith("ImageId", StringComparison.Ordinal);
    }

    /// <summary>
    /// Keeps <see cref="PageSectionImage"/> rows in step with the saved sections of each page and locale, so the
    /// orphan cleanup sees which images the pages use.
    /// </summary>
    public class PageSectionImageService(
        ApplicationDbContext db, IContentImageService images, ILogger<PageSectionImageService> logger)
    {
        // Carries the ids a save dropped from its OnSaving hook to its OnSaved hook, within one request.
        private const string DroppedItem = "PageSectionImages.Dropped";

        /// <summary>
        /// The hook for <see cref="AppKitPageSectionsOptions.OnSaving"/>. Rebuilds the rows through the save's context,
        /// so they are committed with the sections. A failure is thrown, which rolls back the sections too, so the
        /// admin who saved sees it.
        /// </summary>
        public static async Task OnSavingAsync(PageSectionsSaving saving)
        {
            var service = saving.Http.RequestServices.GetRequiredService<PageSectionImageService>();
            saving.Http.Items[DroppedItem] = await service.RebuildAsync(
                (ApplicationDbContext)saving.Db, saving.Key, saving.Locale, saving.Http.RequestAborted);
        }

        /// <summary>
        /// The hook for <see cref="AppKitPageSectionsOptions.OnSaved"/>. Deletes the images the save dropped once the
        /// sections are committed.
        /// </summary>
        public static Task OnSavedAsync(PageSectionsSaved saved) =>
            saved.Http.Items.TryGetValue(DroppedItem, out var value) && value is IReadOnlyList<string> dropped
                ? saved.Http.RequestServices.GetRequiredService<PageSectionImageService>().DeleteDroppedAsync(dropped, saved.Key, saved.Locale)
                : Task.CompletedTask;

        /// <summary>
        /// Deletes the images that a save of one page and locale dropped and that nothing else uses. A failure is
        /// logged, since the sections are already saved.
        /// </summary>
        public async Task DeleteDroppedAsync(IReadOnlyList<string> dropped, string key, string locale)
        {
            if (dropped.Count == 0)
                return;
            // The orphans stay until the next cleanup when this fails.
            try
            {
                await images.DeleteOrphansAsync(dropped, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Image cleanup failed after saving page {Key} in {Locale}", key, locale);
            }
        }

        /// <summary>
        /// Rebuilds the rows of every saved page and locale, each in a transaction of its own. It deletes no images.
        /// A page that fails is logged and the others still run.
        /// </summary>
        public async Task ReconcileAsync(CancellationToken ct)
        {
            var pages = await db.PageSections.AsNoTracking()
                .OrderBy(p => p.Key).ThenBy(p => p.Locale)
                .Select(p => new { p.Key, p.Locale })
                .ToListAsync(ct);
            foreach (var page in pages)
            {
                try
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    await RebuildAsync(db, page.Key, page.Locale, ct);
                    await transaction.CommitAsync(ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    db.ChangeTracker.Clear();
                    logger.LogError(ex, "Rebuilding the image rows of page {Key} in {Locale} failed", page.Key, page.Locale);
                }
            }
        }

        /// <summary>
        /// Rebuilds the rows of one page and locale inside the transaction already open on <paramref name="target"/>
        /// and returns the ids of the rows it removed. The sections are read again under a lock, so the rows follow
        /// the newest save even when the startup rebuild runs at the same time. Sections that cannot be read leave
        /// the rows as they are.
        /// </summary>
        public async Task<IReadOnlyList<string>> RebuildAsync(ApplicationDbContext target, string key, string locale, CancellationToken ct)
        {
            // A provider without transactions, such as the in-memory test database, has nothing to lock.
            if (target.Database.IsRelational())
            {
                if (target.Database.CurrentTransaction is null)
                    throw new InvalidOperationException("The page image rows must be rebuilt inside a transaction.");
                var lockName = $"page-section-images:{key}:{locale}";
                await target.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({lockName}))", ct);
            }

            var json = await target.PageSections.AsNoTracking()
                .Where(p => p.Key == key && p.Locale == locale)
                .Select(p => p.SectionsJson)
                .FirstOrDefaultAsync(ct);
            var ids = PageSectionImageIds.Parse(json ?? "[]");
            if (ids is null)
            {
                logger.LogWarning("The sections of page {Key} in {Locale} could not be read, so its images are kept", key, locale);
                return [];
            }

            // An id that is not an image would break the foreign key. It has nothing to keep either.
            var used = await target.ContentImages.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
            var rows = await target.PageSectionImages.Where(r => r.PageKey == key && r.Locale == locale).ToListAsync(ct);
            var removed = rows.Where(r => !used.Contains(r.ContentImageId, StringComparer.Ordinal)).ToList();
            var added = used.Except(rows.Select(r => r.ContentImageId), StringComparer.Ordinal)
                .Select(id => new PageSectionImage { PageKey = key, Locale = locale, ContentImageId = id });

            target.PageSectionImages.RemoveRange(removed);
            target.PageSectionImages.AddRange(added);
            await target.SaveChangesAsync(ct);
            return removed.Select(r => r.ContentImageId).ToList();
        }
    }

    /// <summary>
    /// Rebuilds the page image rows once at startup, after the migrations, so rows that drifted from the sections are
    /// tracked again. Rows from a save before the rebuild ran inside it, or rows changed by hand, can have drifted. It
    /// deletes no images and never stops the app from starting.
    /// </summary>
    public sealed class PageSectionImageReconcileService(
        IServiceScopeFactory scopes, ILogger<PageSectionImageReconcileService> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Lets the host finish starting before the first query.
            await Task.Yield();
            await RunOnceAsync(stoppingToken);
        }

        /// <summary>One run. A failure is logged.</summary>
        public async Task RunOnceAsync(CancellationToken ct)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<PageSectionImageService>().ReconcileAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Rebuilding the page image rows at startup failed");
            }
        }
    }
}