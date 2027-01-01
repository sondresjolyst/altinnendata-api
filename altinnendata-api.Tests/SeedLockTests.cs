using Microsoft.EntityFrameworkCore;
using altinnendata_api.Features.Shop;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Instances that start together on one empty database add each seeded row once and all start.</summary>
[Collection("postgres")]
public class SeedLockTests(PostgresDatabase postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SeedAsync(ApplicationDbContext db)
    {
        await SeedData.EnsureAppSettingsAsync(db, Ct);
        await SeedData.EnsureComponentCategoriesAsync(db, Ct);
        await ShopSeed.EnsureAsync(db, Ct);
    }

    private static async Task AssertSeededOnceAsync(ApplicationDbContext db)
    {
        Assert.Equal(1, await db.AppSettings.CountAsync(Ct));
        Assert.Equal(10, await db.ComponentCategories.CountAsync(Ct));
        Assert.Equal(1, await db.ShopSettings.CountAsync(Ct));
        Assert.Equal(3, await db.DeliveryOptions.CountAsync(Ct));
    }

    [Fact]
    public async Task InstancesSeedingAtOnce_AddEachRowOnce()
    {
        await using var db = await postgres.NewContextAsync();
        var instances = Enumerable.Range(0, 4).Select(_ => postgres.NewContextOn(db)).ToList();

        await Task.WhenAll(instances.Select(SeedAsync));

        await AssertSeededOnceAsync(db);
        foreach (var instance in instances) await instance.DisposeAsync();
    }

    [Fact]
    public async Task ASeed_WaitsForTheInstanceThatHoldsTheLock()
    {
        await using var db = await postgres.NewContextAsync();
        await using var holder = postgres.NewContextOn(db);
        await using var transaction = await holder.Database.BeginTransactionAsync(Ct);
        await holder.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({SeedLock.Key})", Ct);
        await using var starting = postgres.NewContextOn(db);

        var seeding = SeedAsync(starting);
        var waiting = false;
        for (var i = 0; i < 100 && !waiting && !seeding.IsCompleted; i++)
        {
            await Task.Delay(100, Ct);
            waiting = await holder.Database
                .SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                        AND database = (SELECT oid FROM pg_database WHERE datname = current_database())) AS "Value"
                    """)
                .SingleAsync(Ct);
        }
        Assert.True(waiting, "The seed did not wait for the lock");
        await Task.Delay(500, Ct);
        Assert.False(seeding.IsCompleted);

        await transaction.CommitAsync(Ct);
        await seeding;
        await AssertSeededOnceAsync(db);
    }
}
