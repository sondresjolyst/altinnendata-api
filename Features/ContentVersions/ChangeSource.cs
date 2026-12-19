using System.Security.Claims;
using SjolystInnovation.AppKit.Auth;

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>Who made a change: an admin in the admin site, or an MCP client acting for a user.</summary>
    public sealed record ChangeSource(string Kind, string? UserId, string? ClientName)
    {
        public const string AdminKind = "admin";
        public const string McpKind = "mcp";

        public static ChangeSource Admin(string? userId) => new(AdminKind, userId, null);

        public static ChangeSource Mcp(string? userId, string clientName) => new(McpKind, userId, clientName);

        /// <summary>The source for a request made in the admin site.</summary>
        public static ChangeSource FromAdmin(ClaimsPrincipal user) => Admin(user.GetUserId());
    }
}
