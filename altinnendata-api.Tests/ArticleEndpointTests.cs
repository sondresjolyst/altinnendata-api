using System.Net;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The article routes over HTTP, through the authorization middleware.</summary>
public class ArticleEndpointTests(BadRequestsTests.ApiFactory factory) : IClassFixture<BadRequestsTests.ApiFactory>
{
    [Fact]
    public async Task Edit_SignedOut_Answers401()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/articles/1/edit", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task List_SignedOut_IsPublic()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/articles", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
