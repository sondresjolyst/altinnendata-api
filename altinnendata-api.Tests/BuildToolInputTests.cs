using altinnendata_api.Features.Builds;
using altinnendata_api.Features.Components;
using altinnendata_api.Features.Mcp;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

public class BuildToolInputTests
{
    private static PcBuild Current() => new()
    {
        Id = 1,
        Slug = "gaming-pc",
        Category = "gaming",
        Availability = BuildAvailability.Reserved,
        BuildClassId = 3,
        PriceNok = 12000,
        BuiltOn = new DateOnly(2026, 3, 4),
        SoldOn = new DateOnly(2026, 5, 6),
        FinnUrl = "https://www.finn.no/1",
        Published = true,
        SortOrder = 7,
        Translations =
        [
            new PcBuildTranslation { Locale = "nb", Title = "Spill-PC", Summary = "Kort", Description = "Lang" },
            new PcBuildTranslation { Locale = "en", Title = "Gaming PC", Summary = "Short", Description = "Long" }
        ],
        Components =
        [
            new PcBuildComponent
            {
                Id = 10, ComponentPartId = 5, ComponentCategoryId = 2, ComponentConditionId = 4,
                Name = "CPU", Details = "8 cores", SortOrder = 1,
                Translations = [new PcBuildComponentTranslation { Locale = "en", Name = "Processor", Details = "8 cores en" }]
            }
        ],
        Images =
        [
            new PcBuildImage { ContentImageId = "b", SortOrder = 1 },
            new PcBuildImage { ContentImageId = "a", SortOrder = 0 }
        ]
    };

    [Fact]
    public void Empty_input_keeps_every_scalar()
    {
        var dto = new BuildToolInput().MergeOnto(Current(), []);

        Assert.Equal("gaming", dto.Category);
        Assert.Equal("Reserved", dto.Availability);
        Assert.Equal(3, dto.BuildClassId);
        Assert.Equal(12000, dto.PriceNok);
        Assert.Equal(new DateOnly(2026, 3, 4), dto.BuiltOn);
        Assert.Equal(new DateOnly(2026, 5, 6), dto.SoldOn);
        Assert.Equal("https://www.finn.no/1", dto.FinnUrl);
        Assert.True(dto.Published);
        Assert.Equal(7, dto.SortOrder);
    }

    [Fact]
    public void Given_scalars_overwrite_only_those()
    {
        var dto = new BuildToolInput { PriceNok = 9000, Published = false, Availability = "Sold" }.MergeOnto(Current(), []);

        Assert.Equal(9000, dto.PriceNok);
        Assert.False(dto.Published);
        Assert.Equal("Sold", dto.Availability);
        Assert.Equal("gaming", dto.Category);
        Assert.Equal(7, dto.SortOrder);
    }

    [Fact]
    public void Null_components_keep_parts_conditions_and_part_translations()
    {
        var dto = new BuildToolInput().MergeOnto(Current(), []);

        var part = Assert.Single(dto.Components);
        Assert.Equal(5, part.ComponentPartId);
        Assert.Equal(2, part.ComponentCategoryId);
        Assert.Equal(4, part.ComponentConditionId);
        Assert.Equal("CPU", part.Name);
        Assert.Equal("8 cores", part.Details);
        var tr = Assert.Single(part.Translations!);
        Assert.Equal(new PartTranslationDto("en", "Processor", "8 cores en"), tr);
    }

    [Fact]
    public void Given_components_replace_the_whole_list()
    {
        var dto = new BuildToolInput
        {
            Components = [new BuildComponentInput { Name = "GPU", SortOrder = 0 }]
        }.MergeOnto(Current(), []);

        var part = Assert.Single(dto.Components);
        Assert.Equal("GPU", part.Name);
        Assert.Null(part.ComponentPartId);
    }

    [Fact]
    public void Null_translations_keep_and_given_translations_replace()
    {
        var kept = new BuildToolInput().MergeOnto(Current(), []);
        Assert.Equal(2, kept.Translations.Count);

        var replaced = new BuildToolInput
        {
            Translations = [new BuildTranslationInput { Locale = "nb", Title = "Ny" }]
        }.MergeOnto(Current(), []);
        var t = Assert.Single(replaced.Translations);
        Assert.Equal("Ny", t.Title);
    }

    [Fact]
    public void Null_images_keep_order_and_given_images_use_resolved_ids()
    {
        var kept = new BuildToolInput().MergeOnto(Current(), ["x"]);
        Assert.Equal(["a", "b"], kept.ImageIds);

        var replaced = new BuildToolInput { Images = [new BuildImageRef("z", null)] }.MergeOnto(Current(), ["z", "y"]);
        Assert.Equal(["z", "y"], replaced.ImageIds);

        Assert.Empty(new BuildToolInput { Images = [] }.MergeOnto(Current(), []).ImageIds);
    }

    [Fact]
    public void Merge_does_not_change_the_current_build()
    {
        var current = Current();
        new BuildToolInput { PriceNok = 1, Components = [] }.MergeOnto(current, []);
        Assert.Equal(12000, current.PriceNok);
        Assert.Single(current.Components);
    }

    [Theory]
    [InlineData("abc", null, true)]
    [InlineData(null, "https://example.com/a.jpg", true)]
    [InlineData("abc", "https://example.com/a.jpg", false)]
    [InlineData(null, null, false)]
    [InlineData("", "", false)]
    [InlineData(" ", null, false)]
    public void Image_ref_needs_exactly_one_of_id_or_url(string? id, string? url, bool valid)
    {
        Assert.Equal(valid, new BuildImageRef(id, url).IsValid);
    }

    [Fact]
    public void Input_validator_flags_bad_image_refs()
    {
        var bad = new BuildToolInput { Images = [new BuildImageRef("a", "https://x"), new BuildImageRef("b", null)] };
        var result = new BuildToolInputValidator().Validate(bad);
        Assert.False(result.IsValid);

        var good = new BuildToolInput { Images = [new BuildImageRef("b", null)] };
        Assert.True(new BuildToolInputValidator().Validate(good).IsValid);
        Assert.True(new BuildToolInputValidator().Validate(new BuildToolInput()).IsValid);
    }

    [Theory]
    [InlineData("category")]
    [InlineData("buildClassId")]
    [InlineData("priceNok")]
    [InlineData("builtOn")]
    [InlineData("soldOn")]
    [InlineData("finnUrl")]
    public void Clear_sets_the_named_field_to_null_and_keeps_the_rest(string field)
    {
        var dto = new BuildToolInput { Clear = [field] }.MergeOnto(Current(), []);

        var values = new Dictionary<string, object?>
        {
            ["category"] = dto.Category, ["buildClassId"] = dto.BuildClassId, ["priceNok"] = dto.PriceNok,
            ["builtOn"] = dto.BuiltOn, ["soldOn"] = dto.SoldOn, ["finnUrl"] = dto.FinnUrl,
        };
        var kept = new Dictionary<string, object?>
        {
            ["category"] = "gaming", ["buildClassId"] = 3, ["priceNok"] = 12000,
            ["builtOn"] = new DateOnly(2026, 3, 4), ["soldOn"] = new DateOnly(2026, 5, 6), ["finnUrl"] = "https://www.finn.no/1",
        };
        Assert.Equal(BuildToolInput.ClearableFields.Order(), values.Keys.Order());
        foreach (var (name, value) in values)
            Assert.Equal(name == field ? null : kept[name], value);
        Assert.Single(dto.Components);
    }

    [Fact]
    public void Validator_refuses_unknown_clear_name_and_value_plus_clear()
    {
        var v = new BuildToolInputValidator();
        Assert.False(v.Validate(new BuildToolInput { Clear = ["published"] }).IsValid);

        var both = v.Validate(new BuildToolInput { PriceNok = 5, Clear = ["priceNok"] });
        Assert.False(both.IsValid);
        Assert.Contains(both.Errors, e => e.ErrorMessage == "Give a value or clear the field, not both.");

        Assert.True(v.Validate(new BuildToolInput { Clear = ["finnUrl"] }).IsValid);
    }

    [Fact]
    public void Validator_refuses_null_list_elements_without_throwing()
    {
        var v = new BuildToolInputValidator();

        Assert.False(v.Validate(new BuildToolInput { Images = [null!] }).IsValid);
        Assert.False(v.Validate(new BuildToolInput { Clear = [null!] }).IsValid);
        Assert.False(v.Validate(new BuildToolInput { Translations = [null!] }).IsValid);
        Assert.False(v.Validate(new BuildToolInput { Components = [null!] }).IsValid);
    }

    [Fact]
    public void Validator_caps_parts_and_images_at_fifty()
    {
        var v = new BuildToolInputValidator();
        var parts = Enumerable.Range(0, 51).Select(i => new BuildComponentInput { Name = $"Del {i}" }).ToList();
        var images = Enumerable.Range(0, 51).Select(i => new BuildImageRef($"img{i}", null)).ToList();

        var tooMany = v.Validate(new BuildToolInput { Components = parts, Images = images });
        Assert.Contains(tooMany.Errors, e => e.ErrorMessage.Contains("50") && e.ErrorMessage.Contains("parts"));
        Assert.Contains(tooMany.Errors, e => e.ErrorMessage.Contains("50") && e.ErrorMessage.Contains("images"));

        Assert.True(v.Validate(new BuildToolInput { Components = parts[..50], Images = images[..50] }).IsValid);
    }
}
