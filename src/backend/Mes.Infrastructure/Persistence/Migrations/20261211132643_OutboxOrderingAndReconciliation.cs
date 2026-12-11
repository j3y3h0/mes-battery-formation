using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mes.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutboxOrderingAndReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_OutboxMessage",
                table: "OutboxMessage");

            migrationBuilder.AddColumn<long>(
                name: "Seq",
                table: "OutboxMessage",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("SqlServer:Identity", "1, 1");

            migrationBuilder.AddColumn<string>(
                name: "AckErrorCode",
                table: "OutboxMessage",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AckStatus",
                table: "OutboxMessage",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrderingKey",
                table: "OutboxMessage",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_OutboxMessage",
                table: "OutboxMessage",
                column: "Seq");

            migrationBuilder.CreateTable(
                name: "StockReconciliationLine",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RunAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ItemCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Location = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    MesQty = table.Column<int>(type: "int", nullable: false),
                    ErpQty = table.Column<int>(type: "int", nullable: false),
                    InFlightQty = table.Column<int>(type: "int", nullable: false),
                    UnexplainedQty = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StockReconciliationLine", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessage_Id",
                table: "OutboxMessage",
                column: "Id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessage_OrderingKey_Status_CreatedAt",
                table: "OutboxMessage",
                columns: new[] { "OrderingKey", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_StockReconciliationLine_RunAt_Status",
                table: "StockReconciliationLine",
                columns: new[] { "RunAt", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StockReconciliationLine");

            migrationBuilder.DropPrimaryKey(
                name: "PK_OutboxMessage",
                table: "OutboxMessage");

            migrationBuilder.DropIndex(
                name: "IX_OutboxMessage_Id",
                table: "OutboxMessage");

            migrationBuilder.DropIndex(
                name: "IX_OutboxMessage_OrderingKey_Status_CreatedAt",
                table: "OutboxMessage");

            migrationBuilder.DropColumn(
                name: "Seq",
                table: "OutboxMessage");

            migrationBuilder.DropColumn(
                name: "AckErrorCode",
                table: "OutboxMessage");

            migrationBuilder.DropColumn(
                name: "AckStatus",
                table: "OutboxMessage");

            migrationBuilder.DropColumn(
                name: "OrderingKey",
                table: "OutboxMessage");

            migrationBuilder.AddPrimaryKey(
                name: "PK_OutboxMessage",
                table: "OutboxMessage",
                column: "Id");
        }
    }
}
