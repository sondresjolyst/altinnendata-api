using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace altinnendata_api.Tests;

[Collection("postgres")]
public class ContentImageVariantMigrationTests(PostgresDatabase postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_migration_keeps_one_rendition_per_width_and_refuses_another()
    {
        await using var db = await postgres.NewContextAsync("20261231192823_AddEnquiryReferralSource");
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "ContentImages" ("Id", "ContentType", "CreatedAt", "FileName", "Height", "SizeBytes", "StoredPath", "Width")
            VALUES ('img', 'image/png', now(), 'a.png', 900, 1, 'img.png', 1600);
            INSERT INTO "ContentImageVariants" ("Id", "ContentImageId", "SizeBytes", "StoredPath", "Width")
            VALUES ('v1', 'img', 1, 'img-640-a.webp', 640),
                   ('v2', 'img', 1, 'img-640-b.webp', 640),
                   ('v3', 'img', 1, 'img-1024.webp', 1024);
            """, Ct);

        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);

        Assert.Equal(["v1", "v3"], await db.ContentImageVariants.OrderBy(v => v.Id).Select(v => v.Id).ToListAsync(Ct));
        var repeat = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
            """INSERT INTO "ContentImageVariants" ("Id", "ContentImageId", "SizeBytes", "StoredPath", "Width") VALUES ('v4', 'img', 1, 'img-640-c.webp', 640)""",
            Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, repeat.SqlState);
    }
}
