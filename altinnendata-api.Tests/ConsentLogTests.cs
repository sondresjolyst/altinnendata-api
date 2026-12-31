using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SjolystInnovation.AppKit.Consent;
using SjolystInnovation.AppKit.Hosting;
using altinnendata_api.Constants;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The consent log on the app's database, with the rate limit rule from appsettings.json.</summary>
[Collection("postgres")]
public class ConsentLogTests(PostgresDatabase postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IConfiguration AppSettings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "altinnendata-api.csproj"))) dir = dir.Parent;
        return new ConfigurationBuilder().AddJsonFile(Path.Combine(dir!.FullName, "appsettings.json")).Build();
    }

    private sealed class TestAuth(Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Role", out var role)) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-1"), new Claim(ClaimTypes.Role, role.ToString())], "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }

    private async Task<(WebApplication App, HttpClient Client, ApplicationDbContext Db)> StartAsync()
    {
        var db = await postgres.NewContextAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(db.Database.GetConnectionString()));
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", null);
        builder.Services.AddAuthorization(o => o.AddPolicy(Policies.Admin, p => p.RequireRole(RoleNames.Admin)));
        builder.Services.AddAppKitConsent<ApplicationDbContext>();
        // The tests dispose the app without stopping it, so the retention service would log its cancellation as a crash.
        builder.Services.RemoveAll<IHostedService>();
        builder.Services.AddAppKitRateLimiting(AppSettings().GetSection("RateLimiting"));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAppKitRateLimiting();
        app.MapAppKitConsent<ApplicationDbContext>("/api", o => { o.Policy = Policies.Admin; o.RateLimitedExternally = true; });
        await app.StartAsync(Ct);
        return (app, app.GetTestClient(), db);
    }

    private static object Body(Guid id, bool marketing = true) =>
        new { consentId = id.ToString(), marketing, noticeVersion = "2026-10-24", schemaVersion = 1, source = "banner" };

    [Fact]
    public async Task Post_StoresOneRow_WithoutAUserOrAnyIpColumn()
    {
        var (app, client, db) = await StartAsync();
        await using var _ = app;
        await using var __ = db;
        var id = Guid.NewGuid();

        var r = await client.PostAsJsonAsync("/api/consent", Body(id, marketing: false), Ct);

        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        var row = await db.Set<ConsentRecord>().AsNoTracking().SingleAsync(Ct);
        Assert.Equal(id, row.ConsentId);
        Assert.False(row.Marketing);
        Assert.Equal("2026-10-24", row.NoticeVersion);
        Assert.Null(row.UserId);
        Assert.InRange(row.DecidedAt, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));

        var columns = await db.Database
            .SqlQueryRaw<string>("select column_name as \"Value\" from information_schema.columns where table_name = 'ConsentRecords' order by column_name")
            .ToListAsync(Ct);
        Assert.Equal(["ConsentId", "DecidedAt", "Id", "Marketing", "NoticeVersion", "SchemaVersion", "Source", "UserId"], columns);
    }

    [Fact]
    public async Task Post_The11thInAMinute_Is429()
    {
        var (app, client, db) = await StartAsync();
        await using var _ = app;
        await using var __ = db;

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
            codes.Add((await client.PostAsJsonAsync("/api/consent", Body(Guid.NewGuid()), Ct)).StatusCode);

        Assert.All(codes.Take(10), c => Assert.Equal(HttpStatusCode.NoContent, c));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[10]);
        Assert.Equal(10, await db.Set<ConsentRecord>().CountAsync(Ct));
    }
}

/// <summary>The consent history as Program.cs maps it.</summary>
public class ConsentRouteTests(BadRequestsTests.ApiFactory factory) : IClassFixture<BadRequestsTests.ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task History_IsForAdminsOnly()
    {
        var path = $"/api/consent/{Guid.NewGuid()}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await SignedInNonAdminAsync()).GetAsync(path, Ct)).StatusCode);
    }

    private async Task<HttpClient> SignedInNonAdminAsync()
    {
        const string email = "consent-reader@altinnendata.invalid";
        const string password = "Password1!";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
            if (await users.FindByEmailAsync(email) is null)
                Assert.True((await users.CreateAsync(
                    new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Reader", LastName = "User" }, password)).Succeeded);
        }

        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password }, Ct);
        login.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync(Ct));
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", body.RootElement.GetProperty("token").GetString());
        return client;
    }
}
