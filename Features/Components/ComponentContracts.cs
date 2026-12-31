using FluentValidation;
using altinnendata_api.Constants;

namespace altinnendata_api.Features.Components
{
    public record CategoryTranslationInput(string Locale, string Name);

    public class CategoryInput
    {
        public required string Key { get; set; }
        public int SortOrder { get; set; }
        public List<CategoryTranslationInput> Translations { get; set; } = [];
    }

    public record ManufacturerInput(string Name);

    /// <summary>A part's name and details in a locale other than the default. A null field shows the default locale's text.</summary>
    public record PartTranslationDto(string Locale, string? Name, string? Details);

    public class PartInput
    {
        public int CategoryId { get; set; }
        public int? ManufacturerId { get; set; }
        public required string Name { get; set; }
        public string? Details { get; set; }

        /// <summary>The text in the other locales. Left out (null) by an older client, which keeps the stored ones.</summary>
        public List<PartTranslationDto>? Translations { get; set; }
    }

    public record CategoryDto(int Id, string Key, string Name, int SortOrder, IReadOnlyList<CategoryTranslationInput> Translations);

    public record ManufacturerDto(int Id, string Name);

    public record PartDto(int Id, int CategoryId, string CategoryKey, int? ManufacturerId, string? ManufacturerName, string Name, string? Details, IReadOnlyList<PartTranslationDto> Translations);

    public record CategoryTreeDto(int Id, string Key, string Name, int SortOrder, IReadOnlyList<PartDto> Parts);

    public class CategoryValidator : AbstractValidator<CategoryInput>
    {
        public CategoryValidator()
        {
            RuleFor(x => x.Key)
                .NotEmpty().MaximumLength(60)
                .Matches("^[a-z0-9-]+$").WithMessage("Key may only contain lower-case letters, digits and hyphens.");

            RuleFor(x => x.Translations)
                .Cascade(CascadeMode.Stop)
                .NotNull()
                .Must(list => list.All(t => t != null)).WithMessage("A translation may not be empty.")
                .Must(list => list.Any(t => string.Equals(t.Locale, Locales.Default, StringComparison.OrdinalIgnoreCase)))
                .WithMessage($"A name for the default locale ({Locales.Default}) is required.")
                .Must(list => list.Select(t => t.Locale?.ToLowerInvariant()).Distinct().Count() == list.Count)
                .WithMessage(PartTranslationRules.DuplicateLocaleMessage);

            RuleForEach(x => x.Translations).ChildRules(t =>
            {
                t.RuleFor(x => x.Locale).NotEmpty().Must(Locales.IsSupported).WithMessage("Unsupported locale.");
                t.RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
            });
        }
    }

    public class ManufacturerValidator : AbstractValidator<ManufacturerInput>
    {
        public ManufacturerValidator() => RuleFor(x => x.Name).NotEmpty().MaximumLength(80);
    }

    public class PartValidator : AbstractValidator<PartInput>
    {
        public PartValidator()
        {
            RuleFor(x => x.CategoryId).GreaterThan(0);
            RuleFor(x => x.Name).NotEmpty().MaximumLength(160);
            RuleFor(x => x.Details).MaximumLength(300);
            RuleFor(x => x.Translations).Must(PartTranslationRules.UniqueLocales).WithMessage(PartTranslationRules.DuplicateLocaleMessage);
            RuleForEach(x => x.Translations).ChildRules(t => PartTranslationRules.Item(t, nameLength: 160));
        }
    }

    /// <summary>
    /// Rules for the text of a part or a parts list line in the other locales. The default locale lives on the row
    /// itself, so it is refused here, and each locale may appear once. A static helper rather than a validator class,
    /// so validator scanning does not try to build one.
    /// </summary>
    public static class PartTranslationRules
    {
        public const string DuplicateLocaleMessage = "Each locale may only appear once.";

        public static bool UniqueLocales(List<PartTranslationDto>? list) =>
            list == null || list.Select(t => t.Locale?.ToLowerInvariant()).Distinct().Count() == list.Count;

        public static void Item(InlineValidator<PartTranslationDto> t, int nameLength)
        {
            t.RuleFor(x => x.Locale)
                .NotEmpty()
                .Must(Locales.IsSupported).WithMessage("Unsupported locale.")
                .Must(l => !string.Equals(l, Locales.Default, StringComparison.OrdinalIgnoreCase))
                .WithMessage($"The default locale ({Locales.Default}) is set on the row itself.");
            t.RuleFor(x => x.Name).MaximumLength(nameLength);
            t.RuleFor(x => x.Details).MaximumLength(300);
        }

        /// <summary>The filled translations, trimmed, with blank fields as null. A translation with no text left is dropped.</summary>
        public static IEnumerable<PartTranslationDto> Normalize(IEnumerable<PartTranslationDto>? translations) =>
            (translations ?? [])
                .Select(t => new PartTranslationDto(
                    t.Locale.Trim().ToLowerInvariant(),
                    string.IsNullOrWhiteSpace(t.Name) ? null : t.Name.Trim(),
                    string.IsNullOrWhiteSpace(t.Details) ? null : t.Details.Trim()))
                .Where(t => t.Name != null || t.Details != null);
    }
}
