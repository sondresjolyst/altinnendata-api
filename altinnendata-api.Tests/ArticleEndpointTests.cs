using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Models;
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

    [Fact]
    public async Task Restore_AsAdmin_RecordsARestoreVersionWithTheAdminsId()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = "admin@altinnendata.invalid", password = "Password1!" }, ct);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        int articleId;
        string adminId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            adminId = (await db.Users.SingleAsync(u => u.Email == "admin@altinnendata.invalid", ct)).Id;
            var articles = scope.ServiceProvider.GetRequiredService<ArticleService>();
            var seeder = ChangeSource.Admin("seeder");
            var created = await articles.CreateAsync(Input("Første"), seeder, ct);
            Assert.True(created.Succeeded);
            articleId = created.Value!.Id;
            Assert.True((await articles.UpdateAsync(articleId, Input("Andre"), seeder, requireUnpublished: false, ct)).Succeeded);
        }

        var response = await client.PostAsync($"/api/articles/{articleId}/versions/1/restore", null, ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var newest = await db.ContentVersions
                .Where(v => v.EntityType == ContentEntityTypes.Article && v.EntityId == articleId)
                .OrderByDescending(v => v.Number)
                .FirstAsync(ct);
            Assert.Equal(ContentActions.Restore, newest.Action);
            Assert.Equal("admin", newest.Source);
            Assert.Equal(adminId, newest.UserId);
        }
    }

    [Fact]
    public async Task Update_AsAdmin_WithAnOutdatedExpectedUpdatedAt_Answers409ArticleChanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = "admin@altinnendata.invalid", password = "Password1!" }, ct);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        ArticleAdminDto created;
        using (var scope = factory.Services.CreateScope())
        {
            var articles = scope.ServiceProvider.GetRequiredService<ArticleService>();
            created = (await articles.CreateAsync(Input("Første"), ChangeSource.Admin("seeder"), ct)).Value!;
            Assert.True((await articles.UpdateAsync(created.Id, Input("Andre"), ChangeSource.Admin("seeder"), requireUnpublished: false, ct)).Succeeded);
        }

        var response = await client.PutAsJsonAsync($"/api/articles/{created.Id}", Input("Gammel") with { ExpectedUpdatedAt = created.UpdatedAt }, ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("articleChanged", (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());
    }

    [Fact]
    public void TheContentVersionEraser_RunsOnAccountDeletion()
    {
        using var scope = factory.Services.CreateScope();

        var erasers = scope.ServiceProvider.GetServices<SjolystInnovation.AppKit.Auth.IAccountDataEraser<User>>();

        Assert.Single(erasers.OfType<ContentVersionUserEraser>());
    }

    private static ArticleInput Input(string title) =>
        new(null, false, null, [new ArticleTranslationInput("no", title, "Sammendrag",
            JsonDocument.Parse("[{\"id\":\"a\",\"type\":\"text\",\"visible\":true,\"body\":\"Hei\"}]").RootElement.Clone())]);
}
