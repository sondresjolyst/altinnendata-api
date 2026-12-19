using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Articles
{
    /// <summary>Public read endpoints for articles (list, by slug) plus the admin editor's full view.</summary>
    public static class ArticleQueries
    {
        private static bool IsAdmin(HttpContext http) => http.User.IsInRole(RoleNames.Admin);

        /// <summary>
        /// Articles as rows with their translations. An article has at most one translation a locale, so the
        /// join adds a row per locale and no more. Pass <paramref name="withSections"/> to read the bodies too, and
        /// <paramref name="sectionsLocale"/> to read only the body in that locale.
        /// </summary>
        private static IQueryable<ArticleRow> Rows(IQueryable<Article> articles, bool withSections, string? sectionsLocale = null) =>
            articles.Select(a => new ArticleRow(
                a.Id, a.Slug, a.Published, a.PublishedAt, a.UpdatedAt, a.CoverImageId,
                a.Translations
                    .OrderBy(t => t.Id)
                    .Select(t => new ArticleTranslationRow(t.Locale, t.Title, t.Summary,
                        withSections && (sectionsLocale == null || t.Locale == sectionsLocale) ? t.SectionsJson : "[]"))
                    .ToList()));

        public static async Task<IResult> GetAll(HttpContext http, ApplicationDbContext db, CancellationToken ct,
            string? locale = null, bool all = false)
        {
            var resolved = Locales.Normalize(locale);
            var includeDrafts = all && IsAdmin(http);

            var query = db.Articles.AsNoTracking();
            if (!includeDrafts)
                query = query.Where(a => a.Published && a.Translations.Any(t => t.Locale == resolved));

            // Drafts that were never public have no date and come first, then the newest published.
            var rows = await Rows(
                    query.OrderByDescending(a => a.PublishedAt == null)
                        .ThenByDescending(a => a.PublishedAt)
                        .ThenByDescending(a => a.Id),
                    withSections: false)
                .AsSingleQuery()
                .ToListAsync(ct);

            return TypedResults.Ok(rows.Select(r => ArticleMapping.ToSummary(r, resolved)).ToList());
        }

        public static async Task<IResult> GetBySlug(string slug, ApplicationDbContext db, CancellationToken ct, string? locale = null)
        {
            var resolved = Locales.Normalize(locale);

            var row = await Rows(db.Articles.AsNoTracking().Where(a => a.Published && a.Slug == slug), withSections: true, sectionsLocale: resolved)
                .AsSingleQuery()
                .FirstOrDefaultAsync(ct);

            if (row == null)
            {
                // Only a published article is reached through an old slug. A draft stays a 404.
                var currentSlug = await db.ArticleSlugRedirects
                    .AsNoTracking()
                    .Where(r => r.OldSlug == slug && r.Article!.Published)
                    .Select(r => r.Article!.Slug)
                    .FirstOrDefaultAsync(ct);
                if (currentSlug == null) return TypedResults.NotFound();
                return TypedResults.Ok(new ArticleLookupDto(ArticleLookupStatus.Moved, currentSlug, null));
            }

            var translation = row.Translations.FirstOrDefault(t => t.Locale == resolved);
            if (translation == null)
                return TypedResults.Ok(new ArticleLookupDto(ArticleLookupStatus.OtherLocale, row.Slug, null));

            return TypedResults.Ok(new ArticleLookupDto(ArticleLookupStatus.Found, row.Slug, ArticleMapping.ToDetail(row, translation)));
        }

        /// <summary>The article with every translation and its sections, as the admin editor loads it.</summary>
        internal static Task<ArticleRow?> FindForEditAsync(int id, ApplicationDbContext db, CancellationToken ct) =>
            Rows(db.Articles.AsNoTracking().Where(a => a.Id == id), withSections: true)
                .AsSingleQuery()
                .FirstOrDefaultAsync(ct);

        public static async Task<IResult> GetForEdit(int id, ApplicationDbContext db, CancellationToken ct)
        {
            var row = await FindForEditAsync(id, db, ct);
            if (row == null) return TypedResults.NotFound();
            return TypedResults.Ok(ArticleMapping.ToAdmin(row));
        }

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                // AllowAnonymous goes on the public routes only. On the group it would override the admin policy of the edit route.
                var group = app.MapGroup("/api/articles");
                group.MapGet("", GetAll).AllowAnonymous();
                group.MapGet("{id:int}/edit", GetForEdit).RequireAuthorization(Policies.Admin);
                group.MapGet("{slug}", GetBySlug).AllowAnonymous();
            }
        }
    }
}
