using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>One suggestion as the admin list shows it.</summary>
    public sealed record SuggestionDto(
        int Id,
        string EntityType,
        int EntityId,
        string Title,
        string SlugOrAnchor,
        string ClientName,
        string Reason,
        DateTime CreatedAt,
        string Status,
        string? OutdatedReason,
        DateTime? DecidedAt);

    /// <summary>
    /// A suggestion with the item as it would be after approval and the item as it is now, both in the admin editor's
    /// shape for <see cref="EntityType"/>.
    /// </summary>
    public sealed record SuggestionDetailDto(SuggestionDto Suggestion, string EntityType, object Proposed, object Current);

    public sealed record SuggestionCountDto(int Pending);

    /// <summary>How an approve or a reject ended.</summary>
    public enum SuggestionOutcome
    {
        Done,
        NotFound,
        Decided,
        Outdated,
        /// <summary>The item was saved at the same moment. Nothing changed and the suggestion is still pending.</summary>
        Busy,
        Invalid,
        Failed
    }

    public sealed record SuggestionResult(
        SuggestionOutcome Outcome,
        SuggestionDto? Suggestion = null,
        string? Message = null,
        IDictionary<string, string[]>? Errors = null);

    /// <summary>How <see cref="SuggestionService.CreateAsync"/> ended.</summary>
    public enum SuggestionCreateOutcome
    {
        Created,
        /// <summary>The item is gone.</summary>
        NotFound,
        /// <summary>The item was saved after the base the suggestion was made against.</summary>
        Changed,
        /// <summary>The item already has <see cref="SuggestionService.MaxPendingPerItem"/> pending suggestions.</summary>
        TooMany,
        /// <summary>The proposal is the same as the base.</summary>
        NothingChanged
    }

    public sealed record SuggestionCreateResult(SuggestionCreateOutcome Outcome, ContentSuggestion? Suggestion = null);

    /// <summary>
    /// Suggestions for every kind of item in one table: create, list, compare, approve and reject. What depends on the
    /// kind of item is in its <see cref="ISuggestionTarget"/>. An approval is a normal admin save through the target
    /// that writes only the fields the suggestion changes onto the item as it is then, so a change to other fields
    /// since does not stop it. A suggestion without a base snapshot is checked against the item's <c>UpdatedAt</c>
    /// instead. The suggestion is marked approved in the same transaction as the save, and every other status change
    /// is made only while it is still pending, so two decisions on one suggestion cannot both apply.
    /// </summary>
    public class SuggestionService(ApplicationDbContext db, IEnumerable<ISuggestionTarget> targets, TimeProvider time)
    {
        public const string DecidedMessage = "Forslaget er allerede behandlet.";

        /// <summary>The most pending suggestions one item can have.</summary>
        public const int MaxPendingPerItem = 10;

        public static readonly string[] Statuses =
        [
            ContentSuggestionStatus.Pending, ContentSuggestionStatus.Approved,
            ContentSuggestionStatus.Rejected, ContentSuggestionStatus.Outdated
        ];

        /// <summary>The kinds of item a suggestion can be for.</summary>
        public static readonly string[] Types = [ContentEntityTypes.Build, ContentEntityTypes.Article, ContentEntityTypes.Faq];

        public static readonly string UnknownTypeMessage = $"Unknown type. Use one of: {string.Join(", ", Types)}.";

        private readonly Dictionary<string, ISuggestionTarget> _targets =
            targets.ToDictionary(t => t.EntityType, StringComparer.Ordinal);

        /// <summary>The suggestions with <paramref name="status"/> for items of <paramref name="type"/>, or all of them, newest first.</summary>
        public async Task<List<SuggestionDto>> ListAsync(string? status, string? type, CancellationToken ct)
        {
            await MarkStaleAsync(type, null, ct);
            var query = Filter(type, null);
            if (status != null) query = query.Where(s => s.Status == status);
            return await ToDtosAsync(await Rows(query).ToListAsync(ct), ct);
        }

        /// <summary>One page of the suggestions for <paramref name="type"/> and <paramref name="entityId"/>, each when given, newest first.</summary>
        public async Task<(int Total, List<SuggestionDto> Items)> PageAsync(
            string? type, int? entityId, int offset, int limit, CancellationToken ct)
        {
            await MarkStaleAsync(type, entityId, ct);
            var query = Filter(type, entityId);
            var total = await query.CountAsync(ct);
            var rows = await Rows(query).Skip(offset).Take(limit).ToListAsync(ct);
            return (total, await ToDtosAsync(rows, ct));
        }

        public async Task<int> CountPendingAsync(CancellationToken ct)
        {
            await MarkStaleAsync(null, null, ct);
            return await db.ContentSuggestions.CountAsync(s => s.Status == ContentSuggestionStatus.Pending, ct);
        }

        /// <summary>The number of pending suggestions for one item, after the outdated ones are marked.</summary>
        public async Task<int> CountPendingAsync(string entityType, int entityId, CancellationToken ct)
        {
            await MarkStaleAsync(entityType, entityId, ct);
            return await db.ContentSuggestions.CountAsync(
                s => s.EntityType == entityType && s.EntityId == entityId && s.Status == ContentSuggestionStatus.Pending, ct);
        }

        public async Task<SuggestionDetailDto?> GetAsync(int id, CancellationToken ct)
        {
            var suggestion = await db.ContentSuggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
            if (suggestion == null || Target(suggestion.EntityType) is not { } target) return null;
            if (suggestion.Status == ContentSuggestionStatus.Pending)
            {
                await MarkStaleAsync(suggestion.EntityType, suggestion.EntityId, ct);
                suggestion = await db.ContentSuggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
                if (suggestion == null) return null;
            }
            var current = await target.LoadAsync(suggestion.EntityId, ct);
            if (current == null) return null;

            var proposed = await target.ProposedAdminAsync(suggestion, current, ct);
            return new SuggestionDetailDto(ToDto(suggestion, new SuggestionTitle(current.Title, current.SlugOrAnchor)),
                suggestion.EntityType, proposed, await target.CurrentAdminAsync(current, ct));
        }

        /// <summary>
        /// Marks the pending suggestions that can no longer be approved as outdated: those for an item an order holds,
        /// those for an item that is gone, and those the target's <see cref="ISuggestionTarget.Outdated"/> rules out
        /// against the item as it is now. A suggestion without a base snapshot is outdated by any save since it was
        /// made. Only the suggestions for <paramref name="entityType"/> and <paramref name="entityId"/> are checked,
        /// each when given. A suggestion decided meanwhile is left as it is.
        /// </summary>
        public async Task MarkStaleAsync(string? entityType, int? entityId, CancellationToken ct)
        {
            // Compared here rather than in SQL, which keeps microseconds. The pending set is small.
            var pending = await Filter(entityType, entityId)
                .Where(s => s.Status == ContentSuggestionStatus.Pending)
                .Select(s => new { s.Id, s.EntityType, s.EntityId, s.BaseUpdatedAt, s.BaseSnapshot, s.Snapshot })
                .ToListAsync(ct);

            // Each item is read once, however many suggestions it has.
            var current = new Dictionary<(string, int), TargetState?>();
            foreach (var s in pending)
            {
                if (Target(s.EntityType) is not { } target) continue;
                if (!current.TryGetValue((s.EntityType, s.EntityId), out var now))
                    current[(s.EntityType, s.EntityId)] = now = await target.LoadAsync(s.EntityId, ct);

                string? reason;
                // The item's delete removes its suggestions. One stored while the delete ran is left behind, and
                // can never be approved.
                if (now == null) reason = ContentSuggestionOutdatedReason.Changed;
                else if (now.IsHeld) reason = ContentSuggestionOutdatedReason.Held;
                else if (s.BaseSnapshot == null)
                    reason = BuildService.SameMillisecond(s.BaseUpdatedAt, now.UpdatedAt) ? null : ContentSuggestionOutdatedReason.Changed;
                else reason = target.Outdated(s.BaseSnapshot, s.Snapshot, now);
                if (reason != null) await DecideAsync(s.Id, ContentSuggestionStatus.Outdated, reason, null, ct);
            }
        }

        /// <summary>
        /// Stores a pending suggestion for an item that the caller read at <paramref name="baseUpdatedAt"/> as
        /// <paramref name="baseJson"/> and proposes as <paramref name="proposedJson"/>, both snapshot JSON of the
        /// target's type. Refused when the item has changed since, when it already has
        /// <see cref="MaxPendingPerItem"/> pending suggestions (outdated ones do not count), or when the proposal
        /// changes nothing. The caller checks the reason and the proposal's own rules first.
        /// </summary>
        public async Task<SuggestionCreateResult> CreateAsync(string entityType, int entityId, DateTime baseUpdatedAt,
            string baseJson, string proposedJson, IEnumerable<string> imageIds, string reason, ChangeSource source,
            CancellationToken ct)
        {
            var target = Target(entityType) ?? throw new ArgumentException($"No suggestion target for {entityType}.", nameof(entityType));
            var current = await target.LoadAsync(entityId, ct);
            if (current == null) return new SuggestionCreateResult(SuggestionCreateOutcome.NotFound);
            if (!BuildService.SameMillisecond(baseUpdatedAt, current.UpdatedAt))
                return new SuggestionCreateResult(SuggestionCreateOutcome.Changed);
            if (await CountPendingAsync(entityType, entityId, ct) >= MaxPendingPerItem)
                return new SuggestionCreateResult(SuggestionCreateOutcome.TooMany);
            if (ChangesNothing(baseJson, proposedJson)) return new SuggestionCreateResult(SuggestionCreateOutcome.NothingChanged);

            var suggestion = new ContentSuggestion
            {
                EntityType = entityType,
                EntityId = entityId,
                BaseUpdatedAt = baseUpdatedAt,
                Snapshot = proposedJson,
                BaseSnapshot = baseJson,
                Reason = reason,
                Status = ContentSuggestionStatus.Pending,
                CreatedByUserId = source.UserId,
                ClientName = source.ClientName ?? "MCP client",
                CreatedAt = time.GetUtcNow().UtcDateTime,
                Images = imageIds.Distinct(StringComparer.Ordinal)
                    .Select(imageId => new ContentSuggestionImage { ContentImageId = imageId }).ToList(),
            };
            db.ContentSuggestions.Add(suggestion);
            await db.SaveChangesAsync(ct);
            return new SuggestionCreateResult(SuggestionCreateOutcome.Created, suggestion);
        }

        /// <summary>True when a proposal is the same as its base. Both are serialized the same way, so the text is compared.</summary>
        public static bool ChangesNothing(string baseJson, string proposedJson) => string.Equals(baseJson, proposedJson, StringComparison.Ordinal);

        /// <summary>
        /// Deletes the suggestions for one item and returns the images they held, for the orphan cleanup once the
        /// transaction commits. Call it inside the item's delete transaction.
        /// </summary>
        public static async Task<IReadOnlyList<string>> DeleteForAsync(
            ApplicationDbContext db, string entityType, int entityId, CancellationToken ct)
        {
            var imageIds = await db.ContentSuggestionImages
                .Where(i => i.ContentSuggestion!.EntityType == entityType && i.ContentSuggestion.EntityId == entityId)
                .Select(i => i.ContentImageId)
                .Distinct()
                .ToListAsync(ct);
            var suggestions = db.ContentSuggestions.Where(s => s.EntityType == entityType && s.EntityId == entityId);
            if (db.Database.IsRelational())
            {
                // The image rows go with each suggestion through the cascade.
                await suggestions.ExecuteDeleteAsync(ct);
            }
            else
            {
                // A provider without bulk deletes, such as the in-memory test database, removes them on the caller's save.
                db.ContentSuggestions.RemoveRange(await suggestions.Include(s => s.Images).ToListAsync(ct));
            }
            return imageIds;
        }

        public async Task<SuggestionResult> ApproveAsync(int id, ClaimsPrincipal admin, CancellationToken ct)
        {
            var userId = admin.GetUserId();
            var suggestion = await db.ContentSuggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
            if (suggestion == null || Target(suggestion.EntityType) is not { } target) return new SuggestionResult(SuggestionOutcome.NotFound);
            if (suggestion.Status != ContentSuggestionStatus.Pending) return Decided();

            var outcome = await target.ApproveAsync(suggestion, ChangeSource.FromAdmin(admin),
                c => DecideAsync(id, ContentSuggestionStatus.Approved, null, userId, c), ct);
            switch (outcome)
            {
                case ApproveOutcome.Applied:
                    return await DoneAsync(id, ct);
                case ApproveOutcome.Gone:
                    return new SuggestionResult(SuggestionOutcome.NotFound);
                case ApproveOutcome.Outdated outdated:
                    if (!await DecideAsync(id, ContentSuggestionStatus.Outdated, outdated.Reason, userId, ct)) return await MissingOrDecidedAsync(id, ct);
                    return new SuggestionResult(SuggestionOutcome.Outdated, Message: target.OutdatedMessage(outdated.Reason));
                case ApproveOutcome.Busy:
                    if (!await db.ContentSuggestions.AnyAsync(s => s.Id == id && s.Status == ContentSuggestionStatus.Pending, ct))
                        return await MissingOrDecidedAsync(id, ct);
                    return new SuggestionResult(SuggestionOutcome.Busy, Message: target.BusyMessage);
                case ApproveOutcome.Invalid invalid:
                    return new SuggestionResult(SuggestionOutcome.Invalid, Errors: invalid.Errors);
                case ApproveOutcome.Failed failed:
                    return new SuggestionResult(SuggestionOutcome.Failed, Message: failed.Message);
                default:
                    throw new InvalidOperationException($"Unknown approve outcome {outcome}.");
            }
        }

        public async Task<SuggestionResult> RejectAsync(int id, ClaimsPrincipal admin, CancellationToken ct)
        {
            if (await DecideAsync(id, ContentSuggestionStatus.Rejected, null, admin.GetUserId(), ct)) return await DoneAsync(id, ct);
            return await MissingOrDecidedAsync(id, ct);
        }

        private ISuggestionTarget? Target(string entityType) => _targets.GetValueOrDefault(entityType);

        private IQueryable<ContentSuggestion> Filter(string? entityType, int? entityId)
        {
            var query = db.ContentSuggestions.AsNoTracking();
            if (entityType != null) query = query.Where(s => s.EntityType == entityType);
            if (entityId is { } only) query = query.Where(s => s.EntityId == only);
            return query;
        }

        /// <summary>Moves a pending suggestion to <paramref name="status"/>. False when it is gone or no longer pending.</summary>
        private async Task<bool> DecideAsync(int id, string status, string? outdatedReason, string? userId, CancellationToken ct)
        {
            var now = time.GetUtcNow().UtcDateTime;
            return await db.ContentSuggestions
                .Where(s => s.Id == id && s.Status == ContentSuggestionStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, status)
                    .SetProperty(x => x.OutdatedReason, outdatedReason)
                    .SetProperty(x => x.DecidedByUserId, userId)
                    .SetProperty(x => x.DecidedAt, now), ct) == 1;
        }

        private async Task<SuggestionResult> MissingOrDecidedAsync(int id, CancellationToken ct) =>
            await db.ContentSuggestions.AnyAsync(s => s.Id == id, ct) ? Decided() : new SuggestionResult(SuggestionOutcome.NotFound);

        private static SuggestionResult Decided() => new(SuggestionOutcome.Decided, Message: DecidedMessage);

        private async Task<SuggestionResult> DoneAsync(int id, CancellationToken ct)
        {
            var rows = await Rows(db.ContentSuggestions.AsNoTracking().Where(s => s.Id == id)).ToListAsync(ct);
            return rows.Count == 0
                ? new SuggestionResult(SuggestionOutcome.NotFound)
                : new SuggestionResult(SuggestionOutcome.Done, (await ToDtosAsync(rows, ct))[0]);
        }

        /// <summary>The list columns of a suggestion, without its snapshots.</summary>
        private sealed record Row(
            int Id, string EntityType, int EntityId, string ClientName, string Reason, DateTime CreatedAt,
            string Status, string? OutdatedReason, DateTime? DecidedAt);

        private static IQueryable<Row> Rows(IQueryable<ContentSuggestion> query) =>
            query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)
                .Select(s => new Row(s.Id, s.EntityType, s.EntityId, s.ClientName, s.Reason, s.CreatedAt, s.Status,
                    s.OutdatedReason, s.DecidedAt));

        /// <summary>The rows with each item's title, read once per kind of item.</summary>
        private async Task<List<SuggestionDto>> ToDtosAsync(List<Row> rows, CancellationToken ct)
        {
            var titles = new Dictionary<string, IReadOnlyDictionary<int, SuggestionTitle>>(StringComparer.Ordinal);
            foreach (var group in rows.GroupBy(r => r.EntityType))
                if (Target(group.Key) is { } target)
                    titles[group.Key] = await target.TitlesAsync(group.Select(r => r.EntityId).Distinct().ToList(), ct);

            return rows.Select(r =>
            {
                // An item deleted meanwhile has no title. Its suggestions go with it.
                var title = titles.GetValueOrDefault(r.EntityType)?.GetValueOrDefault(r.EntityId) ?? new SuggestionTitle("", "");
                return new SuggestionDto(r.Id, r.EntityType, r.EntityId, title.Title, title.SlugOrAnchor, r.ClientName,
                    r.Reason, r.CreatedAt, r.Status, r.OutdatedReason, r.DecidedAt);
            }).ToList();
        }

        private static SuggestionDto ToDto(ContentSuggestion s, SuggestionTitle title) => new(
            s.Id, s.EntityType, s.EntityId, title.Title, title.SlugOrAnchor, s.ClientName, s.Reason, s.CreatedAt,
            s.Status, s.OutdatedReason, s.DecidedAt);
    }
}
