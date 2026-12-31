using FluentValidation;
using altinnendata_api.Constants;
using altinnendata_api.Features.Components;

namespace altinnendata_api.Features.ComponentConditions
{
    public record ComponentConditionTranslationInput(string Locale, string Name);

    public class ComponentConditionInput
    {
        public required string Key { get; set; }
        public int SortOrder { get; set; }
        public List<ComponentConditionTranslationInput> Translations { get; set; } = [];
    }

    /// <summary><paramref name="Name"/> is the requested locale's, falling back to the default one.</summary>
    public record ComponentConditionDto(
        int Id,
        string Key,
        string Name,
        int SortOrder,
        IReadOnlyList<ComponentConditionTranslationInput> Translations);

    public class ComponentConditionValidator : AbstractValidator<ComponentConditionInput>
    {
        public ComponentConditionValidator()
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
}
