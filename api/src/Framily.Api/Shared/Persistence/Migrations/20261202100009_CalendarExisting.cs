using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Framily.Api.Shared.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CalendarExisting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_calendar_connections_UserId_Provider",
                table: "calendar_connections");

            migrationBuilder.AddColumn<string>(
                name: "CalendarId",
                table: "calendar_sync_maps",
                type: "character varying(512)",
                maxLength: 512,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "DedicatedCalendarId",
                table: "calendar_connections",
                type: "character varying(512)",
                maxLength: 512,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "DisplayName",
                table: "calendar_connections",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "ImportCalendarIds",
                table: "calendar_connections",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<bool>(
                name: "ImportEvents",
                table: "calendar_connections",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ImportedAt",
                table: "calendar_connections",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "external_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CalendarId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    CalendarName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Location = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AllDay = table.Column<bool>(type: "boolean", nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_external_events", x => x.Id);
                    table.ForeignKey(
                        name: "FK_external_events_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_external_events_calendar_connections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "calendar_connections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_calendar_connections_UserId_Provider",
                table: "calendar_connections",
                columns: new[] { "UserId", "Provider" },
                unique: true,
                filter: "\"Provider\" <> 'ics'");

            migrationBuilder.CreateIndex(
                name: "IX_external_events_ConnectionId_CalendarId_ExternalId",
                table: "external_events",
                columns: new[] { "ConnectionId", "CalendarId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_external_events_UserId_StartsAt",
                table: "external_events",
                columns: new[] { "UserId", "StartsAt" });

            migrationBuilder.Sql("UPDATE calendar_connections SET \"DedicatedCalendarId\" = \"ExternalCalendarId\"");
            migrationBuilder.Sql(
                "UPDATE calendar_sync_maps AS map SET \"CalendarId\" = connection.\"ExternalCalendarId\" " +
                "FROM calendar_connections AS connection WHERE connection.\"Id\" = map.\"ConnectionId\"");
            migrationBuilder.Sql(
                "UPDATE calendar_connections SET \"Status\" = 'needs_reauth', " +
                "\"LastError\" = 'Framily now needs permission to see your existing calendars. Reconnect to continue syncing.', " +
                "\"NextAttemptAt\" = NULL WHERE \"Provider\" = 'google'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "external_events");

            migrationBuilder.DropIndex(
                name: "IX_calendar_connections_UserId_Provider",
                table: "calendar_connections");

            migrationBuilder.DropColumn(
                name: "CalendarId",
                table: "calendar_sync_maps");

            migrationBuilder.DropColumn(
                name: "DedicatedCalendarId",
                table: "calendar_connections");

            migrationBuilder.DropColumn(
                name: "DisplayName",
                table: "calendar_connections");

            migrationBuilder.DropColumn(
                name: "ImportCalendarIds",
                table: "calendar_connections");

            migrationBuilder.DropColumn(
                name: "ImportEvents",
                table: "calendar_connections");

            migrationBuilder.DropColumn(
                name: "ImportedAt",
                table: "calendar_connections");

            migrationBuilder.CreateIndex(
                name: "IX_calendar_connections_UserId_Provider",
                table: "calendar_connections",
                columns: new[] { "UserId", "Provider" },
                unique: true);
        }
    }
}
