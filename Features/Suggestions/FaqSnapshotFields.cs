using System.Text.Json;
using altinnendata_api.Constants;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>
    /// The fields of a <see cref="FaqSnapshot"/> one at a time, so a suggestion touches only the fields it changed.
    /// A field is one translation as <c>translation:{locale}</c> (question and answer together). A locale that is
    /// added or removed counts as that locale's field. The anchor and the published state are never compared and
    /// never applied.
    /// </summary>
    public static class FaqSnapshotFields
    {
        public const string TranslationPrefix = "translation:";

        /// <summary>The field for the translation in <paramref name="locale"/>.</summary>
        public static string Translation(string locale) => TranslationPrefix + locale;

        /// <summary>The fields where <paramref name="proposed"/> differs from <paramref name="baseline"/>, in a fixed order.</summary>
        public static IReadOnlyList<string> Changed(FaqSnapshot baseline, FaqSnapshot proposed)
        {
            var fields = new List<string>();
            foreach (var locale in LocalesOf(baseline, proposed))
                if (!Same(baseline, proposed, Translation(locale))) fields.Add(Translation(locale));
            return fields;
        }

        /// <summary>True when <paramref name="a"/> and <paramref name="b"/> hold the same value for <paramref name="field"/>.</summary>
        public static bool Same(FaqSnapshot a, FaqSnapshot b, string field) => Json(Value(a, field)) == Json(Value(b, field));

        /// <summary>True when the two snapshots are the same in every compared field.</summary>
        public static bool Same(FaqSnapshot a, FaqSnapshot b) => Changed(a, b).Count == 0;

        /// <summary>
        /// True when a suggestion made against <paramref name="baseline"/> can no longer be applied to
        /// <paramref name="current"/>: a field it changes has changed on the item since, or applying it would change
        /// nothing. A change to any other field leaves it applicable.
        /// </summary>
        public static bool Outdated(FaqSnapshot baseline, FaqSnapshot proposed, FaqSnapshot current)
        {
            var fields = Changed(baseline, proposed);
            if (fields.Any(f => !Same(baseline, current, f))) return true;
            return Same(Apply(current, proposed, fields), current);
        }

        /// <summary>
        /// <paramref name="current"/> with the translations of <paramref name="fields"/> taken from <paramref name="proposed"/>.
        /// Every other translation keeps its current value, and the anchor and published state always come from
        /// <paramref name="current"/>. Translations stay in the order a stored item lists them.
        /// </summary>
        public static FaqSnapshot Apply(FaqSnapshot current, FaqSnapshot proposed, IEnumerable<string> fields)
        {
            var translations = current.Translations.ToDictionary(t => Key(t.Locale), StringComparer.Ordinal);
            var touched = false;

            foreach (var field in fields)
            {
                var locale = LocaleOf(field);
                if (TranslationIn(proposed, locale) is { } translation) translations[locale] = translation with { Locale = locale };
                else translations.Remove(locale);
                touched = true;
            }

            if (!touched) return current;
            return current with
            {
                Translations = translations.Values
                    .OrderBy(t => Array.IndexOf(Locales.Supported, Key(t.Locale)) is var i and >= 0 ? i : int.MaxValue)
                    .ThenBy(t => t.Locale, StringComparer.Ordinal)
                    .ToList()
            };
        }

        private static string LocaleOf(string field) =>
            field.StartsWith(TranslationPrefix, StringComparison.Ordinal)
                ? Key(field[TranslationPrefix.Length..])
                : throw new ArgumentException($"Unknown FAQ field {field}.", nameof(field));

        /// <summary>A supported locale in its normal form, anything else as it is.</summary>
        private static string Key(string locale) =>
            Locales.IsSupported(locale?.Trim()) ? Locales.Normalize(locale) : locale ?? "";

        private static IEnumerable<string> LocalesOf(FaqSnapshot a, FaqSnapshot b) =>
            a.Translations.Select(t => Key(t.Locale))
                .Concat(b.Translations.Select(t => Key(t.Locale)))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(l => Array.IndexOf(Locales.Supported, l) is var i and >= 0 ? i : int.MaxValue)
                .ThenBy(l => l, StringComparer.Ordinal);

        private static FaqSnapshotTranslation? TranslationIn(FaqSnapshot s, string locale) =>
            s.Translations.FirstOrDefault(t => string.Equals(Key(t.Locale), locale, StringComparison.Ordinal));

        private static object? Value(FaqSnapshot s, string field) =>
            TranslationIn(s, LocaleOf(field)) is { } t ? new { t.Question, t.Answer } : null;

        private static string Json(object? value) => JsonSerializer.Serialize(value, ContentVersionService.SnapshotOptions);
    }
}
