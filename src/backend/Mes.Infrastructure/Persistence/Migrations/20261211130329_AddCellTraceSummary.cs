using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mes.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCellTraceSummary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CellTraceSummary",
                columns: table => new
                {
                    CellId = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    WorkOrderNo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Grade = table.Column<int>(type: "int", nullable: true),
                    GradingCriteriaVersion = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReworkCount = table.Column<int>(type: "int", nullable: false),
                    RegisteredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FormationEquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    FormationTrayId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    FormationSlot = table.Column<int>(type: "int", nullable: true),
                    RecipeCode = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    RecipeVersion = table.Column<int>(type: "int", nullable: true),
                    FormationStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FormationCompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AgingEquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AgingStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    OcvEquipmentId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    OcvCompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    GradedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    HistoryCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CellTraceSummary", x => x.CellId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CellTraceSummary_FormationEquipmentId_FormationStartedAt",
                table: "CellTraceSummary",
                columns: new[] { "FormationEquipmentId", "FormationStartedAt" })
                .Annotation("SqlServer:Include", new[] { "Grade", "Status", "RecipeVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_CellTraceSummary_FormationTrayId_FormationStartedAt",
                table: "CellTraceSummary",
                columns: new[] { "FormationTrayId", "FormationStartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CellTraceSummary_RecipeCode_RecipeVersion_FormationStartedAt",
                table: "CellTraceSummary",
                columns: new[] { "RecipeCode", "RecipeVersion", "FormationStartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CellTraceSummary_WorkOrderNo",
                table: "CellTraceSummary",
                column: "WorkOrderNo")
                .Annotation("SqlServer:Include", new[] { "Grade", "Status" });

            // 기존 데이터 백필 + 운영 중 재구축용 SP. 규칙은 CellTraceProjection(C#)이 기준 — MsSql 테스트로 동등성 확인.
            migrationBuilder.Sql(@"
CREATE OR ALTER PROCEDURE dbo.usp_BackfillCellTraceSummary
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    BEGIN TRAN;
    DELETE FROM dbo.CellTraceSummary;
    WITH lastStart AS (
        SELECT h.CellId, h.OperationCode, h.Seq, h.EquipmentId, h.TrayId, h.Slot, h.RecipeCode, h.RecipeVersion, h.[At],
               ROW_NUMBER() OVER (PARTITION BY h.CellId, h.OperationCode ORDER BY h.Seq DESC) AS rn
        FROM dbo.CellHistory h
        WHERE h.[Type] = 2 AND h.OperationCode IN (N'FORMATION', N'AGING', N'OCV_IR')
    ),
    runs AS (
        SELECT s.CellId, s.OperationCode, s.EquipmentId, s.TrayId, s.Slot, s.RecipeCode, s.RecipeVersion, s.[At],
               CASE WHEN nx.[Type] = 3 THEN nx.[At] END AS CompletedAt
        FROM lastStart s
        OUTER APPLY (SELECT TOP (1) n.[Type], n.[At] FROM dbo.CellHistory n
                     WHERE n.CellId = s.CellId AND n.Seq > s.Seq
                       AND (n.[Type] = 2 OR (n.[Type] = 3 AND n.OperationCode = s.OperationCode))
                     ORDER BY n.Seq) nx
        WHERE s.rn = 1 AND (nx.[Type] IS NULL OR nx.[Type] = 3)
    ),
    agg AS (
        SELECT CellId, COUNT(*) AS Cnt, MAX(CASE WHEN [Type] = 8 THEN Seq END) AS GradedSeq
        FROM dbo.CellHistory GROUP BY CellId
    )
    INSERT INTO dbo.CellTraceSummary (CellId, WorkOrderNo, Status, Grade, GradingCriteriaVersion, ReworkCount, RegisteredAt,
        FormationEquipmentId, FormationTrayId, FormationSlot, RecipeCode, RecipeVersion, FormationStartedAt, FormationCompletedAt,
        AgingEquipmentId, AgingStartedAt, OcvEquipmentId, OcvCompletedAt, GradedAt, HistoryCount)
    SELECT c.Id, c.WorkOrderNo, c.Status, c.Grade, c.GradingCriteriaVersion, c.ReworkCount, c.CreatedAt,
        f.EquipmentId, f.TrayId, f.Slot, f.RecipeCode, f.RecipeVersion, f.[At], f.CompletedAt,
        a.EquipmentId, a.[At], o.EquipmentId, o.CompletedAt, g.[At], ISNULL(agg.Cnt, 0)
    FROM dbo.Cell c
    LEFT JOIN agg ON agg.CellId = c.Id
    LEFT JOIN runs f ON f.CellId = c.Id AND f.OperationCode = N'FORMATION'
    LEFT JOIN runs a ON a.CellId = c.Id AND a.OperationCode = N'AGING'
    LEFT JOIN runs o ON o.CellId = c.Id AND o.OperationCode = N'OCV_IR'
    LEFT JOIN dbo.CellHistory g ON g.CellId = c.Id AND g.Seq = agg.GradedSeq;
    COMMIT;
END");
            migrationBuilder.Sql("EXEC dbo.usp_BackfillCellTraceSummary;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP PROCEDURE IF EXISTS dbo.usp_BackfillCellTraceSummary;");
            migrationBuilder.DropTable(
                name: "CellTraceSummary");
        }
    }
}
