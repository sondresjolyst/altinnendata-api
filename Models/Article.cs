using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Models
{
    /// <summary>A guide or news article. The text lives in one translation row per locale.</summary>
    public class Article
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [MaxLength(160)]
        public required string Slug { get; set; }

        public bool Published { get; set; }

        /// <summary>Set the first time the article is published. Null while it has never been public.</summary>
        public DateTime? PublishedAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        [MaxLength(32)]
        public string? CoverImageId { get; set; }

        [ForeignKey(nameof(CoverImageId))]
        public ContentImage? CoverImage { get; set; }

        public List<ArticleTranslation> Translations { get; set; } = [];
        public List<ArticleImage> Images { get; set; } = [];
        public List<ArticleSlugRedirect> Redirects { get; set; } = [];
    }
}
