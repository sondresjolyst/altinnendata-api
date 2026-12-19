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
