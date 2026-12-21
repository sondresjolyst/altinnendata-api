using System.Text.Json;
using altinnendata_api.Constants;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.ContentVersions;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>
    /// The fields of an <see cref="ArticleSnapshot"/> one at a time, so a suggestion touches only the fields it changed.
    /// A field is <c>cover</c>, or one part of one translation as <c>title:{locale}</c>, <c>summary:{locale}</c> or
    /// <c>body:{locale}</c> (the sections of that locale as a whole). A locale that is added or removed counts as that
    /// locale's three fields. The slug and the published state are never compared and never applied.
    /// </summary>
    public static class ArticleSnapshotFields
    {
        public const string Cover = "cover";
        public const string TitlePrefix = "title:";
        public const string SummaryPrefix = "summary:";
        public const string BodyPrefix = "body:";

        /// <summary>The title field for <paramref name="locale"/>.</summary>
        public static string Title(string locale) => TitlePrefix + locale;

        /// <summary>The summary field for <paramref name="locale"/>.</summary>
        public static string Summary(string locale) => SummaryPrefix + locale;

        /// <summary>The body field for <paramref name="locale"/>.</summary>
        public static string Body(string locale) => BodyPrefix + locale;

        /// <summary>The fields where <paramref name="proposed"/> differs from <paramref name="baseline"/>, in a fixed order.</summary>
        public static IReadOnlyList<string> Changed(ArticleSnapshot baseline, ArticleSnapshot proposed)
        {
            var fields = new List<string>();
            if (!Same(baseline, proposed, Cover)) fields.Add(Cover);
            foreach (var locale in LocalesOf(baseline, proposed))
                foreach (var field in new[] { Title(locale), Summary(locale), Body(locale) })
                    if (!Same(baseline, proposed, field)) fields.Add(field);
            return fields;
        }

        /// <summary>True when <paramref name="a"/> and <paramref name="b"/> hold the same value for <paramref name="field"/>.</summary>
        public static bool Same(ArticleSnapshot a, ArticleSnapshot b, string field)
        {
            if (field.StartsWith(BodyPrefix, StringComparison.Ordinal))
            {
                var locale = Key(field[BodyPrefix.Length..]);
                var left = TranslationIn(a, locale)?.Sections;
                var right = TranslationIn(b, locale)?.Sections;
                var leftSet = left is { ValueKind: not JsonValueKind.Undefined };
                var rightSet = right is { ValueKind: not JsonValueKind.Undefined };
                if (leftSet != rightSet) return false;
                return !leftSet || JsonElement.DeepEquals(left!.Value, right!.Value);
            }
            return Json(Value(a, field)) == Json(Value(b, field));
        }

        /// <summary>True when the two snapshots are the same in every compared field.</summary>
        public static bool Same(ArticleSnapshot a, ArticleSnapshot b) => Changed(a, b).Count == 0;

        /// <summary>
        /// True when a suggestion made against <paramref name="baseline"/> can no longer be applied to
        /// <paramref name="current"/>: a field it changes has changed on the article since, or applying it would change
        /// nothing. A change to any other field leaves it applicable.
        /// </summary>
        public static bool Outdated(ArticleSnapshot baseline, ArticleSnapshot proposed, ArticleSnapshot current)
        {
            var fields = Changed(baseline, proposed);
            if (fields.Any(f => !Same(baseline, current, f))) return true;
            return Same(Apply(current, proposed, fields), current);
        }

        /// <summary>
        /// <paramref name="current"/> with the values of <paramref name="fields"/> taken from <paramref name="proposed"/>.
        /// Every other field keeps its current value, and the slug and published state always come from
        /// <paramref name="current"/>. A locale the proposal lacks is removed, and a locale the article lacks is added
        /// from the proposal. Translations stay in the order a stored article lists them. Callers pass the fields from
        /// <see cref="Changed"/>. Passing a subset of the fields of a removed locale removes the whole translation.
        /// </summary>
        public static ArticleSnapshot Apply(ArticleSnapshot current, ArticleSnapshot proposed, IEnumerable<string> fields)
        {
            var result = current;
            var translations = current.Translations.ToDictionary(t => Key(t.Locale), StringComparer.Ordinal);
            var translationsTouched = false;

            foreach (var field in fields)
            {
                if (field == Cover)
                {
                    result = result with { CoverImageId = proposed.CoverImageId };
                    continue;
                }

                var (part, locale) = Split(field);
                var proposedTranslation = TranslationIn(proposed, locale);
                translationsTouched = true;
                if (proposedTranslation is null)
                {
                    translations.Remove(locale);
                    continue;
                }
                if (!translations.TryGetValue(locale, out var existing))
                {
                    translations[locale] = proposedTranslation with { Locale = locale };
                    continue;
                }
                translations[locale] = part switch
                {
                    TitlePrefix => existing with { Title = proposedTranslation.Title },
                    SummaryPrefix => existing with { Summary = proposedTranslation.Summary },
                    _ => existing with { Sections = proposedTranslation.Sections }
                };
            }

            if (!translationsTouched) return result;
            return result with
            {
                Translations = translations.Values
                    .OrderBy(t => Array.IndexOf(Locales.Supported, Key(t.Locale)) is var i and >= 0 ? i : int.MaxValue)
                    .ThenBy(t => t.Locale, StringComparer.Ordinal)
                    .ToList()
            };
        }

        private static (string Part, string Locale) Split(string field)
        {
            foreach (var prefix in new[] { TitlePrefix, SummaryPrefix, BodyPrefix })
                if (field.StartsWith(prefix, StringComparison.Ordinal))
                    return (prefix, Key(field[prefix.Length..]));
            throw new ArgumentException($"Unknown article field {field}.", nameof(field));
        }

        /// <summary>A supported locale in its normal form, anything else as it is.</summary>
        private static string Key(string locale) =>
            Locales.IsSupported(locale?.Trim()) ? Locales.Normalize(locale) : locale ?? "";

        private static IEnumerable<string> LocalesOf(ArticleSnapshot a, ArticleSnapshot b) =>
            a.Translations.Select(t => Key(t.Locale))
                .Concat(b.Translations.Select(t => Key(t.Locale)))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(l => Array.IndexOf(Locales.Supported, l) is var i and >= 0 ? i : int.MaxValue)
                .ThenBy(l => l, StringComparer.Ordinal);

        private static ArticleSnapshotTranslation? TranslationIn(ArticleSnapshot s, string locale) =>
            s.Translations.FirstOrDefault(t => string.Equals(Key(t.Locale), locale, StringComparison.Ordinal));

        private static object? Value(ArticleSnapshot s, string field)
        {
            if (field == Cover) return s.CoverImageId;
            var (part, locale) = Split(field);
            var translation = TranslationIn(s, locale);
            if (translation is null) return null;
            return part switch
            {
                TitlePrefix => translation.Title,
                SummaryPrefix => translation.Summary,
                _ => translation.Sections.ValueKind == JsonValueKind.Undefined ? null : (object)translation.Sections
            };
        }

        private static string Json(object? value) => JsonSerializer.Serialize(value, ContentVersionService.SnapshotOptions);
    }
}
