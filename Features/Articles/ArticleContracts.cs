using System.Text.Json;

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
}
