using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using altinnendata_api.Features.Components;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Part saves when another request deletes the part in the middle of them.</summary>
[Collection("postgres")]
public class PartConcurrencyTests(PostgresDatabase postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<int> NewCategoryAsync(ApplicationDbContext db)
    {
        var category = new ComponentCategory { Key = "cooler" };
        db.ComponentCategories.Add(category);
        await db.SaveChangesAsync(Ct);
        return category.Id;
    }

    private static async Task<PartDto> NewPartAsync(ApplicationDbContext db) =>
        Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput { CategoryId = await NewCategoryAsync(db), Name = "Pop Air" }, db, Ct)).Value!;

    private static PartInput Renamed(PartDto part) => new() { CategoryId = part.CategoryId, Name = "Pop Air 2" };

    private static ApplicationDbContext With(ApplicationDbContext existing, IInterceptor interceptor) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(existing.Database.GetConnectionString())
            .AddInterceptors(interceptor)
            .Options);

    private Func<Task> Delete(ApplicationDbContext existing, int id) => async () =>
    {
        await using var deleting = postgres.NewContextOn(existing);
        Assert.IsType<NoContent>(await Parts.Delete(id, deleting, Ct));
    };

    [Fact]
    public async Task Update_of_a_part_deleted_after_it_was_read_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        await using var updating = With(db, new AfterFirstQuery(Delete(db, part.Id)));

        Assert.IsType<NotFound>(await Parts.Update(part.Id, Renamed(part), updating, Ct));
    }

    [Fact]
    public async Task Update_of_a_part_deleted_right_after_its_save_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        await using var updating = With(db, new AfterSave(Delete(db, part.Id)));

        Assert.IsType<NotFound>(await Parts.Update(part.Id, Renamed(part), updating, Ct));
    }

    [Fact]
    public async Task Create_of_a_part_deleted_right_after_its_commit_still_answers_with_it()
    {
        await using var db = await postgres.NewContextAsync();
        var categoryId = await NewCategoryAsync(db);
        await using var creating = AfterCommit.On(db, async () =>
        {
            await using var deleting = postgres.NewContextOn(db);
            var id = await deleting.ComponentParts.Where(p => p.Name == "Pop Air").Select(p => p.Id).SingleAsync(Ct);
            Assert.IsType<NoContent>(await Parts.Delete(id, deleting, Ct));
        });

        // The translation makes EF wrap SaveChanges in a transaction, so the commit hook fires.
        var created = Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput
        {
            CategoryId = categoryId,
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", "Pop Air", null)]
        }, creating, Ct));

        Assert.Equal(("Pop Air", "cooler"), (created.Value!.Name, created.Value.CategoryKey));
        Assert.False(await db.ComponentParts.AnyAsync(p => p.Id == created.Value.Id, Ct));
    }

    [Fact]
    public async Task Update_that_only_adds_a_translation_to_a_part_deleted_after_it_was_read_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        await using var updating = With(db, new AfterFirstQuery(Delete(db, part.Id)));

        var input = new PartInput { CategoryId = part.CategoryId, Name = part.Name, Translations = [new PartTranslationDto("en", "Pop Air", null)] };
        Assert.IsType<NotFound>(await Parts.Update(part.Id, input, updating, Ct));
    }

    [Fact]
    public async Task Update_of_a_translation_another_request_removed_is_a_conflict()
    {
        await using var db = await postgres.NewContextAsync();
        var created = Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput
        {
            CategoryId = await NewCategoryAsync(db),
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", null, "Old")]
        }, db, Ct)).Value!;
        await using var updating = With(db, new AfterFirstQuery(async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await other.ComponentPartTranslations.Where(t => t.ComponentPartId == created.Id).ExecuteDeleteAsync(Ct);
        }));

        var input = new PartInput { CategoryId = created.CategoryId, Name = "Pop Air", Translations = [new PartTranslationDto("en", null, "New")] };
        var problem = Assert.IsType<ProblemHttpResult>(await Parts.Update(created.Id, input, updating, Ct));

        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
    }

    [Fact]
    public async Task Update_to_an_unknown_manufacturer_returns_400()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);

        var problem = Assert.IsType<ProblemHttpResult>(
            await Parts.Update(part.Id, new PartInput { CategoryId = part.CategoryId, ManufacturerId = 999, Name = part.Name }, db, Ct));

        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
    }

    /// <summary>
    /// A context that creates the same part from another request right after its duplicate check, so its own insert
    /// hits the unique index. The part has a manufacturer, since the index treats every missing one as different.
    /// </summary>
    private async Task<(ApplicationDbContext Racing, PartInput Input, Func<Task<int>> OtherId)> RacedCreateAsync(ApplicationDbContext db)
    {
        var manufacturer = new ComponentManufacturer { Name = "Arctic" };
        db.ComponentManufacturers.Add(manufacturer);
        await db.SaveChangesAsync(Ct);
        var input = new PartInput { CategoryId = await NewCategoryAsync(db), ManufacturerId = manufacturer.Id, Name = "Pop Air" };
        var racing = With(db, new AfterQueryContaining("lower(", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            Assert.IsType<Ok<PartDto>>(await Parts.Create(input, other, Ct));
        }));
        return (racing, input, () => db.ComponentParts.Select(p => p.Id).SingleAsync(Ct));
    }

    [Fact]
    public async Task Create_racing_another_create_of_the_same_part_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        var (racing, input, _) = await RacedCreateAsync(db);
        await using var _racing = racing;

        var problem = Assert.IsType<ProblemHttpResult>(await Parts.Create(input, racing, Ct));

        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
    }

    [Fact]
    public async Task Create_core_racing_another_create_of_the_same_part_answers_with_the_other_part()
    {
        await using var db = await postgres.NewContextAsync();
        var (racing, input, otherId) = await RacedCreateAsync(db);
        await using var _racing = racing;

        var result = await Parts.CreateCoreAsync(input, racing, Ct);

        Assert.Equal(new PartCreateResult(PartCreateStatus.Duplicate, await otherId()), result);
    }

    /// <summary>Runs <paramref name="change"/> once, right after the first save of a context has finished.</summary>
    private sealed class AfterSave(Func<Task> change) : SaveChangesInterceptor
    {
        private int _ran;

        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _ran, 1) == 0) await change();
            return result;
        }
    }
}
