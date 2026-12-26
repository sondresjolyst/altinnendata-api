using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using altinnendata_api.Features.Components;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Part writes when another request changes the same rows in the middle of them.</summary>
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

    private static async Task<int> NewManufacturerAsync(ApplicationDbContext db)
    {
        var manufacturer = new ComponentManufacturer { Name = "Arctic" };
        db.ComponentManufacturers.Add(manufacturer);
        await db.SaveChangesAsync(Ct);
        return manufacturer.Id;
    }

    private static async Task<PartDto> NewPartAsync(ApplicationDbContext db, PartInput input) =>
        Assert.IsType<Ok<PartDto>>(await Parts.Create(input, db, Ct)).Value!;

    private static async Task<PartDto> NewPartAsync(ApplicationDbContext db) =>
        await NewPartAsync(db, new PartInput { CategoryId = await NewCategoryAsync(db), Name = "Pop Air" });

    private static PartInput Renamed(PartDto part) => new() { CategoryId = part.CategoryId, Name = "Pop Air 2" };

    private static ApplicationDbContext With(ApplicationDbContext existing, IInterceptor interceptor) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(existing.Database.GetConnectionString())
            .AddInterceptors(interceptor)
            .Options);

    private static int Status(IResult result) => Assert.IsType<ProblemHttpResult>(result).StatusCode;

    /// <summary>Returns once a session on the database of <paramref name="db"/> waits for a row lock.</summary>
    private async Task WaitForALockWaitAsync(ApplicationDbContext db)
    {
        await using var watch = postgres.NewContextOn(db);
        for (var i = 0; i < 200; i++)
        {
            var waiting = await watch.Database.SqlQuery<int>(
                    $"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                .SingleAsync(Ct);
            if (waiting > 0) return;
            await Task.Delay(50, Ct);
        }
        throw new TimeoutException("No session waited for a lock.");
    }

    [Fact]
    public async Task Update_waiting_on_a_delete_of_the_part_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        await using var deleting = postgres.NewContextOn(db);
        await using var transaction = await deleting.Database.BeginTransactionAsync(Ct);
        await deleting.ComponentParts.Where(p => p.Id == part.Id).ExecuteDeleteAsync(Ct);

        await using var updating = postgres.NewContextOn(db);
        var update = Parts.Update(part.Id, Renamed(part), updating, Ct);
        await WaitForALockWaitAsync(db);
        await transaction.CommitAsync(Ct);

        Assert.IsType<NotFound>(await update);
    }

    [Fact]
    public async Task Delete_during_an_update_waits_for_it_and_then_deletes()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        await using var deleting = postgres.NewContextOn(db);
        Task<IResult>? delete = null;
        await using var updating = With(db, new AfterFirstQuery(async () =>
        {
            delete = Parts.Delete(part.Id, deleting, Ct);
            await WaitForALockWaitAsync(db);
        }));

        var updated = Assert.IsType<Ok<PartDto>>(await Parts.Update(part.Id, Renamed(part), updating, Ct));

        Assert.Equal("Pop Air 2", updated.Value!.Name);
        Assert.IsType<NoContent>(await delete!);
        Assert.False(await db.ComponentParts.AnyAsync(p => p.Id == part.Id, Ct));
    }

    [Fact]
    public async Task Delete_of_a_part_another_request_deleted_after_it_was_read_is_not_found()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        await using var deleting = With(db, new AfterFirstQuery(async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await other.ComponentParts.Where(p => p.Id == part.Id).ExecuteDeleteAsync(Ct);
        }));

        Assert.IsType<NotFound>(await Parts.Delete(part.Id, deleting, Ct));
    }

    [Fact]
    public async Task Update_racing_another_request_to_the_same_name_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        var input = new PartInput { CategoryId = await NewCategoryAsync(db), ManufacturerId = await NewManufacturerAsync(db), Name = "Freezer" };
        var part = await NewPartAsync(db, input);
        var renamed = new PartInput { CategoryId = input.CategoryId, ManufacturerId = input.ManufacturerId, Name = "Pop Air" };
        // The duplicate check is the only query with lower(). The part has a manufacturer, since the unique index
        // treats every missing one as different.
        await using var updating = With(db, new AfterQueryContaining("lower(", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await NewPartAsync(other, renamed);
        }));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Parts.Update(part.Id, renamed, updating, Ct)));
    }

    [Fact]
    public async Task Update_to_an_unknown_manufacturer_returns_400()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);

        var result = await Parts.Update(part.Id, new PartInput { CategoryId = part.CategoryId, ManufacturerId = 999, Name = part.Name }, db, Ct);

        Assert.Equal(StatusCodes.Status400BadRequest, Status(result));
    }

    [Fact]
    public async Task Create_whose_category_is_deleted_after_the_check_returns_400()
    {
        await using var db = await postgres.NewContextAsync();
        var categoryId = await NewCategoryAsync(db);
        // The category check is the first query.
        await using var creating = With(db, new AfterFirstQuery(async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await other.ComponentCategories.Where(c => c.Id == categoryId).ExecuteDeleteAsync(Ct);
        }));

        var result = await Parts.Create(new PartInput { CategoryId = categoryId, Name = "Pop Air" }, creating, Ct);

        Assert.Equal(StatusCodes.Status400BadRequest, Status(result));
    }

    [Fact]
    public async Task Create_whose_manufacturer_is_deleted_after_the_check_is_an_unknown_manufacturer()
    {
        await using var db = await postgres.NewContextAsync();
        var input = new PartInput { CategoryId = await NewCategoryAsync(db), ManufacturerId = await NewManufacturerAsync(db), Name = "Pop Air" };
        await using var creating = With(db, new AfterQueryContaining("\"ComponentManufacturers\"", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await other.ComponentManufacturers.Where(m => m.Id == input.ManufacturerId).ExecuteDeleteAsync(Ct);
        }));

        var result = await Parts.CreateCoreAsync(input, creating, Ct);

        Assert.Equal(new PartCreateResult(PartCreateStatus.UnknownManufacturer, null), result);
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

    /// <summary>
    /// A context that creates the same part from another request right after its duplicate check, so its own insert
    /// hits the unique index. The part has a manufacturer, since the index treats every missing one as different.
    /// </summary>
    private async Task<(ApplicationDbContext Racing, PartInput Input, Func<Task<int>> OtherId)> RacedCreateAsync(ApplicationDbContext db)
    {
        var input = new PartInput { CategoryId = await NewCategoryAsync(db), ManufacturerId = await NewManufacturerAsync(db), Name = "Pop Air" };
        var racing = With(db, new AfterQueryContaining("lower(", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await NewPartAsync(other, input);
        }));
        return (racing, input, () => db.ComponentParts.Select(p => p.Id).SingleAsync(Ct));
    }

    [Fact]
    public async Task Create_racing_another_create_of_the_same_part_returns_409()
    {
        await using var db = await postgres.NewContextAsync();
        var (racing, input, _) = await RacedCreateAsync(db);
        await using var _racing = racing;

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Parts.Create(input, racing, Ct)));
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
}
