using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using altinnendata_api.Constants;
using altinnendata_api.Features.Components;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Suggestions;
using altinnendata_api.Helpers;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Builds
{
    /// <summary>What an update checks about the build before it writes.</summary>
    public enum BuildWriteRule
    {
        /// <summary>Any build. The admin form.</summary>
        Any,

        /// <summary>Only a draft as <see cref="BuildService.IsMcpDraftAsync"/> sees it. Any other build is refused.</summary>
        DraftOnly,

        /// <summary>Any build that no order holds in checkout.</summary>
        NotHeld
    }

    /// <summary>
    /// Every build write, for the admin endpoints and the MCP tools. Each create, update and restore records a version
    /// in the same transaction. A version holds the build as it was before the change, and the create version holds
    /// the new build, so there is always a version to restore. A version keeps its images, so an image a build drops
    /// stays until no version uses it.
    /// Every update locks the build row first and decides from it, then takes the version lock. The order flow
    /// (<c>BuildHold</c>) changes the same row and records no version.
    /// </summary>
    public class BuildService(ApplicationDbContext db, ContentVersionService versions, IValidator<CreateBuildDto> validator)
    {
        private const int MaxSaveAttempts = 3;
        private const string DefaultSlug = "bygg";

        /// <summary>Restore and delete are admin actions. The MCP tools never call them.</summary>
        private const string AdminOnly = "Only an admin can restore or delete content.";

        private const string BuildChangedMessage = "The build was changed by someone else. Reload the page and try again.";

        /// <summary>Why a write to a build that an order holds in checkout is refused.</summary>
        public const string HeldMessage = "This computer is in an active checkout. Try again later.";

        public async Task<ServiceResult<BuildAdminDto>> CreateAsync(CreateBuildDto input, ChangeSource source, CancellationToken ct)
        {
            input = ForSource(input, source);
            if (await ValidateAsync(input, ct) is { } invalid) return invalid;
            if (await UnknownReferenceAsync(input, ct) is { } unknown) return ServiceResult<BuildAdminDto>.Failed(unknown);

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = DateTime.UtcNow;
            var availability = ParseAvailability(input.Availability);
            var build = new PcBuild
            {
                Slug = await UniqueSlugAsync(DefaultTitle(input), null, ct),
                Category = input.Category,
                Availability = availability,
                BuildClassId = input.BuildClassId,
                PriceNok = input.PriceNok,
                BuiltOn = input.BuiltOn,
                SoldOn = SoldDate(availability, input.SoldOn, null, wasSold: false),
                FinnUrl = Trimmed(input.FinnUrl),
                Published = input.Published,
                SortOrder = input.SortOrder,
                CreatedAt = now,
                UpdatedAt = now
            };
            ApplyTranslations(build, input);
            ApplyComponents(build, input);
            ApplyImages(build, input);
            db.PcBuilds.Add(build);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsForeignKeyViolation(ex))
            {
                db.ChangeTracker.Clear();
                return ReferenceGone();
            }

            var snapshot = BuildSnapshot.From(build);
            await versions.LockAsync(ContentEntityTypes.Build, build.Id, ct);
            await versions.AddAsync(ContentEntityTypes.Build, build.Id, ContentActions.Create,
                snapshot, snapshot.ImageIds, source, "Opprettet", ct);
            await db.SaveChangesAsync(ct);
            // Read inside the transaction, so a delete that lands after the commit cannot hide the new row.
            var created = await LoadAsync(build.Id, ct);
            await transaction.CommitAsync(ct);

            return ServiceResult<BuildAdminDto>.Ok(BuildMapping.ToAdmin(created!));
        }

        /// <summary>
        /// Saves the input <paramref name="inputFor"/> makes from the build as it is inside the save, after the row
        /// lock. <paramref name="inputFor"/> can run more than once and must not have side effects.
        /// When <paramref name="expectedUpdatedAt"/> is given and the build has changed since, nothing is written.
        /// An MCP write always gives it. <paramref name="summary"/> replaces the summary the history list shows.
        /// <paramref name="claim"/> runs inside the save's transaction, after the build and its version are written and
        /// before the commit. When it returns false the save is rolled back and the result is a conflict.
        /// </summary>
        public Task<ServiceResult<BuildAdminDto>> UpdateAsync(
            int id, Func<PcBuild, CreateBuildDto> inputFor, DateTime? expectedUpdatedAt, ChangeSource source,
            BuildWriteRule rule, string? summary, CancellationToken ct, Func<CancellationToken, Task<bool>>? claim = null)
        {
            if (source.Kind == ChangeSource.McpKind && expectedUpdatedAt == null)
                return Task.FromResult(ServiceResult<BuildAdminDto>.Failed(
                    "Give the updatedAt you read with get_build, so a change made since is not overwritten."));

            return SaveWithRetryAsync(id, current => ForSource(inputFor(current), source), expectedUpdatedAt, source, rule,
                summary, restoring: null, claim, ct);
        }

        /// <summary>
        /// Puts back the content of version <paramref name="number"/>: text, parts, images, price, class, category,
        /// dates and the FINN link. The build keeps its sales state (published, availability, sold date and the order
        /// hold), and the restore is itself a new version. A build an order holds is not restored. When
        /// <paramref name="expectedUpdatedAt"/> is given and the build was saved since, nothing is restored.
        /// </summary>
        public async Task<ServiceResult<BuildAdminDto>> RestoreAsync(int id, int number, ChangeSource source, CancellationToken ct,
            DateTime? expectedUpdatedAt = null)
        {
            if (source.Kind != ChangeSource.AdminKind) return ServiceResult<BuildAdminDto>.Failed(AdminOnly);
            var version = await db.ContentVersions.AsNoTracking()
                .FirstOrDefaultAsync(v => v.EntityType == ContentEntityTypes.Build && v.EntityId == id && v.Number == number, ct);
            if (version == null) return ServiceResult<BuildAdminDto>.Missing();

            var snapshot = JsonSerializer.Deserialize<BuildSnapshot>(version.Snapshot, ContentVersionService.SnapshotOptions)!;
            return await SaveWithRetryAsync(id, current =>
            {
                var input = snapshot.ToInput();
                input.Published = current.Published;
                input.Availability = current.Availability.ToString();
                input.SoldOn = current.SoldOn;
                return input;
            }, expectedUpdatedAt, source, BuildWriteRule.NotHeld, null, restoring: number, claim: null, ct);
        }

        /// <summary>Deletes the build with its versions, then the images nothing else uses.</summary>
        public async Task<ServiceResult<bool>> DeleteAsync(int id, ChangeSource source, CancellationToken ct)
        {
            if (source.Kind != ChangeSource.AdminKind) return ServiceResult<bool>.Failed(AdminOnly);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await DeleteOnceAsync(id, ct);
                }
                catch (Exception ex) when (DatabaseAbort.Is(ex) && attempt < MaxSaveAttempts)
                {
                    db.ChangeTracker.Clear();
                }
            }
        }

        /// <summary>
        /// True when the MCP tools may edit the build directly: unpublished, never ordered, not held and not sold.
        /// The sold checks cover a build whose orders were pruned and one sold outside the shop.
        /// </summary>
        public static async Task<bool> IsMcpDraftAsync(ApplicationDbContext db, PcBuild build, CancellationToken ct) =>
            !build.Published
            && build.HeldByOrderId == null
            && build.SoldOn == null
            && build.Availability != BuildAvailability.Sold
            && !await db.Orders.AnyAsync(o => o.PcBuildId == build.Id, ct);

        private async Task<ServiceResult<bool>> DeleteOnceAsync(int id, CancellationToken ct)
        {
            List<string> imageIds;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // An approval locks the row before it claims the suggestion, so the delete takes the row first too.
                if (db.Database.IsRelational())
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"PcBuilds\" WHERE \"Id\" = {id} FOR UPDATE", ct);
                var build = await db.PcBuilds.Include(b => b.Images).FirstOrDefaultAsync(b => b.Id == id, ct);
                if (build == null) return ServiceResult<bool>.Missing();

                imageIds = build.Images.Select(i => i.ContentImageId).ToList();
                // The suggestions go with the build, so their images are checked too.
                imageIds.AddRange(await SuggestionService.DeleteForAsync(db, ContentEntityTypes.Build, id, ct));
                db.PcBuilds.Remove(build);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
                {
                    // A checkout held the build or another request changed it after it was read.
                    db.ChangeTracker.Clear();
                    return ServiceResult<bool>.Conflicted(BuildChangedMessage);
                }

                // The history goes with the build. Reading it after the build row is gone means a save that
                // committed meanwhile has its version in the list, and no later save can add one.
                var history = await db.ContentVersions.Include(v => v.Images)
                    .Where(v => v.EntityType == ContentEntityTypes.Build && v.EntityId == id).ToListAsync(ct);
                imageIds.AddRange(history.SelectMany(v => v.Images).Select(i => i.ContentImageId));
                db.ContentVersions.RemoveRange(history);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            await versions.CleanUpImagesAsync(ContentEntityTypes.Build, id, imageIds);
            return ServiceResult<bool>.Ok(true);
        }

        /// <summary>
        /// Runs <see cref="SaveAsync"/> again when Postgres ends it with a deadlock or a serialization failure, or when
        /// another writer recorded a version while it ran. Either way the stopped attempt has saved nothing.
        /// </summary>
        private async Task<ServiceResult<BuildAdminDto>> SaveWithRetryAsync(
            int id, Func<PcBuild, CreateBuildDto> inputFor, DateTime? expectedUpdatedAt, ChangeSource source,
            BuildWriteRule rule, string? summary, int? restoring, Func<CancellationToken, Task<bool>>? claim, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await SaveAsync(id, inputFor, expectedUpdatedAt, source, rule, summary, restoring, claim, ct);
                }
                catch (Exception ex) when (DatabaseAbort.Is(ex) && attempt < MaxSaveAttempts)
                {
                    db.ChangeTracker.Clear();
                }
                catch (StaleReadException)
                {
                    db.ChangeTracker.Clear();
                    if (attempt == MaxSaveAttempts) return BuildChanged();
                }
            }
        }

        /// <summary>Another writer committed a version between this save's read and its lock. Nothing was saved.</summary>
        private sealed class StaleReadException : Exception;

        /// <summary>
        /// The shared update: locks and loads the build, checks it against <paramref name="expectedUpdatedAt"/> and
        /// <paramref name="rule"/>, applies the input <paramref name="inputFor"/> makes from it, and records the
        /// version. <paramref name="restoring"/> is the version number a restore puts back.
        /// </summary>
        private async Task<ServiceResult<BuildAdminDto>> SaveAsync(
            int id, Func<PcBuild, CreateBuildDto> inputFor, DateTime? expectedUpdatedAt, ChangeSource source,
            BuildWriteRule rule, string? summary, int? restoring, Func<CancellationToken, Task<bool>>? claim, CancellationToken ct)
        {
            List<string> dropped;
            IReadOnlyList<string> pruned;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // Every check below reads the current build, so it is held until the commit. A checkout waits for it.
                if (db.Database.IsRelational())
                    await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"PcBuilds\" WHERE \"Id\" = {id} FOR UPDATE", ct);

                // Read before the build, so a writer that commits after the read is seen by the check below.
                var latest = await versions.LatestNumberAsync(ContentEntityTypes.Build, id, ct);

                var build = await db.PcBuilds
                    .Include(b => b.Translations)
                    .Include(b => b.Components).ThenInclude(c => c.Translations)
                    .Include(b => b.Images)
                    .AsSplitQuery()
                    .FirstOrDefaultAsync(b => b.Id == id, ct);
                if (build == null) return ServiceResult<BuildAdminDto>.Missing();

                // First, so a form opened before a checkout held the build is told about the hold.
                if (rule == BuildWriteRule.NotHeld && build.HeldByOrderId != null) return ServiceResult<BuildAdminDto>.Failed(HeldMessage);
                // A form opened before a checkout held the build would otherwise clear the hold and allow a second sale.
                if (expectedUpdatedAt is { } expected && !Timestamps.SameMillisecond(expected, build.UpdatedAt)) return BuildChanged();
                if (rule == BuildWriteRule.DraftOnly && !await IsMcpDraftAsync(db, build, ct)) return ServiceResult<BuildAdminDto>.Refused();

                var input = inputFor(build);
                if (restoring != null && await MissingImagesAsync(input.ImageIds, ct) is { Count: > 0 } missing)
                    return ServiceResult<BuildAdminDto>.Failed(
                        $"This version uses images that no longer exist: {string.Join(", ", missing)}. Edit the build instead.");
                if (await ValidateAsync(input, ct) is { } invalid) return invalid;
                if (await UnknownReferenceAsync(input, ct) is { } unknown) return ServiceResult<BuildAdminDto>.Failed(unknown);

                var before = BuildSnapshot.From(build);
                dropped = before.ImageIds.Except(input.ImageIds, StringComparer.Ordinal).ToList();
                await ApplyAsync(build, input, ct);

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
                {
                    // Another save changed the build after this context first read it. The refused changes are
                    // dropped, so a later save on the same context does not send them again.
                    db.ChangeTracker.Clear();
                    return BuildChanged();
                }
                catch (DbUpdateException ex) when (IsForeignKeyViolation(ex))
                {
                    db.ChangeTracker.Clear();
                    return ReferenceGone();
                }

                var (action, described) = restoring is { } number
                    ? (ContentActions.Restore, $"Gjenopprettet versjon {number}")
                    : Describe(before, BuildSnapshot.From(build));
                await versions.LockAsync(ContentEntityTypes.Build, build.Id, ct);
                if (await versions.LatestNumberAsync(ContentEntityTypes.Build, build.Id, ct) != latest)
                    throw new StaleReadException();
                pruned = await versions.AddAsync(ContentEntityTypes.Build, build.Id, action,
                    before, before.ImageIds, source, summary ?? described, ct);
                await db.SaveChangesAsync(ct);
                if (claim != null && !await claim(ct))
                {
                    // Leaving without a commit rolls the build and its version back.
                    db.ChangeTracker.Clear();
                    return BuildChanged();
                }
                await transaction.CommitAsync(ct);
            }

            await versions.CleanUpImagesAsync(ContentEntityTypes.Build, id, dropped.Concat(pruned));
            return await ReadBackAsync(id, ct);
        }

        /// <summary>The saved build as admin sees it. A delete that committed after the save leaves nothing to read.</summary>
        private async Task<ServiceResult<BuildAdminDto>> ReadBackAsync(int id, CancellationToken ct) =>
            await LoadAsync(id, ct) is { } saved
                ? ServiceResult<BuildAdminDto>.Ok(BuildMapping.ToAdmin(saved))
                : ServiceResult<BuildAdminDto>.Missing();

        /// <summary>Writes <paramref name="input"/> over the loaded build, keeping the slug, sold date and hold rules of the admin form.</summary>
        private async Task ApplyAsync(PcBuild build, CreateBuildDto input, CancellationToken ct)
        {
            var defaultTitle = DefaultTitle(input);
            var currentTitle = build.Translations.FirstOrDefault(t => t.Locale == Locales.Default)?.Title;
            if (!string.Equals(currentTitle, defaultTitle, StringComparison.Ordinal))
                build.Slug = await UniqueSlugAsync(defaultTitle, build.Id, ct);

            build.Category = input.Category;
            var availability = ParseAvailability(input.Availability);
            build.SoldOn = SoldDate(availability, input.SoldOn, build.SoldOn, build.Availability == BuildAvailability.Sold);
            // The admin's hand edit wins over the order flow, so the order no longer holds the build.
            if (availability != build.Availability) build.HeldByOrderId = null;
            build.Availability = availability;
            build.BuildClassId = input.BuildClassId;
            build.PriceNok = input.PriceNok;
            build.BuiltOn = input.BuiltOn;
            build.FinnUrl = Trimmed(input.FinnUrl);
            build.Published = input.Published;
            build.SortOrder = input.SortOrder;
            build.UpdatedAt = DateTime.UtcNow;

            db.PcBuildTranslations.RemoveRange(build.Translations);
            build.Translations.Clear();
            ApplyTranslations(build, input);

            db.PcBuildComponents.RemoveRange(build.Components);
            build.Components.Clear();
            ApplyComponents(build, input);

            db.PcBuildImages.RemoveRange(build.Images);
            build.Images.Clear();
            ApplyImages(build, input);
        }

        /// <summary>An MCP write never publishes, whatever the input says. The caller's input is left as it is.</summary>
        private static CreateBuildDto ForSource(CreateBuildDto input, ChangeSource source) =>
            source.Kind != ChangeSource.McpKind ? input : new CreateBuildDto
            {
                Category = input.Category,
                Availability = input.Availability,
                BuildClassId = input.BuildClassId,
                PriceNok = input.PriceNok,
                BuiltOn = input.BuiltOn,
                SoldOn = input.SoldOn,
                FinnUrl = input.FinnUrl,
                Published = false,
                SortOrder = input.SortOrder,
                Translations = input.Translations,
                Components = input.Components,
                ImageIds = input.ImageIds
            };

        private async Task<ServiceResult<BuildAdminDto>?> ValidateAsync(CreateBuildDto input, CancellationToken ct)
        {
            var result = await validator.ValidateAsync(input, ct);
            return result.IsValid ? null : ServiceResult<BuildAdminDto>.Invalid(result.ToDictionary());
        }

        /// <summary>The message for a catalog part or part category id that does not exist, or null when all exist.</summary>
        internal async Task<string?> UnknownCatalogReferenceAsync(CreateBuildDto input, CancellationToken ct)
        {
            var partIds = input.Components.Where(c => c.ComponentPartId != null).Select(c => c.ComponentPartId!.Value).Distinct().ToList();
            if (partIds.Count > 0 && await db.ComponentParts.CountAsync(p => partIds.Contains(p.Id), ct) != partIds.Count)
                return "That catalog part does not exist. Use a componentPartId from list_catalog.";

            var categoryIds = input.Components.Where(c => c.ComponentCategoryId != null).Select(c => c.ComponentCategoryId!.Value).Distinct().ToList();
            if (categoryIds.Count > 0 && await db.ComponentCategories.CountAsync(c => categoryIds.Contains(c.Id), ct) != categoryIds.Count)
                return "That part category does not exist. Use a category id from list_catalog.";
            return null;
        }

        /// <summary>The message for a class or condition id that does not exist, or null when all exist.</summary>
        internal async Task<string?> UnknownReferenceAsync(CreateBuildDto input, CancellationToken ct)
        {
            if (input.BuildClassId is { } classId && !await db.BuildClasses.AnyAsync(c => c.Id == classId, ct))
                return "That build class does not exist.";

            var conditionIds = input.Components
                .Where(c => c.ComponentConditionId != null)
                .Select(c => c.ComponentConditionId!.Value)
                .Distinct()
                .ToList();
            if (conditionIds.Count > 0 && await db.ComponentConditions.CountAsync(c => conditionIds.Contains(c.Id), ct) != conditionIds.Count)
                return "That component condition does not exist.";
            return null;
        }

        private async Task<List<string>> MissingImagesAsync(List<string> ids, CancellationToken ct)
        {
            if (ids.Count == 0) return [];
            var known = await db.ContentImages.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
            return ids.Except(known, StringComparer.Ordinal).ToList();
        }

        /// <summary>The action of an update and a short Norwegian summary of what it changed, for the history list.</summary>
        private static (string Action, string Summary) Describe(BuildSnapshot before, BuildSnapshot after)
        {
            var changed = new List<string>();
            var old = before.Translations.ToDictionary(t => t.Locale);
            var now = after.Translations.ToDictionary(t => t.Locale);
            var shared = now.Keys.Where(old.ContainsKey).ToList();

            if (shared.Any(l => old[l].Title != now[l].Title)) changed.Add("tittel");
            if (shared.Any(l => old[l].Summary != now[l].Summary)) changed.Add("sammendrag");
            if (shared.Any(l => old[l].Description != now[l].Description)) changed.Add("beskrivelse");
            if (old.Count != now.Count || shared.Count != now.Count) changed.Add("språk");
            if (!SameJson(before.Components, after.Components)) changed.Add("deler");
            if (!before.ImageIds.SequenceEqual(after.ImageIds, StringComparer.Ordinal)) changed.Add("bilder");
            if (before.PriceNok != after.PriceNok) changed.Add("pris");
            if (before.Availability != after.Availability) changed.Add("tilgjengelighet");
            if (before.SoldOn != after.SoldOn) changed.Add("salgsdato");
            if (before.BuildClassId != after.BuildClassId) changed.Add("klasse");
            if (before.Category != after.Category) changed.Add("kategori");
            if (before.BuiltOn != after.BuiltOn) changed.Add("byggedato");
            if (before.FinnUrl != after.FinnUrl) changed.Add("FINN-lenke");
            if (before.SortOrder != after.SortOrder) changed.Add("rekkefølge");

            if (changed.Count == 0 && before.Published != after.Published)
                return after.Published ? (ContentActions.Publish, "Publisert") : (ContentActions.Unpublish, "Avpublisert");

            var summary = changed.Count == 0 ? "Lagret uten endringer" : "Endret " + string.Join(", ", changed);
            if (before.Published != after.Published) summary += after.Published ? ", publisert" : ", avpublisert";
            return (ContentActions.Update, summary);
        }

        private static bool SameJson<T>(T a, T b) =>
            JsonSerializer.Serialize(a, ContentVersionService.SnapshotOptions) == JsonSerializer.Serialize(b, ContentVersionService.SnapshotOptions);

        private Task<PcBuild?> LoadAsync(int id, CancellationToken ct) =>
            BuildQueries.FindWithGraphAsync(db, b => b.Id == id, ct);

        private static string DefaultTitle(CreateBuildDto input) =>
            input.Translations.First(t => string.Equals(t.Locale, Locales.Default, StringComparison.OrdinalIgnoreCase)).Title;

        /// <summary>
        /// A given date always wins. Today is stamped only on the edit that turns a build Sold, so a build that was
        /// already Sold, including one sold before this field existed, is never given an invented date by an unrelated
        /// edit. The date survives a build leaving Sold, so moving it back does not lose when it was sold. Only Sold
        /// builds are counted.
        /// </summary>
        private static DateOnly? SoldDate(BuildAvailability availability, DateOnly? given, DateOnly? current, bool wasSold)
        {
            if (given != null) return given;
            if (availability == BuildAvailability.Sold && !wasSold) return DateOnly.FromDateTime(DateTime.UtcNow);
            return current;
        }

        private static BuildAvailability ParseAvailability(string value) =>
            Enum.Parse<BuildAvailability>(value, ignoreCase: true);

        private static string? Trimmed(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static void ApplyTranslations(PcBuild build, CreateBuildDto input)
        {
            foreach (var translation in input.Translations)
            {
                build.Translations.Add(new PcBuildTranslation
                {
                    Locale = Locales.Normalize(translation.Locale),
                    Title = translation.Title.Trim(),
                    Summary = Trimmed(translation.Summary),
                    Description = Trimmed(translation.Description)
                });
            }
        }

        private static void ApplyImages(PcBuild build, CreateBuildDto input)
        {
            var order = 0;
            foreach (var imageId in input.ImageIds.Distinct())
                build.Images.Add(new PcBuildImage { ContentImageId = imageId, SortOrder = order++ });
        }

        private static void ApplyComponents(PcBuild build, CreateBuildDto input)
        {
            var order = 0;
            foreach (var component in input.Components.OrderBy(c => c.SortOrder))
            {
                build.Components.Add(new PcBuildComponent
                {
                    ComponentPartId = component.ComponentPartId,
                    ComponentCategoryId = component.ComponentCategoryId,
                    ComponentConditionId = component.ComponentConditionId,
                    Name = string.IsNullOrWhiteSpace(component.Name) ? null : component.Name.Trim(),
                    Details = string.IsNullOrWhiteSpace(component.Details) ? null : component.Details.Trim(),
                    SortOrder = order++,
                    Translations = PartTranslationRules.Normalize(component.Translations)
                        .Select(t => new PcBuildComponentTranslation { Locale = t.Locale, Name = t.Name, Details = t.Details })
                        .ToList()
                });
            }
        }

        private async Task<string> UniqueSlugAsync(string title, int? excludeId, CancellationToken ct)
        {
            var baseSlug = Slugify.Create(title);
            if (string.IsNullOrEmpty(baseSlug)) baseSlug = DefaultSlug;

            var slug = baseSlug;
            var suffix = 2;
            while (await db.PcBuilds.AnyAsync(b => b.Slug == slug && b.Id != excludeId, ct))
            {
                slug = $"{baseSlug}-{suffix}";
                suffix++;
            }
            return slug;
        }

        private static bool IsForeignKeyViolation(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation }) return true;
            }
            return false;
        }

        private static ServiceResult<BuildAdminDto> BuildChanged() => ServiceResult<BuildAdminDto>.Conflicted(BuildChangedMessage);

        private static ServiceResult<BuildAdminDto> ReferenceGone() =>
            ServiceResult<BuildAdminDto>.Failed("An image, part or category the build uses was deleted while it was saved. Reload and try again.");
    }
}
