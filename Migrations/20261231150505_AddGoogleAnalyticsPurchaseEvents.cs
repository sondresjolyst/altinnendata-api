using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261231150505_AddGoogleAnalyticsPurchaseEvents : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "GoogleAnalyticsApiSecret",
            table: "ShopSettings",
            type: "character varying(512)",
            maxLength: 512,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "GaClientId",
            table: "Orders",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "GaEventAttemptedAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "GaEventAttempts",
            table: "Orders",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "GaEventNextAttemptAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "GaEventSentAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "GoogleAnalyticsApiSecret",
            table: "ShopSettings");

        migrationBuilder.DropColumn(
            name: "GaClientId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "GaEventAttemptedAt",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "GaEventAttempts",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "GaEventNextAttemptAt",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "GaEventSentAt",
            table: "Orders");
    }
}
