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
        /// <summary>The hook for <see cref="AppKitPageSectionsOptions.OnSaved"/>.</summary>
        public static Task OnSavedAsync(PageSectionsSaved saved) =>
            saved.Http.RequestServices.GetRequiredService<PageSectionImageService>()
                .SyncAsync(saved.Key, saved.Locale, CancellationToken.None);

        /// <summary>
        /// Rebuilds the rows of one page and locale from its stored sections, then deletes the dropped images that
        /// nothing else uses. A failure to rebuild is thrown, so the admin who saved sees it.
        /// </summary>
        public async Task SyncAsync(string key, string locale, CancellationToken ct)
        {
            var dropped = await RebuildAsync(key, locale, ct);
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
        /// Rebuilds the rows of every saved page and locale, as after a save hook that failed. It deletes no images.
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
                    await RebuildAsync(page.Key, page.Locale, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    db.ChangeTracker.Clear();
                    logger.LogError(ex, "Rebuilding the image rows of page {Key} in {Locale} failed", page.Key, page.Locale);
                }
            }
        }

        /// <summary>
        /// Rebuilds the rows of one page and locale and returns the ids of the rows it removed. The sections are read
        /// again under a lock, so the rows follow the newest save even when two saves of the page finish out of order.
        /// Sections that cannot be read leave the rows as they are.
        /// </summary>
        private async Task<List<string>> RebuildAsync(string key, string locale, CancellationToken ct)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // A provider without transactions, such as the in-memory test database, has nothing to lock.
            var lockName = $"page-section-images:{key}:{locale}";
            if (db.Database.IsRelational())
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({lockName}))", ct);

            var json = await db.PageSections.AsNoTracking()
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
            var used = await db.ContentImages.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
            var rows = await db.PageSectionImages.Where(r => r.PageKey == key && r.Locale == locale).ToListAsync(ct);
            var removed = rows.Where(r => !used.Contains(r.ContentImageId, StringComparer.Ordinal)).ToList();
            var added = used.Except(rows.Select(r => r.ContentImageId), StringComparer.Ordinal)
                .Select(id => new PageSectionImage { PageKey = key, Locale = locale, ContentImageId = id });

            db.PageSectionImages.RemoveRange(removed);
            db.PageSectionImages.AddRange(added);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return removed.Select(r => r.ContentImageId).ToList();
        }
    }

    /// <summary>
    /// Rebuilds the page image rows once at startup, after the migrations, so a save whose hook failed is tracked
    /// again. It deletes no images and never stops the app from starting.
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