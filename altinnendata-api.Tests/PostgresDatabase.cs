using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using altinnendata_api.Models;
using Xunit;

namespace altinnendata_api.Tests;

/// <summary>
/// One Postgres container for the tests that need real database behaviour, such as row locks.
/// Every context from <see cref="NewContextAsync"/> gets its own database, built by the migrations.
/// </summary>
public sealed class PostgresDatabase : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18")
        .WithLogger(NullLogger.Instance)
        .WithCommand("-c", "max_connections=500")
        // Parallel tests run parallel queries whose workers share memory in /dev/shm, and Docker's 64 MB default runs out.
        .WithCreateParameterModifier(parameters => parameters.HostConfig.ShmSize = 1024L * 1024 * 1024)
        .Build();

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    /// <summary>
    /// A context on a new database, migrated to <paramref name="migration"/> when it is given and to the newest
    /// migration otherwise. <paramref name="cLocale"/> creates the database with the C locale, as production has it.
    /// </summary>
    public async Task<ApplicationDbContext> NewContextAsync(string? migration = null, bool cLocale = false)
    {
        var database = $"test_{Guid.NewGuid():N}";
        var connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = database,
            // Every test database would otherwise keep its own idle pool open until the run ends,
            // so the connection count grows with the number of tests.
            Pooling = false
        }.ConnectionString;

        if (cLocale)
        {
            await using var admin = new NpgsqlConnection(_container.GetConnectionString());
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand(
                $"""CREATE DATABASE "{database}" TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C'""", admin);
            await create.ExecuteNonQueryAsync();
        }

        var db = Create(connectionString);
        if (migration == null) await db.Database.MigrateAsync();
        else await db.GetService<IMigrator>().MigrateAsync(migration);
        return db;
    }

    /// <summary>A second context on the database of <paramref name="existing"/>, for concurrency tests.</summary>
    public ApplicationDbContext NewContextOn(ApplicationDbContext existing) =>
        Create(existing.Database.GetConnectionString()!);

    private static ApplicationDbContext Create(string connectionString) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString)
            .Options);
}

[CollectionDefinition("postgres")]
public sealed class PostgresCollection : ICollectionFixture<PostgresDatabase>;
