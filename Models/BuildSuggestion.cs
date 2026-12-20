using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace altinnendata_api.Models
{
    /// <summary>
    /// A change an AI assistant proposes for a build that is not a draft. Nothing changes on the build until an admin
    /// approves it. <see cref="Snapshot"/> is the whole build as the assistant proposed it.
    /// </summary>
    public class BuildSuggestion
    {
        public const int MaxReasonLength = 1000;

        public int Id { get; set; }

        public int PcBuildId { get; set; }

        [ForeignKey(nameof(PcBuildId))]
        public PcBuild? PcBuild { get; set; }

        /// <summary>
        /// The build's <c>UpdatedAt</c> the suggestion was made against. A suggestion without <see cref="BaseSnapshot"/>
        /// is applied only if the build still has it.
        /// </summary>
        public DateTime BaseUpdatedAt { get; set; }

        /// <summary>The proposed build as <c>BuildSnapshot</c> JSON, the shape a version stores, stored as <c>jsonb</c>.</summary>
        [Required]
        public required string Snapshot { get; set; }

        /// <summary>
        /// The build as it was when the suggestion was made, as <c>BuildSnapshot</c> JSON in <c>jsonb</c>. The fields
        /// where <see cref="Snapshot"/> differs from it are the fields the suggestion changes, and approval applies only
        /// those. Null for a suggestion made before it was stored, which is approved as a whole.
        /// </summary>
        public string? BaseSnapshot { get; set; }

        [Required]
        [MaxLength(MaxReasonLength)]
        public required string Reason { get; set; }

        /// <summary>One of <see cref="BuildSuggestionStatus"/>.</summary>
        [Required]
        [MaxLength(16)]
        public string Status { get; set; } = BuildSuggestionStatus.Pending;

        [MaxLength(450)]
        public string? CreatedByUserId { get; set; }

        [Required]
        [MaxLength(200)]
        public required string ClientName { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [MaxLength(450)]
        public string? DecidedByUserId { get; set; }

        public DateTime? DecidedAt { get; set; }

        /// <summary>Why the suggestion could not be applied, when <see cref="Status"/> is outdated. One of <see cref="BuildSuggestionOutdatedReason"/>.</summary>
        [MaxLength(500)]
        public string? OutdatedReason { get; set; }

        public List<BuildSuggestionImage> Images { get; set; } = [];
    }

    /// <summary>The states of a <see cref="BuildSuggestion"/>.</summary>
    public static class BuildSuggestionStatus
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Rejected = "rejected";
        public const string Outdated = "outdated";
    }

    /// <summary>The codes of <see cref="BuildSuggestion.OutdatedReason"/>. The admin app shows its own text for each.</summary>
    public static class BuildSuggestionOutdatedReason
    {
        /// <summary>An order held the computer in checkout.</summary>
        public const string Held = "held";

        /// <summary>The computer changed after the suggestion was made.</summary>
        public const string Changed = "changed";
    }
}
