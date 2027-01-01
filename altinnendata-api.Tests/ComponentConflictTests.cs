using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using altinnendata_api.Features.ComponentConditions;
using altinnendata_api.Features.Components;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Category, condition and manufacturer writes that clash with an existing key, locale or name.</summary>
[Collection("postgres")]
public class ComponentConflictTests(PostgresDatabase postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string PreviousMigration = "20261228104453_AddCompanyCountry";

    private static CategoryInput Category(string key, List<CategoryTranslationInput>? translations = null) => new()
    {
        Key = key,
        Translations = translations ?? [new("no", "Kjøler"), new("en", "Cooler")]
    };

    private static ComponentConditionInput Condition(string key) => new()
    {
        Key = key,
        Translations = [new("no", "Brukt"), new("en", "Used")]
    };

    private static ApplicationDbContext With(ApplicationDbContext existing, IInterceptor interceptor) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(existing.Database.GetConnectionString())
            .AddInterceptors(interceptor)
            .Options);

    private static int Status(IResult result) => Assert.IsType<ProblemHttpResult>(result).StatusCode;

    [Fact]
    public void Category_with_the_same_locale_in_another_case_is_refused()
    {
        var result = new CategoryValidator().Validate(Category("cooler", [new("no", "Kjøler"), new("NO", "Kjøler 2")]));

        Assert.Contains(result.Errors, e => e.ErrorMessage == PartTranslationRules.DuplicateLocaleMessage);
    }

    [Fact]
    public void Category_translation_without_a_locale_is_refused()
    {
        var result = new CategoryValidator().Validate(Category("cooler", [new("no", "Kjøler"), new(null!, "Cooler")]));

        Assert.Contains("Translations[1].Locale", result.ToDictionary().Keys);
    }

    [Fact]
    public void Condition_translation_without_a_locale_is_refused()
    {
        var result = new ComponentConditionValidator().Validate(new ComponentConditionInput
        {
            Key = "brukt",
            Translations = [new("no", "Brukt"), new(null!, "Used")]
        });

        Assert.Contains("Translations[1].Locale", result.ToDictionary().Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Category_with_no_translation_list_or_an_empty_entry_is_refused(bool noList)
    {
        var result = new CategoryValidator().Validate(new CategoryInput { Key = "cooler", Translations = noList ? null! : [null!] });

        Assert.Contains("Translations", result.ToDictionary().Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Condition_with_no_translation_list_or_an_empty_entry_is_refused(bool noList)
    {
        var result = new ComponentConditionValidator().Validate(new ComponentConditionInput
        {
            Key = "brukt",
            Translations = noList ? null! : [null!]
        });

        Assert.Contains("Translations", result.ToDictionary().Keys);
    }

    [Fact]
    public async Task Category_create_racing_another_create_of_the_same_key_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        await using var creating = With(db, new AfterFirstQuery(async () =>
        {
            await using var other = postgres.NewContextOn(db);
            Assert.IsType<Ok<CategoryDto>>(await Categories.Create(Category("cooler"), other, Ct));
        }));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Categories.Create(Category("cooler"), creating, Ct)));
    }

    [Fact]
    public async Task Category_update_replaces_the_key_and_translations()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Assert.IsType<Ok<CategoryDto>>(await Categories.Create(Category("cooler"), db, Ct)).Value!;

        await using var updating = postgres.NewContextOn(db);
        var result = await Categories.Update(created.Id, Category("fan", [new("no", "Vifte")]), updating, Ct);

        var updated = Assert.IsType<Ok<CategoryDto>>(result).Value!;
        Assert.Equal(("fan", "Vifte"), (updated.Key, updated.Name));
        Assert.Equal([new CategoryTranslationInput("no", "Vifte")], updated.Translations);
    }

    [Fact]
    public async Task Category_update_to_a_key_another_category_has_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        await Categories.Create(Category("fan"), db, Ct);
        var created = Assert.IsType<Ok<CategoryDto>>(await Categories.Create(Category("cooler"), db, Ct)).Value!;

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Categories.Update(created.Id, Category("fan"), db, Ct)));
    }

    [Fact]
    public async Task Category_update_racing_another_create_of_the_same_key_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Assert.IsType<Ok<CategoryDto>>(await Categories.Create(Category("cooler"), db, Ct)).Value!;
        await using var updating = With(db, new AfterQueryContaining("EXISTS", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            Assert.IsType<Ok<CategoryDto>>(await Categories.Create(Category("fan"), other, Ct));
        }));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Categories.Update(created.Id, Category("fan"), updating, Ct)));
    }

    [Fact]
    public async Task Condition_create_racing_another_create_of_the_same_key_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        await using var creating = With(db, new AfterFirstQuery(async () =>
        {
            await using var other = postgres.NewContextOn(db);
            Assert.IsType<Ok<ComponentConditionDto>>(await ComponentConditionEndpoints.Create(Condition("brukt"), other, Ct));
        }));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await ComponentConditionEndpoints.Create(Condition("brukt"), creating, Ct)));
    }

    [Fact]
    public async Task Condition_update_replaces_the_key_and_translations()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Assert.IsType<Ok<ComponentConditionDto>>(await ComponentConditionEndpoints.Create(Condition("brukt"), db, Ct)).Value!;
        var input = new ComponentConditionInput { Key = "ny", SortOrder = 5, Translations = [new("no", "Ny")] };

        await using var updating = postgres.NewContextOn(db);
        var updated = Assert.IsType<Ok<ComponentConditionDto>>(await ComponentConditionEndpoints.Update(created.Id, input, updating, Ct)).Value!;

        Assert.Equal(("ny", "Ny", 5), (updated.Key, updated.Name, updated.SortOrder));
        Assert.Equal([new ComponentConditionTranslationInput("no", "Ny")], updated.Translations);
    }

    [Fact]
    public async Task Condition_update_of_an_unknown_condition_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();

        Assert.IsType<NotFound>(await ComponentConditionEndpoints.Update(999, Condition("brukt"), db, Ct));
    }

    [Fact]
    public async Task Condition_update_to_a_key_another_condition_has_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        await ComponentConditionEndpoints.Create(Condition("ny"), db, Ct);
        var created = Assert.IsType<Ok<ComponentConditionDto>>(await ComponentConditionEndpoints.Create(Condition("brukt"), db, Ct)).Value!;

        Assert.Equal(StatusCodes.Status409Conflict, Status(await ComponentConditionEndpoints.Update(created.Id, Condition("ny"), db, Ct)));
    }

    [Fact]
    public async Task Condition_update_racing_another_create_of_the_same_key_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Assert.IsType<Ok<ComponentConditionDto>>(await ComponentConditionEndpoints.Create(Condition("brukt"), db, Ct)).Value!;
        await using var updating = With(db, new AfterQueryContaining("EXISTS", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            Assert.IsType<Ok<ComponentConditionDto>>(await ComponentConditionEndpoints.Create(Condition("ny"), other, Ct));
        }));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await ComponentConditionEndpoints.Update(created.Id, Condition("ny"), updating, Ct)));
    }

    private static async Task<int> NewManufacturerAsync(ApplicationDbContext db, string name) =>
        Assert.IsType<Ok<ManufacturerDto>>(await Manufacturers.Create(new ManufacturerInput(name), db, Ct)).Value!.Id;

    [Fact]
    public async Task Manufacturer_rename_saves_the_trimmed_name()
    {
        await using var db = await postgres.NewContextAsync();
        var id = await NewManufacturerAsync(db, "Arctic");

        var renamed = Assert.IsType<Ok<ManufacturerDto>>(await Manufacturers.Rename(id, new ManufacturerInput(" Noctua "), db, Ct));

        Assert.Equal(new ManufacturerDto(id, "Noctua"), renamed.Value);
    }

    [Fact]
    public async Task Manufacturer_rename_to_a_name_another_has_in_any_case_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        await NewManufacturerAsync(db, "Noctua");
        var id = await NewManufacturerAsync(db, "Arctic");

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Manufacturers.Rename(id, new ManufacturerInput("noctua"), db, Ct)));
    }

    [Theory]
    [InlineData("Noctua")]
    [InlineData("noctua")]
    public async Task Manufacturer_rename_racing_another_create_of_the_same_name_in_any_case_returns_409(string otherName)
    {
        await using var db = await postgres.NewContextAsync();
        var id = await NewManufacturerAsync(db, "Arctic");
        await using var renaming = With(db, new AfterQueryContaining("lower(", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await NewManufacturerAsync(other, otherName);
        }));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Manufacturers.Rename(id, new ManufacturerInput("Noctua"), renaming, Ct)));
    }

    [Theory]
    [InlineData("Noctua")]
    [InlineData("noctua")]
    public async Task Manufacturer_create_racing_another_create_of_the_same_name_in_any_case_answers_with_the_other(string otherName)
    {
        await using var db = await postgres.NewContextAsync();
        var otherId = 0;
        await using var creating = With(db, new AfterFirstQuery(async () =>
        {
            await using var other = postgres.NewContextOn(db);
            otherId = await NewManufacturerAsync(other, otherName);
        }));

        var (manufacturer, existing) = await Manufacturers.CreateCoreAsync("Noctua", creating, Ct);

        Assert.Equal((otherId, otherName, true), (manufacturer.Id, manufacturer.Name, existing));
        Assert.Equal(1, await db.ComponentManufacturers.CountAsync(Ct));
    }

    [Fact]
    public async Task Database_in_the_c_locale_refuses_a_manufacturer_name_that_differs_only_in_the_case_of_æøå()
    {
        await using var db = await postgres.NewContextAsync(cLocale: true);
        db.ComponentManufacturers.Add(new ComponentManufacturer { Name = "Ærlig Øst" });
        await db.SaveChangesAsync(Ct);
        db.ComponentManufacturers.Add(new ComponentManufacturer { Name = "ærlig øst" });

        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(refused.InnerException).SqlState);
    }

    [Fact]
    public async Task Manufacturer_create_in_the_c_locale_finds_the_one_that_differs_only_in_the_case_of_æøå()
    {
        await using var db = await postgres.NewContextAsync(cLocale: true);
        var id = await NewManufacturerAsync(db, "Ærlig Øst");

        var (manufacturer, existing) = await Manufacturers.CreateCoreAsync("ærlig øst", db, Ct);

        Assert.Equal((id, true), (manufacturer.Id, existing));
    }

    [Fact]
    public async Task Manufacturer_rename_in_the_c_locale_to_a_name_another_has_in_the_case_of_æøå_returns_409()
    {
        await using var db = await postgres.NewContextAsync(cLocale: true);
        await NewManufacturerAsync(db, "Ærlig Øst");
        var id = await NewManufacturerAsync(db, "Arctic");

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Manufacturers.Rename(id, new ManufacturerInput("ÆRLIG ØST"), db, Ct)));
    }

    [Fact]
    public async Task Manufacturer_create_in_the_c_locale_racing_a_create_that_differs_only_in_the_case_of_æøå_answers_with_the_other()
    {
        await using var db = await postgres.NewContextAsync(cLocale: true);
        var otherId = 0;
        await using var creating = With(db, new AfterFirstQuery(async () =>
        {
            await using var other = postgres.NewContextOn(db);
            otherId = await NewManufacturerAsync(other, "ÆRLIG ØST");
        }));

        // A lowercase name, so a plain ToLower lookup would miss the other: it lowers the name in .NET, but the stored
        // ÆRLIG ØST in the C locale, which leaves Æ and Ø.
        var (manufacturer, existing) = await Manufacturers.CreateCoreAsync("ærlig øst", creating, Ct);

        Assert.Equal((otherId, true), (manufacturer.Id, existing));
        Assert.Equal(1, await db.ComponentManufacturers.CountAsync(Ct));
    }

    [Fact]
    public async Task Migration_to_the_unicode_folded_index_names_the_manufacturers_that_differ_only_in_the_case_of_æøå()
    {
        await using var db = await postgres.NewContextAsync("20270101122748_PartNameIgnoresCase", cLocale: true);
        await db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "ComponentManufacturers" ("Name", "CreatedAt") VALUES ('Ærlig Øst', now()), ('ærlig øst', now()), ('Arctic', now())""", Ct);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(Ct));

        Assert.Contains("Ærlig Øst, ærlig øst", refused.MessageText);
        Assert.DoesNotContain("Arctic", refused.MessageText);
    }

    [Fact]
    public async Task Migration_names_the_manufacturers_that_differ_only_by_case()
    {
        await using var db = await postgres.NewContextAsync(PreviousMigration);
        await db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "ComponentManufacturers" ("Name", "CreatedAt") VALUES ('Noctua', now()), ('noctua', now()), ('Arctic', now())""", Ct);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync(Ct));

        Assert.Contains("Noctua, noctua", ex.Message);
        Assert.DoesNotContain("Arctic", ex.Message);
    }
}
