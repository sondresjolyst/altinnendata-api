using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261219203324_AddPartTranslations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ComponentPartTranslations",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ComponentPartId = table.Column<int>(type: "integer", nullable: false),
                Locale = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                Details = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ComponentPartTranslations", x => x.Id);
                table.ForeignKey(
                    name: "FK_ComponentPartTranslations_ComponentParts_ComponentPartId",
                    column: x => x.ComponentPartId,
                    principalTable: "ComponentParts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PcBuildComponentTranslations",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                PcBuildComponentId = table.Column<int>(type: "integer", nullable: false),
                Locale = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Details = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PcBuildComponentTranslations", x => x.Id);
                table.ForeignKey(
                    name: "FK_PcBuildComponentTranslations_PcBuildComponents_PcBuildCompo~",
                    column: x => x.PcBuildComponentId,
                    principalTable: "PcBuildComponents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ComponentPartTranslations_ComponentPartId_Locale",
            table: "ComponentPartTranslations",
            columns: new[] { "ComponentPartId", "Locale" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PcBuildComponentTranslations_PcBuildComponentId_Locale",
            table: "PcBuildComponentTranslations",
            columns: new[] { "PcBuildComponentId", "Locale" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ComponentPartTranslations");

        migrationBuilder.DropTable(
            name: "PcBuildComponentTranslations");
    }
}
