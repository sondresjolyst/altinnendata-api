using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261220131937_AddPageSectionsKey : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_HomePageContents_Locale",
            table: "HomePageContents");

        migrationBuilder.AddColumn<string>(
            name: "Key",
            table: "HomePageContents",
            type: "character varying(40)",
            maxLength: 40,
            nullable: false,
            defaultValue: "home");

        // The default only fills in the existing rows, which all belong to the home page.
        migrationBuilder.AlterColumn<string>(
            name: "Key",
            table: "HomePageContents",
            type: "character varying(40)",
            maxLength: 40,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(40)",
            oldMaxLength: 40,
            oldDefaultValue: "home");

        migrationBuilder.CreateIndex(
            name: "IX_HomePageContents_Key_Locale",
            table: "HomePageContents",
            columns: new[] { "Key", "Locale" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_HomePageContents_Key_Locale",
            table: "HomePageContents");

        // Without the key the table holds only the home page, one row per locale.
        migrationBuilder.Sql("DELETE FROM \"HomePageContents\" WHERE \"Key\" <> 'home';");

        migrationBuilder.DropColumn(
            name: "Key",
            table: "HomePageContents");

        migrationBuilder.CreateIndex(
            name: "IX_HomePageContents_Locale",
            table: "HomePageContents",
            column: "Locale",
            unique: true);
    }
}
