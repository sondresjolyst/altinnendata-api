using System.Security.Claims;
using OpenIddict.Abstractions;
using SjolystInnovation.AppKit.Auth;
using altinnendata_api.Features.ContentVersions;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>
    /// Who is calling a tool: the user in the access token and the client that holds it. The client name is the
    /// stored application's display name, so the history says "Claude" rather than a URL. Scoped, so the lookup
    /// runs once a request.
    /// </summary>
    public sealed class McpCaller(IOpenIddictApplicationManager applications)
    {
        private ChangeSource? _source;

        public async Task<ChangeSource> SourceAsync(ClaimsPrincipal? user, CancellationToken ct)
        {
            if (_source != null) return _source;

            var userId = user?.FindFirst(OpenIddictConstants.Claims.Subject)?.Value ?? user?.GetUserId();
            var clientId = user?.FindFirst(OpenIddictConstants.Claims.ClientId)?.Value
                ?? user?.FindFirst(OpenIddictConstants.Claims.AuthorizedParty)?.Value;

            string? name = null;
            if (!string.IsNullOrEmpty(clientId)
                && await applications.FindByClientIdAsync(clientId, ct) is { } application)
            {
                name = await applications.GetDisplayNameAsync(application, ct);
            }

            if (string.IsNullOrWhiteSpace(name))
                name = Uri.TryCreate(clientId, UriKind.Absolute, out var uri) ? uri.IdnHost : clientId;

            _source = ChangeSource.Mcp(userId, string.IsNullOrWhiteSpace(name) ? "MCP client" : name);
            return _source;
        }
    }
}
