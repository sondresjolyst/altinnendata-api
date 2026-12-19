using System.ComponentModel.DataAnnotations;

namespace altinnendata_api.Models
{
    /// <summary>A question on the FAQ page. The question and answer live in one translation row per locale.</summary>
    public class FaqItem
    {
        [Key]
        public int Id { get; set; }

        /// <summary>The fragment the item has on the FAQ page, for example <c>nesten-ny</c> in <c>/faq#nesten-ny</c>.</summary>
        [Required]
        [MaxLength(80)]
        public required string Anchor { get; set; }

        public int SortOrder { get; set; }

        public bool IsPublished { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public List<FaqItemTranslation> Translations { get; set; } = [];
    }
}
