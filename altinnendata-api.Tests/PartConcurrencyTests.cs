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
            var id = await deleting.ComponentParts.MaxAsync(p => p.Id, Ct);
            Assert.IsType<NoContent>(await Parts.Delete(id, deleting, Ct));
        });

        // The translation makes the save two statements, so even a save without the explicit transaction commits one.
        var created = Assert.IsType<Ok<PartDto>>(await Parts.Create(new PartInput
        {
            CategoryId = categoryId,
            Name = "Pop Air",
            Translations = [new PartTranslationDto("en", "Pop Air", null)]
        }, creating, Ct));

        Assert.Equal(("Pop Air", "cooler"), (created.Value!.Name, created.Value.CategoryKey));
        Assert.False(await db.ComponentParts.AnyAsync(p => p.Id == created.Value.Id, Ct));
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
