using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <summary>
/// Turns the build suggestion tables into one table for every kind of item. Written by hand: the tables and columns
/// are renamed rather than dropped and created, so the suggestions already stored are kept as build suggestions.
/// </summary>
public partial class _20261221173407_GeneralizeSuggestions : Migration
{
    private const string ImagesToSuggestions = "FK_ContentSuggestionImages_ContentSuggestions_ContentSuggestio~";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_BuildSuggestionImages_BuildSuggestions_BuildSuggestionId",
            table: "BuildSuggestionImages");

        migrationBuilder.DropForeignKey(
            name: "FK_BuildSuggestionImages_ContentImages_ContentImageId",
            table: "BuildSuggestionImages");

        migrationBuilder.DropForeignKey(
            name: "FK_BuildSuggestions_PcBuilds_PcBuildId",
            table: "BuildSuggestions");

        migrationBuilder.DropPrimaryKey(
            name: "PK_BuildSuggestionImages",
            table: "BuildSuggestionImages");

        migrationBuilder.DropPrimaryKey(
            name: "PK_BuildSuggestions",
            table: "BuildSuggestions");

        migrationBuilder.DropIndex(
            name: "IX_BuildSuggestions_PcBuildId",
            table: "BuildSuggestions");

        migrationBuilder.RenameTable(
            name: "BuildSuggestions",
            newName: "ContentSuggestions");

        migrationBuilder.RenameTable(
            name: "BuildSuggestionImages",
            newName: "ContentSuggestionImages");

        migrationBuilder.Sql("""ALTER SEQUENCE "BuildSuggestions_Id_seq" RENAME TO "ContentSuggestions_Id_seq";""");

        migrationBuilder.RenameColumn(
            name: "PcBuildId",
            table: "ContentSuggestions",
            newName: "EntityId");

        migrationBuilder.RenameColumn(
            name: "BuildSuggestionId",
            table: "ContentSuggestionImages",
            newName: "ContentSuggestionId");

        migrationBuilder.RenameIndex(
            name: "IX_BuildSuggestions_Status_CreatedAt",
            table: "ContentSuggestions",
            newName: "IX_ContentSuggestions_Status_CreatedAt");

        migrationBuilder.RenameIndex(
            name: "IX_BuildSuggestions_Status_DecidedAt",
            table: "ContentSuggestions",
            newName: "IX_ContentSuggestions_Status_DecidedAt");

        migrationBuilder.RenameIndex(
            name: "IX_BuildSuggestionImages_ContentImageId",
            table: "ContentSuggestionImages",
            newName: "IX_ContentSuggestionImages_ContentImageId");

        // Every suggestion stored so far is for a build. The default fills them in and is dropped again after.
        migrationBuilder.AddColumn<string>(
            name: "EntityType",
            table: "ContentSuggestions",
            type: "character varying(16)",
            maxLength: 16,
            nullable: false,
            defaultValue: "build");

        migrationBuilder.AlterColumn<string>(
            name: "EntityType",
            table: "ContentSuggestions",
            type: "character varying(16)",
            maxLength: 16,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(16)",
            oldMaxLength: 16,
            oldDefaultValue: "build");

        migrationBuilder.AddPrimaryKey(
            name: "PK_ContentSuggestions",
            table: "ContentSuggestions",
            column: "Id");

        migrationBuilder.AddPrimaryKey(
            name: "PK_ContentSuggestionImages",
            table: "ContentSuggestionImages",
            columns: new[] { "ContentSuggestionId", "ContentImageId" });

        migrationBuilder.CreateIndex(
            name: "IX_ContentSuggestions_EntityType_EntityId_Status",
            table: "ContentSuggestions",
            columns: new[] { "EntityType", "EntityId", "Status" });

        migrationBuilder.AddForeignKey(
            name: "FK_ContentSuggestionImages_ContentImages_ContentImageId",
            table: "ContentSuggestionImages",
            column: "ContentImageId",
            principalTable: "ContentImages",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: ImagesToSuggestions,
            table: "ContentSuggestionImages",
            column: "ContentSuggestionId",
            principalTable: "ContentSuggestions",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The old table holds build suggestions only, each for a build that exists. Their images go through the cascade.
        migrationBuilder.Sql("""
            DELETE FROM "ContentSuggestions"
            WHERE "EntityType" <> 'build' OR NOT EXISTS (SELECT 1 FROM "PcBuilds" b WHERE b."Id" = "ContentSuggestions"."EntityId");
            """);

        migrationBuilder.DropForeignKey(
            name: ImagesToSuggestions,
            table: "ContentSuggestionImages");

        migrationBuilder.DropForeignKey(
            name: "FK_ContentSuggestionImages_ContentImages_ContentImageId",
            table: "ContentSuggestionImages");

        migrationBuilder.DropPrimaryKey(
            name: "PK_ContentSuggestionImages",
            table: "ContentSuggestionImages");

        migrationBuilder.DropPrimaryKey(
            name: "PK_ContentSuggestions",
            table: "ContentSuggestions");

        migrationBuilder.DropIndex(
            name: "IX_ContentSuggestions_EntityType_EntityId_Status",
            table: "ContentSuggestions");

        migrationBuilder.DropColumn(
            name: "EntityType",
            table: "ContentSuggestions");

        migrationBuilder.RenameIndex(
            name: "IX_ContentSuggestions_Status_CreatedAt",
            table: "ContentSuggestions",
            newName: "IX_BuildSuggestions_Status_CreatedAt");

        migrationBuilder.RenameIndex(
            name: "IX_ContentSuggestions_Status_DecidedAt",
            table: "ContentSuggestions",
            newName: "IX_BuildSuggestions_Status_DecidedAt");

        migrationBuilder.RenameIndex(
            name: "IX_ContentSuggestionImages_ContentImageId",
            table: "ContentSuggestionImages",
            newName: "IX_BuildSuggestionImages_ContentImageId");

        migrationBuilder.RenameColumn(
            name: "EntityId",
            table: "ContentSuggestions",
            newName: "PcBuildId");

        migrationBuilder.RenameColumn(
            name: "ContentSuggestionId",
            table: "ContentSuggestionImages",
            newName: "BuildSuggestionId");

        migrationBuilder.Sql("""ALTER SEQUENCE "ContentSuggestions_Id_seq" RENAME TO "BuildSuggestions_Id_seq";""");

        migrationBuilder.RenameTable(
            name: "ContentSuggestions",
            newName: "BuildSuggestions");

        migrationBuilder.RenameTable(
            name: "ContentSuggestionImages",
            newName: "BuildSuggestionImages");

        migrationBuilder.AddPrimaryKey(
            name: "PK_BuildSuggestions",
            table: "BuildSuggestions",
            column: "Id");

        migrationBuilder.AddPrimaryKey(
            name: "PK_BuildSuggestionImages",
            table: "BuildSuggestionImages",
            columns: new[] { "BuildSuggestionId", "ContentImageId" });

        migrationBuilder.CreateIndex(
            name: "IX_BuildSuggestions_PcBuildId",
            table: "BuildSuggestions",
            column: "PcBuildId");

        migrationBuilder.AddForeignKey(
            name: "FK_BuildSuggestions_PcBuilds_PcBuildId",
            table: "BuildSuggestions",
            column: "PcBuildId",
            principalTable: "PcBuilds",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_BuildSuggestionImages_BuildSuggestions_BuildSuggestionId",
            table: "BuildSuggestionImages",
            column: "BuildSuggestionId",
            principalTable: "BuildSuggestions",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_BuildSuggestionImages_ContentImages_ContentImageId",
            table: "BuildSuggestionImages",
            column: "ContentImageId",
            principalTable: "ContentImages",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }
}
