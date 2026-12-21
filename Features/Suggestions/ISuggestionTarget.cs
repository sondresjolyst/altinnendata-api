using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>
    /// One kind of item suggestions can be made for: builds, articles or FAQ items. <see cref="SuggestionService"/>
    /// owns the table, the statuses and the shared rules, and asks the target for everything that depends on the
    /// item: how to read it, when a suggestion is outdated, how to show it and how to save an approval. Register each
    /// target in DI as <see cref="ISuggestionTarget"/>. The service picks one by <see cref="EntityType"/>.
    /// </summary>
    public interface ISuggestionTarget
    {
        /// <summary>The kind of item, one of <c>ContentEntityTypes</c>. Stored in <see cref="ContentSuggestion.EntityType"/>.</summary>
        string EntityType { get; }

        /// <summary>The item as it is now, or null when it is gone. Read without tracking.</summary>
        Task<TargetState?> LoadAsync(int id, CancellationToken ct);

        /// <summary>The title and slug or anchor of each item in <paramref name="ids"/> that still exists, for lists.</summary>
        Task<IReadOnlyDictionary<int, SuggestionTitle>> TitlesAsync(IReadOnlyCollection<int> ids, CancellationToken ct);

        /// <summary>
        /// The <see cref="ContentSuggestionOutdatedReason"/> that rules out a suggestion with base snapshot
        /// <paramref name="baseJson"/> and proposal <paramref name="proposedJson"/> against <paramref name="current"/>,
        /// or null when it can still be approved. The service checks <see cref="TargetState.IsHeld"/> and suggestions
        /// without a base snapshot itself. A pure check, safe to run again.
        /// </summary>
        string? Outdated(string baseJson, string proposedJson, TargetState current);

        /// <summary>The item as approval would save it now, in the admin editor's shape, so the page can compare it with <see cref="CurrentAdminAsync"/>.</summary>
        Task<object> ProposedAdminAsync(ContentSuggestion suggestion, TargetState current, CancellationToken ct);

        /// <summary>The item as it is now, in the admin editor's shape.</summary>
        Task<object> CurrentAdminAsync(TargetState current, CancellationToken ct);

        /// <summary>
        /// Saves the pending <paramref name="suggestion"/> as a normal admin save by <paramref name="source"/>, with
        /// summary "Godkjent forslag fra {ClientName}". <paramref name="claim"/> marks the suggestion approved and
        /// must run inside the save's transaction, after the item is written: when it returns false the save rolls
        /// back and the outcome is <see cref="ApproveOutcome.Busy"/> or <see cref="ApproveOutcome.Outdated"/>. Nothing
        /// is written for any outcome but <see cref="ApproveOutcome.Applied"/>. The service records the status for
        /// the other outcomes.
        /// </summary>
        Task<ApproveOutcome> ApproveAsync(ContentSuggestion suggestion, ChangeSource source,
            Func<CancellationToken, Task<bool>> claim, CancellationToken ct);

        /// <summary>The admin message for a suggestion that went outdated for <paramref name="reason"/>.</summary>
        string OutdatedMessage(string reason);

        /// <summary>The admin message when the item was saved at the same moment and the suggestion is still pending.</summary>
        string BusyMessage { get; }
    }

    /// <summary>
    /// An item as a suggestion target sees it now. <see cref="SnapshotJson"/> is the item in the snapshot shape a
    /// version stores, serialized with <c>ContentVersionService.SnapshotOptions</c>. <see cref="Entity"/> is the
    /// loaded item for the target's own use, such as a <c>PcBuild</c> with its graph.
    /// </summary>
    public sealed record TargetState(
        DateTime UpdatedAt,
        string Title,
        string SlugOrAnchor,
        bool IsHeld,
        string SnapshotJson,
        object Entity);

    /// <summary>The name of an item in a suggestion list.</summary>
    public sealed record SuggestionTitle(string Title, string SlugOrAnchor);

    /// <summary>How <see cref="ISuggestionTarget.ApproveAsync"/> ended.</summary>
    public abstract record ApproveOutcome
    {
        /// <summary>The item was saved and the suggestion claimed as approved, in one transaction.</summary>
        public sealed record Applied : ApproveOutcome;

        /// <summary>Nothing was saved. The suggestion can never be approved, for <paramref name="Reason"/>, a <see cref="ContentSuggestionOutdatedReason"/>.</summary>
        public sealed record Outdated(string Reason) : ApproveOutcome;

        /// <summary>Nothing was saved. The item as proposed fails validation. The suggestion stays pending.</summary>
        public sealed record Invalid(IDictionary<string, string[]> Errors) : ApproveOutcome;

        /// <summary>
        /// Nothing was saved. Another save or another decision ran at the same moment. The service answers busy when
        /// the suggestion is still pending, and decided otherwise.
        /// </summary>
        public sealed record Busy : ApproveOutcome;

        /// <summary>Nothing was saved. The item is gone.</summary>
        public sealed record Gone : ApproveOutcome;

        /// <summary>Nothing was saved, for a reason the other outcomes do not cover. The suggestion stays pending.</summary>
        public sealed record Failed(string Message) : ApproveOutcome;
    }
}
