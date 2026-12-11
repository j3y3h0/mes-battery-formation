using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mes.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// 일별 생산 요약 저장 프로시저(23단계). 규칙은 LinqDailySummaryBuilder 와 같다(생산일 = KST 08:00 시작, 비가동은 창으로 자르고 열린 건 @AsOf 까지).
    /// 동등성은 Mes.Infrastructure.Tests(Category=MsSql)에서 검증.
    /// </summary>
    public partial class AddDailySummaryProcedure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
CREATE OR ALTER PROCEDURE dbo.usp_BuildDailyProductionSummary
    @Day  date,
    @AsOf datetimeoffset
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    DECLARE @ws datetimeoffset = DATEADD(hour, -1, CAST(@Day AS datetimeoffset));
    DECLARE @we datetimeoffset = DATEADD(day, 1, @ws);

    BEGIN TRAN;
    DELETE FROM dbo.DailyProductionSummary WHERE [Day] = @Day;

    WITH counts AS (
        SELECT EquipmentId, SUM(Total) AS Cycles, SUM(Good) AS Good
        FROM dbo.ProductionCount
        WHERE [At] >= @ws AND [At] < @we
        GROUP BY EquipmentId
    ),
    downs AS (
        SELECT d.EquipmentId,
               d.ReasonCode,
               CASE WHEN x.e > x.s THEN CAST(DATEDIFF_BIG(millisecond, x.s, x.e) / 1000 AS int) ELSE 0 END AS Sec
        FROM dbo.DowntimeEvent d
        CROSS APPLY (SELECT
            CASE WHEN d.StartedAt > @ws THEN d.StartedAt ELSE @ws END AS s,
            CASE WHEN ISNULL(d.EndedAt, @AsOf) < @we THEN ISNULL(d.EndedAt, @AsOf) ELSE @we END AS e) x
        WHERE d.StartedAt < @we AND (d.EndedAt IS NULL OR d.EndedAt > @ws)
    ),
    dagg AS (
        SELECT EquipmentId, COUNT(*) AS Events, SUM(Sec) AS Sec,
               SUM(CASE WHEN ReasonCode IS NULL THEN Sec ELSE 0 END) AS NoReasonSec
        FROM downs GROUP BY EquipmentId
    ),
    eq AS (SELECT EquipmentId FROM counts UNION SELECT EquipmentId FROM dagg)
    INSERT INTO dbo.DailyProductionSummary ([Day], EquipmentId, Cycles, GoodCycles, DowntimeEvents, DowntimeSeconds, NoReasonDowntimeSeconds, BuiltAt)
    SELECT @Day, eq.EquipmentId, ISNULL(c.Cycles, 0), ISNULL(c.Good, 0), ISNULL(a.Events, 0), ISNULL(a.Sec, 0), ISNULL(a.NoReasonSec, 0), @AsOf
    FROM eq
    LEFT JOIN counts c ON c.EquipmentId = eq.EquipmentId
    LEFT JOIN dagg a ON a.EquipmentId = eq.EquipmentId;
    COMMIT;
END");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP PROCEDURE IF EXISTS dbo.usp_BuildDailyProductionSummary;");
        }
    }
}
