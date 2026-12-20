using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.Components;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

public class PartTranslationTests : TestBase
{
    private static async Task<ComponentCategory> SeedCategoryAsync(ApplicationDbContext db)
    {
        var category = new ComponentCategory
        {
            Key = "case",
            Translations =
            [
                new ComponentCategoryTranslation { Locale = "no", Name = "Kabinett" },
                new ComponentCategoryTranslation { Locale = "en", Name = "Case" }
            ]
        };
        db.ComponentCategories.Add(category);
        await db.SaveChangesAsync();
        return category;
    }

    [Fact]
    public async Task CreatePart_StoresFilledTranslationsAndDropsEmptyOnes()
    {
        await using var db = CreateDbContext();
        var category = await SeedCategoryAsync(db);

        var ok = Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput
        {
            CategoryId = category.Id,
            Name = "Standard ATX-kabinett",
            Details = "Svart",
            Translations = [new PartTranslationDto("EN", " Standard ATX case ", "  "), new PartTranslationDto("en-x", null, null)]
        }, db, default));

        var translation = Assert.Single(ok.Value!.Translations);
        Assert.Equal(new PartTranslationDto("en", "Standard ATX case", null), translation);
    }

    [Fact]
    public async Task UpdatePart_ReplacesTranslations()
    {
        await using var db = CreateDbContext();
        var category = await SeedCategoryAsync(db);
        var created = Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput
        {
            CategoryId = category.Id,
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", null, "Old")]
        }, db, default));

        var ok = Assert.IsType<Ok<PartDto>>(await Parts.Update(created.Value!.Id, new PartInput
        {
            CategoryId = category.Id,
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", null, "New")]
        }, db, default));

        Assert.Equal("New", Assert.Single(ok.Value!.Translations).Details);
        Assert.Equal(1, await db.ComponentPartTranslations.CountAsync());
    }

    [Fact]
    public async Task UpdatePart_WithoutTranslations_KeepsTheStoredOnes()
    {
        await using var db = CreateDbContext();
        var category = await SeedCategoryAsync(db);
        var created = Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput
        {
            CategoryId = category.Id,
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", null, "Kept")]
        }, db, default));

        var ok = Assert.IsType<Ok<PartDto>>(await Parts.Update(created.Value!.Id, new PartInput
        {
            CategoryId = category.Id,
            Name = "Pop Air 2",
            Translations = null
        }, db, default));

        Assert.Equal("Kept", Assert.Single(ok.Value!.Translations).Details);
    }

    [Fact]
    public void Validators_AcceptAMissingTranslationList()
    {
        Assert.True(new PartValidator().Validate(new PartInput { CategoryId = 1, Name = "X", Translations = null }).IsValid);
        Assert.True(new CreateBuildValidator().Validate(new CreateBuildDto
        {
            Translations = [new BuildTranslationInput { Locale = "no", Title = "PC" }],
            Components = [new BuildComponentInput { Name = "Vifte", Translations = null }]
        }).IsValid);
    }

    [Fact]
    public void PartValidator_RefusesDefaultAndRepeatedLocales()
    {
        var validator = new PartValidator();

        Assert.False(validator.Validate(new PartInput
        {
            CategoryId = 1, Name = "X", Translations = [new PartTranslationDto("no", "X", null)]
        }).IsValid);
        Assert.False(validator.Validate(new PartInput
        {
            CategoryId = 1, Name = "X", Translations = [new PartTranslationDto("en", "A", null), new PartTranslationDto("EN", "B", null)]
        }).IsValid);
        Assert.False(validator.Validate(new PartInput
        {
            CategoryId = 1, Name = "X", Translations = [new PartTranslationDto("de", "A", null)]
        }).IsValid);
        Assert.True(validator.Validate(new PartInput
        {
            CategoryId = 1, Name = "X", Translations = [new PartTranslationDto("en", "A", "B")]
        }).IsValid);
    }

    [Fact]
    public void BuildValidator_RefusesDefaultLocaleOnALine()
    {
        var dto = new CreateBuildDto
        {
            Translations = [new BuildTranslationInput { Locale = "no", Title = "PC" }],
            Components = [new BuildComponentInput { Name = "Vifte", Translations = [new PartTranslationDto("no", "Fan", null)] }]
        };

        Assert.False(new CreateBuildValidator().Validate(dto).IsValid);
    }

    [Fact]
    public async Task CreateBuild_StoresLineTranslations()
    {
        await using var db = CreateDbContext();

        var created = Assert.IsType<Created<BuildAdminDto>>(await BuildCommands.Create(new CreateBuildDto
        {
            Translations = [new BuildTranslationInput { Locale = "no", Title = "Gaming-PC" }],
            Components =
            [
                new BuildComponentInput
                {
                    Name = "Vannkjøling 240 mm",
                    Details = "Med RGB-vifter",
                    Translations = [new PartTranslationDto("en", "Water cooling 240 mm", "With RGB fans")]
                }
            ]
        }, CreateBuildService(db), AdminUser, default));

        var line = Assert.Single(created.Value!.Components);
        Assert.Equal("Vannkjøling 240 mm", line.Name);
        Assert.Equal(new PartTranslationDto("en", "Water cooling 240 mm", "With RGB fans"), Assert.Single(line.Translations));
    }

    private static PcBuildComponent CatalogLine(string? lineDetails = null, IEnumerable<PcBuildComponentTranslation>? lineTranslations = null) => new()
    {
        Details = lineDetails,
        Translations = lineTranslations?.ToList() ?? [],
        ComponentPart = new ComponentPart
        {
            Name = "Pop Air, svart",
            Details = "Med glassvegg",
            Manufacturer = new ComponentManufacturer { Name = "Fractal Design" },
            Translations = [new ComponentPartTranslation { Locale = "en", Name = "Pop Air, black", Details = "With a glass side panel" }]
        }
    };

    [Fact]
    public void ToComponentDto_UsesThePartsTranslationInItsLocale()
    {
        var en = BuildMapping.ToComponentDto(CatalogLine(), "en");
        var no = BuildMapping.ToComponentDto(CatalogLine(), "no");

        Assert.Equal("Fractal Design Pop Air, black", en.Name);
        Assert.Equal("With a glass side panel", en.Details);
        Assert.Equal("Fractal Design Pop Air, svart", no.Name);
        Assert.Equal("Med glassvegg", no.Details);
    }

    [Fact]
    public void ToComponentDto_LineTextWinsOverThePart()
    {
        var line = CatalogLine("Testet og fungerer", [new PcBuildComponentTranslation { Locale = "en", Details = "Tested and working" }]);

        Assert.Equal("Tested and working", BuildMapping.ToComponentDto(line, "en").Details);
        Assert.Equal("Testet og fungerer", BuildMapping.ToComponentDto(line, "no").Details);
    }

    [Fact]
    public void ToComponentDto_FallsBackToTheDefaultLocale()
    {
        var line = new PcBuildComponent { Name = "Vifte", Details = "Stille" };

        var en = BuildMapping.ToComponentDto(line, "en");

        Assert.Equal("Vifte", en.Name);
        Assert.Equal("Stille", en.Details);
    }
}

/// <summary>Updates against Postgres, where the unique index on part and locale is enforced.</summary>
[Collection("postgres")]
public class PartTranslationPostgresTests(PostgresDatabase postgres)
{
    [Fact]
    public async Task UpdatePart_ChangesAndRemovesTranslationsWithoutBreakingTheUniqueIndex()
    {
        await using var db = await postgres.NewContextAsync();
        var category = new ComponentCategory { Key = "case", Translations = [new ComponentCategoryTranslation { Locale = "no", Name = "Kabinett" }] };
        db.ComponentCategories.Add(category);
        await db.SaveChangesAsync();

        var created = Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput
        {
            CategoryId = category.Id,
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", "Old", "Old")]
        }, db, default));

        var changed = Assert.IsType<Ok<PartDto>>(await Parts.Update(created.Value!.Id, new PartInput
        {
            CategoryId = category.Id,
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", "New", null)]
        }, db, default));
        Assert.Equal(new PartTranslationDto("en", "New", null), Assert.Single(changed.Value!.Translations));

        var cleared = Assert.IsType<Ok<PartDto>>(await Parts.Update(created.Value.Id, new PartInput
        {
            CategoryId = category.Id,
            Name = "Pop Air",
            Translations = []
        }, db, default));
        Assert.Empty(cleared.Value!.Translations);
    }
}
