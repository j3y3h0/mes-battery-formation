using Mes.Application.Migration;
using Mes.Domain.Quality;
using Mes.Domain.Tracking;
using Mes.Equipment.Simulator.Model;
using Mes.Infrastructure.Legacy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Mes.Infrastructure.Tests;

/// <summary>
/// 25단계: 레거시 SP 를 실제 MSSQL 에서 실행.
///  ① 특성화(characterization): 레거시 결과 = 에뮬레이터(모든 quirk) — 레거시 규칙을 '빠짐없이' 이해했다는 증거
///  ② Parallel Run: 같은 입력을 레거시·새 도메인에 넣고, 모든 불일치가 문서화된 차이로 설명되는지(설명 안 됨 = 0)
/// </summary>
[Trait("Category", "MsSql")]
public class LegacyMigrationTests
{
    private static readonly GradingCriteria Criteria = GradingCriteria.P55V1(DateTimeOffset.MinValue);
    private const LegacyGradingQuirk All = LegacyGradingQuirk.StrictIrLimit | LegacyGradingQuirk.CalendarDayAging | LegacyGradingQuirk.NoOcvUpperLimit | LegacyGradingQuirk.UnroundedK;

    public static IReadOnlyList<GradingCase> Cases(int trays, int seed = 25) =>
        new OcvMeasurementSampler(seed).Sample(trays, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero))
            .Select(s => new GradingCase(s.CellId, s.TrayId, "WO-LEGACY", s.CapacityAh, s.Ocv0V, s.Ocv1V, s.IrMilliOhm, s.Ocv0At, s.Ocv1At))
            .ToList();

    private static async Task<(LegacyGradingRunner Runner, MesFixture Fixture)> LegacyDbAsync(string tag)
    {
        var f = MsSql.NewFixture(tag);
        await using var db = f.NewDb();
        var runner = new LegacyGradingRunner(new SqlConnectionStringBuilder(MsSql.BaseConnection) { InitialCatalog = db.Database.GetDbConnection().Database }.ConnectionString);
        await runner.InstallAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql", "legacy", "legacy_grading.sql")));
        return (runner, f);
    }

    [MsSqlFact]
    public async Task 특성화_레거시SP의_모든_판정은_알려진_차이를_모두_켠_에뮬레이터와_같다()
    {
        var (runner, f) = await LegacyDbAsync("lgc");
        using var _ = f;
        var cases = Cases(60).ToList();
        // 경계값 손 사례(분포에서 드물게 나오는 것을 확실히 포함)
        var t0 = new DateTimeOffset(2026, 11, 30, 15, 30, 0, TimeSpan.Zero);
        cases.AddRange(new[]
        {
            new GradingCase("EDGE-IR", "TX", "WO-LEGACY", 55.6, 3.6900, 3.6885, 1.000, t0, t0.AddHours(72)),
            new GradingCase("EDGE-K", "TX", "WO-LEGACY", 55.6, 3.6900, 3.6870, 0.90, t0.AddHours(1), t0.AddHours(73)),
            new GradingCase("EDGE-DAY", "TX", "WO-LEGACY", 55.6, 3.6900, 3.6868, 0.90, t0, t0.AddHours(79)),
            new GradingCase("EDGE-OCVHI", "TX", "WO-LEGACY", 55.6, 3.6900, 4.1500, 0.90, t0, t0.AddHours(72)),
            new GradingCase("EDGE-OCVLO", "TX", "WO-LEGACY", 55.6, 3.6900, 3.5999, 0.90, t0, t0.AddHours(72)),
            new GradingCase("EDGE-CAP", "TX", "WO-LEGACY", 53.0, 3.6900, 3.6885, 1.50, t0, t0.AddHours(72)),
        });
        var legacy = await runner.RunAsync(cases);

        Assert.All(cases, x => Assert.True(GradingEmulator.Classify(Criteria, x, All) == legacy.Grades[x.CellId], $"{x.CellId}: 레거시 {legacy.Grades[x.CellId]} / 에뮬레이터 {GradingEmulator.Classify(Criteria, x, All)}"));
        // R6: 실적은 A·B 만 양품, 재고는 C 를 FG-C 로 입고 → 같은 셀이 실적에선 불량, 재고에선 완제품
        var c = legacy.Grades.Values.Count(g => g == Grade.C);
        Assert.Equal(legacy.Grades.Values.Count(g => g is Grade.A or Grade.B), legacy.WorkOrder.Good);
        Assert.Equal(c + legacy.Grades.Values.Count(g => g == Grade.NG), legacy.WorkOrder.Defect);
        Assert.Equal(c, legacy.StockFgC);
        Assert.Equal((Grade.B, Grade.A), (legacy.Grades["EDGE-IR"], legacy.Grades["EDGE-OCVHI"]));
    }

    [MsSqlFact]
    public async Task ParallelRun_모든_불일치는_문서화된_차이로_설명된다()
    {
        var (runner, f) = await LegacyDbAsync("lpr");
        using var _ = f;
        var cases = Cases(100);
        var legacy = await runner.RunAsync(cases);
        var report = GradingParallelRun.Compare(Criteria, cases, legacy.Grades, legacy.WorkOrder, legacy.StockFgC);
        Assert.Empty(report.Unexplained);
        Assert.True(report.Matched > report.Total * 0.9, report.ToMarkdown());
        Assert.NotEmpty(report.Mismatches); // 차이가 실제로 존재(입력이 경계를 충분히 건드림)
        Assert.True(report.NewWorkOrder.Good > report.LegacyWorkOrder.Good); // C 를 양품으로 집계(R6)
    }

    [MsSqlFact]
    public async Task 레거시_일보는_달력날짜_기준이라_생산일_08시_경계와_다르다()
    {
        var (runner, f) = await LegacyDbAsync("lrpt");
        using var _ = f;
        // KST 12-03 07:30 에 등급 판정(= 생산일 12-02 야간조) / KST 12-03 09:00 (= 생산일 12-03)
        var night = new DateTimeOffset(2026, 12, 2, 22, 30, 0, TimeSpan.Zero);
        var day = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        await runner.RunAsync(new[]
        {
            new GradingCase("N1", "T1", "WO", 55.6, 3.69, 3.6885, 0.9, night.AddHours(-72), night),
            new GradingCase("D1", "T1", "WO", 55.6, 3.69, 3.6885, 0.9, day.AddHours(-72), day),
        });
        var rpt = await runner.DailyReportAsync(new DateOnly(2026, 12, 3));
        Assert.Equal(2, rpt[Grade.A]); // 레거시: 둘 다 12-03
        Assert.Equal((new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 3)),
            (Mes.Application.Reporting.ProductionDay.Of(night), Mes.Application.Reporting.ProductionDay.Of(day))); // 새 규칙: 다른 생산일
    }
}
