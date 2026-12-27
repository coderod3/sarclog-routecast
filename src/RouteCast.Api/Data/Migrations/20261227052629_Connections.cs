using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;

#nullable disable

namespace RouteCast.Api.Data.Migrations
{
    public partial class Connections : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:postgis", ",,");

            migrationBuilder.AlterColumn<Guid>(
                name: "PlanId",
                table: "Work",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "OpportunityId",
                table: "Work",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "Companies",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CapacityOffer",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<Guid>(type: "uuid", nullable: true),
                    OptionId = table.Column<Guid>(type: "uuid", nullable: true),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    OriginLabel = table.Column<string>(type: "text", nullable: false),
                    DestinationLabel = table.Column<string>(type: "text", nullable: false),
                    Departure = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Arrival = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Kg = table.Column<decimal>(type: "numeric", nullable: false),
                    CubicMeters = table.Column<decimal>(type: "numeric", nullable: false),
                    Refrigerated = table.Column<bool>(type: "boolean", nullable: false),
                    Body = table.Column<int>(type: "integer", nullable: false),
                    High = table.Column<bool>(type: "boolean", nullable: false),
                    Path = table.Column<LineString>(type: "geography (LineStringM, 4326)", nullable: false),
                    Itinerary = table.Column<string>(type: "text", nullable: true),
                    Evidence = table.Column<string>(type: "jsonb", nullable: true),
                    Checked = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CapacityOffer", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_CapacityOffer_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CapacityOffer_PlannedRoute_CompanyId_PlanId",
                        columns: x => new { x.CompanyId, x.PlanId },
                        principalTable: "PlannedRoute",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CapacityOffer_Vehicles_CompanyId_VehicleId",
                        columns: x => new { x.CompanyId, x.VehicleId },
                        principalTable: "Vehicles",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TransportDemand",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CargoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    OriginLabel = table.Column<string>(type: "text", nullable: false),
                    DestinationLabel = table.Column<string>(type: "text", nullable: false),
                    Origin = table.Column<Point>(type: "geography (Point, 4326)", nullable: false),
                    Destination = table.Column<Point>(type: "geography (Point, 4326)", nullable: false),
                    PickupFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PickupUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Kg = table.Column<decimal>(type: "numeric", nullable: false),
                    CubicMeters = table.Column<decimal>(type: "numeric", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransportDemand", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_TransportDemand_CargoTypes_CompanyId_CargoId",
                        columns: x => new { x.CompanyId, x.CargoId },
                        principalTable: "CargoTypes",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TransportDemand_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Opportunity",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OfferCompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    OfferId = table.Column<Guid>(type: "uuid", nullable: false),
                    DemandCompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    DemandId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    PickupAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DetourMeters = table.Column<double>(type: "double precision", nullable: false),
                    Utilization = table.Column<decimal>(type: "numeric", nullable: false),
                    RiskIndex = table.Column<decimal>(type: "numeric", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: false),
                    Score = table.Column<decimal>(type: "numeric", nullable: false),
                    InterestedCompanyId = table.Column<Guid>(type: "uuid", nullable: true),
                    OfferUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DemandUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    InterestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Opportunity", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Opportunity_CapacityOffer_OfferCompanyId_OfferId",
                        columns: x => new { x.OfferCompanyId, x.OfferId },
                        principalTable: "CapacityOffer",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Opportunity_TransportDemand_DemandCompanyId_DemandId",
                        columns: x => new { x.DemandCompanyId, x.DemandId },
                        principalTable: "TransportDemand",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Work_OpportunityId",
                table: "Work",
                column: "OpportunityId");

            migrationBuilder.CreateIndex(
                name: "IX_CapacityOffer_CompanyId_PlanId_Kind",
                table: "CapacityOffer",
                columns: new[] { "CompanyId", "PlanId", "Kind" },
                unique: true,
                filter: "\"Status\" <> 2");

            migrationBuilder.CreateIndex(
                name: "IX_CapacityOffer_CompanyId_VehicleId",
                table: "CapacityOffer",
                columns: new[] { "CompanyId", "VehicleId" });

            migrationBuilder.CreateIndex(
                name: "IX_CapacityOffer_Path",
                table: "CapacityOffer",
                column: "Path")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "IX_CapacityOffer_Status_Departure",
                table: "CapacityOffer",
                columns: new[] { "Status", "Departure" });

            migrationBuilder.CreateIndex(
                name: "IX_Opportunity_DemandCompanyId_DemandId",
                table: "Opportunity",
                columns: new[] { "DemandCompanyId", "DemandId" });

            migrationBuilder.CreateIndex(
                name: "IX_Opportunity_DemandCompanyId_Status",
                table: "Opportunity",
                columns: new[] { "DemandCompanyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Opportunity_OfferCompanyId_OfferId",
                table: "Opportunity",
                columns: new[] { "OfferCompanyId", "OfferId" });

            migrationBuilder.CreateIndex(
                name: "IX_Opportunity_OfferCompanyId_Status",
                table: "Opportunity",
                columns: new[] { "OfferCompanyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Opportunity_OfferId_DemandId",
                table: "Opportunity",
                columns: new[] { "OfferId", "DemandId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TransportDemand_CompanyId_CargoId",
                table: "TransportDemand",
                columns: new[] { "CompanyId", "CargoId" });

            migrationBuilder.CreateIndex(
                name: "IX_TransportDemand_Status_PickupUntil",
                table: "TransportDemand",
                columns: new[] { "Status", "PickupUntil" });

            migrationBuilder.AddForeignKey(
                name: "FK_Work_Opportunity_OpportunityId",
                table: "Work",
                column: "OpportunityId",
                principalTable: "Opportunity",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Work_Opportunity_OpportunityId",
                table: "Work");

            migrationBuilder.DropTable(
                name: "Opportunity");

            migrationBuilder.DropTable(
                name: "CapacityOffer");

            migrationBuilder.DropTable(
                name: "TransportDemand");

            migrationBuilder.DropIndex(
                name: "IX_Work_OpportunityId",
                table: "Work");

            migrationBuilder.DropColumn(
                name: "OpportunityId",
                table: "Work");

            migrationBuilder.DropColumn(
                name: "Phone",
                table: "Companies");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:postgis", ",,");

            migrationBuilder.AlterColumn<Guid>(
                name: "PlanId",
                table: "Work",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
