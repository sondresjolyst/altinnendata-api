using Microsoft.EntityFrameworkCore;
using Npgsql;
using altinnendata_api.Constants;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Components
{
    public enum PartCreateStatus { Created, Duplicate, UnknownCategory, UnknownManufacturer }

    /// <summary>The outcome of creating a part. The id is the new part, or the existing one for a duplicate.</summary>
    public record PartCreateResult(PartCreateStatus Status, int? Id);

    /// <summary>Create / update / delete a catalog part, and list parts filtered by category.</summary>
    public static class Parts
    {
        public static async Task<IResult> GetAll(ApplicationDbContext db, CancellationToken ct, int? categoryId = null)
        {
            var query = db.ComponentParts
                .AsNoTracking()
                .Include(p => p.Category)
                .Include(p => p.Manufacturer)
                .Include(p => p.Translations.OrderBy(t => t.Id))
                .AsQueryable();

            if (categoryId.HasValue)
                query = query.Where(p => p.CategoryId == categoryId.Value);

            var parts = await query
                .OrderBy(p => p.Category!.SortOrder)
                .ThenBy(p => p.Manufacturer!.Name)
                .ThenBy(p => p.Name)
                .ToListAsync(ct);

            return TypedResults.Ok(parts.Select(ToDto));
        }

        public static async Task<IResult> Create(PartInput body, ApplicationDbContext db, CancellationToken ct)
        {
            // The new part is read back before the commit, so a delete from another request cannot remove it first.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var created = await CreateCoreAsync(body, db, ct);
            switch (created.Status)
            {
                case PartCreateStatus.UnknownCategory:
                    return TypedResults.Problem("Unknown category.", statusCode: StatusCodes.Status400BadRequest);
                case PartCreateStatus.UnknownManufacturer:
                    return TypedResults.Problem("Unknown manufacturer.", statusCode: StatusCodes.Status400BadRequest);
                case PartCreateStatus.Duplicate:
                    return TypedResults.Problem("That part already exists in this category.", statusCode: StatusCodes.Status409Conflict);
            }

            var part = await LoadAsync(created.Id!.Value, db, ct);
            await transaction.CommitAsync(ct);
            return TypedResults.Ok(ToDto(part!));
        }

        /// <summary>
        /// Creates a part from validated input, unless the category or manufacturer is unknown or a part with the same
        /// category, manufacturer and name (any case) exists. Shared by admin and the MCP catalog tool.
        /// </summary>
        public static async Task<PartCreateResult> CreateCoreAsync(PartInput body, ApplicationDbContext db, CancellationToken ct)
        {
            if (!await db.ComponentCategories.AnyAsync(c => c.Id == body.CategoryId, ct))
                return new(PartCreateStatus.UnknownCategory, null);

            if (body.ManufacturerId.HasValue && !await db.ComponentManufacturers.AnyAsync(m => m.Id == body.ManufacturerId, ct))
                return new(PartCreateStatus.UnknownManufacturer, null);

            var name = body.Name.Trim();
            var duplicateId = await DuplicateIdAsync(body, name, db, ct);
            if (duplicateId != null)
                return new(PartCreateStatus.Duplicate, duplicateId);

            var part = new ComponentPart
            {
                CategoryId = body.CategoryId,
                ManufacturerId = body.ManufacturerId,
                Name = name,
                Details = string.IsNullOrWhiteSpace(body.Details) ? null : body.Details.Trim()
            };
            ApplyTranslations(part, body);

            db.ComponentParts.Add(part);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (Postgres(ex) is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: PartNameIndex })
            {
                // Another request created the same part after the check above.
                db.ChangeTracker.Clear();
                return new(PartCreateStatus.Duplicate, await DuplicateIdAsync(body, name, db, ct));
            }
            return new(PartCreateStatus.Created, part.Id);
        }

        private static Task<int?> DuplicateIdAsync(PartInput body, string name, ApplicationDbContext db, CancellationToken ct) =>
            db.ComponentParts
                .Where(p => p.CategoryId == body.CategoryId && p.ManufacturerId == body.ManufacturerId && p.Name.ToLower() == name.ToLower())
                .Select(p => (int?)p.Id)
                .FirstOrDefaultAsync(ct);

        public static async Task<IResult> Update(int id, PartInput body, ApplicationDbContext db, CancellationToken ct)
        {
            var part = await db.ComponentParts.Include(p => p.Translations).FirstOrDefaultAsync(p => p.Id == id, ct);
            if (part == null) return TypedResults.NotFound();

            if (!await db.ComponentCategories.AnyAsync(c => c.Id == body.CategoryId, ct))
                return TypedResults.Problem("Unknown category.", statusCode: StatusCodes.Status400BadRequest);

            var name = body.Name.Trim();
            var duplicate = await db.ComponentParts.AnyAsync(
                p => p.Id != id && p.CategoryId == body.CategoryId && p.ManufacturerId == body.ManufacturerId && p.Name.ToLower() == name.ToLower(), ct);
            if (duplicate)
                return TypedResults.Problem("That part already exists in this category.", statusCode: StatusCodes.Status409Conflict);

            part.CategoryId = body.CategoryId;
            part.ManufacturerId = body.ManufacturerId;
            part.Name = name;
            part.Details = string.IsNullOrWhiteSpace(body.Details) ? null : body.Details.Trim();
            if (body.Translations != null) ReplaceTranslations(part, body.Translations, db);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                // Another request deleted the part, or changed a translation this save edits.
                return await NotFoundIfGoneAsync(id, db, ct) ?? TypedResults.Problem(
                    "The part changed while saving. Reload and try again.", statusCode: StatusCodes.Status409Conflict);
            }
            catch (DbUpdateException ex) when (Postgres(ex)?.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                // The part, its category or its manufacturer is gone.
                return await NotFoundIfGoneAsync(id, db, ct) ?? TypedResults.Problem(
                    "Unknown category or manufacturer.", statusCode: StatusCodes.Status400BadRequest);
            }

            // A delete that committed after the save leaves nothing to read.
            var saved = await LoadAsync(part.Id, db, ct);
            return saved == null ? TypedResults.NotFound() : TypedResults.Ok(ToDto(saved));
        }

        private static async Task<IResult?> NotFoundIfGoneAsync(int id, ApplicationDbContext db, CancellationToken ct) =>
            await db.ComponentParts.AnyAsync(p => p.Id == id, ct) ? null : TypedResults.NotFound();

        private const string PartNameIndex = "IX_ComponentParts_CategoryId_ManufacturerId_Name";

        private static PostgresException? Postgres(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is PostgresException postgres) return postgres;
            }
            return null;
        }

        public static async Task<IResult> Delete(int id, ApplicationDbContext db, CancellationToken ct)
        {
            var part = await db.ComponentParts.FindAsync([id], ct);
            if (part == null) return TypedResults.NotFound();

            db.ComponentParts.Remove(part);
            await db.SaveChangesAsync(ct);
            return TypedResults.NoContent();
        }

        /// <summary>
        /// Updates the stored translations in place, by locale, so a locale that stays never has a deleted and a new
        /// row in one save, which the unique index on part and locale could refuse.
        /// </summary>
        private static void ReplaceTranslations(ComponentPart part, List<PartTranslationDto> input, ApplicationDbContext db)
        {
            var wanted = PartTranslationRules.Normalize(input).ToDictionary(t => t.Locale);
            foreach (var stored in part.Translations.ToList())
            {
                if (wanted.Remove(stored.Locale, out var t))
                {
                    stored.Name = t.Name;
                    stored.Details = t.Details;
                }
                else
                {
                    db.ComponentPartTranslations.Remove(stored);
                    part.Translations.Remove(stored);
                }
            }
            foreach (var t in wanted.Values)
                part.Translations.Add(new ComponentPartTranslation { Locale = t.Locale, Name = t.Name, Details = t.Details });
        }

        private static void ApplyTranslations(ComponentPart part, PartInput body)
        {
            foreach (var t in PartTranslationRules.Normalize(body.Translations))
                part.Translations.Add(new ComponentPartTranslation { Locale = t.Locale, Name = t.Name, Details = t.Details });
        }

        private static async Task<ComponentPart?> LoadAsync(int id, ApplicationDbContext db, CancellationToken ct) =>
            await db.ComponentParts
                .AsNoTracking()
                .Include(p => p.Category)
                .Include(p => p.Manufacturer)
                .Include(p => p.Translations.OrderBy(t => t.Id))
                .FirstOrDefaultAsync(p => p.Id == id, ct);

        internal static PartDto ToDto(ComponentPart part) => new(
            part.Id,
            part.CategoryId,
            part.Category?.Key ?? string.Empty,
            part.ManufacturerId,
            part.Manufacturer?.Name,
            part.Name,
            part.Details,
            part.Translations.Select(t => new PartTranslationDto(t.Locale, t.Name, t.Details)).ToList());

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                app.MapGet("/api/components/parts", GetAll).AllowAnonymous();

                var admin = app.MapGroup("/api/components/parts").RequireAuthorization(Policies.Admin);
                admin.MapPost("", Create).WithValidation<PartInput>();
                admin.MapPut("{id:int}", Update).WithValidation<PartInput>();
                admin.MapDelete("{id:int}", Delete);
            }
        }
    }
}
