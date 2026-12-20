using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>
/// The edit route for builds requires an admin, the public build routes stay open to anonymous callers,
/// and no endpoint in the app is both admin only and anonymous.
/// </summary>
public class RouteAccessTests : IClassFixture<BadRequestsTests.ApiFactory>
{
    private readonly BadRequestsTests.ApiFactory _factory;

    public RouteAccessTests(BadRequestsTests.ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task SignedOut_BuildEdit_Answers401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/builds/1/edit", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/builds")]
    [InlineData("/api/builds/some-slug")]
    [InlineData("/api/faq")]
    [InlineData("/api/faq?locale=en")]
    public async Task SignedOut_PublicBuildRoutes_AreNotRefused(string path)
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task SignedOut_FaqAdminList_Answers401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/faq/admin", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/oauth/login")]
    [InlineData("/oauth/consent")]
    [InlineData("/.well-known/oauth-authorization-server")]
    public async Task SignedOut_McpOAuthRoutes_AreNotRefused(string path)
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/mcp/connections")]
    [InlineData("DELETE", "/api/mcp/connections/some-id")]
    [InlineData("POST", "/mcp")]
    public async Task SignedOut_McpProtectedRoutes_Answer401(string method, string path)
    {
        var client = _factory.CreateClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void McpConnectionEndpoints_RequireAdmin()
    {
        var endpoints = _factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/mcp/connections", StringComparison.Ordinal) == true)
            .ToList();
        Assert.NotEmpty(endpoints);

        Assert.All(endpoints, e =>
        {
            Assert.Contains(e.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == "Admin");
            Assert.Null(e.Metadata.GetMetadata<IAllowAnonymous>());
        });
    }

    [Theory]
    [InlineData("GET", "/api/articles/1/versions")]
    [InlineData("GET", "/api/articles/1/versions/1")]
    [InlineData("POST", "/api/articles/1/versions/1/restore")]
    [InlineData("GET", "/api/faq/1/versions")]
    [InlineData("GET", "/api/faq/1/versions/1")]
    [InlineData("POST", "/api/faq/1/versions/1/restore")]
    [InlineData("GET", "/api/builds/1/versions")]
    [InlineData("GET", "/api/builds/1/versions/1")]
    [InlineData("POST", "/api/builds/1/versions/1/restore")]
    [InlineData("GET", "/api/content-changes")]
    public async Task SignedOut_ContentVersionRoutes_Answer401(string method, string path)
    {
        var client = _factory.CreateClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void ContentVersionEndpoints_RequireAdmin()
    {
        var endpoints = _factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } raw
                        && (raw.Contains("/versions", StringComparison.Ordinal) || raw == "/api/content-changes"))
            .ToList();
        Assert.Equal(10, endpoints.Count);

        Assert.All(endpoints, e =>
        {
            Assert.Contains(e.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == "Admin");
            Assert.Null(e.Metadata.GetMetadata<IAllowAnonymous>());
        });
    }

    [Fact]
    public void NoEndpoint_IsBothAdminOnlyAndAnonymous()
    {
        var endpoints = _factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).ToList();
        Assert.NotEmpty(endpoints);

        var conflicts = endpoints
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == "Admin")
                        && e.Metadata.GetMetadata<IAllowAnonymous>() != null)
            .Select(e => e.DisplayName)
            .ToList();

        Assert.Empty(conflicts);
    }
}
