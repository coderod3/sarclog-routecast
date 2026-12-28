using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RouteCast.Api.Data.Migrations
{
    public partial class DriverAndSubscription : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PushSubscription",
                table: "Memberships");

            migrationBuilder.AddColumn<string>(
                name: "Condition",
                table: "Work",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "Entry",
                table: "Work",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Level",
                table: "Work",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Place",
                table: "Work",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Units",
                table: "Vehicles",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "Opened",
                table: "PlannedRoute",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "Billed",
                table: "MonthlyUsage",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "Memberships",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillingCustomer",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillingSubscription",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LeadMinutes",
                table: "Companies",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<bool>(
                name: "PaymentFailed",
                table: "Companies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PlanEnds",
                table: "Companies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Charge",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    External = table.Column<string>(type: "text", nullable: false),
                    Plan = table.Column<string>(type: "text", nullable: false),
                    AmountCents = table.Column<int>(type: "integer", nullable: false),
                    Paid = table.Column<bool>(type: "boolean", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    From = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Receipt = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Charge", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_Charge_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PushDevice",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    PublicKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Secret = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Label = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PushDevice", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PushDevice_Memberships_UserId",
                        column: x => x.UserId,
                        principalTable: "Memberships",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                UPDATE "Work" SET "Entry" = "Due" + interval '30 minutes', "Level" = CASE WHEN "Message" LIKE 'Risco crítico%' THEN 3 ELSE 2 END
                WHERE "Segment" IS NOT NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Companies_BillingCustomer",
                table: "Companies",
                column: "BillingCustomer",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Charge_External",
                table: "Charge",
                column: "External",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PushDevice_Endpoint",
                table: "PushDevice",
                column: "Endpoint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PushDevice_UserId",
                table: "PushDevice",
                column: "UserId");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Charge");

            migrationBuilder.DropTable(
                name: "PushDevice");

            migrationBuilder.DropIndex(
                name: "IX_Companies_BillingCustomer",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "Condition",
                table: "Work");

            migrationBuilder.DropColumn(
                name: "Entry",
                table: "Work");

            migrationBuilder.DropColumn(
                name: "Level",
                table: "Work");

            migrationBuilder.DropColumn(
                name: "Place",
                table: "Work");

            migrationBuilder.DropColumn(
                name: "Units",
                table: "Vehicles");

            migrationBuilder.DropColumn(
                name: "Opened",
                table: "PlannedRoute");

            migrationBuilder.DropColumn(
                name: "Billed",
                table: "MonthlyUsage");

            migrationBuilder.DropColumn(
                name: "Phone",
                table: "Memberships");

            migrationBuilder.DropColumn(
                name: "BillingCustomer",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "BillingSubscription",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "LeadMinutes",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "PaymentFailed",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "PlanEnds",
                table: "Companies");

            migrationBuilder.AddColumn<Guid>(
                name: "PushSubscription",
                table: "Memberships",
                type: "uuid",
                nullable: true);
        }
    }
}
