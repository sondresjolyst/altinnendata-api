using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20270101110638_UniqueContentImageVariantWidth : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Rows that repeat an image and width would make the unique index fail.
        migrationBuilder.Sql("""
            LOCK TABLE "ContentImageVariants" IN ACCESS EXCLUSIVE MODE;
            DELETE FROM "ContentImageVariants" a
            USING "ContentImageVariants" b
            WHERE a."ContentImageId" = b."ContentImageId" AND a."Width" = b."Width" AND a."Id" > b."Id";
            """);

        migrationBuilder.DropIndex(
            name: "IX_ContentImageVariants_ContentImageId",
            table: "ContentImageVariants");

        migrationBuilder.CreateIndex(
            name: "IX_ContentImageVariants_ContentImageId_Width",
            table: "ContentImageVariants",
            columns: new[] { "ContentImageId", "Width" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ContentImageVariants_ContentImageId_Width",
            table: "ContentImageVariants");

        migrationBuilder.CreateIndex(
            name: "IX_ContentImageVariants_ContentImageId",
            table: "ContentImageVariants",
            column: "ContentImageId");
    }
}
