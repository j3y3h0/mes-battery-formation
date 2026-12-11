using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mes.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TerminalDeployment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.AddColumn<bool>(
                name: "IsWithdrawn",
                table: "TerminalRelease",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "RolloutPercent",
                table: "TerminalRelease",
                type: "int",
                nullable: false,
                defaultValue: 100);

            migrationBuilder.AddColumn<string>(
                name: "Sha256",
                table: "TerminalRelease",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TerminalCheckIn",
                columns: table => new
                {
                    TerminalId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Version = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    EquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Decision = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ConfigVersion = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TerminalCheckIn", x => x.TerminalId);
                });

            migrationBuilder.CreateTable(
                name: "TerminalProfile",
                columns: table => new
                {
                    TerminalId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    LineCode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    EquipmentId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RefreshSeconds = table.Column<int>(type: "int", nullable: false),
                    AllowManualEntry = table.Column<bool>(type: "bit", nullable: false),
                    MaxInterKeyMs = table.Column<int>(type: "int", nullable: false),
                    ConfigVersion = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TerminalProfile", x => x.TerminalId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TerminalCheckIn_LastSeenAt",
                table: "TerminalCheckIn",
                column: "LastSeenAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TerminalCheckIn");

            migrationBuilder.DropTable(
                name: "TerminalProfile");

            migrationBuilder.DropColumn(
                name: "IsWithdrawn",
                table: "TerminalRelease");

            migrationBuilder.DropColumn(
                name: "RolloutPercent",
                table: "TerminalRelease");

            migrationBuilder.DropColumn(
                name: "Sha256",
                table: "TerminalRelease");

        }
    }
}
