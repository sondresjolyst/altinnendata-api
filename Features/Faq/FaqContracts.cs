using System.Text.RegularExpressions;
using FluentValidation;
using altinnendata_api.Constants;

namespace altinnendata_api.Features.Faq
{
    /// <summary>A published FAQ item in one locale, as the public page shows it.</summary>
    public record FaqPublicDto(int Id, string Anchor, string Question, string Answer);

    /// <summary>One translation as the admin editor loads it.</summary>
    public record FaqTranslationDto(string Locale, string Question, string Answer);

    /// <summary>A FAQ item with every translation, for the admin list and editor.</summary>
    public record FaqAdminDto(
        int Id,
        string Anchor,
        int SortOrder,
        bool IsPublished,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        IReadOnlyList<FaqTranslationDto> Translations);

    /// <summary>One translation as the admin editor saves it.</summary>
    public record FaqTranslationInput(string Locale, string Question, string Answer);

    /// <summary>A FAQ item as the admin editor saves it. New items go last in the order.</summary>
    public record FaqInput(string Anchor, bool IsPublished, List<FaqTranslationInput> Translations)
    {
        /// <summary>
        /// The <c>UpdatedAt</c> the edit form loaded. When given on an update and the item has been saved since,
        /// the update is refused. Left null, the check is skipped. Create ignores it.
        /// </summary>
        public DateTime? ExpectedUpdatedAt { get; init; }
    }

    /// <summary>Every FAQ item id once, in the order the page shows them.</summary>
    public record FaqOrderInput(List<int> Ids);

    public partial class FaqInputValidator : AbstractValidator<FaqInput>
    {
        public const int MaxAnchor = 80;
        public const int MaxQuestion = 200;
        public const int MaxAnswer = 4000;

        /// <summary>Anchors the page layout already uses as element ids, such as the skip link target.</summary>
        public static readonly string[] ReservedAnchors = ["main"];

        [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?$")]
        private static partial Regex AnchorPattern();

        public FaqInputValidator()
        {
            RuleFor(x => x.Anchor)
                .Must(a => !string.IsNullOrWhiteSpace(a)).WithMessage("An anchor is required.")
                .DependentRules(() =>
                {
                    RuleFor(x => x.Anchor)
                        .Must(a => AnchorPattern().IsMatch(a.Trim()))
                        .WithMessage("The anchor may only contain lowercase letters a to z, digits and hyphens, and must start and end with a letter or digit.")
                        .Must(a => !ReservedAnchors.Contains(a.Trim()))
                        .WithMessage(a => $"The anchor \"{a.Anchor.Trim()}\" is reserved by the page layout. Choose another.")
                        .Must(a => a.Trim().Length <= MaxAnchor)
                        .WithMessage($"The anchor must be at most {MaxAnchor} characters.");
                });

            RuleFor(x => x.Translations)
                .NotEmpty().WithMessage("At least one translation is required.");

            RuleFor(x => x.Translations)
                .Must(list => list.Any(t => t != null && string.Equals(t.Locale, Locales.Default, StringComparison.OrdinalIgnoreCase)))
                .WithMessage($"A translation for the default locale ({Locales.Default}) is required.")
                .When(x => x.Translations is { Count: > 0 });

            RuleFor(x => x.Translations)
                .Must(list => list.Select(t => t?.Locale?.ToLowerInvariant()).Distinct().Count() == list.Count)
                .WithMessage("Each locale may only appear once.")
                .When(x => x.Translations is { Count: > 0 });

            RuleForEach(x => x.Translations).NotNull().ChildRules(t =>
            {
                t.RuleFor(x => x.Locale)
                    .NotEmpty()
                    .Must(Locales.IsSupported).WithMessage("Unsupported locale.");
                t.RuleFor(x => x.Question)
                    .Must(q => !string.IsNullOrWhiteSpace(q)).WithMessage("A question is required.")
                    .Must(q => q == null || q.Trim().Length <= MaxQuestion)
                    .WithMessage($"The question must be at most {MaxQuestion} characters.");
                t.RuleFor(x => x.Answer)
                    .Must(a => !string.IsNullOrWhiteSpace(a)).WithMessage("An answer is required.")
                    .Must(a => a == null || a.Trim().Length <= MaxAnswer)
                    .WithMessage($"The answer must be at most {MaxAnswer} characters.");
            });
        }
    }
}
