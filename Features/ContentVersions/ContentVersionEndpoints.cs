using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.Faq;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>One entry in an item's history.</summary>
    public record ContentVersionDto(int Number, string Action, string Source, string? ClientName, DateTime CreatedAt, string Summary);

    /// <summary>A version with the item's state as it was, for the admin preview.</summary>
    public record ContentVersionDetailDto(
        int Number, string Action, string Source, string? ClientName, DateTime CreatedAt, string Summary, JsonElement Snapshot);

    /// <summary>A version in the list of recent changes across items. <c>Title</c> is null when the item is gone.</summary>
    public record ContentChangeDto(
        string EntityType, int EntityId, string? Title, int Number, string Action, string Source, string? ClientName,
        DateTime CreatedAt, string Summary);

    /// <summary>Admin only reads of the version history, restore, and the list of recent changes.</summary>
    public static class ContentVersionEndpoints
    {
        public const int DefaultTake = 50;
        public const int MaxTake = 200;

        private static IQueryable<ContentVersion> Versions(ApplicationDbContext db, string type, int id) =>
            db.ContentVersions.AsNoTracking().Where(v => v.EntityType == type && v.EntityId == id);

        private static Task<bool> ItemExistsAsync(ApplicationDbContext db, string type, int id, CancellationToken ct) => type switch
        {
            ContentEntityTypes.Article => db.Articles.AnyAsync(a => a.Id == id, ct),
            ContentEntityTypes.Build => db.PcBuilds.AnyAsync(b => b.Id == id, ct),
            _ => db.FaqItems.AnyAsync(f => f.Id == id, ct)
        };

        public static async Task<IResult> ListVersions(string type, int id, ApplicationDbContext db, CancellationToken ct)
        {
            if (!await ItemExistsAsync(db, type, id, ct)) return TypedResults.NotFound();

            var versions = await Versions(db, type, id)
                .OrderByDescending(v => v.Number)
                .Select(v => new ContentVersionDto(v.Number, v.Action, v.Source, v.ClientName, v.CreatedAt, v.Summary))
                .ToListAsync(ct);
            return TypedResults.Ok(versions);
        }

        public static async Task<IResult> GetVersion(string type, int id, int number, ApplicationDbContext db, CancellationToken ct)
        {
            var v = await Versions(db, type, id).FirstOrDefaultAsync(x => x.Number == number, ct);
            if (v == null) return TypedResults.NotFound();

            using var snapshot = JsonDocument.Parse(v.Snapshot);
            return TypedResults.Ok(new ContentVersionDetailDto(
                v.Number, v.Action, v.Source, v.ClientName, v.CreatedAt, v.Summary, snapshot.RootElement.Clone()));
        }

        public static async Task<IResult> RestoreArticle(int id, int number, ArticleService articles, ClaimsPrincipal user, CancellationToken ct) =>
            (await articles.RestoreAsync(id, number, ChangeSource.FromAdmin(user), ct)).ToHttp(dto => TypedResults.Ok(dto));

        public static async Task<IResult> RestoreFaq(int id, int number, FaqService faq, ClaimsPrincipal user, CancellationToken ct) =>
            (await faq.RestoreAsync(id, number, ChangeSource.FromAdmin(user), ct)).ToHttp(dto => TypedResults.Ok(dto));

        /// <summary>A restore with <paramref name="updatedAt"/>, the form's copy of the build, is refused when the build was saved since.</summary>
        public static async Task<IResult> RestoreBuild(int id, int number, BuildService builds, ClaimsPrincipal user, CancellationToken ct,
            DateTime? updatedAt = null) =>
            BuildCommands.ToHttp(await builds.RestoreAsync(id, number, ChangeSource.FromAdmin(user), ct, updatedAt), dto => TypedResults.Ok(dto));

        public static async Task<IResult> ListChanges(string? entityType, int? take, ApplicationDbContext db, CancellationToken ct)
        {
            if (entityType is not (null or ContentEntityTypes.Article or ContentEntityTypes.Faq or ContentEntityTypes.Build))
                return TypedResults.Problem(
                    $"Unknown entityType. Use {ContentEntityTypes.Article}, {ContentEntityTypes.Faq} or {ContentEntityTypes.Build}.",
                    statusCode: StatusCodes.Status400BadRequest);

            var limit = Math.Clamp(take ?? DefaultTake, 1, MaxTake);
            var rows = await db.ContentVersions.AsNoTracking()
                .Where(v => entityType == null || v.EntityType == entityType)
                .OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id)
                .Take(limit)
                .Select(v => new { v.EntityType, v.EntityId, v.Number, v.Action, v.Source, v.ClientName, v.CreatedAt, v.Summary })
                .ToListAsync(ct);

            var articleIds = rows.Where(r => r.EntityType == ContentEntityTypes.Article).Select(r => r.EntityId).Distinct().ToList();
            var faqIds = rows.Where(r => r.EntityType == ContentEntityTypes.Faq).Select(r => r.EntityId).Distinct().ToList();
            var buildIds = rows.Where(r => r.EntityType == ContentEntityTypes.Build).Select(r => r.EntityId).Distinct().ToList();
            var articleTitles = await db.ArticleTranslations.AsNoTracking()
                .Where(t => t.Locale == Locales.Default && articleIds.Contains(t.ArticleId))
                .ToDictionaryAsync(t => t.ArticleId, t => t.Title, ct);
            var faqTitles = await db.FaqItemTranslations.AsNoTracking()
                .Where(t => t.Locale == Locales.Default && faqIds.Contains(t.FaqItemId))
                .ToDictionaryAsync(t => t.FaqItemId, t => t.Question, ct);
            var buildTitles = await db.PcBuildTranslations.AsNoTracking()
                .Where(t => t.Locale == Locales.Default && buildIds.Contains(t.PcBuildId))
                .ToDictionaryAsync(t => t.PcBuildId, t => t.Title, ct);

            var changes = rows.Select(r =>
            {
                var titles = r.EntityType switch
                {
                    ContentEntityTypes.Article => articleTitles,
                    ContentEntityTypes.Build => buildTitles,
                    _ => faqTitles
                };
                return new ContentChangeDto(r.EntityType, r.EntityId, titles.GetValueOrDefault(r.EntityId),
                    r.Number, r.Action, r.Source, r.ClientName, r.CreatedAt, r.Summary);
            }).ToList();
            return TypedResults.Ok(changes);
        }

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var articles = app.MapGroup("/api/articles/{id:int}/versions").RequireAuthorization(Policies.Admin);
                articles.MapGet("", (int id, ApplicationDbContext db, CancellationToken ct) =>
                    ListVersions(ContentEntityTypes.Article, id, db, ct));
                articles.MapGet("{number:int}", (int id, int number, ApplicationDbContext db, CancellationToken ct) =>
                    GetVersion(ContentEntityTypes.Article, id, number, db, ct));
                articles.MapPost("{number:int}/restore", RestoreArticle);

                var faq = app.MapGroup("/api/faq/{id:int}/versions").RequireAuthorization(Policies.Admin);
                faq.MapGet("", (int id, ApplicationDbContext db, CancellationToken ct) =>
                    ListVersions(ContentEntityTypes.Faq, id, db, ct));
                faq.MapGet("{number:int}", (int id, int number, ApplicationDbContext db, CancellationToken ct) =>
                    GetVersion(ContentEntityTypes.Faq, id, number, db, ct));
                faq.MapPost("{number:int}/restore", RestoreFaq);

                var builds = app.MapGroup("/api/builds/{id:int}/versions").RequireAuthorization(Policies.Admin);
                builds.MapGet("", (int id, ApplicationDbContext db, CancellationToken ct) =>
                    ListVersions(ContentEntityTypes.Build, id, db, ct));
                builds.MapGet("{number:int}", (int id, int number, ApplicationDbContext db, CancellationToken ct) =>
                    GetVersion(ContentEntityTypes.Build, id, number, db, ct));
                builds.MapPost("{number:int}/restore", RestoreBuild);

                app.MapGet("/api/content-changes", ListChanges).RequireAuthorization(Policies.Admin);
            }
        }
    }
}
