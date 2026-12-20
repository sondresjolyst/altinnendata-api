using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;
using altinnendata_api.Models;

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>Clears the deleted user's id from the content versions, so the history stays without naming the user.</summary>
    public sealed class ContentVersionUserEraser(ApplicationDbContext db) : IAccountDataEraser<User>
    {
        public async Task EraseAsync(User user, CancellationToken ct) =>
            await db.ContentVersions
                .Where(v => v.UserId == user.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.UserId, (string?)null), ct);
    }
}
