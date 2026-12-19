using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace altinnendata_api.Models
{
    /// <summary>The title, summary and body sections of an article in one locale.</summary>
    public class ArticleTranslation
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int ArticleId { get; set; }

        [ForeignKey(nameof(ArticleId))]
        public Article? Article { get; set; }

        [Required]
        [MaxLength(10)]
        public required string Locale { get; set; }

        [Required]
        [MaxLength(200)]
        public required string Title { get; set; }

        [Required]
        [MaxLength(300)]
        public required string Summary { get; set; }

        /// <summary>The body as a JSON array of sections.</summary>
        [Required]
        public required string SectionsJson { get; set; }
    }
}
