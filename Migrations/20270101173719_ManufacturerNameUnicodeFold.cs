using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20270101173719_ManufacturerNameUnicodeFold : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The database uses the C locale, whose lower() leaves Æ, Ø and Å alone, so names are folded with pg_c_utf8.
        // Names that differ only by the case of those letters stop the deploy with the names to merge. Reads and writes
        // of the table wait until the new index exists, and a wait of more than 5 seconds for the lock fails the deploy.
        migrationBuilder.Sql("""
            SET LOCAL lock_timeout = '5s';
            LOCK TABLE "ComponentManufacturers" IN ACCESS EXCLUSIVE MODE;
            DO $$
            DECLARE
                duplicates text;
            BEGIN
                SELECT string_agg(names, '; ' ORDER BY first_id) INTO duplicates
                FROM (
                    SELECT min("Id") AS first_id, string_agg("Name", ', ' ORDER BY "Id") AS names
                    FROM "ComponentManufacturers"
                    GROUP BY lower("Name" COLLATE "pg_c_utf8")
                    HAVING count(*) > 1
                ) groups;
                IF duplicates IS NOT NULL THEN
                    RAISE EXCEPTION 'Merge the manufacturers whose names differ only by case first: %', duplicates;
                END IF;
            END $$;
            """);

        // The new index keeps the old name, so the previous release still treats a refused insert as a name conflict
        // during a rolling update or after a rollback.
        migrationBuilder.Sql("""
            DROP INDEX "IX_ComponentManufacturers_LowerName";
            CREATE UNIQUE INDEX "IX_ComponentManufacturers_LowerName" ON "ComponentManufacturers" (lower("Name" COLLATE "pg_c_utf8"));
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX "IX_ComponentManufacturers_LowerName";
            CREATE UNIQUE INDEX "IX_ComponentManufacturers_LowerName" ON "ComponentManufacturers" (lower("Name"));
            """);
    }
}
