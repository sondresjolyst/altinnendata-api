using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.Builds;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The build list and detail on Postgres: what they return, and how many rows they read to get it.</summary>
[Collection("postgres")]
public class BuildListTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpContext Anonymous => MakeControllerContext().HttpContext;

    private static HttpContext Admin => MakeControllerContext(isAdmin: true).HttpContext;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static List<T> Translated<T>(Func<string, T> make) => [make("no"), make("en")];

    /// <summary>
    /// A catalog the size of a busy shop: <paramref name="builds"/> builds with 10 catalog parts and 8 images each.
    /// Every build, class, category and condition has a Norwegian and an English translation. Every fifth build is a
    /// draft, every seventh has no class, and the builds alternate between two categories.
    /// </summary>
    private static async Task SeedCatalogAsync(ApplicationDbContext db, int builds)
    {
        var classes = Enumerable.Range(0, 3).Select(i => new BuildClass
        {
            Key = $"class-{i}", SortOrder = i,
            Translations = Translated(l => new BuildClassTranslation { Locale = l, Name = $"Class {i} {l}", Description = $"For {l}" })
        }).ToList();
        var conditions = Enumerable.Range(0, 3).Select(i => new ComponentCondition
        {
            Key = $"condition-{i}", SortOrder = 3 - i,
            Translations = Translated(l => new ComponentConditionTranslation { Locale = l, Name = $"Condition {i} {l}" })
        }).ToList();
        var categories = Enumerable.Range(0, 10).Select(i => new ComponentCategory
        {
            Key = $"category-{i}", SortOrder = i,
            Translations = Translated(l => new ComponentCategoryTranslation { Locale = l, Name = $"Category {i} {l}" })
        }).ToList();
        var manufacturer = new ComponentManufacturer { Name = "Maker" };
        var parts = categories.Select((c, i) => new ComponentPart { Name = $"Part {i}", Category = c, Manufacturer = manufacturer, Details = "Details" }).ToList();
        var images = Enumerable.Range(0, 8 * builds)
            .Select(i => new ContentImage { FileName = $"{i}.png", ContentType = "image/png", StoredPath = $"{i}.png" })
            .ToList();
        db.ContentImages.AddRange(images);

        for (var b = 0; b < builds; b++)
        {
            db.PcBuilds.Add(new PcBuild
            {
                Slug = $"build-{b}",
                Published = b % 5 != 4,
                Availability = b % 3 == 0 ? BuildAvailability.Sold : BuildAvailability.Available,
                Category = b % 2 == 0 ? "gaming" : "kontor",
                PriceNok = 10000 + b,
                SortOrder = b % 4,
                BuildClass = b % 7 == 0 ? null : classes[b % classes.Count],
                Translations = Translated(l => new PcBuildTranslation { Locale = l, Title = $"Build {b} {l}", Summary = "Summary", Description = "Description" }),
                Components = parts.Select((p, i) => new PcBuildComponent
                {
                    ComponentPart = p,
                    ComponentCategory = p.Category,
                    Condition = conditions[(b + i) % conditions.Count],
                    SortOrder = i
                }).ToList(),
                Images = Enumerable.Range(0, 8)
                    .Select(i => new PcBuildImage { ContentImageId = images[b * 8 + i].Id, SortOrder = 7 - i })
                    .ToList()
            });
        }
        await db.SaveChangesAsync(Ct);
    }

    private static ApplicationDbContext Counted(ApplicationDbContext existing, RowCounter counter) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(existing.Database.GetConnectionString())
            .AddInterceptors(counter)
            .Options);

    private static async Task<List<BuildSummaryDto>> ListAsync(ApplicationDbContext db, string locale, string? availability = null) =>
        Assert.IsType<Ok<IEnumerable<BuildSummaryDto>>>(
            await BuildQueries.GetAll(Anonymous, db, Ct, locale, availability)).Value!.ToList();

    // In this catalog the list reads 6 rows a build, its 2 translations times its 3 conditions, and the few classes
    // and conditions they share. Reading the parts and images of every build takes over 80 rows a build, even with a
    // query for each collection. One joined query of the whole graph takes 2,560 a build.
    // 10 a build leaves room for small changes and still catches both.
    private const int ListRowsPerBuild = 10;

    // One build with a query for each collection reads under 100 rows. The same graph in one joined query reads
    // 2 translations x 2 class translations x 10 parts x 8 (2 x 2 x 2 translations of a part) x 8 images = 2,560.
    private const int DetailRows = 150;

    [Fact]
    public async Task List_ReadsAFewRowsPerBuild()
    {
        const int builds = 30;
        await using var seed = await postgres.NewContextAsync();
        await SeedCatalogAsync(seed, builds);
        var counter = new RowCounter();
        await using var db = Counted(seed, counter);

        var list = Assert.IsType<Ok<IEnumerable<BuildSummaryDto>>>(
            await BuildQueries.GetAll(Admin, db, Ct, "en", all: true)).Value!.ToList();

        Assert.Equal(builds, list.Count);
        Assert.InRange(counter.Rows, builds, builds * ListRowsPerBuild);
    }

    [Fact]
    public async Task Detail_ReadsTheGraphWithoutMultiplyingRows()
    {
        await using var seed = await postgres.NewContextAsync();
        await SeedCatalogAsync(seed, 3);
        var counter = new RowCounter();
        await using var db = Counted(seed, counter);

        var detail = Assert.IsType<Ok<BuildDetailDto>>(await BuildQueries.GetBySlug("build-1", Anonymous, db, Ct, "en")).Value!;

        Assert.Equal(10, detail.Components.Count);
        Assert.Equal(8, detail.ImageIds.Count);
        Assert.InRange(counter.Rows, 1, DetailRows);
    }

    [Theory]
    [InlineData("no", null, null, false)]
    [InlineData("en", null, null, false)]
    [InlineData("en", "available", null, false)]
    [InlineData("no", null, "kontor", false)]
    [InlineData("en", null, null, true)]
    [InlineData("no", "sold", "gaming", true)]
    public async Task List_MatchesTheSummaryOfTheFullBuild(string locale, string? availability, string? category, bool admin)
    {
        await using var db = await postgres.NewContextAsync();
        await SeedCatalogAsync(db, 15);

        var list = Assert.IsType<Ok<IEnumerable<BuildSummaryDto>>>(
            await BuildQueries.GetAll(admin ? Admin : Anonymous, db, Ct, locale, availability, category, all: true)).Value!.ToList();

        BuildAvailability? parsed = availability == null ? null : Enum.Parse<BuildAvailability>(availability, ignoreCase: true);
        var full = await BuildQueries.WithGraph(db)
            .Where(b => admin || b.Published)
            .Where(b => parsed == null || b.Availability == parsed)
            .Where(b => category == null || b.Category == category)
            .OrderBy(b => b.SortOrder).ThenByDescending(b => b.BuiltOn).ThenByDescending(b => b.CreatedAt)
            .ToListAsync(Ct);
        Assert.Equal(
            JsonSerializer.Serialize(full.Select(b => BuildMapping.ToSummary(b, locale)), Json),
            JsonSerializer.Serialize(list, Json));
    }

    [Fact]
    public async Task List_FallsBackToTheDefaultLocale_ThenToAnyTranslation()
    {
        await using var db = await postgres.NewContextAsync();
        var other = new PcBuild { Slug = "other", Published = true, SortOrder = 1 };
        db.PcBuilds.AddRange(
            new PcBuild { Slug = "norwegian", Published = true, SortOrder = 0, Translations = [new PcBuildTranslation { Locale = "no", Title = "Norsk" }] },
            other,
            new PcBuild { Slug = "untitled", Published = true, SortOrder = 2 });
        await db.SaveChangesAsync(Ct);
        // Saved one at a time, so the ids follow this order.
        foreach (var (locale, title) in new[] { ("de", "Deutsch"), ("sv", "Svenska") })
        {
            other.Translations.Add(new PcBuildTranslation { Locale = locale, Title = title });
            await db.SaveChangesAsync(Ct);
        }

        var list = await ListAsync(db, "en");

        Assert.Equal(["no", "de", "en"], list.Select(b => b.Locale));
        Assert.Equal(["Norsk", "Deutsch", "untitled"], list.Select(b => b.Title));
    }

    [Fact]
    public async Task List_ClassFallsBackToTheDefaultLocale_ThenToItsKey()
    {
        await using var db = await postgres.NewContextAsync();
        db.PcBuilds.AddRange(
            new PcBuild
            {
                Slug = "a", Published = true, SortOrder = 0,
                BuildClass = new BuildClass { Key = "budsjett", Translations = [new BuildClassTranslation { Locale = "no", Name = "Budsjett", Description = "Billig" }] }
            },
            new PcBuild
            {
                Slug = "b", Published = true, SortOrder = 1,
                BuildClass = new BuildClass { Key = "high-end", Translations = [new BuildClassTranslation { Locale = "de", Name = "Oberklasse" }] }
            },
            new PcBuild { Slug = "c", Published = true, SortOrder = 2 });
        await db.SaveChangesAsync(Ct);

        var list = await ListAsync(db, "en");

        Assert.Equal(new BuildClassRef(list[0].BuildClass!.Id, "budsjett", "Budsjett", "Billig"), list[0].BuildClass);
        Assert.Equal(new BuildClassRef(list[1].BuildClass!.Id, "high-end", "high-end", null), list[1].BuildClass);
        Assert.Null(list[2].BuildClass);
    }

    [Fact]
    public async Task List_CoverIsTheFirstImage_AndTheOlderOneOnATie()
    {
        await using var db = await postgres.NewContextAsync();
        var images = Enumerable.Range(0, 5)
            .Select(i => new ContentImage { FileName = $"{i}.png", ContentType = "image/png", StoredPath = $"{i}.png" })
            .ToList();
        db.ContentImages.AddRange(images);
        await db.SaveChangesAsync(Ct);
        db.PcBuilds.AddRange(
            new PcBuild
            {
                Slug = "sorted", Published = true, SortOrder = 0,
                Images = [new PcBuildImage { ContentImageId = images[0].Id, SortOrder = 2 }, new PcBuildImage { ContentImageId = images[1].Id, SortOrder = 1 }]
            },
            new PcBuild { Slug = "none", Published = true, SortOrder = 1 });
        await db.SaveChangesAsync(Ct);
        // Saved one at a time, so the ids follow this order.
        var tied = new PcBuild { Slug = "tied", Published = true, SortOrder = 2 };
        db.PcBuilds.Add(tied);
        await db.SaveChangesAsync(Ct);
        foreach (var image in new[] { images[4], images[2], images[3] })
        {
            tied.Images.Add(new PcBuildImage { ContentImageId = image.Id, SortOrder = image == images[3] ? 1 : 0 });
            await db.SaveChangesAsync(Ct);
        }

        var list = await ListAsync(db, "no");

        Assert.Equal([images[1].Id, null, images[4].Id], list.Select(b => b.CoverImageId));
    }

    [Fact]
    public async Task List_ConditionsAreDistinct_InTheirOrder_AndTranslated()
    {
        await using var db = await postgres.NewContextAsync();
        var used = new ComponentCondition { Key = "brukt", SortOrder = 2, Translations = [new ComponentConditionTranslation { Locale = "en", Name = "Used" }] };
        var fresh = new ComponentCondition { Key = "ny", SortOrder = 1, Translations = [new ComponentConditionTranslation { Locale = "no", Name = "Ny" }] };
        var refurbished = new ComponentCondition { Key = "fikset", SortOrder = 1 };
        db.PcBuilds.Add(new PcBuild
        {
            Slug = "pc", Published = true,
            Components =
            [
                new PcBuildComponent { Name = "a", Condition = used },
                new PcBuildComponent { Name = "b", Condition = refurbished },
                new PcBuildComponent { Name = "c", Condition = used },
                new PcBuildComponent { Name = "d", Condition = fresh },
                new PcBuildComponent { Name = "e" }
            ]
        });
        await db.SaveChangesAsync(Ct);

        var summary = Assert.Single(await ListAsync(db, "en"));

        // The two with sort order 1 tie, so the lower id comes first.
        var tied = new[] { new ComponentConditionRef(fresh.Id, "ny", "Ny"), new ComponentConditionRef(refurbished.Id, "fikset", "fikset") }
            .OrderBy(c => c.Id);
        Assert.Equal(tied.Append(new ComponentConditionRef(used.Id, "brukt", "Used")).ToList(), summary.Conditions.ToList());
        Assert.False(summary.AllPartsHaveCondition);
    }

    [Fact]
    public async Task List_AllPartsHaveCondition_NeedsPartsAndAConditionOnEach()
    {
        await using var db = await postgres.NewContextAsync();
        var used = new ComponentCondition { Key = "brukt" };
        db.PcBuilds.AddRange(
            new PcBuild { Slug = "empty", Published = true, SortOrder = 0 },
            new PcBuild
            {
                Slug = "complete", Published = true, SortOrder = 1,
                Components = [new PcBuildComponent { Name = "a", Condition = used }, new PcBuildComponent { Name = "b", Condition = used }]
            },
            new PcBuild
            {
                Slug = "partial", Published = true, SortOrder = 2,
                Components = [new PcBuildComponent { Name = "a", Condition = used }, new PcBuildComponent { Name = "b" }]
            });
        await db.SaveChangesAsync(Ct);

        var list = await ListAsync(db, "no");

        Assert.Equal([false, true, false], list.Select(b => b.AllPartsHaveCondition));
        Assert.Empty(list[0].Conditions);
        Assert.Single(list[1].Conditions);
    }

    [Fact]
    public async Task List_UnknownAvailability_IsABadRequest()
    {
        await using var db = await postgres.NewContextAsync();

        var result = await BuildQueries.GetAll(Anonymous, db, Ct, "no", "gone");

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ProblemHttpResult>(result).StatusCode);
    }

    private static ApplicationDbContext ChangedAfterFirstQuery(ApplicationDbContext existing, Func<Task> change) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(existing.Database.GetConnectionString())
            .AddInterceptors(new AfterFirstQuery(change))
            .Options);

    [Theory]
    [InlineData("sort order")]
    [InlineData("unpublished")]
    [InlineData("reserved")]
    public async Task List_ASaveWhileItIsRead_DoesNotMixVersions(string change)
    {
        await using var seed = await postgres.NewContextAsync();
        await SeedCatalogAsync(seed, 6);
        var before = JsonSerializer.Serialize(await ListAsync(seed, "en", "available"), Json);
        await using var other = postgres.NewContextOn(seed);
        var build = other.PcBuilds.Where(b => b.Slug == "build-1");
        await using var db = ChangedAfterFirstQuery(seed, () => change switch
        {
            "sort order" => build.ExecuteUpdateAsync(s => s.SetProperty(b => b.SortOrder, 99), Ct),
            "unpublished" => build.ExecuteUpdateAsync(s => s.SetProperty(b => b.Published, false), Ct),
            _ => build.ExecuteUpdateAsync(s => s.SetProperty(b => b.Availability, BuildAvailability.Reserved), Ct),
        });

        var during = await ListAsync(db, "en", "available");

        Assert.Equal(before, JsonSerializer.Serialize(during, Json));
    }

    [Fact]
    public async Task Detail_ASaveWhileItIsRead_DoesNotMixVersions()
    {
        await using var seed = await postgres.NewContextAsync();
        await SeedCatalogAsync(seed, 3);
        var before = JsonSerializer.Serialize(
            Assert.IsType<Ok<BuildDetailDto>>(await BuildQueries.GetBySlug("build-1", Anonymous, seed, Ct, "en")).Value, Json);
        await using var other = postgres.NewContextOn(seed);
        await using var db = ChangedAfterFirstQuery(seed, () => other.PcBuilds
            .Where(b => b.Slug == "build-1")
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Slug, "build-1-renamed"), Ct));

        var during = Assert.IsType<Ok<BuildDetailDto>>(await BuildQueries.GetBySlug("build-1", Anonymous, db, Ct, "en")).Value;

        Assert.Equal(before, JsonSerializer.Serialize(during, Json));
    }
}
