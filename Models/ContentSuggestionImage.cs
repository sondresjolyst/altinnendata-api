using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Models
{
    /// <summary>An image a suggestion uses. The row keeps the image from being cleaned up as an orphan while the suggestion is kept.</summary>
    public class ContentSuggestionImage
    {
        public int ContentSuggestionId { get; set; }

        [ForeignKey(nameof(ContentSuggestionId))]
        public ContentSuggestion? ContentSuggestion { get; set; }

        [Required]
        [MaxLength(32)]
        public required string ContentImageId { get; set; }

        [ForeignKey(nameof(ContentImageId))]
        public ContentImage? ContentImage { get; set; }
    }
}
