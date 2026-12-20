using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Models
{
    /// <summary>A stored snapshot of an article or FAQ item, taken before a change so the admin can restore it.</summary>
    public class ContentVersion
    {
        public long Id { get; set; }

        /// <summary><c>article</c> or <c>faq</c>.</summary>
        [Required]
        [MaxLength(16)]
        public required string EntityType { get; set; }

        public int EntityId { get; set; }

        /// <summary>Counts up from 1 per item.</summary>
        public int Number { get; set; }

        /// <summary><c>create</c>, <c>update</c>, <c>publish</c>, <c>unpublish</c> or <c>restore</c>.</summary>
        [Required]
        [MaxLength(16)]
        public required string Action { get; set; }

        /// <summary><c>admin</c> or <c>mcp</c>.</summary>
        [Required]
        [MaxLength(16)]
        public required string Source { get; set; }

        [MaxLength(450)]
        public string? UserId { get; set; }

        [MaxLength(200)]
        public string? ClientName { get; set; }

        public DateTime CreatedAt { get; set; }

        [Required]
        [MaxLength(500)]
        public string Summary { get; set; } = "";

        /// <summary>The item as JSON, stored as <c>jsonb</c>.</summary>
        [Required]
        public required string Snapshot { get; set; }

        public List<ContentVersionImage> Images { get; set; } = [];
    }

    /// <summary>An image a version refers to. The row keeps the image from being cleaned up as an orphan.</summary>
    public class ContentVersionImage
    {
        public long ContentVersionId { get; set; }

        [ForeignKey(nameof(ContentVersionId))]
        public ContentVersion? ContentVersion { get; set; }

        [Required]
        [MaxLength(32)]
        public required string ContentImageId { get; set; }

        [ForeignKey(nameof(ContentImageId))]
        public ContentImage? ContentImage { get; set; }
    }
}
