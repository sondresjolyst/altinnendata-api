using System.Security.Claims;
using SjolystInnovation.AppKit.Auth;

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>Who made a change: an admin in the admin site, or an MCP client acting for a user.</summary>
    public sealed record ChangeSource(string Kind, string? UserId, string? ClientName)
    {
        public const string AdminKind = ContentSources.Admin;
        public const string McpKind = ContentSources.Mcp;

        public static ChangeSource Admin(string? userId) => new(AdminKind, userId, null);

        public static ChangeSource Mcp(string? userId, string clientName) => new(McpKind, userId, clientName);

        /// <summary>The source for a request made in the admin site.</summary>
        public static ChangeSource FromAdmin(ClaimsPrincipal user) => Admin(user.GetUserId());
    }
}

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>The kinds of item that have versions.</summary>
    public static class ContentEntityTypes
    {
        public const string Article = "article";
        public const string Faq = "faq";
        public const string Build = "build";
    }

    /// <summary>The changes a version can record.</summary>
    public static class ContentActions
    {
        public const string Create = "create";
        public const string Update = "update";
        public const string Publish = "publish";
        public const string Unpublish = "unpublish";
        public const string Restore = "restore";
    }
}

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>Where a change came from.</summary>
    public static class ContentSources
    {
        public const string Admin = "admin";
        public const string Mcp = "mcp";
    }
}
