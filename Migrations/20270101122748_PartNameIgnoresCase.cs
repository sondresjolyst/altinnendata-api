using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20270101122748_PartNameIgnoresCase : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Parts that would break the new index stop the deploy with their ids to merge, instead of a bare unique index
        // error. Builds may refer to them, so the migration does not merge them itself. Reads and writes of the table
        // wait until the new index exists, and a wait of more than 5 seconds for the lock fails the deploy.
        // The database uses the C locale, whose lower() leaves Æ, Ø and Å alone, so names are folded with pg_c_utf8.
        migrationBuilder.Sql("""
            SET LOCAL lock_timeout = '5s';
            LOCK TABLE "ComponentParts" IN ACCESS EXCLUSIVE MODE;
            DO $$
            DECLARE
                duplicates text;
            BEGIN
                SELECT string_agg(ids, '; ' ORDER BY first_id) INTO duplicates
                FROM (
                    SELECT min("Id") AS first_id, 'parts ' || string_agg("Id"::text, ', ' ORDER BY "Id") AS ids
                    FROM "ComponentParts"
                    GROUP BY "CategoryId", "ManufacturerId", lower("Name" COLLATE "pg_c_utf8")
                    HAVING count(*) > 1
                ) groups;
                IF duplicates IS NOT NULL THEN
                    RAISE EXCEPTION 'Merge the parts with the same category, manufacturer and name in any case first: %', duplicates;
                END IF;
            END $$;
            """);

        // The new index keeps the old name, so the previous release still answers a refused insert with 409 during a
        // rolling update or after a rollback.
        migrationBuilder.Sql("""
            DROP INDEX "IX_ComponentParts_CategoryId_ManufacturerId_Name";
            CREATE UNIQUE INDEX "IX_ComponentParts_CategoryId_ManufacturerId_Name"
            ON "ComponentParts" ("CategoryId", "ManufacturerId", lower("Name" COLLATE "pg_c_utf8")) NULLS NOT DISTINCT;
            """);

        migrationBuilder.CreateIndex(
            name: "IX_ComponentParts_CategoryId",
            table: "ComponentParts",
            column: "CategoryId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ComponentParts_CategoryId",
            table: "ComponentParts");

        migrationBuilder.Sql("""DROP INDEX "IX_ComponentParts_CategoryId_ManufacturerId_Name";""");

        migrationBuilder.CreateIndex(
            name: "IX_ComponentParts_CategoryId_ManufacturerId_Name",
            table: "ComponentParts",
            columns: new[] { "CategoryId", "ManufacturerId", "Name" },
            unique: true);
    }
}
