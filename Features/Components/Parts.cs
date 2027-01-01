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

        private const int MaxSaveAttempts = 3;
        private const string PartNameIndex = "IX_ComponentParts_CategoryId_ManufacturerId_Name";
        private const string NameFoldingCollation = "pg_c_utf8";
        private const string CategoryForeignKey = "FK_ComponentParts_ComponentCategories_CategoryId";
        private const string ManufacturerForeignKey = "FK_ComponentParts_ComponentManufacturers_ManufacturerId";

        public static Task<IResult> Create(PartInput body, ApplicationDbContext db, CancellationToken ct) =>
            WithRetryAsync(db, () => CreateOnceAsync(body, db, ct));

        private static async Task<IResult> CreateOnceAsync(PartInput body, ApplicationDbContext db, CancellationToken ct)
        {
            // The new part is read back before the commit, so a delete from another request cannot remove it first.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var created = await CreatePartAsync(body, db, ct);
            if (created.Status != PartCreateStatus.Created) return Problem(created.Status);

            var part = await LoadAsync(created.Id!.Value, db, ct);
            await transaction.CommitAsync(ct);
            return TypedResults.Ok(ToDto(part!));
        }

        /// <summary>
        /// Creates a part from validated input, unless the category or manufacturer is unknown or a part with the same
        /// category, manufacturer and name (any case) exists. Shared by admin and the MCP catalog tool.
        /// </summary>
        public static Task<PartCreateResult> CreateCoreAsync(PartInput body, ApplicationDbContext db, CancellationToken ct) =>
            WithRetryAsync(db, () => CreatePartAsync(body, db, ct));

        private static async Task<PartCreateResult> CreatePartAsync(PartInput body, ApplicationDbContext db, CancellationToken ct)
        {
            var name = body.Name.Trim();
            if (await CheckAsync(body, name, null, db, ct) is { } failed) return failed;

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
            catch (DbUpdateException ex) when (ConstraintFailure(ex) is { } status)
            {
                db.ChangeTracker.Clear();
                return new(status, status == PartCreateStatus.Duplicate ? await DuplicateIdAsync(body, name, null, db, ct) : null);
            }
            return new(PartCreateStatus.Created, part.Id);
        }

        public static Task<IResult> Update(int id, PartInput body, ApplicationDbContext db, CancellationToken ct) =>
            WithRetryAsync(db, () => UpdateOnceAsync(id, body, db, ct));

        private static async Task<IResult> UpdateOnceAsync(int id, PartInput body, ApplicationDbContext db, CancellationToken ct)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Other updates and deletes of the part wait until this one commits.
            if (db.Database.IsRelational())
                await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"ComponentParts\" WHERE \"Id\" = {id} FOR UPDATE", ct);
            var part = await db.ComponentParts.Include(p => p.Translations).FirstOrDefaultAsync(p => p.Id == id, ct);
            if (part == null) return TypedResults.NotFound();

            var name = body.Name.Trim();
            if (await CheckAsync(body, name, id, db, ct) is { } failed) return Problem(failed.Status);

            part.CategoryId = body.CategoryId;
            part.ManufacturerId = body.ManufacturerId;
            part.Name = name;
            part.Details = string.IsNullOrWhiteSpace(body.Details) ? null : body.Details.Trim();
            if (body.Translations != null) ReplaceTranslations(part, body.Translations, db);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ConstraintFailure(ex) is { } status)
            {
                return Problem(status);
            }

            var saved = await LoadAsync(id, db, ct);
            await transaction.CommitAsync(ct);
            return TypedResults.Ok(ToDto(saved!));
        }

        public static Task<IResult> Delete(int id, ApplicationDbContext db, CancellationToken ct) =>
            WithRetryAsync(db, () => DeleteOnceAsync(id, db, ct));

        private static async Task<IResult> DeleteOnceAsync(int id, ApplicationDbContext db, CancellationToken ct)
        {
            var part = await db.ComponentParts.FindAsync([id], ct);
            if (part == null) return TypedResults.NotFound();

            db.ComponentParts.Remove(part);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                // Another request deleted the part after it was read.
                return TypedResults.NotFound();
            }
            return TypedResults.NoContent();
        }

        /// <summary>
        /// Runs <paramref name="write"/> again when Postgres ends it with a deadlock or a serialization failure, which
        /// saved nothing. Each attempt starts from an empty change tracker and opens its own transaction.
        /// </summary>
        private static async Task<T> WithRetryAsync<T>(ApplicationDbContext db, Func<Task<T>> write)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await write();
                }
                catch (Exception ex) when (DatabaseAbort.Is(ex) && attempt < MaxSaveAttempts)
                {
                    db.ChangeTracker.Clear();
                }
            }
        }

        /// <summary>
        /// The check a part with <paramref name="name"/> fails, or null when it can be saved. <paramref name="exceptId"/>
        /// is the part an update saves.
        /// </summary>
        private static async Task<PartCreateResult?> CheckAsync(PartInput body, string name, int? exceptId, ApplicationDbContext db, CancellationToken ct)
        {
            if (!await db.ComponentCategories.AnyAsync(c => c.Id == body.CategoryId, ct))
                return new(PartCreateStatus.UnknownCategory, null);
            if (body.ManufacturerId.HasValue && !await db.ComponentManufacturers.AnyAsync(m => m.Id == body.ManufacturerId, ct))
                return new(PartCreateStatus.UnknownManufacturer, null);
            if (await DuplicateIdAsync(body, name, exceptId, db, ct) is { } duplicateId)
                return new(PartCreateStatus.Duplicate, duplicateId);
            return null;
        }

        private static Task<int?> DuplicateIdAsync(PartInput body, string name, int? exceptId, ApplicationDbContext db, CancellationToken ct)
        {
            var sameParent = db.ComponentParts
                .Where(p => p.Id != exceptId && p.CategoryId == body.CategoryId && p.ManufacturerId == body.ManufacturerId);
            // The database uses the C locale, whose lower() leaves Æ, Ø and Å alone, so names are folded with pg_c_utf8
            // like the unique index folds them.
            var sameName = db.Database.IsRelational()
                ? sameParent.Where(p => EF.Functions.Collate(p.Name, NameFoldingCollation).ToLower() == EF.Functions.Collate(name, NameFoldingCollation).ToLower())
                : sameParent.Where(p => p.Name.ToLower() == name.ToLower());
            return sameName.Select(p => (int?)p.Id).FirstOrDefaultAsync(ct);
        }

        /// <summary>
        /// The check a constraint refused after <see cref="CheckAsync"/> passed, because another request created the
        /// same part or deleted the category or manufacturer in between. Null for any other failure, which is thrown.
        /// </summary>
        private static PartCreateStatus? ConstraintFailure(DbUpdateException ex) => PostgresError.Find(ex) switch
        {
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: PartNameIndex } => PartCreateStatus.Duplicate,
            { SqlState: PostgresErrorCodes.ForeignKeyViolation, ConstraintName: CategoryForeignKey } => PartCreateStatus.UnknownCategory,
            { SqlState: PostgresErrorCodes.ForeignKeyViolation, ConstraintName: ManufacturerForeignKey } => PartCreateStatus.UnknownManufacturer,
            _ => null
        };

        private static IResult Problem(PartCreateStatus status) => status switch
        {
            PartCreateStatus.UnknownCategory => TypedResults.Problem("Unknown category.", statusCode: StatusCodes.Status400BadRequest),
            PartCreateStatus.UnknownManufacturer => TypedResults.Problem("Unknown manufacturer.", statusCode: StatusCodes.Status400BadRequest),
            PartCreateStatus.Duplicate => TypedResults.Problem("That part already exists in this category.", statusCode: StatusCodes.Status409Conflict),
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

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
