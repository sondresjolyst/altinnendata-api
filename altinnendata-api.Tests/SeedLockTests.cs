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

    private static Task<bool> WaitsOnALockAsync(ApplicationDbContext db, int backend) =>
        db.Database
            .SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE pid = {backend} AND wait_event_type = 'Lock') AS \"Value\"")
            .SingleAsync(Ct);

    public static TheoryData<string> Seeds => ["app settings", "component categories", "shop"];

    private static Task RunSeedAsync(string seed, ApplicationDbContext db) => seed switch
    {
        "app settings" => SeedData.EnsureAppSettingsAsync(db, Ct),
        "component categories" => SeedData.EnsureComponentCategoriesAsync(db, Ct),
        _ => ShopSeed.EnsureAsync(db, Ct)
    };

    private static async Task AssertSeededOnceAsync(string seed, ApplicationDbContext db)
    {
        switch (seed)
        {
            case "app settings":
                Assert.Equal(1, await db.AppSettings.CountAsync(Ct));
                break;
            case "component categories":
                Assert.Equal(10, await db.ComponentCategories.CountAsync(Ct));
                break;
            default:
                Assert.Equal(1, await db.ShopSettings.CountAsync(Ct));
                Assert.Equal(3, await db.DeliveryOptions.CountAsync(Ct));
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task ASeed_WaitsForTheInstanceThatHoldsTheLock(string seed)
    {
        await using var db = await postgres.NewContextAsync();
        await using var holder = postgres.NewContextOn(db);
        await using var transaction = await holder.Database.BeginTransactionAsync(Ct);
        await holder.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({SeedLock.Key})", Ct);
        await using var starting = postgres.NewContextOn(db);
        await starting.Database.OpenConnectionAsync(Ct);
        var seedBackend = await starting.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync(Ct);

        var seeding = RunSeedAsync(seed, starting);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await WaitsOnALockAsync(holder, seedBackend))
        {
            if (seeding.IsCompleted)
            {
                await seeding;
                Assert.Fail("The seed finished without waiting for the lock");
            }
            Assert.True(DateTime.UtcNow < deadline, "The seed did not wait for the lock within 30 seconds");
            await Task.Delay(50, Ct);
        }

        await transaction.CommitAsync(Ct);
        await seeding;
        await AssertSeededOnceAsync(seed, db);
    }
}
