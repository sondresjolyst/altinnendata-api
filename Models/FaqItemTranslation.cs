using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace altinnendata_api.Models
{
    /// <summary>The question and answer of a FAQ item in one locale. The answer is plain text, a blank line starts a new paragraph.</summary>
    public class FaqItemTranslation
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int FaqItemId { get; set; }

        [ForeignKey(nameof(FaqItemId))]
        public FaqItem? FaqItem { get; set; }

        [Required]
        [MaxLength(10)]
        public required string Locale { get; set; }

        [Required]
        [MaxLength(200)]
        public required string Question { get; set; }

        [Required]
        [MaxLength(4000)]
        public required string Answer { get; set; }
    }
}
