using System.ComponentModel.DataAnnotations;

namespace altinnendata_api.Models
{
    /// <summary>
    /// A change an AI assistant proposes for a build, an article or a FAQ item that it may not edit directly. Nothing
    /// changes on the item until an admin approves it. <see cref="Snapshot"/> is the whole item as the assistant
    /// proposed it, in the snapshot shape a version of that type stores. There is no foreign key to the item, since
    /// its table depends on <see cref="EntityType"/>. Deleting the item deletes its suggestions in the same transaction.
    /// </summary>
    public class ContentSuggestion
    {
        public const int MaxReasonLength = 1000;

        public int Id { get; set; }

        /// <summary>The kind of item, one of <c>ContentEntityTypes</c>: build, article or faq.</summary>
        [Required]
        [MaxLength(16)]
        public required string EntityType { get; set; }

        /// <summary>The id of the item in the table <see cref="EntityType"/> names.</summary>
        public int EntityId { get; set; }

        /// <summary>
        /// The item's <c>UpdatedAt</c> the suggestion was made against. A suggestion without <see cref="BaseSnapshot"/>
        /// is applied only if the item still has it.
        /// </summary>
        public DateTime BaseUpdatedAt { get; set; }

        /// <summary>The proposed item as snapshot JSON, the shape a version stores, stored as <c>jsonb</c>.</summary>
        [Required]
        public required string Snapshot { get; set; }

        /// <summary>
        /// The item as it was when the suggestion was made, as snapshot JSON in <c>jsonb</c>. The fields where
        /// <see cref="Snapshot"/> differs from it are the fields the suggestion changes, and approval applies only
        /// those. Null for a build suggestion made before it was stored, which is approved as a whole.
        /// </summary>
        public string? BaseSnapshot { get; set; }

        [Required]
        [MaxLength(MaxReasonLength)]
        public required string Reason { get; set; }

        /// <summary>One of <see cref="ContentSuggestionStatus"/>.</summary>
        [Required]
        [MaxLength(16)]
        public string Status { get; set; } = ContentSuggestionStatus.Pending;

        [MaxLength(450)]
        public string? CreatedByUserId { get; set; }

        [Required]
        [MaxLength(200)]
        public required string ClientName { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [MaxLength(450)]
        public string? DecidedByUserId { get; set; }

        public DateTime? DecidedAt { get; set; }

        /// <summary>Why the suggestion could not be applied, when <see cref="Status"/> is outdated. One of <see cref="ContentSuggestionOutdatedReason"/>.</summary>
        [MaxLength(500)]
        public string? OutdatedReason { get; set; }

        public List<ContentSuggestionImage> Images { get; set; } = [];
    }

    /// <summary>The states of a <see cref="ContentSuggestion"/>.</summary>
    public static class ContentSuggestionStatus
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Rejected = "rejected";
        public const string Outdated = "outdated";
    }

    /// <summary>The codes of <see cref="ContentSuggestion.OutdatedReason"/>. The admin app shows its own text for each.</summary>
    public static class ContentSuggestionOutdatedReason
    {
        /// <summary>An order held the computer in checkout. Builds only.</summary>
        public const string Held = "held";

        /// <summary>A field the suggestion changes was changed after the suggestion was made.</summary>
        public const string Changed = "changed";
    }
}
