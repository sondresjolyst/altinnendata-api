using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace altinnendata_api.Models
{
    /// <summary>One line of a build's parts list. Either points at a catalog part or carries a free-text name.</summary>
    public class PcBuildComponent
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int PcBuildId { get; set; }

        [ForeignKey(nameof(PcBuildId))]
        public PcBuild? PcBuild { get; set; }

        public int? ComponentPartId { get; set; }

        [ForeignKey(nameof(ComponentPartId))]
        public ComponentPart? ComponentPart { get; set; }

        public int? ComponentCategoryId { get; set; }

        [ForeignKey(nameof(ComponentCategoryId))]
        public ComponentCategory? ComponentCategory { get; set; }

        public int? ComponentConditionId { get; set; }

        [ForeignKey(nameof(ComponentConditionId))]
        public ComponentCondition? Condition { get; set; }

        [MaxLength(200)]
        public string? Name { get; set; }

        [MaxLength(300)]
        public string? Details { get; set; }

        public int SortOrder { get; set; }

        /// <summary>The name and details in the other locales. <see cref="Name"/> and <see cref="Details"/> hold the default locale.</summary>
        public ICollection<PcBuildComponentTranslation> Translations { get; set; } = [];
    }

    /// <summary>A parts list line's text in one locale other than the default. A null field falls back to the line's own.</summary>
    public class PcBuildComponentTranslation
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int PcBuildComponentId { get; set; }

        [ForeignKey(nameof(PcBuildComponentId))]
        public PcBuildComponent? PcBuildComponent { get; set; }

        [Required]
        [MaxLength(10)]
        public required string Locale { get; set; }

        [MaxLength(200)]
        public string? Name { get; set; }

        [MaxLength(300)]
        public string? Details { get; set; }
    }
}
