using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;
using altinnendata_api.Constants;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Shop;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Builds
{
    /// <summary>One suggestion as the admin list shows it.</summary>
    public sealed record BuildSuggestionDto(
        int Id,
        int BuildId,
        string BuildTitle,
        string BuildSlug,
        string ClientName,
        string Reason,
        string Status,
        DateTime CreatedAt,
        DateTime BaseUpdatedAt,
        DateTime? DecidedAt,
        string? OutdatedReason);

    /// <summary>A suggestion with the build as it would be after approval and the build as it is now, in the same shape.</summary>
    public sealed record BuildSuggestionDetailDto(BuildSuggestionDto Suggestion, BuildAdminDto Proposed, BuildAdminDto Current);

    public sealed record BuildSuggestionCountDto(int Pending);

    /// <summary>How an approve or a reject ended.</summary>
    public enum SuggestionOutcome
    {
        Done,
        NotFound,
        Decided,
        Outdated,
        /// <summary>The build was saved at the same moment. Nothing changed and the suggestion is still pending.</summary>
        Busy,
        Invalid,
        Failed
    }

    public sealed record SuggestionResult(
        SuggestionOutcome Outcome,
        BuildSuggestionDto? Suggestion = null,
        string? Message = null,
        IDictionary<string, string[]>? Errors = null);

    /// <summary>
    /// The admin side of <see cref="BuildSuggestion"/>: list, compare, approve and reject. An approval is a normal admin
    /// save through <see cref="BuildService"/> that writes only the fields the suggestion changes onto the build as it
    /// is then, so a change to other fields since does not stop it. See <see cref="BuildSnapshotFields.Outdated"/>.
    /// A suggestion without a base snapshot is checked against the build's <c>UpdatedAt</c> instead. The suggestion is
    /// marked approved in the same transaction as the save, and every other status change is made only while it is
    /// still pending, so two decisions on one suggestion cannot both apply.
    /// </summary>
    public class BuildSuggestionService(ApplicationDbContext db, BuildService builds, TimeProvider time)
    {
        private const string HeldMessage = "Datamaskinen er i en aktiv betaling.";
        private const string ChangedMessage = "Datamaskinen er endret etter at forslaget ble laget.";
        public const string DecidedMessage = "Forslaget er allerede behandlet.";
        public const string BusyMessage = "Datamaskinen ble lagret samtidig. Prøv igjen.";

        public static readonly string[] Statuses =
        [
            BuildSuggestionStatus.Pending, BuildSuggestionStatus.Approved,
            BuildSuggestionStatus.Rejected, BuildSuggestionStatus.Outdated
        ];

        /// <summary>The suggestions with <paramref name="status"/>, or all of them, newest first.</summary>
        public async Task<List<BuildSuggestionDto>> ListAsync(string? status, CancellationToken ct)
        {
            await MarkStaleAsync(null, ct);
            var query = db.BuildSuggestions.AsNoTracking();
            if (status != null) query = query.Where(s => s.Status == status);
            return await Project(query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)).ToListAsync(ct);
        }

        public async Task<int> CountPendingAsync(CancellationToken ct)
        {
            await MarkStaleAsync(null, ct);
            return await db.BuildSuggestions.CountAsync(s => s.Status == BuildSuggestionStatus.Pending, ct);
        }

        public async Task<BuildSuggestionDetailDto?> GetAsync(int id, CancellationToken ct)
        {
            var suggestion = await db.BuildSuggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
            if (suggestion == null) return null;
            if (suggestion.Status == BuildSuggestionStatus.Pending)
            {
                await MarkStaleAsync(suggestion.PcBuildId, ct);
                suggestion = await db.BuildSuggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
                if (suggestion == null) return null;
            }
            var current = await BuildQueries.FindWithGraphAsync(db, b => b.Id == suggestion.PcBuildId, ct);
            if (current == null) return null;

            var proposed = await ProposedAsync(current, Proposed(suggestion, BuildSnapshot.From(current)), ct);
            return new BuildSuggestionDetailDto(ToDto(suggestion, current), proposed, BuildMapping.ToAdmin(current));
        }

        /// <summary>
        /// Marks the pending suggestions that can no longer be approved as outdated: those for a build an order holds,
        /// and those <see cref="BuildSnapshotFields.Outdated"/> rules out against the build as it is now. A suggestion
        /// without a base snapshot is outdated by any save since it was made. Only the suggestions for
        /// <paramref name="buildId"/> are checked when it is given. A suggestion decided meanwhile is left as it is.
        /// </summary>
        public async Task MarkStaleAsync(int? buildId, CancellationToken ct)
        {
            var query = db.BuildSuggestions.AsNoTracking().Where(s => s.Status == BuildSuggestionStatus.Pending);
            if (buildId is { } only) query = query.Where(s => s.PcBuildId == only);
            // Compared here rather than in SQL, which keeps microseconds. The pending set is small.
            var pending = await query
                .Select(s => new
                {
                    s.Id, s.PcBuildId, s.BaseUpdatedAt, s.BaseSnapshot, s.Snapshot, s.PcBuild!.UpdatedAt,
                    Held = s.PcBuild.HeldByOrderId != null
                })
                .ToListAsync(ct);

            // Each build is read once, however many suggestions it has.
            var current = new Dictionary<int, BuildSnapshot?>();
            foreach (var s in pending)
            {
                string? reason;
                if (s.Held) reason = BuildSuggestionOutdatedReason.Held;
                else if (s.BaseSnapshot == null)
                    reason = BuildService.SameMillisecond(s.BaseUpdatedAt, s.UpdatedAt) ? null : BuildSuggestionOutdatedReason.Changed;
                else
                {
                    if (!current.TryGetValue(s.PcBuildId, out var now))
                    {
                        var build = await BuildQueries.FindWithGraphAsync(db, b => b.Id == s.PcBuildId, ct);
                        current[s.PcBuildId] = now = build == null ? null : BuildSnapshot.From(build);
                    }
                    // A build deleted meanwhile takes its suggestions with it.
                    if (now == null) continue;
                    reason = BuildSnapshotFields.Outdated(Parse(s.BaseSnapshot), Parse(s.Snapshot), now)
                        ? BuildSuggestionOutdatedReason.Changed
                        : null;
                }
                if (reason != null) await DecideAsync(s.Id, BuildSuggestionStatus.Outdated, reason, null, ct);
            }
        }

        public async Task<SuggestionResult> ApproveAsync(int id, ClaimsPrincipal admin, CancellationToken ct)
        {
            var userId = admin.GetUserId();
            var suggestion = await db.BuildSuggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
            if (suggestion == null) return new SuggestionResult(SuggestionOutcome.NotFound);
            if (suggestion.Status != BuildSuggestionStatus.Pending) return Decided();

            // The save refuses a held build too, but a hold also moves UpdatedAt, so this gives the clearer reason.
            if (await db.PcBuilds.AnyAsync(b => b.Id == suggestion.PcBuildId && b.HeldByOrderId != null, ct))
                return await MarkOutdatedAsync(id, BuildSuggestionOutdatedReason.Held, userId, ct);

            var snapshot = Snapshot(suggestion);
            var baseline = suggestion.BaseSnapshot is { } json ? Parse(json) : null;
            ServiceResult<BuildAdminDto> result;
            try
            {
                result = await builds.UpdateAsync(suggestion.PcBuildId, loaded =>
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
                    ChangeSource.FromAdmin(admin), BuildWriteRule.NotHeld, $"Godkjent forslag fra {suggestion.ClientName}", ct,
                    claim: c => DecideAsync(id, BuildSuggestionStatus.Approved, null, userId, c));
            }
            catch (OutdatedInLockException)
            {
                db.ChangeTracker.Clear();
                return await MarkOutdatedAsync(id, BuildSuggestionOutdatedReason.Changed, userId, ct);
            }

            if (result.Succeeded) return await DoneAsync(id, ct);
            if (result.NotFound) return new SuggestionResult(SuggestionOutcome.NotFound);
            if (result.Error == BuildService.HeldMessage) return await MarkOutdatedAsync(id, BuildSuggestionOutdatedReason.Held, userId, ct);
            // A conflict is a stale build, or another decision that claimed the suggestion first. A hold placed after
            // the check above also moves UpdatedAt, so the build is read again for the reason.
            if (result.Conflict != null)
            {
                var held = await db.PcBuilds.AnyAsync(b => b.Id == suggestion.PcBuildId && b.HeldByOrderId != null, ct);
                if (held) return await MarkOutdatedAsync(id, BuildSuggestionOutdatedReason.Held, userId, ct);
                // A suggestion with a base snapshot is outdated only by its own fields. A save that ran at the same
                // moment does not make it outdated, so it stays pending and the admin can try again.
                if (baseline != null)
                {
                    db.ChangeTracker.Clear();
                    var build = await BuildQueries.FindWithGraphAsync(db, b => b.Id == suggestion.PcBuildId, ct);
                    if (build == null) return new SuggestionResult(SuggestionOutcome.NotFound);
                    if (!BuildSnapshotFields.Outdated(baseline, snapshot, BuildSnapshot.From(build)))
                    {
                        if (!await db.BuildSuggestions.AnyAsync(s => s.Id == id && s.Status == BuildSuggestionStatus.Pending, ct))
                            return await MissingOrDecidedAsync(id, ct);
                        return new SuggestionResult(SuggestionOutcome.Busy, Message: BusyMessage);
                    }
                }
                return await MarkOutdatedAsync(id, BuildSuggestionOutdatedReason.Changed, userId, ct);
            }
            if (result.ValidationErrors != null)
                return new SuggestionResult(SuggestionOutcome.Invalid, Errors: result.ValidationErrors);
            return new SuggestionResult(SuggestionOutcome.Failed, Message: result.Error ?? "The suggestion could not be approved.");
        }

        public async Task<SuggestionResult> RejectAsync(int id, ClaimsPrincipal admin, CancellationToken ct)
        {
            if (await DecideAsync(id, BuildSuggestionStatus.Rejected, null, admin.GetUserId(), ct)) return await DoneAsync(id, ct);
            return await MissingOrDecidedAsync(id, ct);
        }

        /// <summary>Stops an approval inside the save when the locked build shows the suggestion is outdated.</summary>
        private sealed class OutdatedInLockException : Exception;

        private async Task<SuggestionResult> MarkOutdatedAsync(int id, string reason, string? userId, CancellationToken ct)
        {
            if (!await DecideAsync(id, BuildSuggestionStatus.Outdated, reason, userId, ct)) return await MissingOrDecidedAsync(id, ct);
            return new SuggestionResult(SuggestionOutcome.Outdated,
                Message: reason == BuildSuggestionOutdatedReason.Held ? HeldMessage : ChangedMessage);
        }

        /// <summary>Moves a pending suggestion to <paramref name="status"/>. False when it is gone or no longer pending.</summary>
        private async Task<bool> DecideAsync(int id, string status, string? outdatedReason, string? userId, CancellationToken ct)
        {
            var now = time.GetUtcNow().UtcDateTime;
            return await db.BuildSuggestions
                .Where(s => s.Id == id && s.Status == BuildSuggestionStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, status)
                    .SetProperty(x => x.OutdatedReason, outdatedReason)
                    .SetProperty(x => x.DecidedByUserId, userId)
                    .SetProperty(x => x.DecidedAt, now), ct) == 1;
        }

        private async Task<SuggestionResult> MissingOrDecidedAsync(int id, CancellationToken ct) =>
            await db.BuildSuggestions.AnyAsync(s => s.Id == id, ct) ? Decided() : new SuggestionResult(SuggestionOutcome.NotFound);

        private static SuggestionResult Decided() => new(SuggestionOutcome.Decided, Message: DecidedMessage);

        private async Task<SuggestionResult> DoneAsync(int id, CancellationToken ct)
        {
            var dto = await Project(db.BuildSuggestions.AsNoTracking().Where(s => s.Id == id)).FirstOrDefaultAsync(ct);
            return dto == null ? new SuggestionResult(SuggestionOutcome.NotFound) : new SuggestionResult(SuggestionOutcome.Done, dto);
        }

        private static IQueryable<BuildSuggestionDto> Project(IQueryable<BuildSuggestion> query) =>
            query.Select(s => new BuildSuggestionDto(
                s.Id,
                s.PcBuildId,
                s.PcBuild!.Translations.Where(t => t.Locale == Locales.Default).Select(t => t.Title).FirstOrDefault()
                    ?? s.PcBuild.Translations.OrderBy(t => t.Id).Select(t => t.Title).FirstOrDefault()
                    ?? s.PcBuild.Slug,
                s.PcBuild.Slug,
                s.ClientName,
                s.Reason,
                s.Status,
                s.CreatedAt,
                s.BaseUpdatedAt,
                s.DecidedAt,
                s.OutdatedReason));

        private static BuildSuggestionDto ToDto(BuildSuggestion s, PcBuild build) => new(
            s.Id, s.PcBuildId, BuildMapping.PickTranslation(build, Locales.Default)?.Title ?? build.Slug, build.Slug,
            s.ClientName, s.Reason, s.Status, s.CreatedAt, s.BaseUpdatedAt, s.DecidedAt, s.OutdatedReason);

        private static BuildSnapshot Snapshot(BuildSuggestion suggestion) => Parse(suggestion.Snapshot);

        private static BuildSnapshot Parse(string json) =>
            JsonSerializer.Deserialize<BuildSnapshot>(json, ContentVersionService.SnapshotOptions)!;

        /// <summary>
        /// The build as approval would save it now: <paramref name="current"/> with the fields the suggestion changes.
        /// A suggestion without a base snapshot replaces the whole build.
        /// </summary>
        private static BuildSnapshot Proposed(BuildSuggestion suggestion, BuildSnapshot current)
        {
            var proposed = Snapshot(suggestion);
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

    /// <summary>The admin endpoints for suggestions. The work is in <see cref="BuildSuggestionService"/>.</summary>
    public static class BuildSuggestionEndpoints
    {
        public static async Task<IResult> List(BuildSuggestionService suggestions, CancellationToken ct, string? status = null)
        {
            if (status != null && !BuildSuggestionService.Statuses.Contains(status))
                return TypedResults.Problem($"Unknown status. Use one of: {string.Join(", ", BuildSuggestionService.Statuses)}.",
                    statusCode: StatusCodes.Status400BadRequest);
            return TypedResults.Ok(await suggestions.ListAsync(status, ct));
        }

        public static async Task<IResult> Count(BuildSuggestionService suggestions, CancellationToken ct) =>
            TypedResults.Ok(new BuildSuggestionCountDto(await suggestions.CountPendingAsync(ct)));

        public static async Task<IResult> Get(int id, BuildSuggestionService suggestions, CancellationToken ct) =>
            await suggestions.GetAsync(id, ct) is { } detail ? TypedResults.Ok(detail) : TypedResults.NotFound();

        public static async Task<IResult> Approve(int id, BuildSuggestionService suggestions, ClaimsPrincipal user, CancellationToken ct) =>
            ToHttp(await suggestions.ApproveAsync(id, user, ct));

        public static async Task<IResult> Reject(int id, BuildSuggestionService suggestions, ClaimsPrincipal user, CancellationToken ct) =>
            ToHttp(await suggestions.RejectAsync(id, user, ct));

        private static IResult ToHttp(SuggestionResult result) => result.Outcome switch
        {
            SuggestionOutcome.Done => TypedResults.Ok(result.Suggestion),
            SuggestionOutcome.NotFound => TypedResults.NotFound(),
            SuggestionOutcome.Decided => ShopProblems.Code(StatusCodes.Status409Conflict, "suggestionDecided", result.Message!),
            SuggestionOutcome.Outdated => ShopProblems.Code(StatusCodes.Status409Conflict, "suggestionOutdated", result.Message!),
            SuggestionOutcome.Busy => ShopProblems.Code(StatusCodes.Status409Conflict, "suggestionBusy", result.Message!),
            SuggestionOutcome.Invalid => TypedResults.ValidationProblem(result.Errors!),
            _ => TypedResults.Problem(result.Message, statusCode: StatusCodes.Status400BadRequest)
        };

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/admin/build-suggestions").RequireAuthorization(Policies.Admin);
                group.MapGet("", List);
                group.MapGet("count", Count);
                group.MapGet("{id:int}", Get);
                group.MapPost("{id:int}/approve", Approve);
                group.MapPost("{id:int}/reject", Reject);
            }
        }
    }
}
