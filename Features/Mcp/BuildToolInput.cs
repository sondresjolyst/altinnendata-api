using System.Text.Json.Serialization;
using FluentValidation;
using altinnendata_api.Features.Builds;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>An image on a build, given as an existing image id or as a URL to import. Exactly one must be set.</summary>
    public sealed record BuildImageRef(string? Id, string? Url)
    {
        /// <summary>Kept out of JSON, so the tool input schema shows only id and url.</summary>
        [JsonIgnore]
        public bool IsValid => string.IsNullOrWhiteSpace(Id) != string.IsNullOrWhiteSpace(Url);
    }

    /// <summary>
    /// A partial edit of a build. A null field keeps the current value. A given list replaces the whole list.
    /// </summary>
    public sealed class BuildToolInput
    {
        public string? Category { get; set; }
        public string? Availability { get; set; }
        public int? BuildClassId { get; set; }
        public int? PriceNok { get; set; }
        public DateOnly? BuiltOn { get; set; }
        public DateOnly? SoldOn { get; set; }
        public string? FinnUrl { get; set; }
        public bool? Published { get; set; }
        public int? SortOrder { get; set; }
        public List<BuildTranslationInput>? Translations { get; set; }
        public List<BuildComponentInput>? Components { get; set; }
        public List<BuildImageRef>? Images { get; set; }

        /// <summary>Names of optional fields to set to null: category, buildClassId, priceNok, builtOn, soldOn, finnUrl.</summary>
        public List<string>? Clear { get; set; }

        public static readonly IReadOnlyList<string> ClearableFields = ["category", "buildClassId", "priceNok", "builtOn", "soldOn", "finnUrl"];

        internal bool HasValueFor(string field) => field switch
        {
            "category" => Category is not null,
            "buildClassId" => BuildClassId is not null,
            "priceNok" => PriceNok is not null,
            "builtOn" => BuiltOn is not null,
            "soldOn" => SoldOn is not null,
            "finnUrl" => FinnUrl is not null,
            _ => false
        };

        /// <summary>
        /// The current build with this input laid over it. The result is not validated.
        /// <paramref name="resolvedImageIds"/> is the final ordered image id list for the given <see cref="Images"/>:
        /// one id for each reference in the same order, with the references that could not be resolved left out. It
        /// becomes the build's image list as it is, so the caller resolves every reference before the merge. It is
        /// ignored when <see cref="Images"/> is null.
        /// </summary>
        public CreateBuildDto MergeOnto(PcBuild current, IReadOnlyList<string> resolvedImageIds)
        {
            var dto = BuildSnapshot.From(current).ToInput();

            if (Category is not null) dto.Category = Category;
            if (Availability is not null) dto.Availability = Availability;
            if (BuildClassId is not null) dto.BuildClassId = BuildClassId;
            if (PriceNok is not null) dto.PriceNok = PriceNok;
            if (BuiltOn is not null) dto.BuiltOn = BuiltOn;
            if (SoldOn is not null) dto.SoldOn = SoldOn;
            if (FinnUrl is not null) dto.FinnUrl = FinnUrl;
            if (Published is not null) dto.Published = Published.Value;
            if (SortOrder is not null) dto.SortOrder = SortOrder.Value;

            if (Translations is not null) dto.Translations = [.. Translations];
            if (Components is not null) dto.Components = [.. Components];
            if (Images is not null) dto.ImageIds = [.. resolvedImageIds];

            foreach (var field in Clear ?? [])
            {
                switch (field)
                {
                    case "category": dto.Category = null; break;
                    case "buildClassId": dto.BuildClassId = null; break;
                    case "priceNok": dto.PriceNok = null; break;
                    case "builtOn": dto.BuiltOn = null; break;
                    case "soldOn": dto.SoldOn = null; break;
                    case "finnUrl": dto.FinnUrl = null; break;
                }
            }

            return dto;
        }
    }

    public sealed class BuildToolInputValidator : AbstractValidator<BuildToolInput>
    {
        public const int MaxParts = 50;
        public const int MaxImages = 50;

        public BuildToolInputValidator()
        {
            RuleFor(x => x.Components)
                .Must(c => c!.Count <= MaxParts)
                .WithMessage($"Too many parts (max {MaxParts}).")
                .When(x => x.Components is not null);

            RuleFor(x => x.Images)
                .Must(i => i!.Count <= MaxImages)
                .WithMessage($"Too many images (max {MaxImages}).")
                .When(x => x.Images is not null);

            RuleForEach(x => x.Images)
                .Must(i => i is not null && i.IsValid)
                .WithMessage("An image needs exactly one of id or url.")
                .When(x => x.Images is not null);

            RuleForEach(x => x.Clear)
                .Must(f => f is not null && BuildToolInput.ClearableFields.Contains(f))
                .WithMessage("Unknown field to clear.")
                .When(x => x.Clear is not null);

            RuleForEach(x => x.Translations)
                .NotNull()
                .WithMessage("A translation cannot be null.")
                .When(x => x.Translations is not null);

            RuleForEach(x => x.Components)
                .NotNull()
                .WithMessage("A part cannot be null.")
                .When(x => x.Components is not null);

            RuleFor(x => x)
                .Must(x => !(x.Clear ?? []).Any(x.HasValueFor))
                .WithMessage("Give a value or clear the field, not both.");
        }
    }
}
