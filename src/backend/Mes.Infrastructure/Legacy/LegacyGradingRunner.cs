using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Mes.Application.Migration;
using Mes.Domain.Tracking;
using Microsoft.Data.SqlClient;

namespace Mes.Infrastructure.Legacy;

/// <summary>
/// 25단계: 레거시 등급 판정 SP 를 실제로 실행해 결과를 읽는 어댑터(병행 운영 기간 전용, 전환 후 삭제 대상).
/// 운영에서는 '그림자 모드'로 같은 입력을 레거시에도 흘려 결과를 비교하는 자리(docs/MIGRATION.md).
/// 레거시 스키마(db/legacy/legacy_grading.sql)는 호출자가 설치한다.
/// </summary>
public sealed class LegacyGradingRunner
{
    private readonly string _connectionString;

    public LegacyGradingRunner(string connectionString) => _connectionString = connectionString;

    public static IEnumerable<string> Batches(string script) =>
        Regex.Split(script, @"^\s*GO\s*$", RegexOptions.Multiline).Where(b => !string.IsNullOrWhiteSpace(b));

    public async Task InstallAsync(string script, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        foreach (var b in Batches(script))
        {
            await using var cmd = new SqlCommand(b, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using var clear = new SqlCommand("DELETE legacy.TB_CELL; DELETE legacy.TB_CELL_MEAS; DELETE legacy.TB_WO; DELETE legacy.TB_STOCK;", conn);
        await clear.ExecuteNonQueryAsync(ct);
    }

    /// <summary>입력 적재(레거시 형식: KST 문자열 시각) → 트레이마다 SP_GRADE_TRAY → 결과 읽기.</summary>
    public async Task<LegacyGradingResult> RunAsync(IReadOnlyList<GradingCase> cases, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        var t = new DataTable();
        foreach (var col in new[] { "CELL_ID", "TRAY_ID", "WO_NO", "OCV0_DT", "OCV1_DT" }) t.Columns.Add(col, typeof(string));
        foreach (var col in new[] { "CAP", "OCV0", "OCV1", "IR" }) t.Columns.Add(col, typeof(double));
        foreach (var x in cases)
            t.Rows.Add(x.CellId, x.TrayId, x.WorkOrderNo, Kst(x.Ocv0Kst), Kst(x.Ocv1Kst), x.CapacityAh, x.Ocv0V, x.Ocv1V, x.IrMilliOhm);
        using (var bulk = new SqlBulkCopy(conn) { DestinationTableName = "legacy.TB_CELL_MEAS" })
        {
            foreach (DataColumn c in t.Columns) bulk.ColumnMappings.Add(c.ColumnName, c.ColumnName);
            await bulk.WriteToServerAsync(t, ct);
        }
        foreach (var tray in cases.Select(c => c.TrayId).Distinct(StringComparer.Ordinal))
        {
            await using var cmd = new SqlCommand("legacy.SP_GRADE_TRAY", conn) { CommandType = CommandType.StoredProcedure, CommandTimeout = 600 };
            cmd.Parameters.AddWithValue("@TRAY_ID", tray);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var grades = new Dictionary<string, Grade>(StringComparer.Ordinal);
        await using (var cmd = new SqlCommand("SELECT CELL_ID, GRADE FROM legacy.TB_CELL", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                grades[r.GetString(0)] = Enum.Parse<Grade>(r.GetString(1));
        int good = 0, ng = 0, fgC = 0;
        await using (var cmd = new SqlCommand("SELECT ISNULL(SUM(GOOD_QTY),0), ISNULL(SUM(NG_QTY),0), (SELECT ISNULL(SUM(QTY),0) FROM legacy.TB_STOCK WHERE LOC = 'FG-C') FROM legacy.TB_WO", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            (good, ng, fgC) = (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
        }
        return new LegacyGradingResult(grades, new WorkOrderTotals(good, ng), fgC);
    }

    /// <summary>레거시 일보 SP(문자열 날짜 비교) 결과.</summary>
    public async Task<IReadOnlyDictionary<Grade, int>> DailyReportAsync(DateOnly kstDate, CancellationToken ct = default)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand("legacy.SP_GRADE_DAILY_RPT", conn) { CommandType = CommandType.StoredProcedure };
        cmd.Parameters.AddWithValue("@YMD", kstDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        var d = new Dictionary<Grade, int>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) d[Enum.Parse<Grade>(r.GetString(0))] = r.GetInt32(1);
        return d;
    }

    private static string Kst(DateTime local) => local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}

public sealed record LegacyGradingResult(IReadOnlyDictionary<string, Grade> Grades, WorkOrderTotals WorkOrder, int StockFgC);
