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
        // way PageSectionImageIds finds them. A row whose sections Postgres cannot read as JSON is skipped with a
        // warning, and the reconcile at startup tracks it instead.
        migrationBuilder.Sql("""
            DO $$
            DECLARE
                page record;
                doc jsonb;
            BEGIN
                FOR page IN SELECT "Key", "Locale", "SectionsJson" FROM "HomePageContents" LOOP
                    BEGIN
                        doc := page."SectionsJson"::jsonb;
                        INSERT INTO "PageSectionImages" ("PageKey", "Locale", "ContentImageId")
                        SELECT DISTINCT page."Key", page."Locale", i."Id"
                        FROM (
                            SELECT field.kv ->> 'value' AS id
                            FROM jsonb_path_query(doc,
                                'strict $.** ? (@.type() == "object").keyvalue() ? (@.value.type() == "string")') AS field(kv)
                            WHERE field.kv ->> 'key' = 'imageId' OR field.kv ->> 'key' LIKE '%ImageId'
                            UNION
                            SELECT url.m[1]
                            FROM jsonb_path_query(doc, 'strict $.** ? (@.type() == "string")') AS str(value),
                                regexp_matches(str.value #>> '{}', 'content-images/([0-9a-f]{32})', 'g') AS url(m)
                        ) ids
                        JOIN "ContentImages" i ON i."Id" = ids.id
                        ON CONFLICT DO NOTHING;
                    EXCEPTION WHEN invalid_text_representation OR untranslatable_character THEN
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
