using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Mcp;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>
/// The app from Program.cs on a migrated Postgres database, with a client connected through the real OAuth flow. The
/// client metadata document and the image downloads come from stubs, so nothing leaves the process.
/// </summary>
public sealed class McpToolHost(PostgresDatabase postgres) : IAsyncLifetime
{
    public const string Origin = "https://localhost:7297";
    public const string ResourceUrl = Origin + "/mcp";
    public const string SiteBase = "http://localhost:3000";
    public const string ClientId = "https://claude.ai/oauth/mcp-oauth-client-metadata";
    public const string Callback = "https://claude.ai/api/mcp/auth_callback";
    public const string AdminEmail = "mcp-admin@altinnendata.invalid";
    public const string AdminPassword = "Password1!";

    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly string _images = Path.Combine(Path.GetTempPath(), "altinnendata-api-tests", "mcp-tools", Guid.NewGuid().ToString("N"));
    private Factory _factory = null!;

    public string ConnectionString { get; private set; } = "";
    public string WriteToken { get; private set; } = "";
    public string ReadToken { get; private set; } = "";
    public string AdminId { get; private set; } = "";

    /// <summary>Every image URL the stub was asked for.</summary>
    public List<Uri> ImageRequests { get; } = [];

    /// <summary>Runs inside an image download when set, so a test can change data between a tool's read and its save.</summary>
    public Func<Uri, Task>? DuringImage { get; set; }

    public async ValueTask InitializeAsync()
    {
        await using (var db = await postgres.NewContextAsync())
            ConnectionString = db.Database.GetConnectionString()!;

        _factory = new Factory(this);
        WriteToken = await ConnectAsync("content:read content:write");
        ReadToken = await ConnectAsync("content:read");

        await using var read = NewDb();
        AdminId = (await read.Users.SingleAsync(u => u.Email == AdminEmail)).Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        try { Directory.Delete(_images, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public ApplicationDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task<McpClient> ClientAsync(string token)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(ResourceUrl),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token },
            },
            _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin), AllowAutoRedirect = false }),
            loggerFactory: null,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: TestContext.Current.CancellationToken);
    }

    private HttpResponseMessage AnswerImage(HttpRequestMessage request)
    {
        lock (ImageRequests) ImageRequests.Add(request.RequestUri!);
        if (DuringImage is { } during) during(request.RequestUri!).GetAwaiter().GetResult();
        if (!request.RequestUri!.AbsolutePath.EndsWith("ok.png", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        var content = new ByteArrayContent(Png);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage AnswerClientMetadata(HttpRequestMessage request)
    {
        if (request.RequestUri!.AbsoluteUri != ClientId) return new HttpResponseMessage(HttpStatusCode.NotFound);
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["client_id"] = ClientId,
            ["client_name"] = "Claude",
            ["redirect_uris"] = new[] { Callback },
        });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(answer(request));
    }

    private sealed class Factory(McpToolHost host) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:AutoMigrate"] = "false",
                ["ConnectionStrings:DefaultConnection"] = host.ConnectionString,
                ["Jwt:Key"] = "a-test-signing-key-that-is-long-enough-0123456789",
                ["Jwt:Issuer"] = "altinnendata-tests",
                ["Seed:AdminEmail"] = AdminEmail,
                ["Seed:AdminPassword"] = AdminPassword,
                ["BrevoSettings:ApiKey"] = "unused",
                ["BrevoSettings:SenderEmail"] = "post@altinnendata.invalid",
                ["BrevoSettings:SenderName"] = "Altinnendata",
                ["Storage:ImagesPath"] = host._images,
                ["Site:BaseUrl"] = SiteBase,
                // The OAuth and MCP rules, so the shared test client is never limited.
                ["RateLimiting:Rules:11:Limit"] = "100000",
                ["RateLimiting:Rules:12:Limit"] = "100000",
                ["RateLimiting:Rules:13:Limit"] = "100000",
                ["RateLimiting:Rules:14:Limit"] = "100000",
                ["RateLimiting:Rules:15:Limit"] = "100000",
                ["RateLimiting:Rules:16:Limit"] = "100000",
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
                services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(host.ConnectionString));
                services.AddHttpClient("AppKitMcp.Cimd").ConfigurePrimaryHttpMessageHandler(() => new Stub(AnswerClientMetadata));
                services.AddHttpClient(ImageImport.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Stub(host.AnswerImage));
            });
        }
    }

    private static readonly Regex HiddenInput = new("<input type=\"hidden\" name=\"([^\"]*)\" value=\"([^\"]*)\">");

    private static List<KeyValuePair<string, string>> Hidden(string html) =>
        [.. HiddenInput.Matches(html).Select(m => new KeyValuePair<string, string>(
            WebUtility.HtmlDecode(m.Groups[1].Value), WebUtility.HtmlDecode(m.Groups[2].Value)))];

    /// <summary>Authorize, login, consent, Allow and the code exchange, as Claude and the admin's browser do them.</summary>
    private async Task<string> ConnectAsync(string scope)
    {
        var verifier = Base64UrlTextEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64UrlTextEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var browser = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(Origin), AllowAutoRedirect = false, HandleCookies = true,
        });

        var authorize = QueryHelpers.AddQueryString("/oauth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = ClientId,
            ["redirect_uri"] = Callback,
            ["scope"] = scope,
            ["state"] = "state-1",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["resource"] = ResourceUrl,
        });

        var toLogin = await browser.GetAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, toLogin.StatusCode);
        var loginPage = await browser.GetAsync(toLogin.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, loginPage.StatusCode);
        var fields = Hidden(await loginPage.Content.ReadAsStringAsync());
        fields.Add(new("Email", AdminEmail));
        fields.Add(new("Password", AdminPassword));
        var login = await browser.PostAsync("/oauth/login", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var toConsent = await browser.GetAsync(login.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, toConsent.StatusCode);
        var consent = await browser.GetAsync(toConsent.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        var decision = Hidden(await consent.Content.ReadAsStringAsync());
        decision.Add(new("decision", "allow"));
        var allowed = await browser.PostAsync("/oauth/consent", new FormUrlEncodedContent(decision));
        Assert.Equal(HttpStatusCode.Redirect, allowed.StatusCode);
        var code = QueryHelpers.ParseQuery(allowed.Headers.Location!.Query)["code"].ToString();

        var token = await browser.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback,
            ["code_verifier"] = verifier,
        }));
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        return JsonDocument.Parse(await token.Content.ReadAsStringAsync()).RootElement.GetProperty("access_token").GetString()!;
    }
}

/// <summary>The MCP content tools through <c>/mcp</c> with real access tokens.</summary>
[Collection("postgres")]
public class McpToolTests(McpToolHost host) : IClassFixture<McpToolHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Published = "This item is published. Unpublish it in admin first, or edit it there.";

    private static readonly string[] ReadTools =
        ["list_articles", "get_article", "list_faq", "list_builds", "get_build", "list_catalog", "list_conditions", "list_suggestions"];

    private static readonly string[] WriteTools =
        ["create_article_draft", "update_article_draft", "create_faq_item", "update_faq_item", "create_build_draft", "update_build_draft", "suggest_build_change", "suggest_article_change", "suggest_faq_change", "add_manufacturer", "add_catalog_part"];

    private static readonly string[] CatalogTools = ["add_manufacturer", "add_catalog_part"];

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));

    private static JsonElement Json(CallToolResult result)
    {
        Assert.True(result.IsError != true, "Tool error: " + Text(result));
        return JsonDocument.Parse(Text(result)).RootElement.Clone();
    }

    private static JsonElement Items(CallToolResult result) => Json(result).GetProperty("items");

    private static bool Visible(JsonElement section) => section.GetProperty("visible").GetBoolean();

    private async Task<string> NewImageAsync()
    {
        await using var db = host.NewDb();
        var image = new SjolystInnovation.AppKit.Storage.Images.ContentImage
        {
            FileName = "a.png", ContentType = "image/png", StoredPath = $"{Guid.NewGuid():N}.png",
        };
        db.ContentImages.Add(image);
        await db.SaveChangesAsync(Ct);
        return image.Id;
    }

    /// <summary>An unpublished article written straight to the database, with the given sections in Norwegian.</summary>
    private async Task<int> SeedDraftAsync(string sectionsJson, params string[] imageIds)
    {
        await using var db = host.NewDb();
        var article = new Article
        {
            Slug = $"utkast-{Guid.NewGuid():N}",
            Translations = [new ArticleTranslation { Locale = "no", Title = "Utkast", Summary = "S", SectionsJson = sectionsJson }],
            Images = imageIds.Select(i => new ArticleImage { ContentImageId = i }).ToList(),
        };
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);
        return article.Id;
    }

    private async Task<string> MarkdownOfAsync(int id)
    {
        var article = Json(await CallAsync("get_article", new() { ["id"] = id }));
        return article.GetProperty("translations").EnumerateArray()
            .Single(t => t.GetProperty("locale").GetString() == "no").GetProperty("markdown").GetString()!;
    }

    private async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?> args, string? token = null)
    {
        await using var client = await host.ClientAsync(token ?? host.WriteToken);
        return await client.CallToolAsync(tool, args, cancellationToken: Ct);
    }

    private static JsonElement[] Sections(ArticleTranslation translation) =>
        JsonDocument.Parse(translation.SectionsJson).RootElement.EnumerateArray().Select(e => e.Clone()).ToArray();

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private async Task<Article> ArticleAsync(int id)
    {
        await using var db = host.NewDb();
        return await db.Articles.Include(a => a.Translations).Include(a => a.Images).SingleAsync(a => a.Id == id, Ct);
    }

    private async Task<List<ContentVersion>> VersionsAsync(string type, int id)
    {
        await using var db = host.NewDb();
        return await db.ContentVersions.Where(v => v.EntityType == type && v.EntityId == id).OrderBy(v => v.Number).ToListAsync(Ct);
    }

    private async Task<int> ImageCountAsync()
    {
        await using var db = host.NewDb();
        return await db.ContentImages.CountAsync(Ct);
    }

    private async Task<int> SeedPublishedArticleAsync(string title = "Publisert")
    {
        await using var db = host.NewDb();
        var article = new Article
        {
            Slug = $"publisert-{Guid.NewGuid():N}",
            Published = true,
            PublishedAt = DateTime.UtcNow,
            Translations = [new ArticleTranslation { Locale = "no", Title = title, Summary = "S", SectionsJson = "[]" }],
        };
        db.Articles.Add(article);
        await db.SaveChangesAsync(Ct);
        return article.Id;
    }

    private async Task<int> CreateDraftAsync(string markdown = "Intro.", string title = "Utkast")
    {
        var result = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = title, ["summary"] = "Kort.", ["markdown"] = markdown,
        }));
        return result.GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task A_write_token_lists_every_tool_with_its_annotations_and_none_can_publish()
    {
        await using var client = await host.ClientAsync(host.WriteToken);
        var tools = await client.ListToolsAsync(cancellationToken: Ct);

        Assert.Equal(ReadTools.Concat(WriteTools).Order(), tools.Select(t => t.Name).Order());
        // get_build names its part list parts, and the write tools take it as components.
        Assert.Contains("Parts map to the components input of the write tools.", tools.Single(t => t.Name == "get_build").Description);
        var create = tools.Single(t => t.Name == "create_article_draft").ProtocolTool.InputSchema.GetProperty("properties");
        Assert.Equal(
            ["coverImageUrl", "markdown", "markdownEn", "slug", "summary", "summaryEn", "title", "titleEn"],
            create.EnumerateObject().Select(p => p.Name).Order());
        foreach (var tool in tools)
        {
            var annotations = tool.ProtocolTool.Annotations;
            Assert.NotNull(annotations);
            Assert.False(string.IsNullOrWhiteSpace(tool.Description));
            if (ReadTools.Contains(tool.Name))
            {
                Assert.True(annotations.ReadOnlyHint, tool.Name);
            }
            else
            {
                Assert.False(annotations.ReadOnlyHint ?? false, tool.Name);
                Assert.False(annotations.DestructiveHint, tool.Name);
                Assert.False(annotations.IdempotentHint, tool.Name);
                if (!CatalogTools.Contains(tool.Name))
                    Assert.Contains("never published", tool.Description, StringComparison.OrdinalIgnoreCase);
            }

            Assert.DoesNotContain("publish", tool.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("delete", tool.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("restore", tool.Name, StringComparison.OrdinalIgnoreCase);
            // A write tool takes no argument that could set the publish state.
            if (WriteTools.Contains(tool.Name) && tool.ProtocolTool.InputSchema.TryGetProperty("properties", out var properties))
            {
                foreach (var property in properties.EnumerateObject())
                    Assert.DoesNotContain("publish", property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Theory]
    [InlineData("create_build_draft")]
    [InlineData("update_build_draft")]
    [InlineData("suggest_build_change")]
    public async Task A_build_tool_takes_an_image_as_only_id_and_url(string name)
    {
        await using var client = await host.ClientAsync(host.WriteToken);
        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        var schema = tools.Single(t => t.Name == name).ProtocolTool.InputSchema;

        var build = Resolve(schema, schema.GetProperty("properties").GetProperty("build"));
        var images = Resolve(schema, build.GetProperty("properties").GetProperty("images"));
        var image = Resolve(schema, images.GetProperty("items"));

        Assert.Equal(["id", "url"], image.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
    }

    /// <summary>The schema a local <c>$ref</c> points at, or the schema itself.</summary>
    private static JsonElement Resolve(JsonElement root, JsonElement schema)
    {
        while (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("$ref", out var reference))
        {
            var target = root;
            foreach (var part in reference.GetString()!.TrimStart('#').Split('/', StringSplitOptions.RemoveEmptyEntries))
                target = target.GetProperty(part);
            schema = target;
        }
        return schema;
    }

    [Fact]
    public async Task A_read_only_token_sees_only_the_read_tools_and_cannot_call_a_write_tool()
    {
        await using var client = await host.ClientAsync(host.ReadToken);
        var tools = await client.ListToolsAsync(cancellationToken: Ct);
        Assert.Equal(ReadTools.Order(), tools.Select(t => t.Name).Order());

        await using var db = host.NewDb();
        var before = await db.Articles.CountAsync(Ct);

        var refused = false;
        try
        {
            var result = await client.CallToolAsync("create_article_draft",
                new Dictionary<string, object?> { ["title"] = "Nei", ["summary"] = "Nei", ["markdown"] = "Nei" }, cancellationToken: Ct);
            refused = result.IsError == true;
        }
        catch (McpException)
        {
            refused = true;
        }

        Assert.True(refused);
        Assert.Equal(before, await db.Articles.CountAsync(Ct));
    }

    [Fact]
    public async Task Create_article_draft_saves_an_unpublished_article_with_split_blocks_and_an_mcp_version()
    {
        const string markdown = "Intro med **fet** tekst.\n\n## Del 1\n\nFørste del.\n\n![Et kabinett](https://images.test/ok.png)\n\n## Del 2\n\nAndre del.";

        var result = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = "Ny artikkel", ["summary"] = "Om bygg.", ["markdown"] = markdown, ["slug"] = "ny-artikkel-mcp",
            ["titleEn"] = "New article", ["summaryEn"] = "About builds.", ["markdownEn"] = "## Part 1\n\nFirst part.",
        }));

        var id = result.GetProperty("id").GetInt32();
        Assert.Equal("ny-artikkel-mcp", result.GetProperty("slug").GetString());
        Assert.Equal($"{McpToolHost.SiteBase}/no/admin/articles?edit={id}", result.GetProperty("adminUrl").GetString());
        Assert.Empty(result.GetProperty("imageFailures").EnumerateArray());

        var article = await ArticleAsync(id);
        Assert.False(article.Published);
        Assert.Null(article.PublishedAt);

        var no = Sections(article.Translations.Single(t => t.Locale == "no"));
        Assert.Equal(["text", "text", "image", "text"], no.Select(s => Str(s, "type")));
        Assert.Null(Str(no[0], "heading"));
        Assert.Equal("Intro med **fet** tekst.", Str(no[0], "body"));
        Assert.Equal("Del 1", Str(no[1], "heading"));
        Assert.Equal("Første del.", Str(no[1], "body"));
        Assert.Equal("Et kabinett", Str(no[2], "alt"));
        Assert.Equal("Del 2", Str(no[3], "heading"));
        Assert.All(no, s => Assert.True(s.GetProperty("visible").GetBoolean()));
        var imageId = Str(no[2], "imageId")!;
        Assert.Contains(article.Images, i => i.ContentImageId == imageId);

        var en = Sections(article.Translations.Single(t => t.Locale == "en"));
        Assert.Equal("Part 1", Str(Assert.Single(en), "heading"));

        var version = Assert.Single(await VersionsAsync(ContentEntityTypes.Article, id));
        Assert.Equal(ContentActions.Create, version.Action);
        Assert.Equal(ContentSources.Mcp, version.Source);
        Assert.Equal("Claude", version.ClientName);
        Assert.Equal(host.AdminId, version.UserId);
    }

    [Fact]
    public async Task A_failed_image_is_reported_and_left_out_and_the_draft_is_still_saved()
    {
        const string markdown = "Tekst.\n\n![Mangler](https://images.test/missing.png)\n\nMer tekst.\n\n![](https://images.test/ok.png)\n\n![Lokal](http://127.0.0.1/a.png)\n\n## Slutt\n\nSiste.";

        var result = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = "Med feil", ["summary"] = "S.", ["markdown"] = markdown,
            ["coverImageUrl"] = "http://images.test/ok.png",
        }));

        var failures = result.GetProperty("imageFailures").EnumerateArray().Select(f => f.GetString()!).ToList();
        Assert.Equal(4, failures.Count);
        Assert.Contains(failures, f => f.Contains("https://images.test/missing.png") && f.Contains("could not be downloaded") && f.EndsWith("The line was left out."));
        Assert.Contains(failures, f => f.Contains("https://images.test/ok.png") && f.Contains("missing alt text") && f.EndsWith("The line was left out."));
        Assert.Contains(failures, f => f.Contains("http://127.0.0.1/a.png") && f.Contains("https") && f.EndsWith("The line was left out."));
        Assert.Contains(failures, f => f.Contains("cover", StringComparison.OrdinalIgnoreCase) && f.Contains("https"));
        Assert.DoesNotContain(failures, f => f.Contains("kept as text"));

        var article = await ArticleAsync(result.GetProperty("id").GetInt32());
        Assert.False(article.Published);
        Assert.Null(article.CoverImageId);
        var sections = Sections(article.Translations.Single());
        Assert.Equal(2, sections.Length);
        Assert.Equal("Tekst.\n\nMer tekst.", Str(sections[0], "body")!.Replace("\r\n", "\n"));
        Assert.Equal("Slutt", Str(sections[1], "heading"));
        Assert.Equal("Siste.", Str(sections[1], "body"));
        Assert.DoesNotContain(sections, s => (Str(s, "body") ?? "").Contains("!["));
    }

    [Fact]
    public async Task A_failed_image_in_the_English_text_is_left_out()
    {
        var result = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = "Tittel", ["summary"] = "S.", ["markdown"] = "Norsk.",
            ["titleEn"] = "Title", ["summaryEn"] = "S.", ["markdownEn"] = "English.\n\n![](https://other.site/x.png)\n\nMore.",
        }));

        Assert.Single(result.GetProperty("imageFailures").EnumerateArray());
        var article = await ArticleAsync(result.GetProperty("id").GetInt32());
        var en = Sections(article.Translations.Single(t => t.Locale == "en"));
        Assert.Equal("English.\n\nMore.", Str(Assert.Single(en), "body")!.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task An_image_inside_a_text_is_cut_out_and_reported()
    {
        var result = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = "Inline", ["summary"] = "S.",
            ["markdown"] = "Se ![x](https://other.site/x.png) her og ![](http://127.0.0.1/a.png) der.\n\n![a](https://other.site/a.png)\n![b](https://other.site/b.png)",
        }));

        var failures = result.GetProperty("imageFailures").EnumerateArray().Select(f => f.GetString()!).ToList();
        Assert.Equal(4, failures.Count);
        Assert.All(failures, f => Assert.EndsWith("left out.", f));
        var body = Str(Assert.Single(Sections((await ArticleAsync(result.GetProperty("id").GetInt32())).Translations.Single())), "body")!;
        Assert.DoesNotContain("![", body);
        Assert.DoesNotContain("other.site", body);
        Assert.Contains("Se  her og  der.", body);
    }

    [Fact]
    public async Task A_published_argument_is_ignored_and_the_draft_stays_unpublished()
    {
        var result = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = "Prøver å publisere", ["summary"] = "S.", ["markdown"] = "Tekst.",
            ["published"] = true, ["isPublished"] = true,
        }));
        var id = result.GetProperty("id").GetInt32();
        Assert.False((await ArticleAsync(id)).Published);

        Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Fortsatt utkast", ["summary"] = "S.", ["markdown"] = "Tekst.", ["published"] = true,
        }));
        Assert.False((await ArticleAsync(id)).Published);

        var faq = Json(await CallAsync("create_faq_item", new()
        {
            ["question"] = "Kan jeg publisere?", ["answer"] = "Nei.", ["isPublished"] = true,
        }));
        await using var db = host.NewDb();
        Assert.False((await db.FaqItems.SingleAsync(f => f.Id == faq.GetProperty("id").GetInt32(), Ct)).IsPublished);
    }

    [Fact]
    public async Task Update_article_draft_replaces_the_content_and_keeps_english_when_it_is_left_out()
    {
        var created = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = "Før", ["summary"] = "Før.", ["markdown"] = "Gammel tekst.",
            ["titleEn"] = "Before", ["summaryEn"] = "Before.", ["markdownEn"] = "Old text.",
        }));
        var id = created.GetProperty("id").GetInt32();

        var result = Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Etter", ["summary"] = "Etter.", ["markdown"] = "## Ny\n\nNy tekst.",
        }));
        Assert.Equal(id, result.GetProperty("id").GetInt32());

        var article = await ArticleAsync(id);
        var no = article.Translations.Single(t => t.Locale == "no");
        Assert.Equal("Etter", no.Title);
        Assert.Equal("Ny", Str(Assert.Single(Sections(no)), "heading"));
        Assert.Equal("Before", article.Translations.Single(t => t.Locale == "en").Title);

        var versions = await VersionsAsync(ContentEntityTypes.Article, id);
        Assert.Equal(2, versions.Count);
        Assert.Equal(ContentSources.Mcp, versions[1].Source);
        Assert.Equal("Claude", versions[1].ClientName);
    }

    [Fact]
    public async Task Update_of_a_published_article_is_refused_and_nothing_changes()
    {
        var id = await SeedPublishedArticleAsync();
        var before = await ArticleAsync(id);
        var images = await ImageCountAsync();

        var result = await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Endret", ["summary"] = "Endret.", ["markdown"] = "![Bilde](https://images.test/ok.png)",
        });

        Assert.True(result.IsError);
        Assert.Equal(Published, Text(result));
        var after = await ArticleAsync(id);
        Assert.True(after.Published);
        Assert.Equal("Publisert", after.Translations.Single().Title);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Empty(await VersionsAsync(ContentEntityTypes.Article, id));
        Assert.Equal(images, await ImageCountAsync());
    }

    [Fact]
    public async Task A_validation_error_comes_back_as_a_readable_tool_error_and_nothing_is_saved()
    {
        await using var db = host.NewDb();
        var before = await db.Articles.CountAsync(Ct);

        var result = await CallAsync("create_article_draft", new()
        {
            ["title"] = "Lang", ["summary"] = "S.", ["markdown"] = "Intro.\n\n## Del\n\n" + new string('x', 20001),
        });

        Assert.True(result.IsError);
        var text = Text(result);
        Assert.Contains("Translations[0].Sections[1].Body", text);
        Assert.Contains("Norwegian text block 2 is too long (max 20000 characters)", text);
        Assert.Equal(before, await db.Articles.CountAsync(Ct));
    }

    [Fact]
    public async Task Update_of_an_unknown_article_is_a_tool_error()
    {
        var result = await CallAsync("update_article_draft", new()
        {
            ["id"] = 999999, ["title"] = "X", ["summary"] = "X", ["markdown"] = "X",
        });
        Assert.True(result.IsError);
        Assert.Contains("999999", Text(result));
    }

    [Fact]
    public async Task Faq_create_slugifies_the_anchor_and_update_changes_an_unpublished_item()
    {
        var first = Json(await CallAsync("create_faq_item", new()
        {
            ["question"] = "Hvor sender dere fra?", ["answer"] = "Fra Oslo.",
            ["questionEn"] = "Where do you ship from?", ["answerEn"] = "From Oslo.",
        }));
        var id = first.GetProperty("id").GetInt32();
        Assert.Equal("hvor-sender-dere-fra", first.GetProperty("anchor").GetString());
        Assert.Equal($"{McpToolHost.SiteBase}/no/admin/faq?edit={id}", first.GetProperty("adminUrl").GetString());

        var second = Json(await CallAsync("create_faq_item", new()
        {
            ["question"] = "Hvor sender dere fra?", ["answer"] = "Fra Bergen.",
        }));
        Assert.Equal("hvor-sender-dere-fra-2", second.GetProperty("anchor").GetString());

        Json(await CallAsync("update_faq_item", new()
        {
            ["id"] = id, ["question"] = "Hvor sender dere fra i dag?", ["answer"] = "Fra Drammen.",
        }));

        await using var db = host.NewDb();
        var item = await db.FaqItems.Include(f => f.Translations).SingleAsync(f => f.Id == id, Ct);
        Assert.False(item.IsPublished);
        Assert.Equal("hvor-sender-dere-fra", item.Anchor);
        Assert.Equal("Fra Drammen.", item.Translations.Single(t => t.Locale == "no").Answer);
        Assert.Equal("From Oslo.", item.Translations.Single(t => t.Locale == "en").Answer);

        var versions = await VersionsAsync(ContentEntityTypes.Faq, id);
        Assert.Equal([ContentActions.Create, ContentActions.Update], versions.Select(v => v.Action));
        Assert.All(versions, v => Assert.Equal(ContentSources.Mcp, v.Source));
        Assert.All(versions, v => Assert.Equal("Claude", v.ClientName));
    }

    [Fact]
    public async Task Faq_update_of_a_published_item_is_refused_and_nothing_changes()
    {
        await using var db = host.NewDb();
        var item = new FaqItem
        {
            Anchor = $"publisert-{Guid.NewGuid():N}"[..30], IsPublished = true,
            Translations = [new FaqItemTranslation { Locale = "no", Question = "Spørsmål?", Answer = "Svar." }],
        };
        db.FaqItems.Add(item);
        await db.SaveChangesAsync(Ct);

        var result = await CallAsync("update_faq_item", new()
        {
            ["id"] = item.Id, ["question"] = "Endret?", ["answer"] = "Endret.",
        });

        Assert.True(result.IsError);
        Assert.Equal(Published, Text(result));
        await using var read = host.NewDb();
        var after = await read.FaqItems.Include(f => f.Translations).SingleAsync(f => f.Id == item.Id, Ct);
        Assert.True(after.IsPublished);
        Assert.Equal("Svar.", after.Translations.Single().Answer);
        Assert.Empty(await VersionsAsync(ContentEntityTypes.Faq, item.Id));
    }

    [Fact]
    public async Task List_and_get_article_return_summaries_and_markdown_that_round_trips()
    {
        var id = await CreateDraftAsync("Intro.\n\n## Del 1\n\nTekst.\n\n![Kabinett](https://images.test/ok.png)", "Rundtur");
        var published = await SeedPublishedArticleAsync("Synlig");

        var drafts = Items(await CallAsync("list_articles", new() { ["status"] = "draft" }));
        Assert.Contains(drafts.EnumerateArray(), a => a.GetProperty("id").GetInt32() == id);
        Assert.DoesNotContain(drafts.EnumerateArray(), a => a.GetProperty("id").GetInt32() == published);
        var summary = drafts.EnumerateArray().Single(a => a.GetProperty("id").GetInt32() == id);
        Assert.Equal("Rundtur", summary.GetProperty("title").GetString());
        Assert.False(summary.GetProperty("published").GetBoolean());
        Assert.False(summary.TryGetProperty("markdown", out _));

        var live = Items(await CallAsync("list_articles", new() { ["status"] = "published" }));
        Assert.Contains(live.EnumerateArray(), a => a.GetProperty("id").GetInt32() == published);
        Assert.DoesNotContain(live.EnumerateArray(), a => a.GetProperty("id").GetInt32() == id);

        var all = Items(await CallAsync("list_articles", new()));
        Assert.Contains(all.EnumerateArray(), a => a.GetProperty("id").GetInt32() == id);
        Assert.Contains(all.EnumerateArray(), a => a.GetProperty("id").GetInt32() == published);

        var article = Json(await CallAsync("get_article", new() { ["id"] = id }));
        var imageId = Str(Sections((await ArticleAsync(id)).Translations.Single())[2], "imageId");
        var no = article.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("locale").GetString() == "no");
        Assert.Equal(
            $"Intro.\n\n## Del 1\n\nTekst.\n\n![Kabinett]({McpToolHost.SiteBase}/content-images/{imageId})",
            no.GetProperty("markdown").GetString());
        Assert.Equal($"{McpToolHost.SiteBase}/no/admin/articles?edit={id}", article.GetProperty("adminUrl").GetString());
        Assert.False(article.GetProperty("published").GetBoolean());
        var json = article.GetRawText();
        Assert.DoesNotContain("source", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("version", json, StringComparison.OrdinalIgnoreCase);

        // An update with the markdown get_article gave keeps the same image and downloads nothing.
        var images = await ImageCountAsync();
        var requests = host.ImageRequests.Count;
        Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Rundtur", ["summary"] = "Kort.", ["markdown"] = no.GetProperty("markdown").GetString(),
        }));
        Assert.Equal(images, await ImageCountAsync());
        Assert.Equal(requests, host.ImageRequests.Count);
        Assert.Equal(imageId, Str(Sections((await ArticleAsync(id)).Translations.Single())[2], "imageId"));

        var missing = await CallAsync("get_article", new() { ["id"] = 999999 });
        Assert.True(missing.IsError);
    }

    [Fact]
    public async Task List_faq_returns_every_item_with_its_translations()
    {
        var id = Json(await CallAsync("create_faq_item", new()
        {
            ["question"] = "Har dere garanti?", ["answer"] = "Ja.", ["anchor"] = "garanti-mcp",
            ["questionEn"] = "Warranty?", ["answerEn"] = "Yes.",
        })).GetProperty("id").GetInt32();

        var list = Items(await CallAsync("list_faq", new()));
        var item = list.EnumerateArray().Single(f => f.GetProperty("id").GetInt32() == id);
        Assert.Equal("garanti-mcp", item.GetProperty("anchor").GetString());
        Assert.False(item.GetProperty("published").GetBoolean());
        var translations = item.GetProperty("translations").EnumerateArray().ToList();
        Assert.Equal(["no", "en"], translations.Select(t => t.GetProperty("locale").GetString()));
        Assert.Equal("Har dere garanti?", translations[0].GetProperty("question").GetString());
        Assert.Equal("Yes.", translations[1].GetProperty("answer").GetString());
    }

    [Fact]
    public async Task Build_and_catalog_tools_return_facts_and_no_order_data()
    {
        int buildId, draftId, partId, conditionId, manufacturerId, categoryId;
        await using (var db = host.NewDb())
        {
            var category = await db.ComponentCategories.Include(c => c.Translations).OrderBy(c => c.SortOrder).FirstAsync(Ct);
            categoryId = category.Id;
            var manufacturer = new ComponentManufacturer { Name = $"AMD-{Guid.NewGuid():N}"[..12] };
            var part = new ComponentPart { CategoryId = category.Id, Manufacturer = manufacturer, Name = "Ryzen 5 5600", Details = "6 kjerner" };
            var condition = new ComponentCondition
            {
                Key = $"brukt-{Guid.NewGuid():N}"[..20],
                Translations = [new() { Locale = "no", Name = "Brukt" }, new() { Locale = "en", Name = "Used" }],
            };
            db.ComponentParts.Add(part);
            db.ComponentConditions.Add(condition);
            await db.SaveChangesAsync(Ct);
            partId = part.Id;
            conditionId = condition.Id;
            manufacturerId = manufacturer.Id;

            var build = new PcBuild
            {
                Slug = $"bygg-{Guid.NewGuid():N}", Published = true, PriceNok = 12990, Availability = BuildAvailability.Reserved,
                Translations = [new PcBuildTranslation { Locale = "no", Title = "Gamingbygg", Summary = "Rask.", Description = "Lang tekst." }],
                Components =
                [
                    new PcBuildComponent { ComponentPartId = part.Id, ComponentConditionId = condition.Id, SortOrder = 0 },
                    new PcBuildComponent { Name = "Eget kabinett", ComponentCategoryId = category.Id, SortOrder = 1 },
                ],
            };
            var draft = new PcBuild
            {
                Slug = $"utkast-{Guid.NewGuid():N}", Published = false,
                Translations = [new PcBuildTranslation { Locale = "no", Title = "Utkastbygg" }],
            };
            db.PcBuilds.AddRange(build, draft);
            await db.SaveChangesAsync(Ct);
            buildId = build.Id;
            draftId = draft.Id;
        }

        var builds = Items(await CallAsync("list_builds", new()));
        var listed = builds.EnumerateArray().Single(b => b.GetProperty("id").GetInt32() == buildId);
        Assert.Equal("Gamingbygg", listed.GetProperty("title").GetString());
        Assert.Equal(12990, listed.GetProperty("priceNok").GetInt32());
        Assert.Equal("Reserved", listed.GetProperty("availability").GetString());
        Assert.True(listed.GetProperty("published").GetBoolean());
        Assert.Contains("Ryzen 5 5600", listed.GetProperty("parts").EnumerateArray().Select(p => p.GetString()!).First());
        Assert.Contains(builds.EnumerateArray(), b => b.GetProperty("id").GetInt32() == draftId);

        var publicOnly = Items(await CallAsync("list_builds", new() { ["includeUnpublished"] = false }));
        Assert.DoesNotContain(publicOnly.EnumerateArray(), b => b.GetProperty("id").GetInt32() == draftId);

        var detailResult = await CallAsync("get_build", new() { ["id"] = buildId });
        var detail = Json(detailResult);
        var parts = detail.GetProperty("parts").EnumerateArray().ToList();
        Assert.Equal(2, parts.Count);
        Assert.Equal("Brukt", parts[0].GetProperty("condition").GetString());
        Assert.False(string.IsNullOrEmpty(parts[0].GetProperty("category").GetString()));
        Assert.Equal("Eget kabinett", parts[1].GetProperty("name").GetString());
        Assert.Equal("Lang tekst.", detail.GetProperty("translations")[0].GetProperty("description").GetString());
        var raw = Text(detailResult) + builds.GetRawText();
        Assert.DoesNotMatch(@"(?i)held|(?<!sort)order", raw);

        Assert.True((await CallAsync("get_build", new() { ["id"] = 999999 })).IsError);

        var catalog = Json(await CallAsync("list_catalog", new() { ["limit"] = 100 }));
        var catalogPart = catalog.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("id").GetInt32() == partId);
        Assert.Equal("Ryzen 5 5600", catalogPart.GetProperty("name").GetString());
        Assert.Equal("6 kjerner", catalogPart.GetProperty("details").GetString());
        Assert.False(string.IsNullOrEmpty(catalogPart.GetProperty("category").GetString()));
        Assert.Equal(manufacturerId, catalogPart.GetProperty("manufacturerId").GetInt32());
        Assert.Equal(categoryId, catalogPart.GetProperty("categoryId").GetInt32());
        Assert.NotEmpty(catalog.GetProperty("categories").EnumerateArray());

        var conditions = Json(await CallAsync("list_conditions", new()));
        var listedCondition = conditions.EnumerateArray().Single(c => c.GetProperty("id").GetInt32() == conditionId);
        Assert.Equal("Brukt", listedCondition.GetProperty("name").GetString());
        Assert.Equal("Used", listedCondition.GetProperty("nameEn").GetString());
    }

    [Fact]
    public async Task Get_build_returns_every_editable_field_with_ids_and_updated_at()
    {
        var imageA = await NewImageAsync();
        var imageB = await NewImageAsync();
        int buildId, publishedId, partId, conditionId, categoryId;
        // Sub-millisecond ticks, so the check shows get_build gives the millisecond the save compares at.
        var seededUpdatedAt = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc).AddTicks(1_234_567);
        await using (var db = host.NewDb())
        {
            var category = await db.ComponentCategories.OrderBy(c => c.SortOrder).FirstAsync(Ct);
            var condition = new ComponentCondition
            {
                Key = $"brukt-{Guid.NewGuid():N}"[..20],
                Translations = [new() { Locale = "no", Name = "Brukt" }],
            };
            var part = new ComponentPart { CategoryId = category.Id, Name = "Ryzen 5 5600", Details = "6 kjerner" };
            db.ComponentParts.Add(part);
            db.ComponentConditions.Add(condition);
            await db.SaveChangesAsync(Ct);
            var build = new PcBuild
            {
                Slug = $"bygg-{Guid.NewGuid():N}", Published = false, PriceNok = 9000, Category = "gaming", SortOrder = 4,
                UpdatedAt = seededUpdatedAt,
                BuiltOn = new DateOnly(2026, 1, 2), FinnUrl = "https://www.finn.no/1", Availability = BuildAvailability.Available,
                Translations =
                [
                    new PcBuildTranslation { Locale = "no", Title = "Norsk", Summary = "S", Description = "D" },
                    new PcBuildTranslation { Locale = "en", Title = "English" },
                ],
                Components =
                [
                    new PcBuildComponent
                    {
                        ComponentPartId = part.Id, ComponentConditionId = condition.Id, SortOrder = 0,
                        Translations = [new PcBuildComponentTranslation { Locale = "en", Name = "CPU", Details = "Fast" }],
                    },
                ],
                Images =
                [
                    new PcBuildImage { ContentImageId = imageB, SortOrder = 1 },
                    new PcBuildImage { ContentImageId = imageA, SortOrder = 0 },
                ],
            };
            var published = new PcBuild
            {
                Slug = $"publisert-{Guid.NewGuid():N}", Published = true,
                Translations = [new PcBuildTranslation { Locale = "no", Title = "Publisert" }],
            };
            db.PcBuilds.AddRange(build, published);
            await db.SaveChangesAsync(Ct);
            buildId = build.Id;
            publishedId = published.Id;
            partId = part.Id;
            conditionId = condition.Id;
            categoryId = category.Id;
        }

        DateTime stored;
        await using (var db = host.NewDb())
            stored = (await db.PcBuilds.AsNoTracking().SingleAsync(b => b.Id == buildId, Ct)).UpdatedAt.ToUniversalTime();
        Assert.NotEqual(0, stored.Ticks % TimeSpan.TicksPerMillisecond);

        var detail = Json(await CallAsync("get_build", new() { ["id"] = buildId }));
        var readBack = DateTime.Parse(detail.GetProperty("updatedAt").GetString()!, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind);
        Assert.Equal(DateTimeKind.Utc, readBack.Kind);
        Assert.Equal(stored.Ticks / TimeSpan.TicksPerMillisecond, readBack.Ticks / TimeSpan.TicksPerMillisecond);
        Assert.Equal(0, readBack.Ticks % TimeSpan.TicksPerMillisecond);
        Assert.Equal("gaming", detail.GetProperty("category").GetString());
        Assert.Equal(9000, detail.GetProperty("priceNok").GetInt32());
        Assert.Equal("2026-01-02", detail.GetProperty("builtOn").GetString());
        Assert.Equal("https://www.finn.no/1", detail.GetProperty("finnUrl").GetString());
        Assert.Equal("Available", detail.GetProperty("availability").GetString());
        Assert.False(detail.GetProperty("published").GetBoolean());
        Assert.Equal(4, detail.GetProperty("sortOrder").GetInt32());
        Assert.True(detail.GetProperty("isDraft").GetBoolean());
        Assert.False(Json(await CallAsync("get_build", new() { ["id"] = publishedId })).GetProperty("isDraft").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("buildClassId").ValueKind);
        Assert.Equal(["no", "en"], detail.GetProperty("translations").EnumerateArray().Select(t => t.GetProperty("locale").GetString()));

        var firstPart = detail.GetProperty("parts")[0];
        Assert.Equal(partId, firstPart.GetProperty("componentPartId").GetInt32());
        Assert.Equal(conditionId, firstPart.GetProperty("componentConditionId").GetInt32());
        Assert.Equal(JsonValueKind.Null, firstPart.GetProperty("componentCategoryId").ValueKind);
        Assert.Equal("CPU", firstPart.GetProperty("translations")[0].GetProperty("name").GetString());
        Assert.Equal("Fast", firstPart.GetProperty("translations")[0].GetProperty("details").GetString());
        Assert.Equal(JsonValueKind.Null, firstPart.GetProperty("name").ValueKind);
        Assert.Equal("Ryzen 5 5600", firstPart.GetProperty("displayName").GetString());
        Assert.Equal("6 kjerner", firstPart.GetProperty("displayDetails").GetString());
        Assert.True(categoryId > 0);

        var images = detail.GetProperty("images").EnumerateArray().ToList();
        Assert.Equal([imageA, imageB], images.Select(i => i.GetProperty("id").GetString()));
        Assert.EndsWith("/content-images/" + imageA, images[0].GetProperty("url").GetString());
    }

    [Fact]
    public async Task Get_build_parts_round_trip_to_the_build_snapshot_input()
    {
        int buildId;
        await using (var db = host.NewDb())
        {
            var category = await db.ComponentCategories.OrderBy(c => c.SortOrder).FirstAsync(Ct);
            var condition = new ComponentCondition { Key = $"brukt-{Guid.NewGuid():N}"[..20] };
            var catalogPart = new ComponentPart { CategoryId = category.Id, Name = "Ryzen 5 5600", Details = "6 kjerner" };
            db.ComponentParts.Add(catalogPart);
            db.ComponentConditions.Add(condition);
            await db.SaveChangesAsync(Ct);
            var build = new PcBuild
            {
                Slug = $"bygg-{Guid.NewGuid():N}",
                Translations = [new PcBuildTranslation { Locale = "no", Title = "Rund tur" }],
                Components =
                [
                    new PcBuildComponent
                    {
                        ComponentPartId = catalogPart.Id, ComponentConditionId = condition.Id, SortOrder = 0,
                        Translations = [new PcBuildComponentTranslation { Locale = "en", Name = "CPU", Details = "Fast" }],
                    },
                    new PcBuildComponent { Name = "Eget kabinett", Details = "Svart", ComponentCategoryId = category.Id, SortOrder = 1 },
                ],
            };
            db.PcBuilds.Add(build);
            await db.SaveChangesAsync(Ct);
            buildId = build.Id;
        }

        List<BuildComponentInput> expected;
        await using (var db = host.NewDb())
        {
            var build = await db.PcBuilds.Include(b => b.Translations).Include(b => b.Images)
                .Include(b => b.Components).ThenInclude(c => c.Translations).SingleAsync(b => b.Id == buildId, Ct);
            expected = BuildSnapshot.From(build).ToInput().Components;
        }

        var parts = Json(await CallAsync("get_build", new() { ["id"] = buildId })).GetProperty("parts").EnumerateArray().ToList();
        Assert.Equal(expected.Count, parts.Count);
        for (var i = 0; i < parts.Count; i++)
        {
            var got = parts[i];
            var want = expected[i];
            Assert.Equal(want.ComponentPartId, GetInt32OrNull(got.GetProperty("componentPartId")));
            Assert.Equal(want.ComponentCategoryId, GetInt32OrNull(got.GetProperty("componentCategoryId")));
            Assert.Equal(want.ComponentConditionId, GetInt32OrNull(got.GetProperty("componentConditionId")));
            Assert.Equal(want.Name, got.GetProperty("name").GetString());
            Assert.Equal(want.Details, got.GetProperty("details").GetString());
            Assert.Equal(want.SortOrder, got.GetProperty("sortOrder").GetInt32());
            Assert.Equal(want.Translations!.Select(t => (t.Locale, t.Name, t.Details)),
                got.GetProperty("translations").EnumerateArray()
                    .Select(t => (t.GetProperty("locale").GetString()!, t.GetProperty("name").GetString(), t.GetProperty("details").GetString())));
        }
    }

    private static int? GetInt32OrNull(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetInt32();

    [Fact]
    public async Task An_existing_image_keeps_its_caption_text_and_layout_and_its_alt_is_escaped()
    {
        var imageId = await NewImageAsync();
        var sections = JsonSerializer.Serialize(new object[]
        {
            new { id = "t1", type = "text", visible = true, heading = (string?)null, body = "Før." },
            new { id = "i1", type = "image", visible = true, imageId, alt = "Kort [v2] \\ ny", caption = "Bildetekst", text = "Tekst ved bildet", layout = "right" },
        });
        var id = await SeedDraftAsync(sections, imageId);

        var markdown = await MarkdownOfAsync(id);
        Assert.Contains("![Kort \\[v2\\] \\\\ ny](", markdown);

        Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Utkast", ["summary"] = "S", ["markdown"] = markdown.Replace("Før.", "Etter."),
        }));

        var after = Sections((await ArticleAsync(id)).Translations.Single());
        Assert.Equal("Etter.", Str(after[0], "body"));
        Assert.Equal(imageId, Str(after[1], "imageId"));
        Assert.Equal("Kort [v2] \\ ny", Str(after[1], "alt"));
        Assert.Equal("Bildetekst", Str(after[1], "caption"));
        Assert.Equal("Tekst ved bildet", Str(after[1], "text"));
        Assert.Equal("right", Str(after[1], "layout"));
        Assert.True(Visible(after[1]));
    }

    /// <summary>A section as text without its id, for comparing a saved section with the one it came from.</summary>
    private static string Canon(JsonElement section) =>
        string.Join("|", section.EnumerateObject().Where(p => p.Name != "id").OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => p.Name + "=" + p.Value.GetRawText()));

    /// <summary>
    /// A draft with hidden text, a hidden image, a visible image with its own settings, and two text blocks without a
    /// heading in a row. Returns the id, the visible image id and the hidden image id.
    /// </summary>
    private async Task<(int Id, string Visible, string Hidden)> SeedMixedDraftAsync()
    {
        var visible = await NewImageAsync();
        var hidden = await NewImageAsync();
        var sections = JsonSerializer.Serialize(new object[]
        {
            new { id = "t0", type = "text", visible = true, heading = (string?)null, body = "Intro." },
            new { id = "t1", type = "text", visible = false, heading = "Skjult", body = "Hemmelig tekst." },
            new { id = "i2", type = "image", visible = true, imageId = visible, alt = "Synlig bilde", caption = "Under", text = "Ved siden", layout = "right" },
            new { id = "t3", type = "text", visible = true, heading = (string?)null, body = "Etter bildet." },
            new { id = "t4", type = "text", visible = true, heading = (string?)null, body = "Egen blokk." },
            new { id = "i5", type = "image", visible = false, imageId = hidden, alt = "Skjult bilde", caption = "Hemmelig bildetekst", layout = "full" },
            new { id = "t6", type = "text", visible = true, heading = "Slutt", body = "Ferdig." },
        });
        return (await SeedDraftAsync(sections, visible, hidden), visible, hidden);
    }

    [Fact]
    public async Task Hidden_blocks_are_never_shown_and_an_unchanged_round_trip_keeps_every_section()
    {
        var (id, visible, hidden) = await SeedMixedDraftAsync();
        var before = Sections((await ArticleAsync(id)).Translations.Single());

        var markdown = await MarkdownOfAsync(id);
        Assert.Equal(
            $"Intro.\n\n<!-- hidden block 1 -->\n\n![Synlig bilde]({McpToolHost.SiteBase}/content-images/{visible})\n\n<!-- block -->\n\nEtter bildet.\n\n<!-- block -->\n\nEgen blokk.\n\n<!-- hidden block 5 -->\n\n## Slutt\n\nFerdig.",
            markdown);
        var article = Json(await CallAsync("get_article", new() { ["id"] = id })).GetRawText();
        Assert.DoesNotContain("Hemmelig", article);
        Assert.DoesNotContain("Skjult", article);
        Assert.DoesNotContain(hidden, article);

        var result = Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Utkast", ["summary"] = "S", ["markdown"] = markdown,
        }));
        Assert.Empty(result.GetProperty("keptHiddenBlocks").EnumerateArray());
        Assert.Empty(result.GetProperty("ignoredPlaceholders").EnumerateArray());

        var after = Sections((await ArticleAsync(id)).Translations.Single());
        Assert.Equal(before.Select(Canon), after.Select(Canon));
        Assert.Equal(["t1", "i2", "i5"], new[] { 1, 2, 5 }.Select(i => Str(after[i], "id")));
    }

    [Fact]
    public async Task A_removed_placeholder_keeps_the_hidden_block_at_the_end_and_other_placeholders_are_ignored()
    {
        var (id, _, _) = await SeedMixedDraftAsync();
        var before = Sections((await ArticleAsync(id)).Translations.Single());
        var markdown = (await MarkdownOfAsync(id))
            .Replace("<!-- hidden block 1 -->\n\n", "")
            .Replace("<!-- hidden block 5 -->\n\n", "<!-- hidden block 0 -->\n\n<!-- hidden block 99 -->\n\n");
        Assert.DoesNotContain("hidden block 1 ", markdown);

        var result = Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Utkast", ["summary"] = "S", ["markdown"] = markdown,
        }));
        Assert.Equal([1, 5], result.GetProperty("keptHiddenBlocks").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal([0, 99], result.GetProperty("ignoredPlaceholders").EnumerateArray().Select(e => e.GetInt32()));

        var after = Sections((await ArticleAsync(id)).Translations.Single());
        Assert.Equal(7, after.Length);
        Assert.Equal([before[1].GetRawText(), before[5].GetRawText()], after[^2..].Select(s => s.GetRawText()));
        Assert.All(after[^2..], s => Assert.False(Visible(s)));
        Assert.All(after[..^2], s => Assert.True(Visible(s)));
    }

    [Fact]
    public async Task An_image_that_exists_only_as_a_hidden_block_stays_hidden()
    {
        var (id, _, hidden) = await SeedMixedDraftAsync();
        var markdown = await MarkdownOfAsync(id) + $"\n\n![Prøver å vise]({McpToolHost.SiteBase}/content-images/{hidden})";

        Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Utkast", ["summary"] = "S", ["markdown"] = markdown,
        }));

        var after = Sections((await ArticleAsync(id)).Translations.Single());
        var copies = after.Where(s => Str(s, "imageId") == hidden).ToList();
        Assert.Equal(2, copies.Count);
        Assert.All(copies, s => Assert.False(Visible(s)));
    }

    [Fact]
    public async Task A_site_image_without_alt_text_is_reported_and_left_out()
    {
        var (id, visible, _) = await SeedMixedDraftAsync();

        var result = Json(await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "Utkast", ["summary"] = "S",
            ["markdown"] = $"Tekst.\n\n![]({McpToolHost.SiteBase}/content-images/{visible})\n\n<!-- hidden block 1 -->\n\n<!-- hidden block 5 -->",
        }));

        var failure = Assert.Single(result.GetProperty("imageFailures").EnumerateArray()).GetString()!;
        Assert.Contains("missing alt text", failure);
        Assert.Contains("left out", failure);
        var after = Sections((await ArticleAsync(id)).Translations.Single());
        Assert.Equal("Tekst.", Str(after[0], "body"));
        Assert.Equal(3, after.Length);
        Assert.DoesNotContain(after, s => (Str(s, "body") ?? "").Contains("content-images"));
    }

    [Fact]
    public async Task A_very_large_article_is_cut_to_fit_the_result_cap()
    {
        // Quotes double in size when escaped, so only measuring the JSON keeps the result under the cap.
        var body = new string('"', 19_000);
        var sections = JsonSerializer.Serialize(Enumerable.Range(0, 5)
            .Select(i => new { id = $"t{i}", type = "text", visible = true, heading = $"Del {i}", body }));
        var id = await SeedDraftAsync(sections);

        var result = await CallAsync("get_article", new() { ["id"] = id });

        Assert.True(result.IsError != true, Text(result));
        Assert.True(Encoding.UTF8.GetByteCount(Text(result)) <= ToolResults.MaxBytes);
        Assert.True(Json(result).GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task An_admin_edit_made_while_the_tool_runs_is_not_overwritten()
    {
        var created = Json(await CallAsync("create_article_draft", new()
        {
            ["title"] = "Samtidig", ["summary"] = "S.", ["markdown"] = "Tekst.",
            ["titleEn"] = "Concurrent", ["summaryEn"] = "S.", ["markdownEn"] = "Text.",
        }));
        var id = created.GetProperty("id").GetInt32();

        // The admin saves a new English title after the tool has read the article and before it saves.
        host.DuringImage = async uri =>
        {
            if (!uri.AbsolutePath.Contains("admin-edit")) return;
            await using var db = host.NewDb();
            var english = await db.ArticleTranslations.SingleAsync(t => t.ArticleId == id && t.Locale == "en");
            english.Title = "Edited by admin";
            await db.SaveChangesAsync();
        };
        try
        {
            Json(await CallAsync("update_article_draft", new()
            {
                ["id"] = id, ["title"] = "Samtidig 2", ["summary"] = "S.",
                ["markdown"] = "Tekst.\n\n![Bilde](https://images.test/admin-edit-ok.png)",
            }));
        }
        finally
        {
            host.DuringImage = null;
        }

        var article = await ArticleAsync(id);
        Assert.Equal("Samtidig 2", article.Translations.Single(t => t.Locale == "no").Title);
        Assert.Equal("Edited by admin", article.Translations.Single(t => t.Locale == "en").Title);
    }

    [Fact]
    public async Task An_article_published_while_the_tool_runs_is_refused_and_the_new_image_is_removed()
    {
        var id = await CreateDraftAsync("Tekst.", "Publiseres underveis");
        var images = await ImageCountAsync();

        // The admin publishes after the tool's early check and before its save, so only the service guard can refuse.
        host.DuringImage = async uri =>
        {
            if (!uri.AbsolutePath.Contains("publish-during")) return;
            await using var db = host.NewDb();
            var article = await db.Articles.SingleAsync(a => a.Id == id);
            article.Published = true;
            article.PublishedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        };
        CallToolResult result;
        try
        {
            result = await CallAsync("update_article_draft", new()
            {
                ["id"] = id, ["title"] = "Endret", ["summary"] = "S.",
                ["markdown"] = "Endret.\n\n![Bilde](https://images.test/publish-during-ok.png)",
            });
        }
        finally
        {
            host.DuringImage = null;
        }

        Assert.Equal(Published, Text(result));
        var article = await ArticleAsync(id);
        Assert.Equal("Publiseres underveis", article.Translations.Single().Title);
        Assert.Single(await VersionsAsync(ContentEntityTypes.Article, id));
        Assert.Equal(images, await ImageCountAsync());
    }

    [Fact]
    public async Task Too_many_blocks_are_refused_before_any_download()
    {
        var requests = host.ImageRequests.Count;
        var markdown = "![Bilde](https://images.test/many-ok.png)\n\n"
            + string.Join("\n\n", Enumerable.Range(1, ArticleSections.MaxSections).Select(i => $"## Del {i}\n\nTekst."));

        var result = await CallAsync("create_article_draft", new() { ["title"] = "Mange", ["summary"] = "S.", ["markdown"] = markdown });

        Assert.True(result.IsError);
        Assert.Contains("too many blocks (max 50)", Text(result));
        Assert.Equal(requests, host.ImageRequests.Count);
    }

    [Fact]
    public async Task At_most_20_images_are_downloaded_in_one_call()
    {
        var requests = host.ImageRequests.Count;
        var markdown = string.Join("\n\n", Enumerable.Range(1, ContentWriteTools.MaxDownloads + 2)
            .Select(i => $"Tekst {i}.\n\n![Bilde {i}](https://images.test/cap-{i}-ok.png)"));

        var result = Json(await CallAsync("create_article_draft", new() { ["title"] = "Mange bilder", ["summary"] = "S.", ["markdown"] = markdown }));

        Assert.Equal(ContentWriteTools.MaxDownloads, host.ImageRequests.Count - requests);
        var failures = result.GetProperty("imageFailures").EnumerateArray().Select(f => f.GetString()!).ToList();
        Assert.Equal(2, failures.Count);
        Assert.All(failures, f => Assert.Contains("too many images in one call", f));
        var sections = Sections((await ArticleAsync(result.GetProperty("id").GetInt32())).Translations.Single());
        Assert.Equal(ContentWriteTools.MaxDownloads, sections.Count(s => Str(s, "type") == "image"));
    }

    [Fact]
    public async Task A_published_article_is_refused_before_any_download()
    {
        var id = await SeedPublishedArticleAsync();
        var requests = host.ImageRequests.Count;

        var result = await CallAsync("update_article_draft", new()
        {
            ["id"] = id, ["title"] = "X", ["summary"] = "X", ["markdown"] = "![Bilde](https://images.test/early-ok.png)",
        });

        Assert.Equal(Published, Text(result));
        Assert.Equal(requests, host.ImageRequests.Count);
    }

    [Fact]
    public async Task Lists_come_in_pages()
    {
        await CreateDraftAsync("A.", "Side 1");
        await CreateDraftAsync("B.", "Side 2");

        var first = Json(await CallAsync("list_articles", new() { ["limit"] = 1 }));
        Assert.True(first.GetProperty("total").GetInt32() >= 2);
        Assert.Equal(0, first.GetProperty("offset").GetInt32());
        var one = Assert.Single(first.GetProperty("items").EnumerateArray());

        var second = Json(await CallAsync("list_articles", new() { ["limit"] = 1, ["offset"] = 1 }));
        var two = Assert.Single(second.GetProperty("items").EnumerateArray());
        Assert.NotEqual(one.GetProperty("id").GetInt32(), two.GetProperty("id").GetInt32());

        var clamped = Json(await CallAsync("list_articles", new() { ["limit"] = 1000 }));
        Assert.True(clamped.GetProperty("items").GetArrayLength() <= 100);
    }

    [Fact]
    public void A_result_over_100_kB_is_refused_and_an_empty_error_list_has_a_generic_text()
    {
        var large = ToolResults.Ok(new { text = new string('x', ToolResults.MaxBytes) });
        Assert.True(large.IsError);
        Assert.Equal(ToolResults.TooLarge, Text(large));
        Assert.True(ToolResults.Ok(new { text = "liten" }).IsError != true);

        var empty = ToolErrors.Invalid(new Dictionary<string, string[]>(), []);
        Assert.True(empty.IsError);
        Assert.Equal(ToolErrors.Generic, Text(empty));
    }

    [Fact]
    public void A_cut_to_a_byte_budget_ends_between_text_elements()
    {
        Assert.Equal("ab", ContentReadTools.CutToBytes("abø", 3));
        Assert.Equal("abø", ContentReadTools.CutToBytes("abø", 4));
        Assert.Equal("a", ContentReadTools.CutToBytes("a👍🏽", 8));
        Assert.Equal("a👍🏽", ContentReadTools.CutToBytes("a👍🏽", 9));
    }

    [Fact]
    public async Task List_suggestions_refuses_an_id_without_a_type()
    {
        await using var client = await host.ClientAsync(host.ReadToken);

        var result = await client.CallToolAsync("list_suggestions", new Dictionary<string, object?> { ["id"] = 1 }, cancellationToken: Ct);

        Assert.True(result.IsError);
        Assert.Equal("Give type together with id.", Text(result));
    }
}
