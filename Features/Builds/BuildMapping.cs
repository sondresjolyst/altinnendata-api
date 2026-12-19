using altinnendata_api.Constants;
using altinnendata_api.Features.Components;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Builds
{
    /// <summary>
    /// What the build list needs of one build, read without its parts and images. <see cref="Build"/> has no
    /// navigations loaded. <see cref="Conditions"/> may repeat a condition, and the mapping keeps one of each.
    /// </summary>
    internal sealed record BuildListRow(
        PcBuild Build,
        IReadOnlyList<PcBuildTranslation> Translations,
        BuildClass? BuildClass,
        string? CoverImageId,
        IReadOnlyList<ComponentCondition?> Conditions,
        bool AllPartsHaveCondition);

    /// <summary>Turns a build plus its translations into the locale-resolved shapes the API returns.</summary>
    public static class BuildMapping
    {
        public static PcBuildTranslation? PickTranslation(PcBuild build, string locale) =>
            PickTranslation(build.Translations, locale);

        /// <summary>The translation in <paramref name="locale"/>, else in the default locale, else the first one.</summary>
        public static PcBuildTranslation? PickTranslation(IEnumerable<PcBuildTranslation> translations, string locale) =>
            translations.FirstOrDefault(t => t.Locale == locale)
            ?? translations.FirstOrDefault(t => t.Locale == Locales.Default)
            ?? translations.FirstOrDefault();

        public static string CategoryName(ComponentCategory? category, string locale)
        {
            if (category == null) return string.Empty;
            var translation = category.Translations.FirstOrDefault(t => t.Locale == locale)
                ?? category.Translations.FirstOrDefault(t => t.Locale == Locales.Default)
                ?? category.Translations.FirstOrDefault();
            return translation?.Name ?? category.Key;
        }

        public static BuildClassRef? ClassRef(PcBuild build, string locale) => ClassRef(build.BuildClass, locale);

        public static BuildClassRef? ClassRef(BuildClass? buildClass, string locale)
        {
            if (buildClass == null) return null;
            var translation = BuildClasses.BuildClassEndpoints.Pick(buildClass, locale);
            return new BuildClassRef(
                buildClass.Id,
                buildClass.Key,
                translation?.Name ?? buildClass.Key,
                translation?.Description);
        }

        public static ComponentConditionRef? ConditionRef(PcBuildComponent component, string locale) =>
            ConditionRef(component.Condition, locale);

        private static ComponentConditionRef? ConditionRef(ComponentCondition? condition, string locale)
        {
            if (condition == null) return null;
            var translation = ComponentConditions.ComponentConditionEndpoints.Pick(condition, locale);
            return new ComponentConditionRef(
                condition.Id,
                condition.Key,
                translation?.Name ?? condition.Key);
        }

        /// <summary>The distinct conditions of the build's parts, in the conditions' own order.</summary>
        public static IReadOnlyList<ComponentConditionRef> Conditions(PcBuild build, string locale) =>
            Conditions(build.Components.Select(c => c.Condition), locale);

        /// <summary>The distinct conditions among <paramref name="conditions"/>, in the conditions' own order.</summary>
        public static IReadOnlyList<ComponentConditionRef> Conditions(IEnumerable<ComponentCondition?> conditions, string locale) =>
            conditions
                .OfType<ComponentCondition>()
                .DistinctBy(c => c.Id)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .Select(c => ConditionRef(c, locale)!)
                .ToList();

        /// <summary>True when the build has parts and every one of them has a condition, so it can be sold.</summary>
        public static bool AllPartsHaveCondition(PcBuild build) =>
            build.Components.Count > 0 && build.Components.All(c => c.ComponentConditionId != null);

        /// <summary>
        /// The line in <paramref name="locale"/>. Each field is the first one set of: the line's translation, the line's
        /// own text, the catalog part's translation and the catalog part's own text.
        /// </summary>
        public static BuildComponentDto ToComponentDto(PcBuildComponent component, string locale)
        {
            var category = component.ComponentPart?.Category ?? component.ComponentCategory;
            var part = component.ComponentPart;
            var lineText = component.Translations.FirstOrDefault(t => t.Locale == locale);
            var partText = part?.Translations.FirstOrDefault(t => t.Locale == locale);
            var name = lineText?.Name
                ?? component.Name
                ?? (part == null
                    ? string.Empty
                    : string.Join(' ', new[] { part.Manufacturer?.Name, partText?.Name ?? part.Name }
                        .Where(s => !string.IsNullOrWhiteSpace(s))));

            return new BuildComponentDto(
                component.Id,
                component.ComponentPartId,
                category?.Id,
                category?.Key,
                category == null ? null : CategoryName(category, locale),
                component.ComponentPart?.Manufacturer?.Name,
                name,
                lineText?.Details ?? component.Details ?? partText?.Details ?? part?.Details,
                ConditionRef(component, locale),
                component.SortOrder,
                component.Translations
                    .OrderBy(t => t.Locale)
                    .Select(t => new PartTranslationDto(t.Locale, t.Name, t.Details))
                    .ToList());
        }

        private static List<string> GalleryIds(PcBuild build) =>
            build.Images.OrderBy(i => i.SortOrder).Select(i => i.ContentImageId).ToList();

        private static string? CoverId(PcBuild build) => GalleryIds(build).FirstOrDefault();

        public static BuildSummaryDto ToSummary(PcBuild build, string locale) =>
            ToSummary(new BuildListRow(
                build,
                build.Translations.ToList(),
                build.BuildClass,
                CoverId(build),
                build.Components.Select(c => c.Condition).ToList(),
                AllPartsHaveCondition(build)), locale);

        internal static BuildSummaryDto ToSummary(BuildListRow row, string locale)
        {
            var build = row.Build;
            var translation = PickTranslation(row.Translations, locale);
            return new BuildSummaryDto(
                build.Id,
                build.Slug,
                build.Category,
                build.Availability.ToString(),
                ClassRef(row.BuildClass, locale),
                build.PriceNok,
                build.BuiltOn,
                build.SoldOn,
                row.CoverImageId,
                build.Published,
                build.SortOrder,
                translation?.Locale ?? locale,
                translation?.Title ?? build.Slug,
                translation?.Summary,
                build.CreatedAt,
                build.UpdatedAt,
                Conditions(row.Conditions, locale),
                row.AllPartsHaveCondition);
        }

        public static BuildDetailDto ToDetail(PcBuild build, string locale)
        {
            var translation = PickTranslation(build, locale);
            return new BuildDetailDto(
                build.Id,
                build.Slug,
                build.Category,
                build.Availability.ToString(),
                ClassRef(build, locale),
                build.PriceNok,
                build.BuiltOn,
                build.SoldOn,
                CoverId(build),
                build.FinnUrl,
                build.Published,
                build.SortOrder,
                translation?.Locale ?? locale,
                translation?.Title ?? build.Slug,
                translation?.Summary,
                translation?.Description,
                GalleryIds(build),
                build.Components.OrderBy(c => c.SortOrder).Select(c => ToComponentDto(c, locale)).ToList(),
                build.Translations.Select(t => t.Locale).OrderBy(l => l).ToList(),
                build.CreatedAt,
                build.UpdatedAt,
                Conditions(build, locale),
                AllPartsHaveCondition(build));
        }

        public static BuildAdminDto ToAdmin(PcBuild build) => new(
            build.Id,
            build.Slug,
            build.Category,
            build.Availability.ToString(),
            ClassRef(build, Locales.Default),
            build.PriceNok,
            build.BuiltOn,
            build.SoldOn,
            CoverId(build),
            build.FinnUrl,
            build.Published,
            build.SortOrder,
            build.Translations
                .OrderBy(t => t.Locale == Locales.Default ? 0 : 1)
                .ThenBy(t => t.Locale)
                .Select(t => new BuildTranslationDto(t.Locale, t.Title, t.Summary, t.Description))
                .ToList(),
            build.Components.OrderBy(c => c.SortOrder).Select(c => ToComponentDto(c, Locales.Default)).ToList(),
            GalleryIds(build),
            build.CreatedAt,
            build.UpdatedAt,
            Conditions(build, Locales.Default),
            AllPartsHaveCondition(build));
    }
}
