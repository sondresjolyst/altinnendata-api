using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Models
{
    /// <summary>An image used in the body of an article. The row keeps the image from being cleaned up as an orphan.</summary>
    public class ArticleImage
    {
        public int ArticleId { get; set; }

        [ForeignKey(nameof(ArticleId))]
        public Article? Article { get; set; }

        [Required]
        [MaxLength(32)]
        public required string ContentImageId { get; set; }

        [ForeignKey(nameof(ContentImageId))]
        public ContentImage? ContentImage { get; set; }
    }
}
