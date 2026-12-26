using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RouteCast.Api.Data.Migrations
{
    public partial class ProductSchema : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""CREATE UNIQUE INDEX "UX_Users_Email_Normalized" ON "Users" (upper(btrim("Email")));""");

            migrationBuilder.CreateTable(
                name: "ApiUsage",
                columns: table => new
                {
                    Service = table.Column<int>(type: "integer", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Requests = table.Column<int>(type: "integer", nullable: false),
                    Records = table.Column<int>(type: "integer", nullable: false),
                    Measured = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiUsage", x => new { x.Service, x.Day });
                });

            migrationBuilder.CreateTable(
                name: "Companies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Document = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Plan = table.Column<string>(type: "text", nullable: false),
                    DailyHours = table.Column<int>(type: "integer", nullable: false),
                    Meal = table.Column<bool>(type: "boolean", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Companies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Forecasts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    Latitude = table.Column<decimal>(type: "numeric", nullable: false),
                    Longitude = table.Column<decimal>(type: "numeric", nullable: false),
                    SizeDegrees = table.Column<decimal>(type: "numeric", nullable: false),
                    RetrievedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HorizonUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TimeZone = table.Column<string>(type: "text", nullable: false),
                    Hours = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Forecasts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RoadSurface",
                columns: table => new
                {
                    SegmentRef = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    Pieces = table.Column<string>(type: "jsonb", nullable: false),
                    ExpiresUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoadSurface", x => x.SegmentRef);
                });

            migrationBuilder.CreateTable(
                name: "CargoTypes",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Category = table.Column<int>(type: "integer", nullable: false),
                    Profile_RainSensitivity = table.Column<int>(type: "integer", nullable: false),
                    Profile_TemperatureSensitivity = table.Column<int>(type: "integer", nullable: false),
                    Profile_VibrationSensitivity = table.Column<int>(type: "integer", nullable: false),
                    Profile_UpperTemperatureLimitCelsius = table.Column<decimal>(type: "numeric", nullable: true),
                    Profile_LowerTemperatureLimitCelsius = table.Column<decimal>(type: "numeric", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CargoTypes", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_CargoTypes_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Memberships",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    PushSubscription = table.Column<Guid>(type: "uuid", nullable: true),
                    Stamp = table.Column<Guid>(type: "uuid", nullable: false),
                    TermsVersion = table.Column<string>(type: "text", nullable: false),
                    PrivacyVersion = table.Column<string>(type: "text", nullable: false),
                    AcceptedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmationHash = table.Column<string>(type: "text", nullable: true),
                    ConfirmationExpiry = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    InvitationHash = table.Column<string>(type: "text", nullable: true),
                    InvitationExpiry = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResetHash = table.Column<string>(type: "text", nullable: true),
                    ResetExpiry = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Memberships", x => x.UserId);
                    table.UniqueConstraint("AK_Memberships_CompanyId_UserId", x => new { x.CompanyId, x.UserId });
                    table.ForeignKey(
                        name: "FK_Memberships_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Memberships_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VehicleTypes",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Category = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<int>(type: "integer", nullable: false),
                    HeightCm = table.Column<int>(type: "integer", nullable: false),
                    AverageSpeedKph = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VehicleTypes", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_VehicleTypes_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Vehicles",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    WidthCm = table.Column<int>(type: "integer", nullable: true),
                    LengthCm = table.Column<int>(type: "integer", nullable: true),
                    TareKg = table.Column<int>(type: "integer", nullable: true),
                    GrossKg = table.Column<int>(type: "integer", nullable: true),
                    High = table.Column<bool>(type: "boolean", nullable: true),
                    Plate = table.Column<string>(type: "text", nullable: false),
                    CapacityKg = table.Column<decimal>(type: "numeric", nullable: false),
                    CapacityCubicMeters = table.Column<decimal>(type: "numeric", nullable: false),
                    Refrigerated = table.Column<bool>(type: "boolean", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Vehicles", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_Vehicles_VehicleTypes_CompanyId_TypeId",
                        columns: x => new { x.CompanyId, x.TypeId },
                        principalTable: "VehicleTypes",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlannedRoute",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VehicleId = table.Column<Guid>(type: "uuid", nullable: false),
                    CargoId = table.Column<Guid>(type: "uuid", nullable: false),
                    DriverId = table.Column<Guid>(type: "uuid", nullable: false),
                    Draft = table.Column<string>(type: "text", nullable: false),
                    Target = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Departure = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    SharedStamp = table.Column<Guid>(type: "uuid", nullable: true),
                    Started = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Finished = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AlertReason = table.Column<string>(type: "text", nullable: true),
                    Stale = table.Column<bool>(type: "boolean", nullable: false),
                    Latest = table.Column<Guid>(type: "uuid", nullable: true),
                    Approved = table.Column<Guid>(type: "uuid", nullable: true),
                    Level = table.Column<int>(type: "integer", nullable: true),
                    Failure = table.Column<string>(type: "text", nullable: true),
                    Due = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Intent = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlannedRoute", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_PlannedRoute_CargoTypes_CompanyId_CargoId",
                        columns: x => new { x.CompanyId, x.CargoId },
                        principalTable: "CargoTypes",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlannedRoute_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlannedRoute_Memberships_CompanyId_DriverId",
                        columns: x => new { x.CompanyId, x.DriverId },
                        principalTable: "Memberships",
                        principalColumns: new[] { "CompanyId", "UserId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlannedRoute_Vehicles_CompanyId_VehicleId",
                        columns: x => new { x.CompanyId, x.VehicleId },
                        principalTable: "Vehicles",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AnalysisOperation",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<Guid>(type: "uuid", nullable: false),
                    Lease = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Month = table.Column<int>(type: "integer", nullable: false),
                    Reserved = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Result = table.Column<Guid>(type: "uuid", nullable: true),
                    Request = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AnalysisOperation", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_AnalysisOperation_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AnalysisOperation_PlannedRoute_CompanyId_PlanId",
                        columns: x => new { x.CompanyId, x.PlanId },
                        principalTable: "PlannedRoute",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MonthlyUsage",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Month = table.Column<int>(type: "integer", nullable: false),
                    Excess = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonthlyUsage", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_MonthlyUsage_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MonthlyUsage_PlannedRoute_CompanyId_PlanId",
                        columns: x => new { x.CompanyId, x.PlanId },
                        principalTable: "PlannedRoute",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RiskAnalysis",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Snapshot = table.Column<string>(type: "text", nullable: false),
                    Policy = table.Column<string>(type: "text", nullable: false),
                    Algorithm = table.Column<string>(type: "text", nullable: false),
                    Report = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RiskAnalysis", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_RiskAnalysis_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RiskAnalysis_PlannedRoute_CompanyId_PlanId",
                        columns: x => new { x.CompanyId, x.PlanId },
                        principalTable: "PlannedRoute",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RouteAlternative",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AnalysisId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Geometry = table.Column<string>(type: "text", nullable: false),
                    Digest = table.Column<string>(type: "text", nullable: false),
                    Blocked = table.Column<bool>(type: "boolean", nullable: false),
                    BeyondSevenDays = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RouteAlternative", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_RouteAlternative_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RouteAlternative_RiskAnalysis_CompanyId_AnalysisId",
                        columns: x => new { x.CompanyId, x.AnalysisId },
                        principalTable: "RiskAnalysis",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OptionRecord",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AlternativeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Departure = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Arrival = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Shift = table.Column<TimeSpan>(type: "interval", nullable: false),
                    Comparable = table.Column<bool>(type: "boolean", nullable: false),
                    Recommended = table.Column<bool>(type: "boolean", nullable: false),
                    Feasible = table.Column<bool>(type: "boolean", nullable: false),
                    RiskIndex = table.Column<decimal>(type: "numeric", nullable: true),
                    Level = table.Column<int>(type: "integer", nullable: true),
                    BeyondHorizon = table.Column<bool>(type: "boolean", nullable: false),
                    OfficialCoverage = table.Column<bool>(type: "boolean", nullable: false),
                    Metrics = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OptionRecord", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_OptionRecord_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OptionRecord_RouteAlternative_CompanyId_AlternativeId",
                        columns: x => new { x.CompanyId, x.AlternativeId },
                        principalTable: "RouteAlternative",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RouteSegment",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AlternativeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Meters = table.Column<double>(type: "double precision", nullable: false),
                    Driving = table.Column<TimeSpan>(type: "interval", nullable: false),
                    Points = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RouteSegment", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_RouteSegment_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RouteSegment_RouteAlternative_CompanyId_AlternativeId",
                        columns: x => new { x.CompanyId, x.AlternativeId },
                        principalTable: "RouteAlternative",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlanEvent",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    SystemActor = table.Column<bool>(type: "boolean", nullable: false),
                    Actor = table.Column<Guid>(type: "uuid", nullable: false),
                    OptionId = table.Column<Guid>(type: "uuid", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    CriticalAccepted = table.Column<bool>(type: "boolean", nullable: false),
                    Rested = table.Column<bool>(type: "boolean", nullable: false),
                    Available = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanEvent", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_PlanEvent_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlanEvent_OptionRecord_CompanyId_OptionId",
                        columns: x => new { x.CompanyId, x.OptionId },
                        principalTable: "OptionRecord",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlanEvent_PlannedRoute_CompanyId_PlanId",
                        columns: x => new { x.CompanyId, x.PlanId },
                        principalTable: "PlannedRoute",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlannedStop",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OptionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    End = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    Segment = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlannedStop", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_PlannedStop_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlannedStop_OptionRecord_CompanyId_OptionId",
                        columns: x => new { x.CompanyId, x.OptionId },
                        principalTable: "OptionRecord",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RouteInvite",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Approval = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Accepted = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Hash = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RouteInvite", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_RouteInvite_Memberships_CompanyId_UserId",
                        columns: x => new { x.CompanyId, x.UserId },
                        principalTable: "Memberships",
                        principalColumns: new[] { "CompanyId", "UserId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RouteInvite_OptionRecord_CompanyId_Approval",
                        columns: x => new { x.CompanyId, x.Approval },
                        principalTable: "OptionRecord",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RouteInvite_PlannedRoute_CompanyId_PlanId",
                        columns: x => new { x.CompanyId, x.PlanId },
                        principalTable: "PlannedRoute",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Work",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanId = table.Column<Guid>(type: "uuid", nullable: false),
                    Approval = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    Due = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Ready = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    Lease = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true),
                    Recipient = table.Column<Guid>(type: "uuid", nullable: true),
                    Message = table.Column<string>(type: "text", nullable: true),
                    Channel = table.Column<string>(type: "text", nullable: true),
                    Attempted = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Accepted = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RelevantUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Forecast = table.Column<string>(type: "text", nullable: true),
                    Segment = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Work", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_Work_Memberships_CompanyId_Recipient",
                        columns: x => new { x.CompanyId, x.Recipient },
                        principalTable: "Memberships",
                        principalColumns: new[] { "CompanyId", "UserId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Work_OptionRecord_CompanyId_Approval",
                        columns: x => new { x.CompanyId, x.Approval },
                        principalTable: "OptionRecord",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Work_PlannedRoute_CompanyId_PlanId",
                        columns: x => new { x.CompanyId, x.PlanId },
                        principalTable: "PlannedRoute",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SegmentAssessment",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OptionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SegmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: true),
                    Covered = table.Column<TimeSpan>(type: "interval", nullable: false),
                    Road = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SegmentAssessment", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_SegmentAssessment_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SegmentAssessment_OptionRecord_CompanyId_OptionId",
                        columns: x => new { x.CompanyId, x.OptionId },
                        principalTable: "OptionRecord",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SegmentAssessment_RouteSegment_CompanyId_SegmentId",
                        columns: x => new { x.CompanyId, x.SegmentId },
                        principalTable: "RouteSegment",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ForecastEvidence",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AssessmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    ForecastId = table.Column<Guid>(type: "uuid", nullable: true),
                    AlternateId = table.Column<Guid>(type: "uuid", nullable: true),
                    Start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Sample = table.Column<string>(type: "text", nullable: false),
                    Observation = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ForecastEvidence", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_ForecastEvidence_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ForecastEvidence_Forecasts_AlternateId",
                        column: x => x.AlternateId,
                        principalTable: "Forecasts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ForecastEvidence_Forecasts_ForecastId",
                        column: x => x.ForecastId,
                        principalTable: "Forecasts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ForecastEvidence_SegmentAssessment_CompanyId_AssessmentId",
                        columns: x => new { x.CompanyId, x.AssessmentId },
                        principalTable: "SegmentAssessment",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AnalysisOperation_CompanyId_PlanId_Key",
                table: "AnalysisOperation",
                columns: new[] { "CompanyId", "PlanId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ForecastEvidence_AlternateId",
                table: "ForecastEvidence",
                column: "AlternateId");

            migrationBuilder.CreateIndex(
                name: "IX_ForecastEvidence_CompanyId_AssessmentId",
                table: "ForecastEvidence",
                columns: new[] { "CompanyId", "AssessmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_ForecastEvidence_ForecastId",
                table: "ForecastEvidence",
                column: "ForecastId");

            migrationBuilder.CreateIndex(
                name: "IX_Forecasts_Latitude_Longitude_Provider_RetrievedUtc",
                table: "Forecasts",
                columns: new[] { "Latitude", "Longitude", "Provider", "RetrievedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Forecasts_RetrievedUtc",
                table: "Forecasts",
                column: "RetrievedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Memberships_ConfirmationHash",
                table: "Memberships",
                column: "ConfirmationHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Memberships_InvitationHash",
                table: "Memberships",
                column: "InvitationHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Memberships_ResetHash",
                table: "Memberships",
                column: "ResetHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MonthlyUsage_CompanyId_Month",
                table: "MonthlyUsage",
                columns: new[] { "CompanyId", "Month" });

            migrationBuilder.CreateIndex(
                name: "IX_MonthlyUsage_CompanyId_PlanId",
                table: "MonthlyUsage",
                columns: new[] { "CompanyId", "PlanId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OptionRecord_CompanyId_AlternativeId",
                table: "OptionRecord",
                columns: new[] { "CompanyId", "AlternativeId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlanEvent_CompanyId_OptionId",
                table: "PlanEvent",
                columns: new[] { "CompanyId", "OptionId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlanEvent_CompanyId_PlanId",
                table: "PlanEvent",
                columns: new[] { "CompanyId", "PlanId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlannedRoute_CompanyId_CargoId",
                table: "PlannedRoute",
                columns: new[] { "CompanyId", "CargoId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlannedRoute_CompanyId_DriverId",
                table: "PlannedRoute",
                columns: new[] { "CompanyId", "DriverId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlannedRoute_CompanyId_Status_Departure",
                table: "PlannedRoute",
                columns: new[] { "CompanyId", "Status", "Departure" });

            migrationBuilder.CreateIndex(
                name: "IX_PlannedRoute_CompanyId_VehicleId",
                table: "PlannedRoute",
                columns: new[] { "CompanyId", "VehicleId" });

            migrationBuilder.CreateIndex(
                name: "IX_PlannedStop_CompanyId_OptionId",
                table: "PlannedStop",
                columns: new[] { "CompanyId", "OptionId" });

            migrationBuilder.CreateIndex(
                name: "IX_RiskAnalysis_CompanyId_PlanId_Version",
                table: "RiskAnalysis",
                columns: new[] { "CompanyId", "PlanId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RoadSurface_ExpiresUtc",
                table: "RoadSurface",
                column: "ExpiresUtc");

            migrationBuilder.CreateIndex(
                name: "IX_RouteAlternative_CompanyId_AnalysisId",
                table: "RouteAlternative",
                columns: new[] { "CompanyId", "AnalysisId" });

            migrationBuilder.CreateIndex(
                name: "IX_RouteInvite_CompanyId_Approval",
                table: "RouteInvite",
                columns: new[] { "CompanyId", "Approval" });

            migrationBuilder.CreateIndex(
                name: "IX_RouteInvite_CompanyId_PlanId",
                table: "RouteInvite",
                columns: new[] { "CompanyId", "PlanId" });

            migrationBuilder.CreateIndex(
                name: "IX_RouteInvite_CompanyId_UserId",
                table: "RouteInvite",
                columns: new[] { "CompanyId", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_RouteInvite_Hash",
                table: "RouteInvite",
                column: "Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RouteSegment_CompanyId_AlternativeId_Ordinal",
                table: "RouteSegment",
                columns: new[] { "CompanyId", "AlternativeId", "Ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SegmentAssessment_CompanyId_OptionId_SegmentId",
                table: "SegmentAssessment",
                columns: new[] { "CompanyId", "OptionId", "SegmentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SegmentAssessment_CompanyId_SegmentId",
                table: "SegmentAssessment",
                columns: new[] { "CompanyId", "SegmentId" });

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_CompanyId_Plate",
                table: "Vehicles",
                columns: new[] { "CompanyId", "Plate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_CompanyId_TypeId",
                table: "Vehicles",
                columns: new[] { "CompanyId", "TypeId" });

            migrationBuilder.CreateIndex(
                name: "IX_Work_CompanyId_Approval",
                table: "Work",
                columns: new[] { "CompanyId", "Approval" });

            migrationBuilder.CreateIndex(
                name: "IX_Work_CompanyId_PlanId_Key",
                table: "Work",
                columns: new[] { "CompanyId", "PlanId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Work_CompanyId_Recipient",
                table: "Work",
                columns: new[] { "CompanyId", "Recipient" });

            migrationBuilder.CreateIndex(
                name: "IX_Work_State_Ready",
                table: "Work",
                columns: new[] { "State", "Ready" });

            migrationBuilder.Sql("""
                ALTER TABLE "PlannedRoute" ADD CONSTRAINT "FK_latest_analysis"
                  FOREIGN KEY ("CompanyId", "Latest") REFERENCES "RiskAnalysis" ("CompanyId", "Id")
                  DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE "PlannedRoute" ADD CONSTRAINT "FK_approved_option"
                  FOREIGN KEY ("CompanyId", "Approved") REFERENCES "OptionRecord" ("CompanyId", "Id")
                  DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE "AnalysisOperation" ADD CONSTRAINT "FK_operation_result"
                  FOREIGN KEY ("CompanyId", "Result") REFERENCES "RiskAnalysis" ("CompanyId", "Id")
                  DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE "MonthlyUsage" ADD CONSTRAINT "CK_calendar_month" CHECK ("Month" % 100 BETWEEN 1 AND 12);
                ALTER TABLE "PlannedRoute" ADD CONSTRAINT "CK_plan_version" CHECK ("Version" > 0);
                """);

            migrationBuilder.Sql("""
                CREATE FUNCTION check_operation_link() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE candidate uuid;
                BEGIN
                  IF TG_TABLE_NAME = 'SegmentAssessment' THEN
                    IF NOT EXISTS (SELECT FROM "OptionRecord" o JOIN "RouteSegment" s
                      ON s."CompanyId"=o."CompanyId" AND s."AlternativeId"=o."AlternativeId"
                      WHERE o."CompanyId"=NEW."CompanyId" AND o."Id"=NEW."OptionId" AND s."Id"=NEW."SegmentId")
                      THEN RAISE foreign_key_violation; END IF;
                    RETURN NEW;
                  END IF;
                  candidate := NEW."Approval";
                  IF candidate IS NOT NULL AND NOT EXISTS (SELECT FROM "OptionRecord" o
                    JOIN "RouteAlternative" a ON a."CompanyId"=o."CompanyId" AND a."Id"=o."AlternativeId"
                    JOIN "RiskAnalysis" r ON r."CompanyId"=a."CompanyId" AND r."Id"=a."AnalysisId"
                    WHERE o."CompanyId"=NEW."CompanyId" AND o."Id"=candidate AND r."PlanId"=NEW."PlanId")
                    THEN RAISE foreign_key_violation; END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER assessment_link BEFORE INSERT OR UPDATE ON "SegmentAssessment"
                  FOR EACH ROW EXECUTE FUNCTION check_operation_link();
                CREATE TRIGGER work_link BEFORE INSERT OR UPDATE OF "Approval", "PlanId" ON "Work"
                  FOR EACH ROW EXECUTE FUNCTION check_operation_link();
                CREATE TRIGGER invite_link BEFORE INSERT OR UPDATE ON "RouteInvite"
                  FOR EACH ROW EXECUTE FUNCTION check_operation_link();
                """);

            migrationBuilder.Sql("""
                CREATE FUNCTION registry_revoke() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_TABLE_NAME = 'Memberships' THEN
                    NEW."Stamp" := gen_random_uuid();
                    NEW."ResetHash" := NULL;
                    NEW."ConfirmationHash" := NULL;
                  ELSE
                    UPDATE "Memberships" SET "Stamp" = gen_random_uuid(), "ResetHash" = NULL,
                      "ConfirmationHash" = NULL WHERE "CompanyId" = NEW."Id";
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER revoke_membership BEFORE UPDATE OF "Active", "CompanyId" ON "Memberships"
                  FOR EACH ROW EXECUTE FUNCTION registry_revoke();
                CREATE TRIGGER revoke_company BEFORE UPDATE OF "Active" ON "Companies"
                  FOR EACH ROW EXECUTE FUNCTION registry_revoke();
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER revoke_membership ON "Memberships";
                DROP TRIGGER revoke_company ON "Companies";
                DROP FUNCTION registry_revoke();
                DROP FUNCTION check_operation_link() CASCADE;
                DROP INDEX "UX_Users_Email_Normalized";
                ALTER TABLE "PlannedRoute" DROP CONSTRAINT "FK_latest_analysis", DROP CONSTRAINT "FK_approved_option";
                ALTER TABLE "AnalysisOperation" DROP CONSTRAINT "FK_operation_result";
                """);

            migrationBuilder.DropTable(
                name: "AnalysisOperation");

            migrationBuilder.DropTable(
                name: "ApiUsage");

            migrationBuilder.DropTable(
                name: "ForecastEvidence");

            migrationBuilder.DropTable(
                name: "MonthlyUsage");

            migrationBuilder.DropTable(
                name: "PlanEvent");

            migrationBuilder.DropTable(
                name: "PlannedStop");

            migrationBuilder.DropTable(
                name: "RoadSurface");

            migrationBuilder.DropTable(
                name: "RouteInvite");

            migrationBuilder.DropTable(
                name: "Work");

            migrationBuilder.DropTable(
                name: "Forecasts");

            migrationBuilder.DropTable(
                name: "SegmentAssessment");

            migrationBuilder.DropTable(
                name: "OptionRecord");

            migrationBuilder.DropTable(
                name: "RouteSegment");

            migrationBuilder.DropTable(
                name: "RouteAlternative");

            migrationBuilder.DropTable(
                name: "RiskAnalysis");

            migrationBuilder.DropTable(
                name: "PlannedRoute");

            migrationBuilder.DropTable(
                name: "CargoTypes");

            migrationBuilder.DropTable(
                name: "Memberships");

            migrationBuilder.DropTable(
                name: "Vehicles");

            migrationBuilder.DropTable(
                name: "VehicleTypes");

            migrationBuilder.DropTable(
                name: "Companies");
        }
    }
}
