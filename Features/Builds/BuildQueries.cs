using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Builds
{
    /// <summary>Public read endpoints for PC builds (list, by slug) plus the admin editor's full view.</summary>
    public static class BuildQueries
    {
        private static bool IsAdmin(HttpContext http) => http.User.IsInRole(RoleNames.Admin);

        /// <summary>The columns of a translation the list shows. The long description stays in the database.</summary>
        private sealed record ListTranslation(int Id, string Locale, string Title, string? Summary);

        /// <summary>
        /// A build with everything the detail and admin views show. Each collection is read in its own query, ordered
        /// by id, so the first translation and ties in sort order do not depend on the order the database returns.
        /// </summary>
        internal static IQueryable<PcBuild> WithGraph(ApplicationDbContext db) =>
            db.PcBuilds
                .AsNoTracking()
                .Include(b => b.Translations.OrderBy(t => t.Id))
                .Include(b => b.BuildClass).ThenInclude(c => c!.Translations.OrderBy(t => t.Id))
                .Include(b => b.Components.OrderBy(c => c.Id)).ThenInclude(c => c.Translations.OrderBy(t => t.Id))
                .Include(b => b.Components.OrderBy(c => c.Id)).ThenInclude(c => c.ComponentPart).ThenInclude(p => p!.Manufacturer)
                .Include(b => b.Components.OrderBy(c => c.Id)).ThenInclude(c => c.ComponentPart).ThenInclude(p => p!.Translations.OrderBy(t => t.Id))
                .Include(b => b.Components.OrderBy(c => c.Id)).ThenInclude(c => c.ComponentPart).ThenInclude(p => p!.Category).ThenInclude(c => c!.Translations.OrderBy(t => t.Id))
                .Include(b => b.Components.OrderBy(c => c.Id)).ThenInclude(c => c.ComponentCategory).ThenInclude(c => c!.Translations.OrderBy(t => t.Id))
                .Include(b => b.Components.OrderBy(c => c.Id)).ThenInclude(c => c.Condition).ThenInclude(c => c!.Translations.OrderBy(t => t.Id))
                .Include(b => b.Images.OrderBy(i => i.Id))
                .AsSplitQuery();

        /// <summary>The first build that matches, with its graph. Its queries read one snapshot, so a save in between cannot split the result.</summary>
        internal static Task<PcBuild?> FindWithGraphAsync(ApplicationDbContext db, Expression<Func<PcBuild, bool>> match, CancellationToken ct) =>
            db.ReadInSnapshotAsync(() => WithGraph(db).FirstOrDefaultAsync(match, ct), ct);

        public static async Task<IResult> GetAll(HttpContext http, ApplicationDbContext db, CancellationToken ct,
            string? locale = null, string? availability = null, string? category = null, bool all = false)
        {
            var resolved = Locales.Normalize(locale);
            var includeDrafts = all && IsAdmin(http);

            var query = db.PcBuilds.AsNoTracking();
            if (!includeDrafts)
                query = query.Where(b => b.Published);

            if (!string.IsNullOrWhiteSpace(availability))
            {
                if (!Enum.TryParse<BuildAvailability>(availability, ignoreCase: true, out var parsed))
                    return TypedResults.Problem("Unknown availability filter.", statusCode: StatusCodes.Status400BadRequest);
                query = query.Where(b => b.Availability == parsed);
            }

            if (!string.IsNullOrWhiteSpace(category))
                query = query.Where(b => b.Category == category);

            // The list reads only what a summary shows. Parts and images stay in the database. One query, so a save
            // while it runs cannot pair a build with the translations or parts of another version.
            var builds = await query
                .OrderBy(b => b.SortOrder)
                .ThenByDescending(b => b.BuiltOn)
                .ThenByDescending(b => b.CreatedAt)
                .Select(b => new
                {
                    Build = new
                    {
                        b.Id, b.Slug, b.Category, b.Availability, b.BuildClassId, b.PriceNok,
                        b.BuiltOn, b.SoldOn, b.Published, b.SortOrder, b.CreatedAt, b.UpdatedAt,
                    },
                    Translations = b.Translations
                        .Select(t => new ListTranslation(t.Id, t.Locale, t.Title, t.Summary))
                        .ToList(),
                    CoverImageId = b.Images.OrderBy(i => i.SortOrder).ThenBy(i => i.Id).Select(i => i.ContentImageId).FirstOrDefault(),
                    ConditionIds = b.Components
                        .Where(c => c.ComponentConditionId != null)
                        .Select(c => c.ComponentConditionId!.Value)
                        .Distinct()
                        .ToList(),
                    AllPartsHaveCondition = b.Components.Any() && b.Components.All(c => c.ComponentConditionId != null),
                })
                .AsSingleQuery()
                .ToListAsync(ct);

            // Classes and conditions are looked up by id. One deleted since the list was read is left out.
            var classIds = builds.Select(b => b.Build.BuildClassId).OfType<int>().Distinct().ToList();
            var classes = classIds.Count == 0
                ? new Dictionary<int, BuildClass>()
                : await db.BuildClasses
                    .AsNoTracking()
                    .Include(c => c.Translations.OrderBy(t => t.Id))
                    .Where(c => classIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, ct);

            var conditionIds = builds.SelectMany(b => b.ConditionIds).Distinct().ToList();
            var conditions = conditionIds.Count == 0
                ? new Dictionary<int, ComponentCondition>()
                : await db.ComponentConditions
                    .AsNoTracking()
                    .Include(c => c.Translations.OrderBy(t => t.Id))
                    .Where(c => conditionIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, ct);

            return TypedResults.Ok(builds.Select(b => BuildMapping.ToSummary(new BuildListRow(
                new PcBuild
                {
                    Id = b.Build.Id, Slug = b.Build.Slug, Category = b.Build.Category, Availability = b.Build.Availability,
                    BuildClassId = b.Build.BuildClassId, PriceNok = b.Build.PriceNok, BuiltOn = b.Build.BuiltOn,
                    SoldOn = b.Build.SoldOn, Published = b.Build.Published, SortOrder = b.Build.SortOrder,
                    CreatedAt = b.Build.CreatedAt, UpdatedAt = b.Build.UpdatedAt,
                },
                b.Translations
                    .OrderBy(t => t.Id)
                    .Select(t => new PcBuildTranslation { Locale = t.Locale, Title = t.Title, Summary = t.Summary })
                    .ToList(),
                b.Build.BuildClassId is { } classId ? classes.GetValueOrDefault(classId) : null,
                b.CoverImageId,
                b.ConditionIds.Select(id => conditions.GetValueOrDefault(id)).ToList(),
                b.AllPartsHaveCondition), resolved)));
        }

        public static async Task<IResult> GetBySlug(string slug, HttpContext http, ApplicationDbContext db, CancellationToken ct, string? locale = null)
        {
            var resolved = Locales.Normalize(locale);
            var build = await FindWithGraphAsync(db, b => b.Slug == slug, ct);
            if (build == null || (!build.Published && !IsAdmin(http)))
                return TypedResults.NotFound();

            return TypedResults.Ok(BuildMapping.ToDetail(build, resolved));
        }

        public static async Task<IResult> GetForEdit(int id, ApplicationDbContext db, CancellationToken ct)
        {
            var build = await FindWithGraphAsync(db, b => b.Id == id, ct);
            if (build == null) return TypedResults.NotFound();
            return TypedResults.Ok(BuildMapping.ToAdmin(build));
        }

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/builds");
                group.MapGet("", GetAll).AllowAnonymous();
                group.MapGet("{id:int}/edit", GetForEdit).RequireAuthorization(Policies.Admin);
                group.MapGet("{slug}", GetBySlug).AllowAnonymous();
            }
        }
    }
}
