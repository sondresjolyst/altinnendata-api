using System.Text.Json;
using altinnendata_api.Constants;
using altinnendata_api.Features.ContentVersions;

namespace altinnendata_api.Features.Builds
{
    /// <summary>
    /// The fields of a <see cref="BuildSnapshot"/> one at a time, so a suggestion touches only the fields it changed.
    /// A field is a scalar by its camelCase name, one translation as <c>translation:{locale}</c> (title, summary and
    /// description of that locale together), <c>components</c> for the whole parts list or <c>images</c> for the whole
    /// image list. A locale that is added or removed counts as that locale's field.
    /// </summary>
    public static class BuildSnapshotFields
    {
        public const string Category = "category";
        public const string Availability = "availability";
        public const string BuildClassId = "buildClassId";
        public const string PriceNok = "priceNok";
        public const string BuiltOn = "builtOn";
        public const string SoldOn = "soldOn";
        public const string FinnUrl = "finnUrl";
        public const string Published = "published";
        public const string SortOrder = "sortOrder";
        public const string Components = "components";
        public const string Images = "images";
        public const string TranslationPrefix = "translation:";

        private static readonly string[] Scalars =
            [Category, Availability, BuildClassId, PriceNok, BuiltOn, SoldOn, FinnUrl, Published, SortOrder];

        /// <summary>The field for the translation in <paramref name="locale"/>.</summary>
        public static string Translation(string locale) => TranslationPrefix + locale;

        /// <summary>The fields where <paramref name="proposed"/> differs from <paramref name="baseline"/>, in a fixed order.</summary>
        public static IReadOnlyList<string> Changed(BuildSnapshot baseline, BuildSnapshot proposed)
        {
            var fields = new List<string>();
            foreach (var field in Scalars.Append(Components).Append(Images))
                if (!Same(baseline, proposed, field)) fields.Add(field);
            foreach (var locale in LocalesOf(baseline, proposed))
                if (!Same(baseline, proposed, Translation(locale))) fields.Add(Translation(locale));
            return fields;
        }

        /// <summary>True when <paramref name="a"/> and <paramref name="b"/> hold the same value for <paramref name="field"/>.</summary>
        public static bool Same(BuildSnapshot a, BuildSnapshot b, string field) => Json(Value(a, field)) == Json(Value(b, field));

        /// <summary>True when the two snapshots are the same in every field.</summary>
        public static bool Same(BuildSnapshot a, BuildSnapshot b) => Changed(a, b).Count == 0;

        /// <summary>
        /// True when a suggestion made against <paramref name="baseline"/> can no longer be applied to
        /// <paramref name="current"/>: a field it changes has changed on the build since, or applying it would change
        /// nothing. A change to any other field leaves it applicable.
        /// </summary>
        public static bool Outdated(BuildSnapshot baseline, BuildSnapshot proposed, BuildSnapshot current)
        {
            var fields = Changed(baseline, proposed);
            if (fields.Any(f => !Same(baseline, current, f))) return true;
            return Same(Apply(current, proposed, fields), current);
        }

        /// <summary>
        /// <paramref name="current"/> with the values of <paramref name="fields"/> taken from <paramref name="proposed"/>.
        /// Every other field keeps its current value. Translations stay in the order a stored build lists them.
        /// </summary>
        public static BuildSnapshot Apply(BuildSnapshot current, BuildSnapshot proposed, IEnumerable<string> fields)
        {
            var result = current;
            var translations = current.Translations.ToDictionary(t => t.Locale, StringComparer.Ordinal);
            var translationsTouched = false;

            foreach (var field in fields)
            {
                switch (field)
                {
                    case Category: result = result with { Category = proposed.Category }; break;
                    case Availability: result = result with { Availability = proposed.Availability }; break;
                    case BuildClassId: result = result with { BuildClassId = proposed.BuildClassId }; break;
                    case PriceNok: result = result with { PriceNok = proposed.PriceNok }; break;
                    case BuiltOn: result = result with { BuiltOn = proposed.BuiltOn }; break;
                    case SoldOn: result = result with { SoldOn = proposed.SoldOn }; break;
                    case FinnUrl: result = result with { FinnUrl = proposed.FinnUrl }; break;
                    case Published: result = result with { Published = proposed.Published }; break;
                    case SortOrder: result = result with { SortOrder = proposed.SortOrder }; break;
                    case Components: result = result with { Components = proposed.Components }; break;
                    case Images: result = result with { ImageIds = proposed.ImageIds }; break;
                    default:
                        if (!field.StartsWith(TranslationPrefix, StringComparison.Ordinal))
                            throw new ArgumentException($"Unknown build field {field}.", nameof(fields));
                        var locale = field[TranslationPrefix.Length..];
                        if (TranslationIn(proposed, locale) is { } translation) translations[locale] = translation;
                        else translations.Remove(locale);
                        translationsTouched = true;
                        break;
                }
            }

            if (!translationsTouched) return result;
            return result with
            {
                Translations = translations.Values
                    .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                    .ThenBy(t => t.Locale, StringComparer.Ordinal)
                    .ToList()
            };
        }

        private static IEnumerable<string> LocalesOf(BuildSnapshot a, BuildSnapshot b) =>
            a.Translations.Select(t => t.Locale)
                .Concat(b.Translations.Select(t => t.Locale))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(l => Array.IndexOf(Locales.Supported, l) is var i and >= 0 ? i : int.MaxValue)
                .ThenBy(l => l, StringComparer.Ordinal);

        private static BuildSnapshotTranslation? TranslationIn(BuildSnapshot s, string locale) =>
            s.Translations.FirstOrDefault(t => string.Equals(t.Locale, locale, StringComparison.Ordinal));

        private static object? Value(BuildSnapshot s, string field) => field switch
        {
            Category => s.Category,
            Availability => s.Availability,
            BuildClassId => s.BuildClassId,
            PriceNok => s.PriceNok,
            BuiltOn => s.BuiltOn,
            SoldOn => s.SoldOn,
            FinnUrl => s.FinnUrl,
            Published => s.Published,
            SortOrder => s.SortOrder,
            Components => s.Components,
            Images => s.ImageIds,
            _ when field.StartsWith(TranslationPrefix, StringComparison.Ordinal) => TranslationIn(s, field[TranslationPrefix.Length..]),
            _ => throw new ArgumentException($"Unknown build field {field}.", nameof(field))
        };

        private static string Json(object? value) => JsonSerializer.Serialize(value, ContentVersionService.SnapshotOptions);
    }
}
