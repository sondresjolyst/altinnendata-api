using System.Net;
using System.Net.Http.Json;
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
    public async Task Create_SignedOut_Answers401()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/articles", new { translations = Array.Empty<object>() }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Update_and_delete_SignedOut_Answer401()
    {
        var client = factory.CreateClient();

        var update = await client.PutAsJsonAsync("/api/articles/1", new { translations = Array.Empty<object>() }, TestContext.Current.CancellationToken);
        var delete = await client.DeleteAsync("/api/articles/1", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, update.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, delete.StatusCode);
    }

    [Fact]
    public async Task Detail_SignedOut_IsPublic()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/articles/some-slug", TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task List_SignedOut_IsPublic()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/articles", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
