using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Framily.Api.Shared.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Trips : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TripId",
                table: "lists",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "trips",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SpaceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Destination = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CoverMediaItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    BudgetCents = table.Column<long>(type: "bigint", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    SortDate = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trips", x => x.Id);
                    table.ForeignKey(
                        name: "FK_trips_AspNetUsers_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_trips_memory_media_CoverMediaItemId",
                        column: x => x.CoverMediaItemId,
                        principalTable: "memory_media",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_trips_spaces_SpaceId",
                        column: x => x.SpaceId,
                        principalTable: "spaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "trip_bookings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TripId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Provider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ConfirmationCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Location = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CostCents = table.Column<long>(type: "bigint", nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    PaidById = table.Column<Guid>(type: "uuid", nullable: true),
                    SharedExpenseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trip_bookings", x => x.Id);
                    table.CheckConstraint("CK_trip_bookings_cost_not_negative", "\"CostCents\" IS NULL OR \"CostCents\" >= 0");
                    table.ForeignKey(
                        name: "FK_trip_bookings_AspNetUsers_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_trip_bookings_AspNetUsers_PaidById",
                        column: x => x.PaidById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_trip_bookings_expenses_SharedExpenseId",
                        column: x => x.SharedExpenseId,
                        principalTable: "expenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_trip_bookings_trips_TripId",
                        column: x => x.TripId,
                        principalTable: "trips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "trip_itinerary_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TripId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    Title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Location = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trip_itinerary_items", x => x.Id);
                    table.ForeignKey(
                        name: "FK_trip_itinerary_items_AspNetUsers_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_trip_itinerary_items_trips_TripId",
                        column: x => x.TripId,
                        principalTable: "trips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "trip_participants",
                columns: table => new
                {
                    TripId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AddedById = table.Column<Guid>(type: "uuid", nullable: true),
                    JoinedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trip_participants", x => new { x.TripId, x.UserId });
                    table.ForeignKey(
                        name: "FK_trip_participants_AspNetUsers_AddedById",
                        column: x => x.AddedById,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_trip_participants_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_trip_participants_trips_TripId",
                        column: x => x.TripId,
                        principalTable: "trips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_lists_TripId",
                table: "lists",
                column: "TripId",
                filter: "\"TripId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_trip_bookings_CreatedById",
                table: "trip_bookings",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_trip_bookings_PaidById",
                table: "trip_bookings",
                column: "PaidById");

            migrationBuilder.CreateIndex(
                name: "IX_trip_bookings_SharedExpenseId",
                table: "trip_bookings",
                column: "SharedExpenseId");

            migrationBuilder.CreateIndex(
                name: "IX_trip_bookings_TripId_StartsAt_Id",
                table: "trip_bookings",
                columns: new[] { "TripId", "StartsAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_trip_itinerary_items_CreatedById",
                table: "trip_itinerary_items",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_trip_itinerary_items_TripId_Day_Position",
                table: "trip_itinerary_items",
                columns: new[] { "TripId", "Day", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_trip_participants_AddedById",
                table: "trip_participants",
                column: "AddedById");

            migrationBuilder.CreateIndex(
                name: "IX_trip_participants_UserId",
                table: "trip_participants",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_trips_CoverMediaItemId",
                table: "trips",
                column: "CoverMediaItemId");

            migrationBuilder.CreateIndex(
                name: "IX_trips_CreatedById",
                table: "trips",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_trips_SpaceId_SortDate_Id",
                table: "trips",
                columns: new[] { "SpaceId", "SortDate", "Id" },
                filter: "\"DeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_trips_StartDate",
                table: "trips",
                column: "StartDate",
                filter: "\"DeletedAt\" IS NULL AND \"StartDate\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_lists_trips_TripId",
                table: "lists",
                column: "TripId",
                principalTable: "trips",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_lists_trips_TripId",
                table: "lists");

            migrationBuilder.DropTable(
                name: "trip_bookings");

            migrationBuilder.DropTable(
                name: "trip_itinerary_items");

            migrationBuilder.DropTable(
                name: "trip_participants");

            migrationBuilder.DropTable(
                name: "trips");

            migrationBuilder.DropIndex(
                name: "IX_lists_TripId",
                table: "lists");

            migrationBuilder.DropColumn(
                name: "TripId",
                table: "lists");
        }
    }
}
