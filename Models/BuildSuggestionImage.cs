using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Models
{
    /// <summary>An image a suggestion uses. The row keeps the image from being cleaned up as an orphan while the suggestion is kept.</summary>
    public class BuildSuggestionImage
    {
        public int BuildSuggestionId { get; set; }

        [ForeignKey(nameof(BuildSuggestionId))]
        public BuildSuggestion? BuildSuggestion { get; set; }

        [Required]
        [MaxLength(32)]
        public required string ContentImageId { get; set; }

        [ForeignKey(nameof(ContentImageId))]
        public ContentImage? ContentImage { get; set; }
    }
}
