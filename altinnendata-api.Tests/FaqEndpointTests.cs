using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The FAQ routes over HTTP: who may call them, the JSON they take and return, and the error keys.</summary>
public class FaqEndpointTests(BadRequestsTests.ApiFactory factory) : IClassFixture<BadRequestsTests.ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Body(string anchor, bool isPublished = true) => new
    {
        anchor,
        isPublished,
        translations = new[]
        {
            new { locale = "no", question = $"Spørsmål {anchor}?", answer = "Svar." },
            new { locale = "en", question = $"Question {anchor}?", answer = "Answer." }
        }
    };

    private async Task<HttpClient> AdminAsync()
    {
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = "admin@altinnendata.invalid", password = "Password1!" }, Ct);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private static string[] KeysOf(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    [Fact]
    public async Task SignedOut_AdminRoutes_Answer401()
    {
        var client = factory.CreateClient();

        var responses = new[]
        {
            await client.GetAsync("/api/faq/admin", Ct),
            await client.PostAsJsonAsync("/api/faq", Body("a"), Ct),
            await client.PutAsJsonAsync("/api/faq/1", Body("a"), Ct),
            await client.PutAsJsonAsync("/api/faq/order", new { ids = new[] { 1 } }, Ct),
            await client.DeleteAsync("/api/faq/1", Ct)
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
    }

    [Fact]
    public async Task SignedOut_PublicList_IsOpen()
    {
        var response = await factory.CreateClient().GetAsync("/api/faq?locale=no", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UnknownLocale_Answers400_WithALocaleError()
    {
        var response = await factory.CreateClient().GetAsync("/api/faq?locale=de", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("locale", KeysOf((await JsonOf(response)).GetProperty("errors")));
    }

    [Fact]
    public async Task EmptyLocale_Answers400_WithALocaleError()
    {
        var response = await factory.CreateClient().GetAsync("/api/faq?locale=", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("locale", KeysOf((await JsonOf(response)).GetProperty("errors")));
    }

    [Fact]
    public async Task Admin_CreateUpdateListAndDelete_UseTheDocumentedShapes()
    {
        var client = await AdminAsync();

        var created = await client.PostAsJsonAsync("/api/faq", Body("http-shape"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = await JsonOf(created);
        Assert.Equal(["id", "anchor", "sortOrder", "isPublished", "createdAt", "updatedAt", "translations"], KeysOf(item));
        Assert.Equal(["locale", "question", "answer"], KeysOf(item.GetProperty("translations")[0]));
        var id = item.GetProperty("id").GetInt32();

        var updated = await client.PutAsJsonAsync($"/api/faq/{id}", Body("http-shape-2"), Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("http-shape-2", (await JsonOf(updated)).GetProperty("anchor").GetString());

        var list = await JsonOf(await client.GetAsync("/api/faq/admin", Ct));
        Assert.Contains(list.EnumerateArray(), f => f.GetProperty("id").GetInt32() == id);

        var publicList = await JsonOf(await client.GetAsync("/api/faq?locale=en", Ct));
        var publicItem = publicList.EnumerateArray().Single(f => f.GetProperty("id").GetInt32() == id);
        Assert.Equal(["id", "anchor", "question", "answer"], KeysOf(publicItem));
        Assert.Equal("Question http-shape-2?", publicItem.GetProperty("question").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/faq/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/faq/{id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Admin_InvalidItem_Answers400_WithFieldKeys()
    {
        var client = await AdminAsync();

        var response = await client.PostAsJsonAsync("/api/faq", new
        {
            anchor = "Ikke Gyldig",
            isPublished = true,
            translations = new[] { new { locale = "no", question = "", answer = "Svar." } }
        }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var keys = KeysOf((await JsonOf(response)).GetProperty("errors"));
        Assert.Contains("Anchor", keys);
        Assert.Contains("Translations[0].Question", keys);
    }

    [Fact]
    public async Task Admin_DuplicateAnchor_Answers409()
    {
        var client = await AdminAsync();
        (await client.PostAsJsonAsync("/api/faq", Body("http-dup"), Ct)).EnsureSuccessStatusCode();

        var response = await client.PostAsJsonAsync("/api/faq", Body("http-dup"), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Another question already uses that anchor.", (await JsonOf(response)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Admin_Reorder_TakesEveryIdOnce()
    {
        var client = await AdminAsync();
        (await client.PostAsJsonAsync("/api/faq", Body("http-order-a"), Ct)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/faq", Body("http-order-b"), Ct)).EnsureSuccessStatusCode();
        var ids = (await JsonOf(await client.GetAsync("/api/faq/admin", Ct))).EnumerateArray()
            .Select(f => f.GetProperty("id").GetInt32()).ToArray();

        var bad = await client.PutAsJsonAsync("/api/faq/order", new { ids = ids.Skip(1) }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Ids", KeysOf((await JsonOf(bad)).GetProperty("errors")));

        var reversed = ids.Reverse().ToArray();
        var ok = await client.PutAsJsonAsync("/api/faq/order", new { ids = reversed }, Ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(reversed, (await JsonOf(ok)).EnumerateArray().Select(f => f.GetProperty("id").GetInt32()));
    }
}
