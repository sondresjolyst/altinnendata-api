using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Features.Builds;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

public class BuildSlicesTests : TestBase
{
    private static CreateBuildDto Dto(string title = "Gaming-PC 4070", string availability = "Available") => new()
    {
        Category = "gaming",
        Availability = availability,
        PriceNok = 18990,
        Published = true,
        Translations =
        [
            new BuildTranslationInput
            {
                Locale = "no",
                Title = title,
                Summary = "Rask gaming-PC",
                Description = "Satt sammen etter kundens behov."
            }
        ],
        Components =
        [
            new BuildComponentInput { Name = "Ryzen 7 9800X3D", SortOrder = 0 }
        ]
    };

    /// <summary>The build unpublished, so the service saves it without a condition on its part.</summary>
    private static CreateBuildDto Draft()
    {
        var dto = Dto();
        dto.Published = false;
        return dto;
    }

    private static async Task<PcBuild> SeedBuildAsync(ApplicationDbContext db, string slug = "gaming-pc", bool published = true)
    {
        var build = new PcBuild
        {
            Slug = slug,
            Published = published,
            Availability = BuildAvailability.Available,
            Translations =
            [
                new PcBuildTranslation { Locale = "no", Title = "Gaming-PC", Summary = "Rask", Description = "Norsk" },
                new PcBuildTranslation { Locale = "en", Title = "Gaming PC", Summary = "Fast", Description = "English" }
            ]
        };
        db.PcBuilds.Add(build);
        await db.SaveChangesAsync();
        return build;
    }

    [Fact]
    public async Task Create_StoresTranslationsAndSlug()
    {
        await using var db = CreateDbContext();

        var created = Assert.IsType<Created<BuildAdminDto>>(await BuildCommands.Create(Draft(), CreateBuildService(db), AdminUser, default));

        Assert.Equal("gaming-pc-4070", created.Value!.Slug);
        Assert.Single(created.Value.Translations);
        Assert.Equal("Available", created.Value.Availability);
        Assert.Equal(18990, created.Value.PriceNok);
        Assert.Single(created.Value.Components);
    }

    [Fact]
    public async Task Create_GivesDuplicateTitlesDistinctSlugs()
    {
        await using var db = CreateDbContext();

        await BuildCommands.Create(Draft(), CreateBuildService(db), AdminUser, default);
        var second = Assert.IsType<Created<BuildAdminDto>>(await BuildCommands.Create(Draft(), CreateBuildService(db), AdminUser, default));

        Assert.Equal("gaming-pc-4070-2", second.Value!.Slug);
    }

    [Fact]
    public async Task GetAll_HidesDraftsFromAnonymousVisitors()
    {
        await using var db = CreateDbContext();
        await SeedBuildAsync(db, "published-build");
        await SeedBuildAsync(db, "draft-build", published: false);

        var http = MakeControllerContext().HttpContext;
        var ok = Assert.IsType<Ok<IEnumerable<BuildSummaryDto>>>(await BuildQueries.GetAll(http, db, default));

        Assert.Single(ok.Value!);
        Assert.Equal("published-build", ok.Value!.Single().Slug);
    }

    [Fact]
    public async Task GetAll_AdminCanRequestDrafts()
    {
        await using var db = CreateDbContext();
        await SeedBuildAsync(db, "published-build");
        await SeedBuildAsync(db, "draft-build", published: false);

        var http = MakeControllerContext(isAdmin: true).HttpContext;
        var ok = Assert.IsType<Ok<IEnumerable<BuildSummaryDto>>>(await BuildQueries.GetAll(http, db, default, all: true));

        Assert.Equal(2, ok.Value!.Count());
    }

    [Fact]
    public async Task GetAll_FiltersByAvailability()
    {
        await using var db = CreateDbContext();
        var sold = await SeedBuildAsync(db, "sold-build");
        sold.Availability = BuildAvailability.Sold;
        await db.SaveChangesAsync();
        await SeedBuildAsync(db, "available-build");

        var http = MakeControllerContext().HttpContext;
        var ok = Assert.IsType<Ok<IEnumerable<BuildSummaryDto>>>(await BuildQueries.GetAll(http, db, default, availability: "sold"));

        Assert.Equal("sold-build", ok.Value!.Single().Slug);
    }

    [Fact]
    public async Task GetBySlug_ReturnsRequestedLocale()
    {
        await using var db = CreateDbContext();
        await SeedBuildAsync(db);
        var http = MakeControllerContext().HttpContext;

        var en = Assert.IsType<Ok<BuildDetailDto>>(await BuildQueries.GetBySlug("gaming-pc", http, db, default, "en"));

        Assert.Equal("Gaming PC", en.Value!.Title);
        Assert.Equal("English", en.Value.Description);
        Assert.Equal(["en", "no"], en.Value.AvailableLocales);
    }

    [Theory]
    [InlineData("Available", true)]
    [InlineData("reserved", true)]
    [InlineData("SOLD", true)]
    [InlineData("2", false)]
    [InlineData("0,2", false)]
    [InlineData(" sold ", false)]
    [InlineData("", false)]
    public void Validator_AcceptsOnlyAvailabilityNames(string availability, bool valid)
    {
        var dto = Draft();
        dto.Availability = availability;

        var result = new CreateBuildValidator().Validate(dto);

        Assert.Equal(valid, !result.Errors.Any(e => e.PropertyName == nameof(CreateBuildDto.Availability)));
    }

    [Fact]
    public async Task GetBySlug_UnknownLocale_FallsBackToDefault()
    {
        await using var db = CreateDbContext();
        await SeedBuildAsync(db);
        var http = MakeControllerContext().HttpContext;

        var ok = Assert.IsType<Ok<BuildDetailDto>>(await BuildQueries.GetBySlug("gaming-pc", http, db, default, "de"));

        Assert.Equal("Gaming-PC", ok.Value!.Title);
        Assert.Equal("no", ok.Value.Locale);
    }

    [Fact]
    public async Task GetBySlug_DraftIsNotFoundForAnonymous()
    {
        await using var db = CreateDbContext();
        await SeedBuildAsync(db, "draft-build", published: false);
        var http = MakeControllerContext().HttpContext;

        Assert.IsType<NotFound>(await BuildQueries.GetBySlug("draft-build", http, db, default));
    }

    [Fact]
    public async Task Update_ReplacesTranslationsAndReslugsOnTitleChange()
    {
        await using var db = CreateDbContext();
        var created = Assert.IsType<Created<BuildAdminDto>>(await BuildCommands.Create(Draft(), CreateBuildService(db), AdminUser, default));

        var dto = new UpdateBuildDto
        {
            Category = "kontor",
            Availability = "Sold",
            Published = true,
            Translations =
            [
                new BuildTranslationInput { Locale = "no", Title = "Kontor-PC" },
                new BuildTranslationInput { Locale = "en", Title = "Office PC" }
            ]
        };

        var ok = Assert.IsType<Ok<BuildAdminDto>>(await BuildCommands.Update(created.Value!.Id, dto, CreateBuildService(db), AdminUser, default));

        Assert.Equal("kontor-pc", ok.Value!.Slug);
        Assert.Equal("Sold", ok.Value.Availability);
        Assert.Equal(2, ok.Value.Translations.Count);
        Assert.Equal(2, await db.PcBuildTranslations.CountAsync());
    }

    [Fact]
    public async Task Delete_RemovesBuildAndTranslations()
    {
        await using var db = CreateDbContext();
        var build = await SeedBuildAsync(db);

        Assert.IsType<NoContent>(await BuildCommands.Delete(build.Id, CreateBuildService(db), AdminUser, default));

        Assert.Empty(await db.PcBuilds.ToListAsync());
    }

    [Fact]
    public async Task Delete_UnknownId_ReturnsNotFound()
    {
        await using var db = CreateDbContext();
        Assert.IsType<NotFound>(await BuildCommands.Delete(404, CreateBuildService(db), AdminUser, default));
    }

    private static UpdateBuildDto UpdateDto(string availability, DateOnly? soldOn = null) => new()
    {
        Availability = availability,
        SoldOn = soldOn,
        Published = true,
        Translations = [new BuildTranslationInput { Locale = "no", Title = "Gaming-PC" }]
    };

    [Fact]
    public async Task Update_TurningSold_StampsToday()
    {
        await using var db = CreateDbContext();
        var build = await SeedBuildAsync(db);

        var ok = Assert.IsType<Ok<BuildAdminDto>>(
            await BuildCommands.Update(build.Id, UpdateDto("Sold"), CreateBuildService(db), AdminUser, default));

        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), ok.Value!.SoldOn);
    }

    [Fact]
    public async Task Update_AlreadySoldWithoutDate_DoesNotInventOne()
    {
        await using var db = CreateDbContext();
        var build = await SeedBuildAsync(db);
        build.Availability = BuildAvailability.Sold;
        await db.SaveChangesAsync();

        var ok = Assert.IsType<Ok<BuildAdminDto>>(
            await BuildCommands.Update(build.Id, UpdateDto("Sold"), CreateBuildService(db), AdminUser, default));

        Assert.Null(ok.Value!.SoldOn);
    }

    [Fact]
    public async Task Update_GivenDate_WinsOverToday()
    {
        await using var db = CreateDbContext();
        var build = await SeedBuildAsync(db);
        var sold = new DateOnly(2026, 3, 14);

        var ok = Assert.IsType<Ok<BuildAdminDto>>(
            await BuildCommands.Update(build.Id, UpdateDto("Sold", sold), CreateBuildService(db), AdminUser, default));

        Assert.Equal(sold, ok.Value!.SoldOn);
    }

    [Fact]
    public async Task Update_LeavingSold_KeepsTheDate()
    {
        await using var db = CreateDbContext();
        var build = await SeedBuildAsync(db);
        var sold = new DateOnly(2026, 3, 14);
        build.Availability = BuildAvailability.Sold;
        build.SoldOn = sold;
        await db.SaveChangesAsync();

        var ok = Assert.IsType<Ok<BuildAdminDto>>(
            await BuildCommands.Update(build.Id, UpdateDto("Reserved"), CreateBuildService(db), AdminUser, default));

        Assert.Equal("Reserved", ok.Value!.Availability);
        Assert.Equal(sold, ok.Value.SoldOn);
    }

    private static async Task<PcBuild> SeedHeldBuildAsync(ApplicationDbContext db)
    {
        var build = await SeedBuildAsync(db);
        build.Availability = BuildAvailability.Reserved;
        build.HeldByOrderId = 5;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return build;
    }

    [Fact]
    public async Task Update_ClearsTheOrderHold_WhenTheAdminChangesAvailability()
    {
        await using var db = CreateDbContext();
        var build = await SeedHeldBuildAsync(db);

        Assert.IsType<Ok<BuildAdminDto>>(
            await BuildCommands.Update(build.Id, UpdateDto("Available"), CreateBuildService(db), AdminUser, TestContext.Current.CancellationToken));

        var reloaded = await db.PcBuilds.AsNoTracking().SingleAsync(b => b.Id == build.Id, TestContext.Current.CancellationToken);
        Assert.Equal(BuildAvailability.Available, reloaded.Availability);
        Assert.Null(reloaded.HeldByOrderId);
    }

    [Fact]
    public async Task Update_KeepsTheHold_WhenAvailabilityIsUnchanged()
    {
        await using var db = CreateDbContext();
        var build = await SeedHeldBuildAsync(db);
        var dto = UpdateDto("Reserved");
        dto.Translations = [new BuildTranslationInput { Locale = "no", Title = "Ny tittel" }];

        Assert.IsType<Ok<BuildAdminDto>>(
            await BuildCommands.Update(build.Id, dto, CreateBuildService(db), AdminUser, TestContext.Current.CancellationToken));

        var reloaded = await db.PcBuilds.AsNoTracking().SingleAsync(b => b.Id == build.Id, TestContext.Current.CancellationToken);
        Assert.Equal("ny-tittel", reloaded.Slug);
        Assert.Equal(5, reloaded.HeldByOrderId);
    }

    [Fact]
    public async Task Create_UnknownClass_IsRejected()
    {
        await using var db = CreateDbContext();

        var dto = Draft();
        dto.BuildClassId = 404;

        var result = await BuildCommands.Create(dto, CreateBuildService(db), AdminUser, default);

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ProblemHttpResult>(result).StatusCode);
        Assert.Empty(await db.PcBuilds.ToListAsync());
    }

    [Fact]
    public async Task Update_UnknownClass_IsRejected()
    {
        await using var db = CreateDbContext();
        var build = await SeedBuildAsync(db);

        var dto = UpdateDto("Available");
        dto.BuildClassId = 404;

        var result = await BuildCommands.Update(build.Id, dto, CreateBuildService(db), AdminUser, default);

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ProblemHttpResult>(result).StatusCode);
    }

    private static async Task<ComponentCondition> SeedConditionAsync(ApplicationDbContext db)
    {
        var condition = new ComponentCondition
        {
            Key = "brukt",
            Translations =
            [
                new ComponentConditionTranslation { Locale = "no", Name = "Brukt" },
                new ComponentConditionTranslation { Locale = "en", Name = "Used" }
            ]
        };
        db.ComponentConditions.Add(condition);
        await db.SaveChangesAsync();
        return condition;
    }

    [Fact]
    public async Task Create_StoresComponentCondition()
    {
        await using var db = CreateDbContext();
        var condition = await SeedConditionAsync(db);

        var dto = Dto();
        dto.Components[0].ComponentConditionId = condition.Id;

        var created = Assert.IsType<Created<BuildAdminDto>>(await BuildCommands.Create(dto, CreateBuildService(db), AdminUser, default));

        Assert.Equal(new ComponentConditionRef(condition.Id, "brukt", "Brukt"), created.Value!.Components.Single().Condition);
    }

    [Fact]
    public async Task GetBySlug_ReturnsConditionInRequestedLocale()
    {
        await using var db = CreateDbContext();
        var condition = await SeedConditionAsync(db);
        var dto = Dto("Gaming-PC");
        dto.Components[0].ComponentConditionId = condition.Id;
        await BuildCommands.Create(dto, CreateBuildService(db), AdminUser, default);
        var http = MakeControllerContext().HttpContext;

        var en = Assert.IsType<Ok<BuildDetailDto>>(await BuildQueries.GetBySlug("gaming-pc", http, db, default, "en"));

        Assert.Equal("Used", en.Value!.Components.Single().Condition!.Name);
    }

    [Fact]
    public async Task Create_UnknownCondition_IsRejected()
    {
        await using var db = CreateDbContext();

        var dto = Dto();
        dto.Components[0].ComponentConditionId = 404;

        var result = await BuildCommands.Create(dto, CreateBuildService(db), AdminUser, default);

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ProblemHttpResult>(result).StatusCode);
        Assert.Empty(await db.PcBuilds.ToListAsync());
    }

    [Fact]
    public async Task Update_UnknownCondition_IsRejected()
    {
        await using var db = CreateDbContext();
        var build = await SeedBuildAsync(db);

        var dto = UpdateDto("Available");
        dto.Components = [new BuildComponentInput { Name = "RTX 3070", ComponentConditionId = 404 }];

        var result = await BuildCommands.Update(build.Id, dto, CreateBuildService(db), AdminUser, default);

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ProblemHttpResult>(result).StatusCode);
    }

    [Fact]
    public void Validator_ABuildOnSale_NeedsAConditionOnEveryPart()
    {
        var dto = Dto();
        dto.Components.Add(new BuildComponentInput { Name = "RTX 4070", ComponentConditionId = 3, SortOrder = 1 });

        var result = new CreateBuildValidator().Validate(dto);

        var error = Assert.Single(result.Errors);
        Assert.Equal("Components[0].ComponentConditionId", error.PropertyName);
        Assert.Equal(CreateBuildValidator.ConditionRequiredMessage, error.ErrorMessage);
    }

    [Fact]
    public void Validator_ABuildOnSale_NeedsParts()
    {
        var dto = Dto();
        dto.Components = [];

        var error = Assert.Single(new CreateBuildValidator().Validate(dto).Errors);
        Assert.Equal("Components", error.PropertyName);
        Assert.Equal(CreateBuildValidator.ConditionRequiredMessage, error.ErrorMessage);
    }

    [Theory]
    [InlineData(false, 18990, "Available")]
    [InlineData(true, null, "Available")]
    [InlineData(true, 18990, "Sold")]
    [InlineData(true, 18990, "Reserved")]
    public void Validator_ABuildNotOnSale_NeedsNoCondition(bool published, int? price, string availability)
    {
        var dto = Dto(availability: availability);
        dto.Published = published;
        dto.PriceNok = price;

        Assert.True(new UpdateBuildValidator().Validate(new UpdateBuildDto
        {
            Availability = dto.Availability, Published = dto.Published, PriceNok = dto.PriceNok,
            Translations = dto.Translations, Components = dto.Components
        }).IsValid);
        dto.Components = [];
        Assert.True(new CreateBuildValidator().Validate(dto).IsValid);
    }

    [Fact]
    public void Validator_ABuildOnSaleWithEveryCondition_IsValid()
    {
        var dto = Dto(availability: "available");
        dto.Components[0].ComponentConditionId = 1;

        Assert.True(new CreateBuildValidator().Validate(dto).IsValid);
    }

    [Fact]
    public async Task Summary_ListsTheDistinctConditionsInTheirOrder_AndWhetherEveryPartHasOne()
    {
        await using var db = CreateDbContext();
        var used = new ComponentCondition { Key = "brukt", SortOrder = 2, Translations = [new ComponentConditionTranslation { Locale = "en", Name = "Used" }] };
        var fresh = new ComponentCondition { Key = "ny", SortOrder = 1, Translations = [new ComponentConditionTranslation { Locale = "en", Name = "New" }] };
        var build = new PcBuild
        {
            Slug = "pc",
            Components =
            [
                new PcBuildComponent { Name = "a", Condition = used },
                new PcBuildComponent { Name = "b", Condition = fresh },
                new PcBuildComponent { Name = "c", Condition = used }
            ]
        };
        db.PcBuilds.Add(build);
        await db.SaveChangesAsync();

        var summary = BuildMapping.ToSummary(build, "en");

        Assert.Equal(["New", "Used"], summary.Conditions.Select(c => c.Name));
        Assert.True(summary.AllPartsHaveCondition);
        Assert.True(BuildMapping.ToDetail(build, "en").AllPartsHaveCondition);
        Assert.True(BuildMapping.ToAdmin(build).AllPartsHaveCondition);

        build.Components.Add(new PcBuildComponent { Name = "d" });
        Assert.False(BuildMapping.ToSummary(build, "en").AllPartsHaveCondition);
        Assert.Equal(2, BuildMapping.ToSummary(build, "en").Conditions.Count);
        Assert.False(BuildMapping.ToSummary(new PcBuild { Slug = "empty" }, "en").AllPartsHaveCondition);
    }
}
