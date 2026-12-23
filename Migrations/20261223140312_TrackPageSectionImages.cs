using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261223140312_TrackPageSectionImages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PageSectionImages",
            columns: table => new
            {
                PageKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                Locale = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                ContentImageId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PageSectionImages", x => new { x.PageKey, x.Locale, x.ContentImageId });
                table.ForeignKey(
                    name: "FK_PageSectionImages_ContentImages_ContentImageId",
                    column: x => x.ContentImageId,
                    principalTable: "ContentImages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PageSectionImages_ContentImageId",
            table: "PageSectionImages",
            column: "ContentImageId");

        // The images the saved pages use already count as used before any cleanup runs. The ids are found the same
        // way PageSectionImageIds finds them. A row whose sections are not valid JSON is skipped with a warning.
        migrationBuilder.Sql("""
            DO $$
            DECLARE
                page record;
            BEGIN
                FOR page IN SELECT "Key", "Locale", "SectionsJson" FROM "HomePageContents" LOOP
                    BEGIN
                        INSERT INTO "PageSectionImages" ("PageKey", "Locale", "ContentImageId")
                        SELECT DISTINCT page."Key", page."Locale", i."Id"
                        FROM jsonb_path_query(page."SectionsJson"::jsonb,
                            'strict $.** ? (@.type() == "object").keyvalue() ? (@.value.type() == "string")') AS field(kv)
                        JOIN "ContentImages" i ON i."Id" = field.kv ->> 'value'
                        WHERE field.kv ->> 'key' = 'imageId' OR field.kv ->> 'key' LIKE '%ImageId'
                        ON CONFLICT DO NOTHING;
                    EXCEPTION WHEN invalid_text_representation THEN
                        RAISE WARNING 'Sections of page % in % are not valid JSON, their images are not tracked', page."Key", page."Locale";
                    END;
                END LOOP;
            END $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PageSectionImages");
    }
}
