using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Moq;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>Content versions: numbering, the item lock, pruning past 50, and the images a kept version holds.</summary>
[Collection("postgres")]
public class ContentVersionTests(PostgresDatabase postgres) : TestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChangeSource Admin = ChangeSource.Admin("admin-1");

    private static ContentVersionService ServiceOn(ApplicationDbContext db) =>
        new(db, CreateImageService(db), TimeProvider.System, new ListLogger<ContentVersionService>());

    /// <summary>The caller's sequence: transaction, lock, add, save, commit. Returns the number it got.</summary>
    private static async Task<int> Record(
        ApplicationDbContext db, int entityId, string[]? images = null, string entityType = ContentEntityTypes.Article)
    {
        var service = ServiceOn(db);
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await service.LockAsync(entityType, entityId, Ct);
        await service.AddAsync(entityType, entityId, ContentActions.Update, new { title = "T" }, images ?? [], Admin, "Edited", Ct);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        return await db.ContentVersions
            .Where(v => v.EntityType == entityType && v.EntityId == entityId)
            .MaxAsync(v => v.Number, Ct);
    }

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

        Assert.Equal(1, await Record(db, 1));
        Assert.Equal(2, await Record(db, 1));
        Assert.Equal(1, await Record(db, 2));
        Assert.Equal(1, await Record(db, 1, entityType: ContentEntityTypes.Faq));
        Assert.Equal(3, await Record(db, 1));
    }

    [Fact]
    public async Task StoresSourceSummaryAndSnapshotAsJson()
    {
        await using var db = await postgres.NewContextAsync();
        var image = await NewImageAsync(db);
        var service = ServiceOn(db);

        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await service.LockAsync("faq", 7, Ct);
            await service.AddAsync("faq", 7, "create", new { Title = "Hei", Count = 2 }, [image, image],
                ChangeSource.Mcp("u-1", "Claude"), "Created", Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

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
    public async Task LockAndAdd_NeedATransaction()
    {
        await using var db = await postgres.NewContextAsync();
        var service = ServiceOn(db);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.LockAsync("article", 1, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AddAsync("article", 1, "update", new { }, [], Admin, "x", Ct));
    }

    [Fact]
    public async Task AWriterWaitsForTheItemLock_ThenGetsTheNextNumber()
    {
        await using var seed = await postgres.NewContextAsync();
        await using var a = postgres.NewContextOn(seed);
        await using var b = postgres.NewContextOn(seed);

        var serviceB = ServiceOn(b);
        await using var transactionB = await b.Database.BeginTransactionAsync(Ct);
        await serviceB.LockAsync("article", 5, Ct);

        var writerA = Task.Run(() => Record(a, 5), Ct);
        var finished = await Task.WhenAny(writerA, Task.Delay(TimeSpan.FromSeconds(2), Ct));
        Assert.NotSame(writerA, finished);

        await serviceB.AddAsync("article", 5, "update", new { }, [], Admin, "B", Ct);
        await b.SaveChangesAsync(Ct);
        await transactionB.CommitAsync(Ct);

        Assert.Equal(2, await writerA);
        Assert.Equal([1, 2], await seed.ContentVersions.OrderBy(v => v.Number).Select(v => v.Number).ToListAsync(Ct));
        Assert.Equal("B", (await seed.ContentVersions.SingleAsync(v => v.Number == 1, Ct)).Summary);
    }

    [Fact]
    public async Task PruningOneItem_LeavesOtherItemsAlone()
    {
        await using var db = await postgres.NewContextAsync();
        await Record(db, 2);
        for (var i = 0; i < 52; i++)
            await Record(db, 1);

        Assert.Equal(50, await db.ContentVersions.CountAsync(v => v.EntityId == 1, Ct));
        Assert.Equal(1, await db.ContentVersions.CountAsync(v => v.EntityId == 2, Ct));
    }

    [Fact]
    public async Task The51stVersion_PrunesTheOldest_AndReturnsItsImages()
    {
        await using var db = await postgres.NewContextAsync();
        var onlyOld = await NewImageAsync(db);
        var shared = await NewImageAsync(db);
        var onNewer = await NewImageAsync(db);
        var service = ServiceOn(db);

        await Record(db, 3, [onlyOld, shared]);
        await Record(db, 3, [onNewer]);
        for (var i = 3; i <= 49; i++)
            await Record(db, 3, i == 10 ? [shared] : []);
        Assert.Equal(49, await db.ContentVersions.CountAsync(v => v.EntityId == 3, Ct));
        await Record(db, 3);
        Assert.Equal(50, await db.ContentVersions.CountAsync(v => v.EntityId == 3, Ct));

        IReadOnlyList<string> pruned;
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            await service.LockAsync("article", 3, Ct);
            pruned = await service.AddAsync("article", 3, "update", new { }, [], Admin, "51st", Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(50, await db.ContentVersions.CountAsync(v => v.EntityId == 3, Ct));
        Assert.Equal(2, await db.ContentVersions.Where(v => v.EntityId == 3).MinAsync(v => v.Number, Ct));
        Assert.Equal(new[] { onlyOld, shared }.Order(), pruned.Order());

        await CreateImageService(db).DeleteOrphansAsync(pruned, Ct);
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == onlyOld, Ct));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == shared, Ct));
        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == onNewer, Ct));
    }

    [Fact]
    public async Task AnImageOnlyAKeptVersionReferences_SurvivesDeleteOrphans()
    {
        await using var db = await postgres.NewContextAsync();
        var held = await NewImageAsync(db);
        var loose = await NewImageAsync(db);
        await Record(db, 4, [held]);

        await CreateImageService(db).DeleteOrphansAsync([held, loose], Ct);

        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == held, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == loose, Ct));
    }

    [Fact]
    public async Task AnImageOnlyAPendingSuggestionUses_SurvivesDeleteOrphans()
    {
        await using var db = await postgres.NewContextAsync();
        var held = await NewImageAsync(db);
        var loose = await NewImageAsync(db);
        var build = new PcBuild { Slug = $"forslag-{Guid.NewGuid():N}" };
        db.PcBuilds.Add(build);
        await db.SaveChangesAsync(Ct);
        db.ContentSuggestions.Add(new ContentSuggestion
        {
            EntityType = ContentEntityTypes.Build, EntityId = build.Id,
            Snapshot = "{}", Reason = "Nytt bilde", ClientName = "Claude",
            Images = [new ContentSuggestionImage { ContentImageId = held }]
        });
        await db.SaveChangesAsync(Ct);

        await CreateImageService(db).DeleteOrphansAsync([held, loose], Ct);

        Assert.True(await db.ContentImages.AnyAsync(i => i.Id == held, Ct));
        Assert.False(await db.ContentImages.AnyAsync(i => i.Id == loose, Ct));
    }

    [Fact]
    public async Task AFailedImageCleanup_IsLogged_NotThrown()
    {
        await using var db = await postgres.NewContextAsync();
        var images = new Mock<IContentImageService>();
        images.Setup(i => i.DeleteOrphansAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("disk gone"));
        var logger = new ListLogger<ContentVersionService>();
        var service = new ContentVersionService(db, images.Object, TimeProvider.System, logger);

        await service.CleanUpImagesAsync("faq", 9, ["a", "a"]);

        Assert.Contains(logger.Entries, e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error && e.Exception is IOException);
        images.Verify(i => i.DeleteOrphansAsync(It.Is<IEnumerable<string>>(ids => ids.SequenceEqual(new[] { "a" })), CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task TheAccountEraser_ClearsOnlyTheDeletedUsersId()
    {
        await using var db = await postgres.NewContextAsync();
        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            var service = ServiceOn(db);
            await service.LockAsync("article", 1, Ct);
            await service.AddAsync("article", 1, "update", new { }, [], ChangeSource.Admin("gone"), "A", Ct);
            await service.LockAsync("faq", 1, Ct);
            await service.AddAsync("faq", 1, "update", new { }, [], ChangeSource.Mcp("gone", "Claude"), "B", Ct);
            await service.LockAsync("article", 2, Ct);
            await service.AddAsync("article", 2, "update", new { }, [], ChangeSource.Admin("stays"), "C", Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await new ContentVersionUserEraser(db).EraseAsync(new User { Id = "gone", FirstName = "A", LastName = "B" }, Ct);

        await using var read = postgres.NewContextOn(db);
        var users = await read.ContentVersions.OrderBy(v => v.Summary).Select(v => new { v.Summary, v.UserId, v.ClientName }).ToListAsync(Ct);
        Assert.Equal([("A", null), ("B", null), ("C", "stays")], users.Select(v => (v.Summary, v.UserId)));
        Assert.Equal("Claude", users[1].ClientName);
    }

    [Fact]
    public async Task TheAccountEraser_ClearsTheDeletedUsersIdOnSuggestions()
    {
        await using var db = await postgres.NewContextAsync();
        ContentSuggestion Suggestion(string reason, string? createdBy, string? decidedBy) => new()
        {
            EntityType = "faq", EntityId = 1, Snapshot = "{}", Reason = reason, ClientName = "Claude",
            CreatedByUserId = createdBy, DecidedByUserId = decidedBy
        };
        db.ContentSuggestions.AddRange(
            Suggestion("A", "gone", "stays"),
            Suggestion("B", "stays", "gone"),
            Suggestion("C", "stays", "stays"));
        await db.SaveChangesAsync(Ct);

        await new ContentVersionUserEraser(db).EraseAsync(new User { Id = "gone", FirstName = "A", LastName = "B" }, Ct);

        await using var read = postgres.NewContextOn(db);
        var users = await read.ContentSuggestions.OrderBy(s => s.Reason).Select(s => new { s.CreatedByUserId, s.DecidedByUserId }).ToListAsync(Ct);
        Assert.Equal([(null, "stays"), ("stays", null), ("stays", "stays")], users.Select(s => (s.CreatedByUserId, s.DecidedByUserId)));
    }

    [Fact]
    public async Task TheSummary_IsTrimmedOnATextElementBoundary()
    {
        await using var db = await postgres.NewContextAsync();
        var service = ServiceOn(db);
        var summary = new string('a', 499) + "\U0001F600";

        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await service.LockAsync("article", 1, Ct);
        await service.AddAsync("article", 1, "update", new { }, [], Admin, summary, Ct);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(new string('a', 499), (await db.ContentVersions.SingleAsync(Ct)).Summary);
    }

    [Fact]
    public void FromAdmin_ReadsTheUserIdFromTheClaims()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-9")], "Test"));

        Assert.Equal(new ChangeSource("admin", "admin-9", null), ChangeSource.FromAdmin(user));
        Assert.Equal(new ChangeSource("mcp", "u", "Claude"), ChangeSource.Mcp("u", "Claude"));
    }
}
