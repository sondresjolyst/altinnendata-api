using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SjolystInnovation.AppKit.Storage.Images;
using altinnendata_api.Constants;
using System.Security.Claims;
using altinnendata_api.Models;
using altinnendata_api.Features.Articles;
using altinnendata_api.Features.Builds;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Faq;
using altinnendata_api.Features.Suggestions;
using Microsoft.Extensions.Logging.Abstractions;

namespace altinnendata_api.Tests;

/// <summary>The helpers the tests share: an in-memory database, the content image service, and a sample user.</summary>
public abstract class TestBase
{
    protected static ApplicationDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static readonly string ImagesRoot = Path.Combine(Path.GetTempPath(), "altinnendata-api-tests", "images");

    /// <summary>The package's content image service on <paramref name="db"/>, with the image files in a temporary directory.</summary>
    protected static IContentImageService CreateImageService(ApplicationDbContext db)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(db);
        services.AddAppKitContentImages<ApplicationDbContext>(o => o.ImagesPath = ImagesRoot);
        return services.BuildServiceProvider().GetRequiredService<IContentImageService>();
    }

    /// <summary>The version service on <paramref name="db"/>, with the real content image service.</summary>
    protected static ContentVersionService CreateVersionService(ApplicationDbContext db) =>
        new(db, CreateImageService(db), TimeProvider.System, NullLogger<ContentVersionService>.Instance);

    /// <summary>The article service on <paramref name="db"/>, as the admin endpoints and the MCP tools get it.</summary>
    protected static ArticleService CreateArticleService(ApplicationDbContext db) =>
        new(db, CreateVersionService(db), new ArticleInputValidator());

    /// <summary>The FAQ service on <paramref name="db"/>, as the admin endpoints and the MCP tools get it.</summary>
    protected static FaqService CreateFaqService(ApplicationDbContext db) =>
        new(db, CreateVersionService(db), new FaqInputValidator());

    /// <summary>The build service on <paramref name="db"/>, as the admin endpoints and the MCP tools get it.</summary>
    protected static BuildService CreateBuildService(ApplicationDbContext db) =>
        new(db, CreateVersionService(db), new CreateBuildValidator());

    /// <summary>The suggestion service on <paramref name="db"/> with every target the app registers.</summary>
    protected static SuggestionService CreateSuggestionService(ApplicationDbContext db) =>
        new(db,
        [
            new BuildSuggestionTarget(db, CreateBuildService(db)),
            new ArticleSuggestionTarget(db, CreateArticleService(db)),
            new FaqSuggestionTarget(db, CreateFaqService(db))
        ], TimeProvider.System);

    /// <summary>A signed in admin with no claims, as the endpoint handlers receive it.</summary>
    protected static ClaimsPrincipal AdminUser { get; } = new(new ClaimsIdentity());

    /// <summary>A part with a condition of its own, so a build that has it can be sold.</summary>
    protected static PcBuildComponent PartWithCondition(string name = "Ryzen 5 5600") => new()
    {
        Name = name,
        Condition = new ComponentCondition { Key = $"brukt-{Guid.NewGuid():N}" }
    };

    protected static ControllerContext MakeControllerContext(string userId = "user-1", bool isAdmin = false)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        if (isAdmin)
            claims.Add(new(ClaimTypes.Role, RoleNames.Admin));
        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
            }
        };
    }

    protected static User MakeUser(string id = "user-1", string email = "test@example.com") => new()
    {
        Id = id,
        Email = email,
        UserName = "testuser",
        FirstName = "Test",
        LastName = "User",
        EmailConfirmed = true
    };
}
