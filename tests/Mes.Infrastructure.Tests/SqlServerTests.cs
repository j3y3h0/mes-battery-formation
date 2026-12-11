using Mes.Application.Measurements;
using Mes.Application.Persistence;
using Mes.Application.Reporting;
using Mes.Contracts;
using Mes.Domain.Downtime;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Infrastructure.Measurements;
using Mes.Infrastructure.Persistence;
using Mes.Infrastructure.Seed;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Mes.Infrastructure.Tests;

/// <summary>
/// 23단계: MSSQL 실제 엔진 검증(Category=MsSql). SQLite 단위 테스트가 못 잡는 것들:
/// 마이그레이션 적용, RowVersion 동시성, 저장 프로시저, SqlBulkCopy, datetimeoffset·TimeSpan 매핑, 파티션 SWITCH.
/// </summary>
[Trait("Category", "MsSql")]
public class SqlServerTests
{
    [MsSqlFact]
    public async Task 마이그레이션을_적용하면_대기중인_마이그레이션이_없고_SP가_생긴다()
    {
        using var f = MsSql.NewFixture("mig");
        await using var db = f.NewDb();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var sp = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.procedures WHERE name = 'usp_BuildDailyProductionSummary'").SingleAsync();
        Assert.Equal(1, sp);
        Assert.Equal(9, await db.Equipment.CountAsync()); // 시드
    }

    [MsSqlFact]
    public async Task 같은_비가동에_두_사람이_동시에_사유를_넣으면_뒤의_저장은_동시성_예외()
    {
        using var f = MsSql.NewFixture("rv");
        var id = new Guid(7, 0, 0, new byte[8]);
        await using (var db = f.NewDb())
        {
            db.DowntimeEvents.Add(new DowntimeEvent(id, "CHG-01", EquipmentState.Alarm, MesFixture.Start, DowntimePolicy.Default));
            await db.SaveChangesAsync();
        }
        await using var a = f.NewDb();
        await using var b = f.NewDb();
        var da = await a.DowntimeEvents.SingleAsync(d => d.Id == id);
        var dbb = await b.DowntimeEvents.SingleAsync(d => d.Id == id);
        da.RecordReason(await a.ReasonCodes.SingleAsync(r => r.Code == "DT-EQ-01"), "op.park", MesFixture.Start.AddMinutes(3));
        dbb.RecordReason(await b.ReasonCodes.SingleAsync(r => r.Code == "DT-EQ-02"), "op.kim", MesFixture.Start.AddMinutes(4));
        await a.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
        await using var check = f.NewDb();
        Assert.Equal("DT-EQ-01", (await check.DowntimeEvents.SingleAsync(d => d.Id == id)).ReasonCode);
    }

    [MsSqlFact]
    public async Task 일별요약_저장프로시저는_LINQ_기준구현과_같은_결과를_낸다()
    {
        using var f = MsSql.NewFixture("sum");
        await using (var db = f.NewDb()) await SummaryScenario.InsertAsync(db);

        string linq, sp;
        await using (var db = f.NewDb()) linq = SummaryScenario.Format(await new LinqDailySummaryBuilder(db).BuildAsync(SummaryScenario.Day, SummaryScenario.AsOf));
        await using (var db = f.NewDb()) sp = SummaryScenario.Format(await new SqlServerDailySummaryBuilder(db).BuildAsync(SummaryScenario.Day, SummaryScenario.AsOf));
        Assert.Equal(linq, sp);
        Assert.Equal(SummaryTests.Expected, sp);

        // 다시 만들어도 교체(멱등)
        await using (var db = f.NewDb()) await new SqlServerDailySummaryBuilder(db).BuildAsync(SummaryScenario.Day, SummaryScenario.AsOf);
        await using (var db = f.NewDb()) Assert.Equal(5, await db.DailyProductionSummaries.CountAsync());
    }

    [MsSqlFact]
    public async Task SqlBulk_측정쓰기는_EF와_같은_결과를_저장하고_중복배치를_무시한다()
    {
        using var f = MsSql.NewFixture("bulk");
        var wo = await f.ReleasedErpOrderAsync();
        var cells = MesFixture.CellIds("CF1261201");
        await f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, cells));
        var batch = new MeasurementBatchDto("f#1", "CHG-01", "T0001", Enumerable.Range(1, 32).SelectMany(s => Enumerable.Range(0, 100)
            .Select(i => new MeasurementPointDto(s, MesFixture.Start.AddSeconds(i * 10), 3f + (i * 0.005f), 11f, 25f, i * 0.1f))).ToList());

        await using (var db = f.NewDb())
        {
            var r = await new MeasurementIngestService(db, f.Clock, new SqlBulkMeasurementWriter()).IngestAsync(batch);
            Assert.Equal((EventHandleOutcome.Processed, 3200), (r.Outcome, r.Stored));
        }
        await using (var db = f.NewDb())
            Assert.Equal(EventHandleOutcome.Duplicate, (await new MeasurementIngestService(db, f.Clock, new SqlBulkMeasurementWriter()).IngestAsync(batch)).Outcome);
        await using var check = f.NewDb();
        Assert.Equal(3200, await check.MeasurementPoints.CountAsync());
        var s1 = await check.CellMeasurements.SingleAsync(m => m.CellId == cells[0]);
        Assert.Equal(100, s1.PointCount);
        Assert.Equal(MesFixture.Start.AddSeconds(990), await check.MeasurementPoints.Where(p => p.CellId == cells[0]).MaxAsync(p => p.At));
    }

    [MsSqlFact]
    public async Task 하루를_넘는_TimeSpan도_저장된다_회귀()
    {
        // 22단계 실측 중 발견: time 형식은 24h 미만만 → 에이징 72h 레시피 저장 실패. ticks(bigint) 로 매핑.
        using var f = MsSql.NewFixture("ts");
        await using var db = f.NewDb();
        var agr = await db.Equipment.AsNoTracking().SingleAsync(e => e.Id == "AGR-01");
        Assert.Equal(TimeSpan.FromHours(72), agr.IdealCycleTime);
    }

    [MsSqlFact]
    public async Task 트레이가_ERP지시부터_충방전까지_흐르고_실적이_집계된다()
    {
        using var f = MsSql.NewFixture("e2e");
        var wo = await f.ReleasedErpOrderAsync();
        await f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, MesFixture.CellIds("CF1261201")));
        var permit = await f.Events().StartPermitAsync(new StartPermitRequest("CHG-01", "T0001", FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()));
        Assert.True(permit.Allowed);
        await f.Events().HandleAsync(f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Alarm, alarm: "CHG_OVERTEMP"));
        f.Clock.Advance(TimeSpan.FromMinutes(20));
        await f.Events().HandleAsync(f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Running));
        f.Clock.Advance(TimeSpan.FromHours(6));
        var r = await f.Events().HandleAsync(f.Evt("CHG-01", EquipmentEventType.CycleCompleted, tray: "T0001", cycle: 1,
            cells: Enumerable.Range(1, 32).Select(i => new CellValues(i, new Dictionary<string, double> { ["CapacityAh"] = i == 1 ? 52.0 : 55.6, ["Ocv0V"] = 3.7 })).ToList()));
        Assert.Equal(EventHandleOutcome.Processed, r.Outcome);

        await using var db = f.NewDb();
        var rows = await new SqlServerDailySummaryBuilder(db).BuildAsync(ProductionDay.Of(MesFixture.Start), f.Clock.UtcNow);
        var chg = rows.Single(x => x.EquipmentId == "CHG-01");
        Assert.Equal((1, 1, 1, 1200), (chg.Cycles, chg.GoodCycles, chg.DowntimeEvents, chg.DowntimeSeconds));
        Assert.Equal(1200, chg.NoReasonDowntimeSeconds);
    }

    [MsSqlFact]
    public async Task 파티션_SWITCH_OUT은_그달만_비우고_다른달과_인덱스_조회는_그대로다()
    {
        using var f = MsSql.NewFixture("part");
        await using var db = f.NewDb();
        foreach (var batch in SqlBatches("measurement_partitioning.sql")) await db.Database.ExecuteSqlRawAsync(batch);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.usp_MeasurementPartition_Setup @FromMonth = '2026-09-01', @Months = 4");
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.usp_MeasurementPartition_Setup @FromMonth = '2026-09-01', @Months = 4"); // 멱등
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.usp_MeasurementPartition_SplitMonth @Month = '2027-01-01'");

        var sep = new DateTimeOffset(2026, 9, 15, 0, 0, 0, TimeSpan.Zero);
        var nov = new DateTimeOffset(2026, 11, 30, 23, 59, 59, TimeSpan.Zero);
        var kstNov = new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.FromHours(9)); // UTC 11-30 23:30 → 11월 파티션
        db.MeasurementPoints.AddRange(
            Enumerable.Range(0, 500).Select(i => new MeasurementPoint { CellId = "C1", EquipmentId = "CHG-01", At = sep.AddMinutes(i), VoltageV = 3 })
            .Concat(Enumerable.Range(0, 300).Select(i => new MeasurementPoint { CellId = "C1", EquipmentId = "CHG-01", At = nov.AddSeconds(-i), VoltageV = 4 }))
            .Append(new MeasurementPoint { CellId = "C2", EquipmentId = "CHG-01", At = kstNov, VoltageV = 4 }));
        await db.SaveChangesAsync();
        Assert.Equal(2, await Partitions(db)); // 9월, 11월(KST 12-01 08:30 도 UTC 로는 11월)
        Assert.Equal(6, await PartitionCount(db)); // 경계 5개(9~12월 + 1월 SPLIT) → 파티션 6개

        var moved = new SqlParameter("@m", System.Data.SqlDbType.BigInt) { Direction = System.Data.ParameterDirection.Output };
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.usp_MeasurementPartition_SwitchOut @Month = '2026-09-01', @Truncate = 1, @Moved = @m OUTPUT", moved);
        Assert.Equal(500L, (long)moved.Value);
        Assert.Equal(301, await db.MeasurementPoints.CountAsync());
        Assert.Equal(5, await PartitionCount(db)); // 9월 경계 MERGE
        Assert.Equal(1, await db.MeasurementPoints.CountAsync(p => p.CellId == "C2" && p.At < new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));
    }

    [MsSqlFact]
    public async Task 추적요약_백필SP는_쓰기시점_C샵_투영과_같은_결과를_낸다()
    {
        using var f = MsSql.NewFixture("trace");
        var wo = await f.ReleasedErpOrderAsync();
        var a = MesFixture.CellIds("CF1261201");
        var b = MesFixture.CellIds("CF1261202");
        await f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, a));
        await f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0002", wo, b));
        await f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0003", wo, MesFixture.CellIds("CF1261203", 4))); // 입고만
        await TrayFlow.RunToOcvAsync(f, "T0001", "CHG-02", "AGR-01");
        await TrayFlow.Step(f, t => t.GradeTrayAsync("T0001", "GRD-01"));
        await TrayFlow.RunToOcvAsync(f, "T0002", "CHG-03", "AGR-02");
        await TrayFlow.Step(f, t => t.ReworkAsync(b[0], OperationCodes.Formation));
        await TrayFlow.Step(f, t => t.StartOperationAsync("T0002", OperationCodes.Formation, "CHG-04", FactorySeed.FormationRecipe, 1)); // 열린 재화성

        static string Dump(IEnumerable<CellTraceSummary> rows) => string.Join("\n", rows.OrderBy(r => r.CellId, StringComparer.Ordinal)
            .Select(r => System.Text.Json.JsonSerializer.Serialize(r)));
        string projected;
        await using (var db = f.NewDb()) projected = Dump(await db.CellTraceSummaries.AsNoTracking().ToListAsync());
        await using (var db = f.NewDb()) await db.Database.ExecuteSqlRawAsync("EXEC dbo.usp_BackfillCellTraceSummary");
        await using (var db = f.NewDb())
        {
            var rows = await db.CellTraceSummaries.AsNoTracking().ToListAsync();
            Assert.Equal(68, rows.Count);
            Assert.Equal(projected, Dump(rows));
        }
    }

    private static Task<int> Partitions(MesDbContext db) => db.Database.SqlQueryRaw<int>(
        "SELECT COUNT(*) AS Value FROM sys.partitions p WHERE p.object_id = OBJECT_ID('dbo.MeasurementPoint') AND p.index_id = 1 AND p.rows > 0").SingleAsync();

    private static Task<int> PartitionCount(MesDbContext db) => db.Database.SqlQueryRaw<int>(
        "SELECT COUNT(*) AS Value FROM sys.partitions p WHERE p.object_id = OBJECT_ID('dbo.MeasurementPoint') AND p.index_id = 1").SingleAsync();

    internal static IEnumerable<string> SqlBatches(string file)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sql", file));
        return System.Text.RegularExpressions.Regex.Split(text, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Where(b => !string.IsNullOrWhiteSpace(b));
    }
}
