using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using SjolystInnovation.AppKit.Storage.Images;

namespace altinnendata_api.Models
{
    /// <summary>
    /// An image the sections of one page use in one locale. The row keeps the image from being cleaned up as an orphan.
    /// </summary>
    public class PageSectionImage
    {
        [MaxLength(40)]
        public required string PageKey { get; set; }

        [MaxLength(10)]
        public required string Locale { get; set; }

        [MaxLength(32)]
        public required string ContentImageId { get; set; }

        [ForeignKey(nameof(ContentImageId))]
        public ContentImage? ContentImage { get; set; }
    }
}
