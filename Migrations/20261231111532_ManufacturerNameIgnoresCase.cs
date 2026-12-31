using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261231111532_ManufacturerNameIgnoresCase : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Names that differ only by case stop the deploy with the names to merge, instead of a bare unique index error.
        migrationBuilder.Sql("""
            DO $$
            DECLARE
                duplicates text;
            BEGIN
                SELECT string_agg(names, '; ' ORDER BY names) INTO duplicates
                FROM (
                    SELECT string_agg("Name", ', ' ORDER BY "Name" COLLATE "C") AS names
                    FROM "ComponentManufacturers"
                    GROUP BY lower("Name")
                    HAVING count(*) > 1
                ) groups;
                IF duplicates IS NOT NULL THEN
                    RAISE EXCEPTION 'Merge the manufacturers whose names differ only by case first: %', duplicates;
                END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "IX_ComponentManufacturers_Name",
            table: "ComponentManufacturers");

        migrationBuilder.Sql("""CREATE UNIQUE INDEX "IX_ComponentManufacturers_LowerName" ON "ComponentManufacturers" (lower("Name"));""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""DROP INDEX "IX_ComponentManufacturers_LowerName";""");

        migrationBuilder.CreateIndex(
            name: "IX_ComponentManufacturers_Name",
            table: "ComponentManufacturers",
            column: "Name",
            unique: true);
    }
}
