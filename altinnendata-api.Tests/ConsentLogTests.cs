using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SjolystInnovation.AppKit.Consent;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>The consent log as Program.cs maps it, on a Postgres database built by the migrations.</summary>
[Collection("postgres")]
public class ConsentLogTests(PostgresDatabase postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Program.cs on the database of <paramref name="db"/>, with no background services and keys kept in memory.</summary>
    private sealed class PostgresApp(ApplicationDbContext db) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:AutoMigrate"] = "false",
                ["Jwt:Key"] = "a-test-signing-key-that-is-long-enough-0123456789",
                ["Jwt:Issuer"] = "altinnendata-tests",
                ["BrevoSettings:ApiKey"] = "unused",
                ["BrevoSettings:SenderEmail"] = "post@altinnendata.invalid",
                ["BrevoSettings:SenderName"] = "Altinnendata",
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
                services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>(o => o.UseNpgsql(db.Database.GetConnectionString()));
            });
        }
    }

    private static object Body(Guid id, bool marketing = true) =>
        new { consentId = id.ToString(), marketing, noticeVersion = "2026-10-24", schemaVersion = 1, source = "banner" };

    [Fact]
    public async Task Post_StoresOneRow_WithoutAUserOrAnyIpColumn()
    {
        await using var db = await postgres.NewContextAsync();
        await using var app = new PostgresApp(db);
        var id = Guid.NewGuid();

        var r = await app.CreateClient().PostAsJsonAsync("/api/consent", Body(id, marketing: false), Ct);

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
        await using var db = await postgres.NewContextAsync();
        await using var app = new PostgresApp(db);
        var client = app.CreateClient();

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
        Assert.Equal(HttpStatusCode.OK, (await (await SignedInAdminAsync()).GetAsync(path, Ct)).StatusCode);
    }

    private async Task<HttpClient> SignedInAdminAsync()
    {
        var config = factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        return await SignedInAsync(config["Seed:AdminEmail"]!, config["Seed:AdminPassword"]!);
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

        return await SignedInAsync(email, password);
    }

    private async Task<HttpClient> SignedInAsync(string email, string password)
    {
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password }, Ct);
        login.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await login.Content.ReadAsStringAsync(Ct));
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", body.RootElement.GetProperty("token").GetString());
        return client;
    }
}
