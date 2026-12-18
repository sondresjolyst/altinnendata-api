using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace altinnendata_api.Models
{
    /// <summary>A former slug of an article, kept so old links still reach it.</summary>
    public class ArticleSlugRedirect
    {
        [Key]
        [MaxLength(160)]
        public required string OldSlug { get; set; }

        public int ArticleId { get; set; }

        [ForeignKey(nameof(ArticleId))]
        public Article? Article { get; set; }
    }
}
