using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261220082823_AddContentVersions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ContentVersions",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                EntityType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                EntityId = table.Column<int>(type: "integer", nullable: false),
                Number = table.Column<int>(type: "integer", nullable: false),
                Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                UserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                ClientName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                Snapshot = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ContentVersions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ContentVersionImages",
            columns: table => new
            {
                ContentVersionId = table.Column<long>(type: "bigint", nullable: false),
                ContentImageId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ContentVersionImages", x => new { x.ContentVersionId, x.ContentImageId });
                table.ForeignKey(
                    name: "FK_ContentVersionImages_ContentImages_ContentImageId",
                    column: x => x.ContentImageId,
                    principalTable: "ContentImages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ContentVersionImages_ContentVersions_ContentVersionId",
                    column: x => x.ContentVersionId,
                    principalTable: "ContentVersions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ContentVersionImages_ContentImageId",
            table: "ContentVersionImages",
            column: "ContentImageId");

        migrationBuilder.CreateIndex(
            name: "IX_ContentVersions_CreatedAt",
            table: "ContentVersions",
            column: "CreatedAt");

        migrationBuilder.CreateIndex(
            name: "IX_ContentVersions_EntityType_EntityId_Number",
            table: "ContentVersions",
            columns: new[] { "EntityType", "EntityId", "Number" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ContentVersionImages");

        migrationBuilder.DropTable(
            name: "ContentVersions");
    }
}
