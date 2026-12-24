using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace altinnendata_api.Migrations;

/// <inheritdoc />
public partial class _20261224133231_AddOrderNotices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "NoticeRound",
            table: "Orders",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "OwnerNotifiedAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "OwnerNotifyAttemptedAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "OwnerNotifyAttempts",
            table: "Orders",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "OrderNotices",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                OrderId = table.Column<int>(type: "integer", nullable: false),
                Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                AmountInOre = table.Column<int>(type: "integer", nullable: true),
                VippsEvent = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                GaveUpOn = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                SentAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Attempts = table.Column<int>(type: "integer", nullable: false),
                AttemptedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderNotices", x => x.Id);
                table.ForeignKey(
                    name: "FK_OrderNotices_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OrderNotices_OrderId",
            table: "OrderNotices",
            column: "OrderId");

        migrationBuilder.CreateIndex(
            name: "IX_OrderNotices_OrderId_GaveUpOn",
            table: "OrderNotices",
            columns: new[] { "OrderId", "GaveUpOn" },
            unique: true);

        // Orders past Pending had the owner email sent inline before, or never need it, so the sweep leaves them alone.
        migrationBuilder.Sql(
            """UPDATE "Orders" SET "OwnerNotifiedAt" = COALESCE("AuthorizedAt", "CapturedAt", "CreatedAt") WHERE "Status" <> 'Pending';""");

        // A confirmation that used the 8 tries it had before was already logged for sending by hand. It stays given up,
        // and its give-up notice is recorded as sent, so the owner gets no email about it now.
        migrationBuilder.Sql(
            """
            INSERT INTO "OrderNotices" ("OrderId", "Kind", "GaveUpOn", "CreatedAt", "SentAt", "Attempts")
            SELECT "Id", 'OwnerEmailNotSent', 'Confirmation:0', now(), now(), 0 FROM "Orders"
            WHERE "ConfirmationSentAt" IS NULL AND "ConfirmationAttempts" >= 8;
            UPDATE "Orders" SET "ConfirmationAttempts" = 34 WHERE "ConfirmationSentAt" IS NULL AND "ConfirmationAttempts" >= 8;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OrderNotices");

        migrationBuilder.DropColumn(
            name: "NoticeRound",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "OwnerNotifiedAt",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "OwnerNotifyAttemptedAt",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "OwnerNotifyAttempts",
            table: "Orders");
    }
}
