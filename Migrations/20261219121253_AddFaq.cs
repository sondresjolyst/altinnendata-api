using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261219121253_AddFaq : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FaqItems",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Anchor = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false),
                IsPublished = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FaqItems", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FaqItemTranslations",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                FaqItemId = table.Column<int>(type: "integer", nullable: false),
                Locale = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                Question = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Answer = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FaqItemTranslations", x => x.Id);
                table.ForeignKey(
                    name: "FK_FaqItemTranslations_FaqItems_FaqItemId",
                    column: x => x.FaqItemId,
                    principalTable: "FaqItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FaqItemTranslations_FaqItemId_Locale",
            table: "FaqItemTranslations",
            columns: new[] { "FaqItemId", "Locale" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FaqItems_Anchor",
            table: "FaqItems",
            column: "Anchor",
            unique: true);

        // The first item explains the "Nesten Ny" in build titles. It is edited in admin like any other item.
        migrationBuilder.Sql("""
            INSERT INTO "FaqItems" ("Anchor", "SortOrder", "IsPublished", "CreatedAt", "UpdatedAt")
            VALUES ('nesten-ny', 0, TRUE, now(), now());

            INSERT INTO "FaqItemTranslations" ("FaqItemId", "Locale", "Question", "Answer")
            SELECT "Id", 'no', 'Hva betyr «Nesten Ny»?',
                   '«Nesten Ny» betyr at maskinen er bygget av en blanding av nye deler, brukte deler og B-vare (returnerte demovarer fra butikk). På siden til hver maskin står det ved hver del om den er Ny, Brukt eller B-vare. Alle maskiner er montert, testet og satt opp av oss før salg.'
            FROM "FaqItems" WHERE "Anchor" = 'nesten-ny';

            INSERT INTO "FaqItemTranslations" ("FaqItemId", "Locale", "Question", "Answer")
            SELECT "Id", 'en', 'What does "Nesten Ny" (almost new) mean?',
                   '"Nesten Ny" means the PC is built from a mix of new parts, used parts and B-vare, meaning returned demo goods from shops. Each PC''s page says next to every part whether it''s new, used or B-vare. We assemble, test and set up every PC before it''s sold.'
            FROM "FaqItems" WHERE "Anchor" = 'nesten-ny';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "FaqItemTranslations");

        migrationBuilder.DropTable(
            name: "FaqItems");
    }
}
