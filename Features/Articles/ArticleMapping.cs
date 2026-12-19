using System.Text.Json;
using altinnendata_api.Constants;

namespace altinnendata_api.Features.Articles
{
    /// <summary>The columns of a translation the queries read, so no entity graph is loaded.</summary>
    internal sealed record ArticleTranslationRow(string Locale, string Title, string Summary, string SectionsJson);

    /// <summary>The columns of an article the queries read, with its translations.</summary>
    internal sealed record ArticleRow(
        int Id,
        string Slug,
        bool Published,
        DateTime? PublishedAt,
        DateTime UpdatedAt,
        string? CoverImageId,
        IReadOnlyList<ArticleTranslationRow> Translations);

    /// <summary>Turns article rows into the shapes the API returns.</summary>
    public static class ArticleMapping
    {
        /// <summary>The locales the article has a translation for, in the order of <see cref="Locales.Supported"/>.</summary>
        internal static IReadOnlyList<string> LocalesOf(IEnumerable<ArticleTranslationRow> translations)
        {
            var present = translations.Select(t => t.Locale).ToHashSet();
            return Locales.Supported.Where(present.Contains).ToList();
        }

        /// <summary>The stored sections as JSON. A body that does not parse comes out as an empty array.</summary>
        public static JsonElement ParseSections(string sectionsJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(sectionsJson ?? "");
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                using var empty = JsonDocument.Parse("[]");
                return empty.RootElement.Clone();
            }
        }

        /// <summary>The sections a visitor sees: only those with <c>visible</c> set to true. The editor keeps the others.</summary>
        public static JsonElement VisibleSections(JsonElement sections)
        {
            if (sections.ValueKind != JsonValueKind.Array) return sections;
            var visible = sections.EnumerateArray()
                .Where(s => s.ValueKind == JsonValueKind.Object
                    && s.TryGetProperty("visible", out var flag) && flag.ValueKind == JsonValueKind.True)
                .ToList();
            return JsonSerializer.SerializeToElement(visible);
        }

        internal static ArticleSummaryDto ToSummary(ArticleRow article, string locale)
        {
            var translation = article.Translations.FirstOrDefault(t => t.Locale == locale)
                ?? article.Translations.FirstOrDefault(t => t.Locale == Locales.Default)
                ?? article.Translations.FirstOrDefault();
            return new ArticleSummaryDto(
                article.Id, article.Slug, translation?.Title ?? article.Slug, translation?.Summary ?? "",
                article.CoverImageId, article.PublishedAt, article.UpdatedAt, article.Published,
                LocalesOf(article.Translations));
        }

        /// <summary>The detail in the locale of <paramref name="translation"/>. The article must be published.</summary>
        internal static ArticleDetailDto ToDetail(ArticleRow article, ArticleTranslationRow translation) =>
            new(article.Id, article.Slug, translation.Locale, translation.Title, translation.Summary,
                article.CoverImageId, VisibleSections(ParseSections(translation.SectionsJson)),
                article.PublishedAt ?? article.UpdatedAt, article.UpdatedAt, LocalesOf(article.Translations));

        internal static ArticleAdminDto ToAdmin(ArticleRow article) =>
            new(article.Id, article.Slug, article.Published, article.PublishedAt, article.UpdatedAt, article.CoverImageId,
                article.Translations
                    .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                    .Select(t => new ArticleTranslationDto(t.Locale, t.Title, t.Summary, ParseSections(t.SectionsJson)))
                    .ToList());
    }
}
