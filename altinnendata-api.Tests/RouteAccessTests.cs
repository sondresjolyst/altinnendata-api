using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using altinnendata_api.Models;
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

    [Theory]
    [MemberData(nameof(SuggestionRoutes))]
    public async Task SignedOut_BuildSuggestionRoutes_Answer401(string method, string path)
    {
        var client = _factory.CreateClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(SuggestionRoutes))]
    public async Task NonAdmin_BuildSuggestionRoutes_Answer403(string method, string path)
    {
        var client = await SignedInNonAdminAsync();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void BuildSuggestionEndpoints_RequireAdmin()
    {
        var endpoints = _factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/admin/build-suggestions", StringComparison.Ordinal) == true)
            .ToList();
        Assert.Equal(5, endpoints.Count);

        Assert.All(endpoints, e =>
        {
            Assert.Contains(e.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == "Admin");
            Assert.Null(e.Metadata.GetMetadata<IAllowAnonymous>());
        });
    }

    public static TheoryData<string, string> SuggestionRoutes => new()
    {
        { "GET", "/api/admin/build-suggestions?status=pending" },
        { "GET", "/api/admin/build-suggestions/count" },
        { "GET", "/api/admin/build-suggestions/1" },
        { "POST", "/api/admin/build-suggestions/1/approve" },
        { "POST", "/api/admin/build-suggestions/1/reject" },
    };

    /// <summary>A client signed in as a user without the admin role.</summary>
    private async Task<HttpClient> SignedInNonAdminAsync()
    {
        const string email = "reader@altinnendata.invalid";
        const string password = "Password1!";
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            if (await users.FindByEmailAsync(email) is null)
            {
                var result = await users.CreateAsync(
                    new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Reader", LastName = "User" },
                    password);
                Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(e => e.Description)));
            }
        }

        var client = _factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password }, TestContext.Current.CancellationToken);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<TokenResponse>(TestContext.Current.CancellationToken))!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private sealed record TokenResponse(string Token);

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
