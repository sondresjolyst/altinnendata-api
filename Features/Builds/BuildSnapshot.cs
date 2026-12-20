using altinnendata_api.Constants;
using altinnendata_api.Features.Components;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Builds
{
    /// <summary>
    /// A build as a version stores it: every field the admin form saves. <see cref="ToInput"/> reads it back into the
    /// input a save takes, so a restore and an approved suggestion go through the same save as the form.
    /// </summary>
    public sealed record BuildSnapshot(
        string? Category,
        string Availability,
        int? BuildClassId,
        int? PriceNok,
        DateOnly? BuiltOn,
        DateOnly? SoldOn,
        string? FinnUrl,
        bool Published,
        int SortOrder,
        IReadOnlyList<BuildSnapshotTranslation> Translations,
        IReadOnlyList<BuildSnapshotComponent> Components,
        IReadOnlyList<string> ImageIds)
    {
        /// <summary>The build as it is now. Its translations, parts with their translations, and images must be loaded.</summary>
        public static BuildSnapshot From(PcBuild b) => new(
            b.Category,
            b.Availability.ToString(),
            b.BuildClassId,
            b.PriceNok,
            b.BuiltOn,
            b.SoldOn,
            b.FinnUrl,
            b.Published,
            b.SortOrder,
            b.Translations
                .OrderBy(t => Array.IndexOf(Locales.Supported, t.Locale) is var i and >= 0 ? i : int.MaxValue)
                .Select(t => new BuildSnapshotTranslation(t.Locale, t.Title, t.Summary, t.Description))
                .ToList(),
            b.Components
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .Select(c => new BuildSnapshotComponent(
                    c.ComponentPartId, c.ComponentCategoryId, c.ComponentConditionId, c.Name, c.Details, c.SortOrder,
                    c.Translations.OrderBy(t => t.Locale, StringComparer.Ordinal)
                        .Select(t => new PartTranslationDto(t.Locale, t.Name, t.Details)).ToList()))
                .ToList(),
            b.Images.OrderBy(i => i.SortOrder).Select(i => i.ContentImageId).ToList());

        /// <summary>
        /// The build as <paramref name="input"/> would save it, in the input's order. A known availability is stored by
        /// its name, so it compares equal to a snapshot <see cref="From"/> made.
        /// </summary>
        public static BuildSnapshot FromInput(CreateBuildDto input) => new(
            input.Category,
            Enum.TryParse<BuildAvailability>(input.Availability, ignoreCase: true, out var availability)
                && BuildValidator<CreateBuildDto>.IsAvailabilityName(input.Availability)
                ? availability.ToString()
                : input.Availability,
            input.BuildClassId,
            input.PriceNok,
            input.BuiltOn,
            input.SoldOn,
            input.FinnUrl,
            input.Published,
            input.SortOrder,
            input.Translations.Select(t => new BuildSnapshotTranslation(t.Locale, t.Title, t.Summary, t.Description)).ToList(),
            input.Components
                .Select(c => new BuildSnapshotComponent(
                    c.ComponentPartId, c.ComponentCategoryId, c.ComponentConditionId, c.Name, c.Details, c.SortOrder,
                    (c.Translations ?? []).ToList()))
                .ToList(),
            input.ImageIds.ToList());

        public CreateBuildDto ToInput() => new()
        {
            Category = Category,
            Availability = Availability,
            BuildClassId = BuildClassId,
            PriceNok = PriceNok,
            BuiltOn = BuiltOn,
            SoldOn = SoldOn,
            FinnUrl = FinnUrl,
            Published = Published,
            SortOrder = SortOrder,
            Translations = Translations
                .Select(t => new BuildTranslationInput { Locale = t.Locale, Title = t.Title, Summary = t.Summary, Description = t.Description })
                .ToList(),
            Components = Components
                .Select(c => new BuildComponentInput
                {
                    ComponentPartId = c.ComponentPartId,
                    ComponentCategoryId = c.ComponentCategoryId,
                    ComponentConditionId = c.ComponentConditionId,
                    Name = c.Name,
                    Details = c.Details,
                    SortOrder = c.SortOrder,
                    Translations = c.Translations.ToList()
                })
                .ToList(),
            ImageIds = ImageIds.ToList()
        };
    }

    /// <summary>One translation in a <see cref="BuildSnapshot"/>.</summary>
    public sealed record BuildSnapshotTranslation(string Locale, string Title, string? Summary, string? Description);

    /// <summary>One parts list line in a <see cref="BuildSnapshot"/>, with its text in the other locales.</summary>
    public sealed record BuildSnapshotComponent(
        int? ComponentPartId,
        int? ComponentCategoryId,
        int? ComponentConditionId,
        string? Name,
        string? Details,
        int SortOrder,
        IReadOnlyList<PartTranslationDto> Translations);
}
