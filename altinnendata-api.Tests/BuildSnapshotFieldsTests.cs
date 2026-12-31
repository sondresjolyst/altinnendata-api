using altinnendata_api.Features.Builds;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The field by field compare and apply that suggestions use.</summary>
public class BuildSnapshotFieldsTests
{
    private static BuildSnapshot Build() => new(
        Category: "gaming",
        Availability: "Available",
        BuildClassId: 1,
        PriceNok: 10000,
        BuiltOn: new DateOnly(2026, 1, 2),
        SoldOn: null,
        FinnUrl: null,
        Published: true,
        SortOrder: 0,
        Translations:
        [
            new BuildSnapshotTranslation("no", "Gaming-PC", "Rask", "Norsk"),
            new BuildSnapshotTranslation("en", "Gaming PC", "Fast", "English")
        ],
        Components: [new BuildSnapshotComponent(null, null, 5, "Ryzen 7", null, 0, [])],
        ImageIds: ["a", "b"]);

    private static BuildSnapshotComponent Part(int conditionId) => new(null, null, conditionId, "Ryzen 7", null, 0, []);

    [Fact]
    public void Changed_is_empty_for_the_same_build()
    {
        Assert.Empty(BuildSnapshotFields.Changed(Build(), Build()));
    }

    [Fact]
    public void Changed_names_each_scalar_that_differs()
    {
        var proposed = Build() with
        {
            Category = null, Availability = "Sold", BuildClassId = 2, PriceNok = 9000, BuiltOn = null,
            SoldOn = new DateOnly(2026, 2, 3), FinnUrl = "https://finn.no/1", Published = false, SortOrder = 4
        };

        Assert.Equal(
            ["category", "availability", "buildClassId", "priceNok", "builtOn", "soldOn", "finnUrl", "published", "sortOrder"],
            BuildSnapshotFields.Changed(Build(), proposed));
    }

    [Fact]
    public void Changed_names_the_parts_and_the_images_as_whole_lists()
    {
        var proposed = Build() with { Components = [Part(6)], ImageIds = ["b", "a"] };

        Assert.Equal(["components", "images"], BuildSnapshotFields.Changed(Build(), proposed));
    }

    [Fact]
    public void Changed_names_a_translation_by_its_locale()
    {
        var baseline = Build();
        var proposed = baseline with
        {
            Translations = [baseline.Translations[0] with { Summary = "Raskere" }, baseline.Translations[1]]
        };

        Assert.Equal(["translation:no"], BuildSnapshotFields.Changed(baseline, proposed));
    }

    [Fact]
    public void Changed_ignores_the_order_of_the_translations()
    {
        var baseline = Build();
        var proposed = baseline with { Translations = [baseline.Translations[1], baseline.Translations[0]] };

        Assert.Empty(BuildSnapshotFields.Changed(baseline, proposed));
    }

    [Fact]
    public void Changed_counts_a_removed_or_added_locale_as_that_locale()
    {
        var baseline = Build();
        var onlyNo = baseline with { Translations = [baseline.Translations[0]] };

        Assert.Equal(["translation:en"], BuildSnapshotFields.Changed(baseline, onlyNo));
        Assert.Equal(["translation:en"], BuildSnapshotFields.Changed(onlyNo, baseline));
    }

    [Fact]
    public void Apply_takes_only_the_given_fields_from_the_proposal()
    {
        var current = Build() with { PriceNok = 12000, Components = [Part(7)] };
        var proposed = Build() with { PriceNok = 9000, Components = [Part(6)], Category = "office" };

        var applied = BuildSnapshotFields.Apply(current, proposed, ["components"]);

        Assert.Equal(12000, applied.PriceNok);
        Assert.Equal("gaming", applied.Category);
        Assert.Equal(6, Assert.Single(applied.Components).ComponentConditionId);

        // Every field a proposal changes lands in its own field.
        var everything = Build() with
        {
            Category = null, Availability = "Sold", BuildClassId = 2, PriceNok = 9000, BuiltOn = new DateOnly(2025, 6, 7),
            SoldOn = new DateOnly(2026, 2, 3), FinnUrl = "https://finn.no/1", Published = false, SortOrder = 4,
            Components = [Part(6)], ImageIds = ["b"],
            Translations = [new BuildSnapshotTranslation("no", "Ny", "Ny kort", "Ny lang")]
        };
        Assert.Empty(BuildSnapshotFields.Changed(everything, BuildSnapshotFields.Apply(Build(), everything, BuildSnapshotFields.Changed(Build(), everything))));
    }

    [Fact]
    public void Apply_replaces_adds_and_removes_single_locales_and_keeps_the_stored_order()
    {
        var current = Build();
        var proposed = current with
        {
            Translations = [new BuildSnapshotTranslation("no", "Ny tittel", null, null)]
        };

        var changedNo = BuildSnapshotFields.Apply(current, proposed, ["translation:no"]);
        Assert.Equal(["no", "en"], changedNo.Translations.Select(t => t.Locale));
        Assert.Equal(("Ny tittel", "Gaming PC"), (changedNo.Translations[0].Title, changedNo.Translations[1].Title));

        var removedEn = BuildSnapshotFields.Apply(current, proposed, ["translation:en"]);
        Assert.Equal("Gaming-PC", Assert.Single(removedEn.Translations).Title);

        var onlyNo = current with { Translations = [current.Translations[0]] };
        var addedEn = BuildSnapshotFields.Apply(onlyNo, current with { Translations = [current.Translations[1], current.Translations[0]] }, ["translation:en"]);
        Assert.Equal(["no", "en"], addedEn.Translations.Select(t => t.Locale));
    }

    [Fact]
    public void Apply_with_no_fields_is_the_current_build()
    {
        var current = Build();

        Assert.True(BuildSnapshotFields.Same(current, BuildSnapshotFields.Apply(current, Build() with { PriceNok = 1 }, [])));
    }

    [Fact]
    public void Apply_refuses_an_unknown_field()
    {
        Assert.Throws<ArgumentException>(() => BuildSnapshotFields.Apply(Build(), Build(), ["slug"]));
    }

    [Fact]
    public void Outdated_is_false_when_only_other_fields_changed()
    {
        var baseline = Build();
        var proposed = baseline with { PriceNok = 9000 };
        var current = baseline with { Components = [Part(6)], Translations = [baseline.Translations[0]] };

        Assert.False(BuildSnapshotFields.Outdated(baseline, proposed, current));
    }

    [Fact]
    public void Outdated_is_true_when_a_changed_field_changed_on_the_build()
    {
        var baseline = Build();

        Assert.True(BuildSnapshotFields.Outdated(baseline, baseline with { PriceNok = 9000 }, baseline with { PriceNok = 11000 }));
    }

    [Fact]
    public void Outdated_is_true_when_the_change_is_already_in_place()
    {
        var baseline = Build();
        var proposed = baseline with { PriceNok = 9000 };

        Assert.True(BuildSnapshotFields.Outdated(baseline, proposed, proposed));
        Assert.True(BuildSnapshotFields.Outdated(baseline, baseline, baseline));
    }

    [Fact]
    public void Outdated_looks_at_one_locale_at_a_time()
    {
        var baseline = Build();
        var proposed = baseline with { Translations = [baseline.Translations[0] with { Title = "Ny" }, baseline.Translations[1]] };
        var current = baseline with { Translations = [baseline.Translations[0], baseline.Translations[1] with { Title = "New" }] };

        Assert.False(BuildSnapshotFields.Outdated(baseline, proposed, current));
    }
}
