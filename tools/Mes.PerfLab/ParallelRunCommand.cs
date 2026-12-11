using System.Diagnostics;
using Mes.Application.Migration;
using Mes.Domain.Quality;
using Mes.Equipment.Simulator.Model;
using Mes.Infrastructure.Legacy;
using Microsoft.Data.SqlClient;

namespace Mes.PerfLab;

/// <summary>25단계: 레거시 등급 SP 와 새 도메인 규칙의 Parallel Run 리포트(docs/MIGRATION.md 에 붙이는 값).</summary>
public static class ParallelRunCommand
{
    public static async Task<List<string>> RunAsync(string connectionString, int trays, int seed)
    {
        var lines = new List<string>();
        var b = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "mes_legacy_pr" };
        await using (var master = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString))
        {
            await master.OpenAsync();
            await using var cmd = new SqlCommand("IF DB_ID('mes_legacy_pr') IS NOT NULL BEGIN ALTER DATABASE mes_legacy_pr SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE mes_legacy_pr; END; CREATE DATABASE mes_legacy_pr;", master);
            await cmd.ExecuteNonQueryAsync();
        }
        var runner = new LegacyGradingRunner(b.ConnectionString);
        await runner.InstallAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql", "legacy", "legacy_grading.sql")));
        var cases = new OcvMeasurementSampler(seed).Sample(trays, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero))
            .Select(s => new GradingCase(s.CellId, s.TrayId, "WO-LEGACY", s.CapacityAh, s.Ocv0V, s.Ocv1V, s.IrMilliOhm, s.Ocv0At, s.Ocv1At))
            .ToList();
        var criteria = GradingCriteria.P55V1(DateTimeOffset.MinValue);

        var sw = Stopwatch.StartNew();
        var legacy = await runner.RunAsync(cases);
        var legacySec = sw.Elapsed.TotalSeconds;
        sw.Restart();
        var report = GradingParallelRun.Compare(criteria, cases, legacy.Grades, legacy.WorkOrder, legacy.StockFgC);
        var compareSec = sw.Elapsed.TotalSeconds;

        lines.Add($"입력: 시드 {seed}, 트레이 {trays}개 = {cases.Count:N0}셀 (OcvMeasurementSampler, 프로브 불량 0.3% 가정)");
        lines.Add($"레거시 SP 실행(적재 + SP_GRADE_TRAY × {trays}): {legacySec:F2}s = {cases.Count / legacySec:N0} 셀/s");
        lines.Add($"새 규칙 판정 + 불일치 설명(조합 탐색 포함, 단일 스레드): {compareSec:F3}s");
        lines.Add("");
        lines.Add(report.ToMarkdown());
        lines.Add("설명 안 된 불일치 표본(최대 10):");
        foreach (var m in report.Unexplained.Take(10))
            lines.Add($"- {m.Case} 레거시 {m.Legacy} / 새 {m.New}");
        lines.Add("레거시→새 등급이 바뀐 표본(원인별 2건):");
        foreach (var g in report.Mismatches.GroupBy(m => m.ExplainedBy))
            foreach (var m in g.Take(2))
                lines.Add($"- [{g.Key}] {m.Case.CellId}: 용량 {m.Case.CapacityAh} OCV0 {m.Case.Ocv0V} OCV1 {m.Case.Ocv1V} IR {m.Case.IrMilliOhm} 경과 {m.Case.AgingDays:F3}일(KST {m.Case.Ocv0Kst:MM-dd HH:mm}→{m.Case.Ocv1Kst:MM-dd HH:mm}) → 레거시 {m.Legacy}, 새 {m.New}");
        return lines;
    }
}
