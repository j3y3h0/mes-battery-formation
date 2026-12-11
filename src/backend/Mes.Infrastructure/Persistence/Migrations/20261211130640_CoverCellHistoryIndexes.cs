using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mes.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CoverCellHistoryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CellHistory_EquipmentId_At",
                table: "CellHistory");

            migrationBuilder.DropIndex(
                name: "IX_CellHistory_TrayId_At",
                table: "CellHistory");

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_EquipmentId_At",
                table: "CellHistory",
                columns: new[] { "EquipmentId", "At" })
                .Annotation("SqlServer:Include", new[] { "CellId", "Type", "OperationCode" });

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_TrayId_At",
                table: "CellHistory",
                columns: new[] { "TrayId", "At" })
                .Annotation("SqlServer:Include", new[] { "CellId", "Type", "OperationCode" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CellHistory_EquipmentId_At",
                table: "CellHistory");

            migrationBuilder.DropIndex(
                name: "IX_CellHistory_TrayId_At",
                table: "CellHistory");

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_EquipmentId_At",
                table: "CellHistory",
                columns: new[] { "EquipmentId", "At" })
                .Annotation("SqlServer:Include", new[] { "CellId", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_CellHistory_TrayId_At",
                table: "CellHistory",
                columns: new[] { "TrayId", "At" });
        }
    }
}
