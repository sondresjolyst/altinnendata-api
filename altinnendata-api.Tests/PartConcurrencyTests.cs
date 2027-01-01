using System.Data.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using altinnendata_api.Features.Components;
using altinnendata_api.Features.Mcp;
using altinnendata_api.Models;
using ModelContextProtocol.Protocol;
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
        try
        {
            await WaitForALockWaitAsync(db);
        }
        finally
        {
            // The update ends either way before its context is disposed.
            await transaction.CommitAsync(Ct);
            await Task.WhenAny(update);
        }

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

        Ok<PartDto> updated;
        try
        {
            updated = Assert.IsType<Ok<PartDto>>(await Parts.Update(part.Id, Renamed(part), updating, Ct));
        }
        finally
        {
            // The delete ends either way before its context is disposed.
            if (delete != null) await Task.WhenAny(delete);
        }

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
        var input = new PartInput { CategoryId = await NewCategoryAsync(db), Name = "Freezer" };
        var part = await NewPartAsync(db, input);
        var renamed = new PartInput { CategoryId = input.CategoryId, Name = "Pop Air" };
        // The duplicate check is the only query with lower().
        await using var updating = With(db, new AfterQueryContaining("lower(", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await NewPartAsync(other, new PartInput { CategoryId = input.CategoryId, Name = "pop air" });
        }));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Parts.Update(part.Id, renamed, updating, Ct)));
    }

    [Fact]
    public async Task Update_into_a_category_deleted_after_the_checks_returns_400()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        var target = new ComponentCategory { Key = "case" };
        db.ComponentCategories.Add(target);
        await db.SaveChangesAsync(Ct);
        // The duplicate check is the last check. The target category holds no parts, so its delete does not wait on the
        // locked part.
        await using var updating = With(db, new AfterQueryContaining("lower(", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await other.ComponentCategories.Where(c => c.Id == target.Id).ExecuteDeleteAsync(Ct);
        }));

        var result = await Parts.Update(part.Id, new PartInput { CategoryId = target.Id, Name = part.Name }, updating, Ct);

        Assert.Equal(StatusCodes.Status400BadRequest, Status(result));
    }

    [Fact]
    public async Task Update_after_a_deadlock_saves_on_the_next_attempt()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        await DatabaseAbortTrigger.InstallAsync(db, "ComponentParts", 1, Ct);

        await using var updating = postgres.NewContextOn(db);
        var updated = Assert.IsType<Ok<PartDto>>(await Parts.Update(part.Id, Renamed(part), updating, Ct));

        Assert.Equal("Pop Air 2", updated.Value!.Name);
    }

    [Fact]
    public async Task Delete_after_a_deadlock_deletes_on_the_next_attempt()
    {
        await using var db = await postgres.NewContextAsync();
        var part = await NewPartAsync(db);
        // Deleting the part sets the build component's part to null, which is the UPDATE the trigger fails once.
        var build = new PcBuild { Slug = "pc", Components = [new PcBuildComponent { ComponentPartId = part.Id, Name = "Pop Air" }] };
        db.PcBuilds.Add(build);
        await db.SaveChangesAsync(Ct);
        await DatabaseAbortTrigger.InstallAsync(db, "PcBuildComponents", 1, Ct);

        await using var deleting = postgres.NewContextOn(db);
        Assert.IsType<NoContent>(await Parts.Delete(part.Id, deleting, Ct));

        Assert.False(await db.ComponentParts.AnyAsync(p => p.Id == part.Id, Ct));
    }

    [Fact]
    public async Task Mcp_add_whose_matching_part_is_removed_before_it_is_read_is_a_tool_error()
    {
        await using var db = await postgres.NewContextAsync();
        var input = new PartInput { CategoryId = await NewCategoryAsync(db), ManufacturerId = await NewManufacturerAsync(db), Name = "Pop Air" };
        var otherId = 0;
        // Another request adds the same part right after the duplicate check, and removes it again once this insert
        // has failed on the unique index.
        await using var adding = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(db.Database.GetConnectionString())
            .AddInterceptors(
                new AfterQueryContaining("lower(", async () =>
                {
                    await using var other = postgres.NewContextOn(db);
                    otherId = (await NewPartAsync(other, input)).Id;
                }),
                new AfterFailedCommand(async () =>
                {
                    await using var other = postgres.NewContextOn(db);
                    Assert.IsType<NoContent>(await Parts.Delete(otherId, other, Ct));
                }))
            .Options);
        var tools = new CatalogWriteTools(adding, new ManufacturerValidator(), new PartValidator());

        var result = await tools.AddCatalogPart(input.CategoryId, input.Name, input.ManufacturerId, ct: Ct);

        Assert.True(result.IsError);
        Assert.Equal(CatalogWriteTools.MatchRemoved, Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    /// <summary>Runs <paramref name="change"/> once, right after the first command of a context fails.</summary>
    private sealed class AfterFailedCommand(Func<Task> change) : DbCommandInterceptor
    {
        private int _ran;

        public override async Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _ran, 1) == 0) await change();
        }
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

        // The hook fires on the commit of the transaction Create opens. The translation makes the save open one of its
        // own too, so a Create without that transaction fails this test instead of skipping the hook.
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
    /// hits the unique index.
    /// </summary>
    private async Task<(ApplicationDbContext Racing, PartInput Input, Func<Task<int>> OtherId)> RacedCreateAsync(ApplicationDbContext db)
    {
        var input = new PartInput { CategoryId = await NewCategoryAsync(db), Name = "Pop Air" };
        var racing = With(db, new AfterQueryContaining("lower(", async () =>
        {
            await using var other = postgres.NewContextOn(db);
            await NewPartAsync(other, new PartInput { CategoryId = input.CategoryId, Name = "pop air" });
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

    private static async Task<DbUpdateException?> SaveBothAsync(ApplicationDbContext db, ComponentPart first, ComponentPart second)
    {
        db.ComponentParts.Add(first);
        await db.SaveChangesAsync(Ct);
        db.ComponentParts.Add(second);
        return await Record.ExceptionAsync(() => db.SaveChangesAsync(Ct)) as DbUpdateException;
    }

    [Theory]
    [InlineData("Pop Air")]
    [InlineData("pop air")]
    public async Task Database_refuses_a_second_part_with_no_manufacturer_and_the_same_name_in_any_case(string secondName)
    {
        await using var db = await postgres.NewContextAsync();
        var categoryId = await NewCategoryAsync(db);

        var refused = await SaveBothAsync(db,
            new ComponentPart { CategoryId = categoryId, Name = "Pop Air" },
            new ComponentPart { CategoryId = categoryId, Name = secondName });

        var postgresError = Assert.IsType<PostgresException>(refused?.InnerException);
        Assert.Equal((PostgresErrorCodes.UniqueViolation, "IX_ComponentParts_CategoryId_ManufacturerId_Name"), (postgresError.SqlState, postgresError.ConstraintName));
    }

    [Fact]
    public async Task Database_in_the_c_locale_refuses_a_name_that_differs_only_in_the_case_of_æøå()
    {
        await using var db = await postgres.NewContextAsync(cLocale: true);
        var categoryId = await NewCategoryAsync(db);

        var refused = await SaveBothAsync(db,
            new ComponentPart { CategoryId = categoryId, Name = "Ærlig Vifte" },
            new ComponentPart { CategoryId = categoryId, Name = "ærlig vifte" });

        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(refused?.InnerException).SqlState);
    }

    [Fact]
    public async Task Create_core_in_the_c_locale_of_a_name_that_differs_only_in_the_case_of_æøå_answers_with_the_existing_part()
    {
        await using var db = await postgres.NewContextAsync(cLocale: true);
        var categoryId = await NewCategoryAsync(db);
        var existing = await NewPartAsync(db, new PartInput { CategoryId = categoryId, Name = "Ærlig Vifte" });

        var result = await Parts.CreateCoreAsync(new PartInput { CategoryId = categoryId, Name = "ærlig vifte" }, db, Ct);

        Assert.Equal(new PartCreateResult(PartCreateStatus.Duplicate, existing.Id), result);
    }

    [Fact]
    public async Task Database_allows_the_same_name_under_another_manufacturer()
    {
        await using var db = await postgres.NewContextAsync();
        var categoryId = await NewCategoryAsync(db);
        var manufacturerId = await NewManufacturerAsync(db);

        Assert.Null(await SaveBothAsync(db,
            new ComponentPart { CategoryId = categoryId, Name = "Pop Air" },
            new ComponentPart { CategoryId = categoryId, ManufacturerId = manufacturerId, Name = "pop air" }));
    }

    [Fact]
    public async Task Migration_to_the_case_blind_part_index_stops_on_existing_duplicates_and_names_them()
    {
        await using var db = await postgres.NewContextAsync("20270101110638_UniqueContentImageVariantWidth", cLocale: true);
        var categoryId = await NewCategoryAsync(db);
        db.ComponentParts.AddRange(
            new ComponentPart { CategoryId = categoryId, Name = "Ærlig Vifte" },
            new ComponentPart { CategoryId = categoryId, Name = "ærlig vifte" });
        await db.SaveChangesAsync(Ct);
        var ids = await db.ComponentParts.OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(Ct);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(Ct));

        Assert.Contains($"parts {ids[0]}, {ids[1]}", refused.MessageText);
        Assert.Equal(2, await db.ComponentParts.CountAsync(Ct));
    }
}
