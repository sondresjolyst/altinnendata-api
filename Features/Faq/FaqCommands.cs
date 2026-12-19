using Microsoft.EntityFrameworkCore;
using Npgsql;
using altinnendata_api.Constants;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Faq
{
    /// <summary>Admin create, update, delete and reorder for FAQ items.</summary>
    public static class FaqCommands
    {
        private const string AnchorIndex = "IX_FaqItems_Anchor";

        public static async Task<IResult> Create(FaqInput input, ApplicationDbContext db, CancellationToken ct)
        {
            var anchor = input.Anchor.Trim();
            if (await db.FaqItems.AnyAsync(f => f.Anchor == anchor, ct)) return AnchorTaken();

            var now = DateTime.UtcNow;
            var item = new FaqItem
            {
                Anchor = anchor,
                IsPublished = input.IsPublished,
                SortOrder = (await db.FaqItems.MaxAsync(f => (int?)f.SortOrder, ct) ?? -1) + 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            foreach (var translation in input.Translations)
                item.Translations.Add(NewTranslation(translation));
            db.FaqItems.Add(item);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsAnchorConflict(ex))
            {
                // Another save took the anchor after it was checked.
                return AnchorTaken();
            }

            return TypedResults.Created("/api/faq/admin", FaqQueries.ToAdmin(item));
        }

        public static async Task<IResult> Update(int id, FaqInput input, ApplicationDbContext db, CancellationToken ct)
        {
            var item = await db.FaqItems.Include(f => f.Translations).FirstOrDefaultAsync(f => f.Id == id, ct);
            if (item == null) return TypedResults.NotFound();

            var anchor = input.Anchor.Trim();
            if (anchor != item.Anchor && await db.FaqItems.AnyAsync(f => f.Anchor == anchor && f.Id != id, ct))
                return AnchorTaken();

            item.Anchor = anchor;
            item.IsPublished = input.IsPublished;
            item.UpdatedAt = DateTime.UtcNow;
            UpdateTranslations(item, input, db);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsAnchorConflict(ex))
            {
                return AnchorTaken();
            }
            catch (DbUpdateException ex) when (Postgres(ex)?.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return ItemChanged();
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                // Another save deleted or replaced a row this one read.
                return ItemChanged();
            }

            return TypedResults.Ok((await FaqQueries.FindAdminAsync(item.Id, db, ct))!);
        }

        public static async Task<IResult> Delete(int id, ApplicationDbContext db, CancellationToken ct)
        {
            var item = await db.FaqItems.FirstOrDefaultAsync(f => f.Id == id, ct);
            if (item == null) return TypedResults.NotFound();

            db.FaqItems.Remove(item);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                // Another request deleted the item after it was read.
                return TypedResults.NotFound();
            }
            return TypedResults.NoContent();
        }

        /// <summary>
        /// Sets the order of every item by its position in <see cref="FaqOrderInput.Ids"/>, which must name each
        /// item exactly once. Returns the admin list in the new order.
        /// </summary>
        public static async Task<IResult> Reorder(FaqOrderInput input, ApplicationDbContext db, CancellationToken ct)
        {
            var items = await db.FaqItems.ToListAsync(ct);
            var ids = input.Ids ?? [];

            var known = items.Select(f => f.Id).ToHashSet();
            if (ids.Count != known.Count || ids.Distinct().Count() != ids.Count || !ids.All(known.Contains))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(FaqOrderInput.Ids)] = ["The list must contain every FAQ item id exactly once."]
                });

            var byId = items.ToDictionary(f => f.Id);
            for (var i = 0; i < ids.Count; i++)
                byId[ids[i]].SortOrder = i;

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                return ItemChanged();
            }

            return TypedResults.Ok(await FaqQueries.AdminListAsync(db, ct));
        }

        /// <summary>Updates the translations in place by locale, so the unique locale key is never hit by a save.</summary>
        private static void UpdateTranslations(FaqItem item, FaqInput input, ApplicationDbContext db)
        {
            var wanted = input.Translations.ToDictionary(t => Locales.Normalize(t.Locale));

            foreach (var existing in item.Translations.Where(t => !wanted.ContainsKey(t.Locale)).ToList())
            {
                item.Translations.Remove(existing);
                db.FaqItemTranslations.Remove(existing);
            }

            foreach (var (locale, translation) in wanted)
            {
                var existing = item.Translations.FirstOrDefault(t => t.Locale == locale);
                if (existing == null)
                {
                    item.Translations.Add(NewTranslation(translation));
                    continue;
                }
                existing.Question = translation.Question.Trim();
                existing.Answer = CleanAnswer(translation.Answer);
            }
        }

        private static FaqItemTranslation NewTranslation(FaqTranslationInput input) => new()
        {
            Locale = Locales.Normalize(input.Locale),
            Question = input.Question.Trim(),
            Answer = CleanAnswer(input.Answer)
        };

        /// <summary>Trims the answer and stores line breaks as <c>\n</c>, so a blank line is always <c>\n\n</c>.</summary>
        private static string CleanAnswer(string answer) => answer.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        private static bool IsAnchorConflict(Exception ex) =>
            Postgres(ex) is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: AnchorIndex };

        private static PostgresException? Postgres(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is PostgresException postgres) return postgres;
            }
            return null;
        }

        private static IResult AnchorTaken() =>
            TypedResults.Problem("Another question already uses that anchor.", statusCode: StatusCodes.Status409Conflict);

        private static IResult ItemChanged() =>
            TypedResults.Problem("The FAQ changed while saving. Reload and try again.", statusCode: StatusCodes.Status409Conflict);

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/faq").RequireAuthorization(Policies.Admin);
                group.MapPost("", Create).WithValidation<FaqInput>();
                group.MapPut("order", Reorder);
                group.MapPut("{id:int}", Update).WithValidation<FaqInput>();
                group.MapDelete("{id:int}", Delete);
            }
        }
    }
}
