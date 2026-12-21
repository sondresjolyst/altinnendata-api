using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>
    /// Suggestions for builds. The snapshots are <see cref="BuildSnapshot"/> JSON, and a suggestion is outdated when
    /// <see cref="BuildSnapshotFields.Outdated"/> says so or an order holds the build. An approval saves through
    /// <see cref="BuildService"/> with only the fields the suggestion changes written onto the build as the save has
    /// locked it.
    /// </summary>
    public sealed class BuildSuggestionTarget(ApplicationDbContext db, BuildService builds) : ISuggestionTarget
    {
        private const string HeldMessage = "Datamaskinen er i en aktiv betaling.";
        private const string ChangedMessage = "Datamaskinen er endret etter at forslaget ble laget.";

        public string EntityType => ContentEntityTypes.Build;

        public string BusyMessage => "Datamaskinen ble lagret samtidig. Prøv igjen.";

        public string OutdatedMessage(string reason) =>
            reason == ContentSuggestionOutdatedReason.Held ? HeldMessage : ChangedMessage;

        public async Task<TargetState?> LoadAsync(int id, CancellationToken ct)
        {
            var build = await BuildQueries.FindWithGraphAsync(db, b => b.Id == id, ct);
            if (build == null) return null;
            return new TargetState(
                build.UpdatedAt,
                BuildMapping.PickTranslation(build, Locales.Default)?.Title ?? build.Slug,
                build.Slug,
                build.HeldByOrderId != null,
                JsonSerializer.Serialize(BuildSnapshot.From(build), ContentVersionService.SnapshotOptions),
                build);
        }

        public async Task<IReadOnlyDictionary<int, SuggestionTitle>> TitlesAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
        {
            var rows = await db.PcBuilds.AsNoTracking()
                .Where(b => ids.Contains(b.Id))
                .Select(b => new
                {
                    b.Id,
                    b.Slug,
                    Title = b.Translations.Where(t => t.Locale == Locales.Default).Select(t => t.Title).FirstOrDefault()
                        ?? b.Translations.OrderBy(t => t.Id).Select(t => t.Title).FirstOrDefault()
                })
                .ToListAsync(ct);
            return rows.ToDictionary(r => r.Id, r => new SuggestionTitle(r.Title ?? r.Slug, r.Slug));
        }

        public string? Outdated(string baseJson, string proposedJson, TargetState current) =>
            BuildSnapshotFields.Outdated(Parse(baseJson), Parse(proposedJson), BuildSnapshot.From(Build(current)))
                ? ContentSuggestionOutdatedReason.Changed
                : null;

        public async Task<object> ProposedAdminAsync(ContentSuggestion suggestion, TargetState current, CancellationToken ct)
        {
            var build = Build(current);
            return await ProposedAsync(build, Proposed(suggestion, BuildSnapshot.From(build)), ct);
        }

        public Task<object> CurrentAdminAsync(TargetState current, CancellationToken ct) =>
            Task.FromResult<object>(BuildMapping.ToAdmin(Build(current)));

        public async Task<ApproveOutcome> ApproveAsync(ContentSuggestion suggestion, ChangeSource source,
            Func<CancellationToken, Task<bool>> claim, CancellationToken ct)
        {
            var buildId = suggestion.EntityId;
            // The save refuses a held build too, but a hold also moves UpdatedAt, so this gives the clearer reason.
            if (await db.PcBuilds.AnyAsync(b => b.Id == buildId && b.HeldByOrderId != null, ct))
                return new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Held);

            var snapshot = Parse(suggestion.Snapshot);
            var baseline = suggestion.BaseSnapshot is { } json ? Parse(json) : null;
            ServiceResult<BuildAdminDto> result;
            try
            {
                result = await builds.UpdateAsync(buildId, loaded =>
                    {
                        if (baseline == null) return snapshot.ToInput();
                        // The build as the save has locked and loaded it. An outdated suggestion stops the save here,
                        // before anything is written, and the transaction rolls back.
                        var current = BuildSnapshot.From(loaded);
                        if (BuildSnapshotFields.Outdated(baseline, snapshot, current)) throw new OutdatedInLockException();
                        return BuildSnapshotFields.Apply(current, snapshot, BuildSnapshotFields.Changed(baseline, snapshot)).ToInput();
                    },
                    // A suggestion with a base snapshot is checked field by field above, not by the build's save time.
                    baseline == null ? suggestion.BaseUpdatedAt : null,
                    source, BuildWriteRule.NotHeld, $"Godkjent forslag fra {suggestion.ClientName}", ct,
                    claim: claim);
            }
            catch (OutdatedInLockException)
            {
                db.ChangeTracker.Clear();
                return new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Changed);
            }

            if (result.Succeeded) return new ApproveOutcome.Applied();
            if (result.NotFound) return new ApproveOutcome.Gone();
            if (result.Error == BuildService.HeldMessage) return new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Held);
            // A conflict is a stale build, or another decision that claimed the suggestion first. A hold placed after
            // the check above also moves UpdatedAt, so the build is read again for the reason.
            if (result.Conflict != null)
            {
                if (await db.PcBuilds.AnyAsync(b => b.Id == buildId && b.HeldByOrderId != null, ct))
                    return new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Held);
                // A suggestion with a base snapshot is outdated only by its own fields. A save that ran at the same
                // moment does not make it outdated, so it stays pending and the admin can try again.
                if (baseline != null)
                {
                    db.ChangeTracker.Clear();
                    var build = await BuildQueries.FindWithGraphAsync(db, b => b.Id == buildId, ct);
                    if (build == null) return new ApproveOutcome.Gone();
                    if (!BuildSnapshotFields.Outdated(baseline, snapshot, BuildSnapshot.From(build))) return new ApproveOutcome.Busy();
                }
                return new ApproveOutcome.Outdated(ContentSuggestionOutdatedReason.Changed);
            }
            if (result.ValidationErrors != null) return new ApproveOutcome.Invalid(result.ValidationErrors);
            return new ApproveOutcome.Failed(result.Error ?? "The suggestion could not be approved.");
        }

        /// <summary>Stops an approval inside the save when the locked build shows the suggestion is outdated.</summary>
        private sealed class OutdatedInLockException : Exception;

        private static PcBuild Build(TargetState state) => (PcBuild)state.Entity;

        private static BuildSnapshot Parse(string json) =>
            JsonSerializer.Deserialize<BuildSnapshot>(json, ContentVersionService.SnapshotOptions)!;

        /// <summary>
        /// The build as approval would save it now: <paramref name="current"/> with the fields the suggestion changes.
        /// A suggestion without a base snapshot replaces the whole build.
        /// </summary>
        private static BuildSnapshot Proposed(ContentSuggestion suggestion, BuildSnapshot current)
        {
            var proposed = Parse(suggestion.Snapshot);
            if (suggestion.BaseSnapshot is not { } json) return proposed;
            return BuildSnapshotFields.Apply(current, proposed, BuildSnapshotFields.Changed(Parse(json), proposed));
        }

        /// <summary>
        /// The build as approval would save it, mapped like a saved build so the admin page can compare field by field.
        /// The class, conditions, catalog parts and categories are read from the database for their names. The id,
        /// slug and dates are the current build's.
        /// </summary>
        private async Task<BuildAdminDto> ProposedAsync(PcBuild current, BuildSnapshot s, CancellationToken ct)
        {
            var partIds = s.Components.Where(c => c.ComponentPartId != null).Select(c => c.ComponentPartId!.Value).Distinct().ToList();
            var categoryIds = s.Components.Where(c => c.ComponentCategoryId != null).Select(c => c.ComponentCategoryId!.Value).Distinct().ToList();
            var conditionIds = s.Components.Where(c => c.ComponentConditionId != null).Select(c => c.ComponentConditionId!.Value).Distinct().ToList();

            var buildClass = s.BuildClassId is { } classId
                ? await db.BuildClasses.AsNoTracking().Include(c => c.Translations.OrderBy(t => t.Id)).FirstOrDefaultAsync(c => c.Id == classId, ct)
                : null;
            var parts = await db.ComponentParts.AsNoTracking()
                .Include(p => p.Manufacturer)
                .Include(p => p.Translations.OrderBy(t => t.Id))
                .Include(p => p.Category).ThenInclude(c => c!.Translations.OrderBy(t => t.Id))
                .AsSplitQuery()
                .Where(p => partIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct);
            var categories = await db.ComponentCategories.AsNoTracking()
                .Include(c => c.Translations.OrderBy(t => t.Id))
                .Where(c => categoryIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, ct);
            var conditions = await db.ComponentConditions.AsNoTracking()
                .Include(c => c.Translations.OrderBy(t => t.Id))
                .Where(c => conditionIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, ct);

            var build = new PcBuild
            {
                Id = current.Id,
                Slug = current.Slug,
                Category = s.Category,
                Availability = Enum.TryParse<BuildAvailability>(s.Availability, ignoreCase: true, out var availability)
                    ? availability
                    : current.Availability,
                BuildClassId = s.BuildClassId,
                BuildClass = buildClass,
                PriceNok = s.PriceNok,
                BuiltOn = s.BuiltOn,
                SoldOn = s.SoldOn,
                FinnUrl = s.FinnUrl,
                Published = s.Published,
                SortOrder = s.SortOrder,
                CreatedAt = current.CreatedAt,
                UpdatedAt = current.UpdatedAt,
                Translations = s.Translations
                    .Select(t => new PcBuildTranslation { Locale = t.Locale, Title = t.Title, Summary = t.Summary, Description = t.Description })
                    .ToList(),
                Components = s.Components
                    .Select(c => new PcBuildComponent
                    {
                        ComponentPartId = c.ComponentPartId,
                        ComponentPart = c.ComponentPartId is { } partId ? parts.GetValueOrDefault(partId) : null,
                        ComponentCategoryId = c.ComponentCategoryId,
                        ComponentCategory = c.ComponentCategoryId is { } categoryId ? categories.GetValueOrDefault(categoryId) : null,
                        ComponentConditionId = c.ComponentConditionId,
                        Condition = c.ComponentConditionId is { } conditionId ? conditions.GetValueOrDefault(conditionId) : null,
                        Name = c.Name,
                        Details = c.Details,
                        SortOrder = c.SortOrder,
                        Translations = c.Translations
                            .Select(t => new PcBuildComponentTranslation { Locale = t.Locale, Name = t.Name, Details = t.Details })
                            .ToList()
                    })
                    .ToList(),
                Images = s.ImageIds.Select((imageId, i) => new PcBuildImage { ContentImageId = imageId, SortOrder = i }).ToList()
            };
            return BuildMapping.ToAdmin(build);
        }
    }
}
