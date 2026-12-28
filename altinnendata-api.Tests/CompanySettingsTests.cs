using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SjolystInnovation.AppKit.SiteSettings;
using altinnendata_api.Constants;
using altinnendata_api.Models;
using altinnendata_api.Models.Admin;
using Xunit;

namespace altinnendata_api.Tests;

public class CompanySettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class TestAuth(Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-1"), new Claim(ClaimTypes.Role, RoleNames.Admin)], "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync()
    {
        var name = Guid.NewGuid().ToString();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(name));
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", null);
        builder.Services.AddAuthorization(o => o.AddPolicy(Policies.Admin, p => p.RequireRole(RoleNames.Admin)));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapAppKitSiteSettings<ApplicationDbContext, AppSettings>(configure: o => o.Policy = Policies.Admin);
        await app.StartAsync(Ct);
        return (app, app.GetTestClient());
    }

    private static object Body(string country) => new
    {
        contactRecipientEmail = "post@altinnendata.no",
        companyName = "Altinnendata",
        companyLegalName = "",
        orgNumber = "",
        vatRegistered = false,
        streetAddress = "Mårvegen 21a",
        postalCode = "4347",
        addressLocality = "Lye",
        addressRegion = "",
        addressCountry = country,
        publicEmail = "havard@altinnendata.no",
        publicPhone = "+47 473 88 759",
    };

    [Fact]
    public async Task Save_KeepsTheCountry_AndClearingItLeavesItBlank()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;

        foreach (var country in new[] { "Norge", "" })
        {
            var saved = await client.PutAsJsonAsync("/api/settings", Body(country), Ct);
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

            using var read = JsonDocument.Parse(await client.GetStringAsync("/api/settings", Ct));
            Assert.Equal(country, read.RootElement.GetProperty("addressCountry").GetString());
        }
    }
}
