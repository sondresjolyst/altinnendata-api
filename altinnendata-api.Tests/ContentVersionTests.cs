using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Content versions: numbering, concurrent writers, pruning past 50 and the images a kept version holds.</summary>
[Collection("postgres")]
public class ContentVersionTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChangeSource Admin = ChangeSource.Admin("admin-1");

    private static ContentVersionService ServiceOn(ApplicationDbContext db) =>
        new(db, CreateImageService(db), TimeProvider.System);

    private static Task<ContentVersion> Record(
        ContentVersionService service, int entityId, string[]? images = null, string entityType = "article") =>
        service.RecordAsync(entityType, entityId, "update", new { title = "T" }, images ?? [], Admin, "Edited", Ct);

    private static async Task<string> NewImageAsync(ApplicationDbContext db)
    {
        var image = new ContentImage { FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png" };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    [Fact]
    public async Task NumbersIncreaseFromOne_PerItem()
    {
        await using var db = await postgres.NewContextAsync();
        var service = ServiceOn(db);

        Assert.Equal(1, (await Record(service, 1)).Number);
        Assert.Equal(2, (await Record(service, 1)).Number);
        Assert.Equal(1, (await Record(service, 2)).Number);
        Assert.Equal(1, (await Record(service, 1, entityType: "faq")).Number);
        Assert.Equal(3, (await Record(service, 1)).Number);
    }

    [Fact]
    public async Task StoresSourceSummaryAndSnapshotAsJson()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);

        await ServiceOn(db).RecordAsync(
            "faq", 7, "create", new { title = "Hei", count = 2 }, [image, image],
            ChangeSource.Mcp("u-1", "Claude"), "Created", Ct);

        await using var read = postgres.NewContextOn(db);
        var stored = await read.ContentVersions.Include(v => v.Images).SingleAsync(Ct);
        Assert.Equal("mcp", stored.Source);
        Assert.Equal("u-1", stored.UserId);
        Assert.Equal("Claude", stored.ClientName);
        Assert.Equal("create", stored.Action);
        Assert.Equal("Created", stored.Summary);
        Assert.Contains("\"title\"", stored.Snapshot);
        Assert.Equal([image], stored.Images.Select(i => i.ContentImageId));
    }

    [Fact]
    public async Task ConcurrentRecordsForOneItem_GetDifferentNumbers()
    {
        await using var seed = await postgres.NewContextAsync();
        await using var a = postgres.NewContextOn(seed);
        await using var b = postgres.NewContextOn(seed);

        var results = await Task.WhenAll(
            Task.Run(() => Record(ServiceOn(a), 5), Ct),
            Task.Run(() => Record(ServiceOn(b), 5), Ct));

        Assert.Equal([1, 2], results.Select(r => r.Number).Order());
        Assert.Equal(2, await seed.ContentVersions.CountAsync(Ct));
    }

    [Fact]
    public async Task ManyConcurrentRecords_AllLand()
    {
        await using var seed = await postgres.NewContextAsync();
        var contexts = Enumerable.Range(0, 4).Select(_ => postgres.NewContextOn(seed)).ToList();
        try
        {
            var results = await Task.WhenAll(contexts.Select(c => Task.Run(() => Record(ServiceOn(c), 9), Ct)));
            Assert.Equal([1, 2, 3, 4], results.Select(r => r.Number).Order());
        }
        finally
        {
            foreach (var c in contexts)
                await c.DisposeAsync();
        }
    }

    [Fact]
    public async Task The51stRecord_PrunesTheOldest_AndKeepsImagesOthersStillUse()
    {
        await using var db = await postgres.NewContextAsync();
        var service = ServiceOn(db);
        var onlyOld = await NewImageAsync(db);
        var shared = await NewImageAsync(db);
        var onNewer = await NewImageAsync(db);

        await Record(service, 3, [onlyOld, shared]);
        await Record(service, 3, [onNewer]);
        for (var i = 3; i <= 49; i++)
            await Record(service, 3, i == 10 ? [shared] : []);
        Assert.Equal(49, await db.ContentVersions.CountAsync(Ct));

        await Record(service, 3);
        await Record(service, 3);

        Assert.Equal(50, await db.ContentVersions.CountAsync(Ct));
        Assert.Equal(2, await db.ContentVersions.MinAsync(v => v.Number, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == onlyOld, Ct));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == shared, Ct));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == onNewer, Ct));
        Assert.Equal(0, await db.ContentVersionImages.CountAsync(i => i.ContentImageId == onlyOld, Ct));
    }

    [Fact]
    public async Task PruningOneItem_LeavesOtherItemsAlone()
    {
        await using var db = await postgres.NewContextAsync();
        var service = ServiceOn(db);
        await Record(service, 2);
        for (var i = 0; i < 52; i++)
            await Record(service, 1);

        Assert.Equal(50, await db.ContentVersions.CountAsync(v => v.EntityId == 1, Ct));
        Assert.Equal(1, await db.ContentVersions.CountAsync(v => v.EntityId == 2, Ct));
    }

    [Fact]
    public async Task AnImageOnlyAKeptVersionReferences_SurvivesDeleteOrphans()
    {
        await using var db = await postgres.NewContextAsync();
        var images = CreateImageService(db);
        var held = await NewImageAsync(db);
        var loose = await NewImageAsync(db);
        await Record(ServiceOn(db), 4, [held]);

        await images.DeleteOrphansAsync([held, loose], Ct);

        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == held, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == loose, Ct));
    }

    [Fact]
    public void FromAdmin_ReadsTheUserIdFromTheClaims()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-9")], "Test"));

        Assert.Equal(new ChangeSource("admin", "admin-9", null), ChangeSource.FromAdmin(user));
        Assert.Equal(new ChangeSource("mcp", "u", "Claude"), ChangeSource.Mcp("u", "Claude"));
    }
}
