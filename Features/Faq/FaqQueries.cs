using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Faq
{
    /// <summary>The public FAQ list in one locale, and the admin list with every translation.</summary>
    public static class FaqQueries
    {
        public static async Task<IResult> GetPublished(ApplicationDbContext db, CancellationToken ct, string? locale = null)
        {
            if (locale != null && !Locales.IsSupported(locale))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["locale"] = [$"Unsupported locale. Use one of: {string.Join(", ", Locales.Supported)}."]
                });
            var resolved = Locales.Normalize(locale);

            var items = await db.FaqItemTranslations
                .AsNoTracking()
                .Where(t => t.Locale == resolved && t.FaqItem!.IsPublished)
                .OrderBy(t => t.FaqItem!.SortOrder)
                .ThenBy(t => t.FaqItemId)
                .Select(t => new FaqPublicDto(t.FaqItemId, t.FaqItem!.Anchor, t.Question, t.Answer))
                .ToListAsync(ct);

            return TypedResults.Ok(items);
        }

        public static async Task<IResult> GetAdmin(ApplicationDbContext db, CancellationToken ct) =>
            TypedResults.Ok(await AdminListAsync(db, ct));

        internal static async Task<List<FaqAdminDto>> AdminListAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var items = await db.FaqItems
                .AsNoTracking()
                .Include(f => f.Translations)
                .OrderBy(f => f.SortOrder)
                .ThenBy(f => f.Id)
                .ToListAsync(ct);
            return items.Select(ToAdmin).ToList();
        }

        internal static async Task<FaqAdminDto?> FindAdminAsync(int id, ApplicationDbContext db, CancellationToken ct)
        {
            var item = await db.FaqItems.AsNoTracking().Include(f => f.Translations).FirstOrDefaultAsync(f => f.Id == id, ct);
            return item == null ? null : ToAdmin(item);
        }

        internal static FaqAdminDto ToAdmin(FaqItem item) =>
            new(item.Id, item.Anchor, item.SortOrder, item.IsPublished, item.CreatedAt, item.UpdatedAt,
                item.Translations
                    .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                    .Select(t => new FaqTranslationDto(t.Locale, t.Question, t.Answer))
                    .ToList());

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                // AllowAnonymous goes on the public route only. On the group it would override the admin policy.
                var group = app.MapGroup("/api/faq");
                group.MapGet("", GetPublished).AllowAnonymous();
                group.MapGet("admin", GetAdmin).RequireAuthorization(Policies.Admin);
            }
        }
    }
}
