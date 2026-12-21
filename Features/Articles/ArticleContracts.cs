using System.Text.Json;
using FluentValidation;
using altinnendata_api.Constants;
using altinnendata_api.Helpers;

namespace altinnendata_api.Features.Articles
{
    /// <summary>One article in a list. <c>PublishedAt</c> is null for a draft that has never been public.</summary>
    public record ArticleSummaryDto(
        int Id,
        string Slug,
        string Title,
        string Summary,
        string? CoverImageId,
        DateTime? PublishedAt,
        DateTime UpdatedAt,
        bool Published,
        IReadOnlyList<string> Locales);

    /// <summary>A published article in one locale. <c>Locales</c> lists every locale it has a translation for.</summary>
    public record ArticleDetailDto(
        int Id,
        string Slug,
        string Locale,
        string Title,
        string Summary,
        string? CoverImageId,
        JsonElement Sections,
        DateTime PublishedAt,
        DateTime UpdatedAt,
        IReadOnlyList<string> Locales);

    /// <summary>
    /// The result of looking an article up by slug. <c>Status</c> is <c>found</c> with the article,
    /// <c>moved</c> with the current slug, or <c>otherLocale</c> when the article has no translation in the locale.
    /// </summary>
    public record ArticleLookupDto(string Status, string? Slug, ArticleDetailDto? Article);

    /// <summary>One translation as the admin editor loads it.</summary>
    public record ArticleTranslationDto(string Locale, string Title, string Summary, JsonElement Sections);

    /// <summary>An article with every translation, for the admin editor.</summary>
    public record ArticleAdminDto(
        int Id,
        string Slug,
        bool Published,
        DateTime? PublishedAt,
        DateTime UpdatedAt,
        string? CoverImageId,
        IReadOnlyList<ArticleTranslationDto> Translations);

    /// <summary>The values of <see cref="ArticleLookupDto.Status"/>.</summary>
    public static class ArticleLookupStatus
    {
        public const string Found = "found";
        public const string Moved = "moved";
        public const string OtherLocale = "otherLocale";
    }

    /// <summary>One translation as the admin editor saves it. <c>Sections</c> is the body as a JSON array.</summary>
    public record ArticleTranslationInput(string Locale, string Title, string Summary, JsonElement Sections);

    /// <summary>
    /// An article as the admin editor saves it. A blank <c>Slug</c> keeps the current slug, or on create
    /// takes one from the Norwegian title.
    /// </summary>
    public record ArticleInput(string? Slug, bool Published, string? CoverImageId, List<ArticleTranslationInput> Translations)
    {
        /// <summary>
        /// The <c>UpdatedAt</c> the edit form loaded. When given on an update and the article has been saved since,
        /// the update is refused. Left null, the check is skipped. Create ignores it.
        /// </summary>
        public DateTime? ExpectedUpdatedAt { get; init; }
    }

    public class ArticleInputValidator : AbstractValidator<ArticleInput>
    {
        public const int MaxSlug = 160;
        public const int MaxTitle = 200;
        public const int MaxSummary = 300;
        public const int MaxImageId = 32;

        public ArticleInputValidator()
        {
            RuleFor(x => x.Slug)
                .Must(s => Slugify.Create(s!).Length > 0)
                .WithMessage("The slug must contain letters or digits.")
                .Must(s => Slugify.Create(s!).Length <= MaxSlug)
                .WithMessage($"The slug must be at most {MaxSlug} characters.")
                .When(x => !string.IsNullOrWhiteSpace(x.Slug));

            RuleFor(x => x.CoverImageId).MaximumLength(MaxImageId);

            // What the public page needs: a cover for the list and a summary in every language it is shown in.
            RuleFor(x => x.CoverImageId)
                .NotEmpty()
                .When(x => x.Published)
                .WithMessage("An article needs a cover image before it is published.");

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
                t.RuleFor(x => x.Title)
                    .Must(title => !string.IsNullOrWhiteSpace(title)).WithMessage("A title is required.")
                    .Must(title => title == null || title.Trim().Length <= MaxTitle)
                    .WithMessage($"The title must be at most {MaxTitle} characters.");
                t.RuleFor(x => x.Summary)
                    .Must(summary => summary == null || summary.Trim().Length <= MaxSummary)
                    .WithMessage($"The summary must be at most {MaxSummary} characters.");
                t.RuleFor(x => x.Sections).Custom((sections, context) =>
                {
                    if (sections.ValueKind == JsonValueKind.Undefined)
                    {
                        context.AddFailure("Sections are required.");
                        return;
                    }
                    // Each error is keyed by its section field, for example Translations[0].Sections[3].Alt.
                    foreach (var error in ArticleSections.Parse(sections.GetRawText()).Errors)
                        context.AddFailure(error.Path, error.Message);
                });
            });

            RuleForEach(x => x.Translations).ChildRules(t =>
            {
                t.RuleFor(x => x.Summary)
                    .Must(summary => !string.IsNullOrWhiteSpace(summary))
                    .WithMessage("Every translation needs a summary before the article is published.");
            }).When(x => x.Published);
        }
    }
}
