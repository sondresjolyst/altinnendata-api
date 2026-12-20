using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261220191329_AddBuildSuggestions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BuildSuggestions",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                PcBuildId = table.Column<int>(type: "integer", nullable: false),
                BaseUpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Snapshot = table.Column<string>(type: "jsonb", nullable: false),
                Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                CreatedByUserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                ClientName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                DecidedByUserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                OutdatedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuildSuggestions", x => x.Id);
                table.ForeignKey(
                    name: "FK_BuildSuggestions_PcBuilds_PcBuildId",
                    column: x => x.PcBuildId,
                    principalTable: "PcBuilds",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "BuildSuggestionImages",
            columns: table => new
            {
                BuildSuggestionId = table.Column<int>(type: "integer", nullable: false),
                ContentImageId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BuildSuggestionImages", x => new { x.BuildSuggestionId, x.ContentImageId });
                table.ForeignKey(
                    name: "FK_BuildSuggestionImages_BuildSuggestions_BuildSuggestionId",
                    column: x => x.BuildSuggestionId,
                    principalTable: "BuildSuggestions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_BuildSuggestionImages_ContentImages_ContentImageId",
                    column: x => x.ContentImageId,
                    principalTable: "ContentImages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BuildSuggestionImages_ContentImageId",
            table: "BuildSuggestionImages",
            column: "ContentImageId");

        migrationBuilder.CreateIndex(
            name: "IX_BuildSuggestions_PcBuildId",
            table: "BuildSuggestions",
            column: "PcBuildId");

        migrationBuilder.CreateIndex(
            name: "IX_BuildSuggestions_Status_CreatedAt",
            table: "BuildSuggestions",
            columns: new[] { "Status", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_BuildSuggestions_Status_DecidedAt",
            table: "BuildSuggestions",
            columns: new[] { "Status", "DecidedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BuildSuggestionImages");

        migrationBuilder.DropTable(
            name: "BuildSuggestions");
    }
}
