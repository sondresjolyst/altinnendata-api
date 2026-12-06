using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261206071937_AddGoogleAnalyticsId : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "GoogleAnalyticsId",
            table: "ShopSettings",
            type: "character varying(24)",
            maxLength: 24,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "GoogleAnalyticsId",
            table: "ShopSettings");
    }
}
