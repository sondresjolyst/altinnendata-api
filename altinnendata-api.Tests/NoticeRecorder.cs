using Microsoft.EntityFrameworkCore;
using altinnendata_api.Features.Shop;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>
/// What payment changes left for the background emails: the orders they nudged on <see cref="Queue"/> and the
/// notices they saved. A notice reads as its kind, then its amount or Vipps event when it has one.
/// </summary>
public sealed class NoticeRecorder(PostgresDatabase postgres)
{
    private readonly List<int> _nudged = [];

    public OrderNoticeQueue Queue { get; } = new();

    /// <summary>Every order nudged so far, in order.</summary>
    public IReadOnlyList<int> Nudged
    {
        get
        {
            while (Queue.Reader.TryRead(out var id)) _nudged.Add(id);
            return _nudged;
        }
    }

    /// <summary>Every notice saved on the database of <paramref name="existing"/>, in the order they were saved.</summary>
    public async Task<List<string>> SavedAsync(ApplicationDbContext existing)
    {
        await using var db = postgres.NewContextOn(existing);
        var notices = await db.OrderNotices.AsNoTracking().OrderBy(n => n.Id).ToListAsync(TestContext.Current.CancellationToken);
        return notices.Select(n => $"{n.Kind}{(n.AmountInOre is { } a ? $" {a}" : "")}{(n.VippsEvent is { } e ? $" {e}" : "")}").ToList();
    }

    /// <summary>Exactly <paramref name="nudged"/> were nudged and exactly <paramref name="saved"/> were saved.</summary>
    public async Task AssertAsync(ApplicationDbContext db, int[] nudged, params string[] saved)
    {
        Assert.Equal(nudged, Nudged);
        Assert.Equal(saved, await SavedAsync(db));
    }

    /// <summary>The change left no email: nothing was nudged and no notice was saved.</summary>
    public Task AssertNoneAsync(ApplicationDbContext db) => AssertAsync(db, []);
}
