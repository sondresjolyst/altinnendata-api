using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261218214617_AddArticles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Articles",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Slug = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                Published = table.Column<bool>(type: "boolean", nullable: false),
                PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CoverImageId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Articles", x => x.Id);
                table.ForeignKey(
                    name: "FK_Articles_ContentImages_CoverImageId",
                    column: x => x.CoverImageId,
                    principalTable: "ContentImages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "ArticleImages",
            columns: table => new
            {
                ArticleId = table.Column<int>(type: "integer", nullable: false),
                ContentImageId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArticleImages", x => new { x.ArticleId, x.ContentImageId });
                table.ForeignKey(
                    name: "FK_ArticleImages_Articles_ArticleId",
                    column: x => x.ArticleId,
                    principalTable: "Articles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ArticleImages_ContentImages_ContentImageId",
                    column: x => x.ContentImageId,
                    principalTable: "ContentImages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ArticleSlugRedirects",
            columns: table => new
            {
                OldSlug = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                ArticleId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArticleSlugRedirects", x => x.OldSlug);
                table.ForeignKey(
                    name: "FK_ArticleSlugRedirects_Articles_ArticleId",
                    column: x => x.ArticleId,
                    principalTable: "Articles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ArticleTranslations",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ArticleId = table.Column<int>(type: "integer", nullable: false),
                Locale = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Summary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                SectionsJson = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArticleTranslations", x => x.Id);
                table.ForeignKey(
                    name: "FK_ArticleTranslations_Articles_ArticleId",
                    column: x => x.ArticleId,
                    principalTable: "Articles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArticleImages_ContentImageId",
            table: "ArticleImages",
            column: "ContentImageId");

        migrationBuilder.CreateIndex(
            name: "IX_ArticleSlugRedirects_ArticleId",
            table: "ArticleSlugRedirects",
            column: "ArticleId");

        migrationBuilder.CreateIndex(
            name: "IX_ArticleTranslations_ArticleId_Locale",
            table: "ArticleTranslations",
            columns: new[] { "ArticleId", "Locale" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Articles_CoverImageId",
            table: "Articles",
            column: "CoverImageId");

        migrationBuilder.CreateIndex(
            name: "IX_Articles_Slug",
            table: "Articles",
            column: "Slug",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ArticleImages");

        migrationBuilder.DropTable(
            name: "ArticleSlugRedirects");

        migrationBuilder.DropTable(
            name: "ArticleTranslations");

        migrationBuilder.DropTable(
            name: "Articles");
    }
}
