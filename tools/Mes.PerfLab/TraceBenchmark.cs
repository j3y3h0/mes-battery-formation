using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Mes.PerfLab;

/// <summary>
/// 24단계 실측: 역추적·대량 이력 조회를 3단계로 비교(MSSQL).
///  S0 이력 테이블에 보조 인덱스 없음(레거시 상태 재현)
///  S1 초기 설계 인덱스(쿼리 그대로)
///  S1+ 실측 후 고친 인덱스(INCLUDE) + 쿼리 개선(sargable 범위, 인덱스 선두 열 조건)
///  S2 셀 추적 요약 테이블(CellTraceSummary)
/// 측정값: 중앙값·p95(ms, 웜 캐시), 논리 읽기(페이지, 캐시와 무관), 결과 행 수·해시(단계 간 결과 동일성 검증).
/// </summary>
public static class TraceBenchmark
{
    private static readonly DateTimeOffset Base = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed record Query(string Id, string Name, string Sql, Func<SqlCommand, Task>? Bind = null);

    public static async Task<List<string>> RunAsync(string connectionString, int days, int runs, string workDir)
    {
        var lines = new List<string>();
        await using (var env = await MesEnv.CreateAsync("mssql", connectionString, workDir))
        {
            var sw = Stopwatch.StartNew();
            await ExecAsync(connectionString, Generate(days, env.WorkOrderNo!), 3600);
            lines.Add($"데이터 생성: {days}일 × 100트레이 × 32셀 = {days * 3200:N0}셀, 이력 {days * 3200 * 12:N0}행 — {sw.Elapsed.TotalSeconds:F1}s");
        }
        await ExecAsync(connectionString, "UPDATE STATISTICS dbo.CellHistory WITH FULLSCAN; UPDATE STATISTICS dbo.Cell WITH FULLSCAN;", 600);

        // 측정 대상 파라미터(데이터 중간 지점)
        var mid = days / 2;
        var cell = CellId(mid, 37, 5);
        var trayAt = Base.AddDays(mid).AddMinutes(37 * 14.4);
        var recallDay = Math.Min(35, Math.Max(0, days - 8));
        var recallFrom = Base.AddDays(recallDay);
        var recallVersion = 1 + (recallDay / 30);
        var day = DateOnly.FromDateTime(Base.AddDays(mid).UtcDateTime);
        var rangeFrom = Base.AddDays(Math.Max(0, days - 30));
        var rangeTo = Base.AddDays(days);

        Func<SqlCommand, Task> P(params (string, object)[] ps) => c =>
        {
            foreach (var (n, v) in ps) c.Parameters.AddWithValue(n, v);
            return Task.CompletedTask;
        };

        var q1History = new Query("Q1", "역추적: 셀 1개 전체 이력 + 같은 화성 트레이 동료",
            """
            SELECT Seq, Type, OperationCode, At, EquipmentId, TrayId, Slot, RecipeCode, RecipeVersion FROM dbo.CellHistory WHERE CellId = @c ORDER BY Seq;
            SELECT CellId FROM dbo.CellHistory WHERE TrayId = @t AND Type = 2 AND OperationCode = N'FORMATION' AND At = @at AND CellId <> @c ORDER BY CellId;
            """, P(("@c", cell), ("@t", TrayId(37 + (mid * 100))), ("@at", trayAt)));
        var q1Summary = q1History with
        {
            Sql = """
            SELECT Seq, Type, OperationCode, At, EquipmentId, TrayId, Slot, RecipeCode, RecipeVersion FROM dbo.CellHistory WHERE CellId = @c ORDER BY Seq;
            SELECT CellId FROM dbo.CellTraceSummary WHERE FormationTrayId = @t AND FormationStartedAt = @at AND CellId <> @c ORDER BY CellId;
            """,
        };
        var q2History = new Query("Q2", "정방향(리콜): 레시피 버전 × CHG-03 × 7일 → 셀 목록",
            "SELECT DISTINCT CellId FROM dbo.CellHistory WHERE Type = 2 AND EquipmentId = N'CHG-03' AND RecipeCode = N'RCP-FORM-P55' AND RecipeVersion = @v AND At >= @f AND At < @to ORDER BY CellId;",
            P(("@f", recallFrom), ("@to", recallFrom.AddDays(7)), ("@v", recallVersion)));
        var q2Summary = q2History with
        {
            Sql = "SELECT CellId FROM dbo.CellTraceSummary WHERE FormationEquipmentId = N'CHG-03' AND RecipeCode = N'RCP-FORM-P55' AND RecipeVersion = @v AND FormationStartedAt >= @f AND FormationStartedAt < @to ORDER BY CellId;",
        };
        var q3History = new Query("Q3", "대량 이력: 최근 30일 충방전기별 등급 분포",
            """
            SELECT h.EquipmentId, c.Grade, COUNT(*) AS N FROM dbo.CellHistory h JOIN dbo.Cell c ON c.Id = h.CellId
            WHERE h.Type = 2 AND h.OperationCode = N'FORMATION' AND h.At >= @f AND h.At < @to
            GROUP BY h.EquipmentId, c.Grade ORDER BY h.EquipmentId, c.Grade;
            """, P(("@f", rangeFrom), ("@to", rangeTo)));
        var q3InList = q3History with
        {
            Name = "대량 이력: 같은 집계, 설비 목록을 선행 조건으로(인덱스 선두 열 활용)",
            Sql = """
            SELECT h.EquipmentId, c.Grade, COUNT(*) AS N FROM dbo.CellHistory h JOIN dbo.Cell c ON c.Id = h.CellId
            WHERE h.EquipmentId IN (N'CHG-01', N'CHG-02', N'CHG-03', N'CHG-04') AND h.Type = 2 AND h.OperationCode = N'FORMATION' AND h.At >= @f AND h.At < @to
            GROUP BY h.EquipmentId, c.Grade ORDER BY h.EquipmentId, c.Grade;
            """,
        };
        var q3Summary = q3History with
        {
            Sql = """
            SELECT FormationEquipmentId, Grade, COUNT(*) AS N FROM dbo.CellTraceSummary
            WHERE FormationEquipmentId IN (N'CHG-01', N'CHG-02', N'CHG-03', N'CHG-04') AND FormationStartedAt >= @f AND FormationStartedAt < @to
            GROUP BY FormationEquipmentId, Grade ORDER BY FormationEquipmentId, Grade;
            """,
        };
        var q4Legacy = new Query("Q4", "일자 조회: CHG-01 이 그날 시작한 셀(레거시식 CONVERT(varchar(10), At, 23) = '날짜')",
            "SELECT CellId, At FROM dbo.CellHistory WHERE CONVERT(varchar(10), At, 23) = @d AND EquipmentId = N'CHG-01' AND Type = 2 ORDER BY CellId;",
            P(("@d", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        var q4Sargable = q4Legacy with
        {
            Name = "일자 조회: 같은 조건을 범위로(At >= @f AND At < @to)",
            Sql = "SELECT CellId, At FROM dbo.CellHistory WHERE At >= @f AND At < @to AND EquipmentId = N'CHG-01' AND Type = 2 ORDER BY CellId;",
            Bind = P(("@f", new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)), ("@to", new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(1))),
        };
        var q5 = new Query("Q5", "트레이 이력: 트레이 1개가 30일 동안 실어 나른 셀(재사용 트레이)",
            "SELECT CellId, OperationCode, At FROM dbo.CellHistory WHERE TrayId = @t AND Type = 2 AND At >= @f AND At < @to ORDER BY At, CellId;",
            P(("@t", TrayId(37)), ("@f", rangeFrom), ("@to", rangeTo)));

        var results = new List<(string Stage, Query Q, Measure M)>();
        var space = new List<string>();

        // S0: 보조 인덱스 제거(레거시 재현). 요약 테이블은 쓰지 않음.
        var legacy = new[] { q1History, q2History, q3History, q4Legacy, q5 };
        await ExecAsync(connectionString, DropHistoryIndexes, 600);
        space.Add("S0 " + await SpaceAsync(connectionString, "CellHistory"));
        foreach (var q in legacy) results.Add(("S0 인덱스 없음", q, await MeasureAsync(connectionString, q, runs)));

        // S1: 17단계 설계 인덱스(초기 마이그레이션 정의), 쿼리는 그대로
        var sw2 = Stopwatch.StartNew();
        await ExecAsync(connectionString, CreateHistoryIndexesV1, 3600);
        lines.Add($"S1 이력 인덱스 4개 생성: {sw2.Elapsed.TotalSeconds:F1}s");
        space.Add("S1 " + await SpaceAsync(connectionString, "CellHistory"));
        foreach (var q in legacy) results.Add(("S1 인덱스(초기 설계)", q, await MeasureAsync(connectionString, q, runs)));

        // S1+: 측정 결과로 고친 인덱스(INCLUDE 로 키 조회 제거, 마이그레이션 CoverCellHistoryIndexes) + 쿼리 개선
        sw2.Restart();
        await ExecAsync(connectionString, CoverHistoryIndexesV2, 3600);
        lines.Add($"S1+ 인덱스 2개 재생성(INCLUDE): {sw2.Elapsed.TotalSeconds:F1}s");
        space.Add("S1+ " + await SpaceAsync(connectionString, "CellHistory"));
        foreach (var q in new[] { q1History, q2History, q3InList, q4Sargable, q5 })
            results.Add(("S1+ 인덱스·쿼리 개선", q, await MeasureAsync(connectionString, q, runs)));

        // S2: 요약 테이블 백필(SP) 후 요약 기반 쿼리
        sw2.Restart();
        await ExecAsync(connectionString, "EXEC dbo.usp_BackfillCellTraceSummary; UPDATE STATISTICS dbo.CellTraceSummary WITH FULLSCAN;", 3600);
        lines.Add($"S2 요약 테이블 백필(usp_BackfillCellTraceSummary, {days * 3200:N0}행): {sw2.Elapsed.TotalSeconds:F1}s");
        space.Add("S2 " + await SpaceAsync(connectionString, "CellTraceSummary"));
        foreach (var q in new[] { q1Summary, q2Summary, q3Summary })
            results.Add(("S2 요약 테이블", q, await MeasureAsync(connectionString, q, runs)));

        lines.Add("");
        lines.Add("| 쿼리 | 단계 | 중앙값 ms | p95 ms | 논리 읽기(페이지) | 결과 행 | 결과 해시 |");
        lines.Add("|---|---|---:|---:|---:|---:|---|");
        foreach (var (stage, q, m) in results.OrderBy(r => r.Q.Id, StringComparer.Ordinal))
            lines.Add($"| {q.Id} {q.Name} | {stage} | {m.MedianMs:F2} | {m.P95Ms:F2} | {m.LogicalReads:N0} | {m.Rows:N0} | {m.Hash} |");
        lines.Add("");
        lines.AddRange(space.Select(s => "- 공간: " + s));

        // 단계 간 결과 동일성(같은 Id 는 같은 해시여야 함)
        foreach (var g in results.GroupBy(r => r.Q.Id))
            if (g.Select(r => r.M.Hash).Distinct().Count() != 1)
                lines.Add($"⚠️ {g.Key} 결과가 단계마다 다름: {string.Join(", ", g.Select(r => $"{r.Stage}={r.M.Hash}"))}");
        return lines;
    }

    private sealed record Measure(double MedianMs, double P95Ms, long LogicalReads, int Rows, string Hash);

    private static async Task<Measure> MeasureAsync(string cs, Query q, int runs)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        long reads = 0;
        conn.InfoMessage += (_, e) =>
        {
            foreach (Match m in Regex.Matches(e.Message, @"logical reads (\d+)"))
                reads += long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        };
        // 1회: 논리 읽기 + 결과 해시
        await ExecOnAsync(conn, "SET STATISTICS IO ON;");
        var (rows, hash) = await RunOnceAsync(conn, q);
        await ExecOnAsync(conn, "SET STATISTICS IO OFF;");
        var ioReads = reads;
        // 웜업 1회 + 측정
        await RunOnceAsync(conn, q);
        var times = new List<double>();
        for (var i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            await RunOnceAsync(conn, q);
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        return new Measure(times[times.Count / 2], times[(int)Math.Ceiling(times.Count * 0.95) - 1], ioReads, rows, hash);
    }

    private static async Task<(int Rows, string Hash)> RunOnceAsync(SqlConnection conn, Query q)
    {
        await using var cmd = new SqlCommand(q.Sql, conn) { CommandTimeout = 600 };
        if (q.Bind is not null) await q.Bind(cmd);
        await using var r = await cmd.ExecuteReaderAsync();
        var sb = new StringBuilder();
        var rows = 0;
        var set = 0;
        do
        {
            while (await r.ReadAsync())
            {
                rows++;
                // Q1 두 번째 결과 집합(동료 목록)·나머지는 값 전체를 해시. 열 이름은 단계마다 달라도 값은 같아야 한다.
                sb.Append(set).Append(':');
                for (var i = 0; i < r.FieldCount; i++)
                    sb.Append(r.IsDBNull(i) ? "∅" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)).Append('|');
                sb.Append('\n');
            }
            set++;
        } while (await r.NextResultAsync());
        return (rows, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..10]);
    }

    private static async Task ExecOnAsync(SqlConnection conn, string sql)
    {
        await using var cmd = new SqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task ExecAsync(string cs, string sql, int timeoutSec)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(sql, conn) { CommandTimeout = timeoutSec };
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<string> SpaceAsync(string cs, string table)
    {
        await using var conn = new SqlConnection(cs);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand("EXEC sp_spaceused @t", conn);
        cmd.Parameters.AddWithValue("@t", "dbo." + table);
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        return $"{table} 행 {r["rows"]}, 데이터 {r["data"]}, 인덱스 {r["index_size"]}";
    }

    private static string CellId(int day, int tray, int slot) => $"C{day:D3}{tray:D3}{slot:D2}";

    /// <summary>트레이 400개를 돌려 쓴다(하루 100개 → 4일마다 재사용).</summary>
    private static string TrayId(int seq) => $"T{(seq % 400) + 1:D4}";

    private const string DropHistoryIndexes = """
        DROP INDEX IF EXISTS IX_CellHistory_CellId_Seq ON dbo.CellHistory;
        DROP INDEX IF EXISTS IX_CellHistory_EquipmentId_At ON dbo.CellHistory;
        DROP INDEX IF EXISTS IX_CellHistory_TrayId_At ON dbo.CellHistory;
        DROP INDEX IF EXISTS IX_CellHistory_RecipeCode_RecipeVersion ON dbo.CellHistory;
        """;

    /// <summary>초기 마이그레이션(InitialCreate)의 정의 그대로.</summary>
    private const string CreateHistoryIndexesV1 = """
        CREATE UNIQUE INDEX IX_CellHistory_CellId_Seq ON dbo.CellHistory (CellId, Seq);
        CREATE INDEX IX_CellHistory_EquipmentId_At ON dbo.CellHistory (EquipmentId, At) INCLUDE (CellId, Type);
        CREATE INDEX IX_CellHistory_TrayId_At ON dbo.CellHistory (TrayId, At);
        CREATE INDEX IX_CellHistory_RecipeCode_RecipeVersion ON dbo.CellHistory (RecipeCode, RecipeVersion);
        """;

    /// <summary>마이그레이션 CoverCellHistoryIndexes 와 같은 정의.</summary>
    private const string CoverHistoryIndexesV2 = """
        DROP INDEX IX_CellHistory_EquipmentId_At ON dbo.CellHistory;
        DROP INDEX IX_CellHistory_TrayId_At ON dbo.CellHistory;
        CREATE INDEX IX_CellHistory_EquipmentId_At ON dbo.CellHistory (EquipmentId, At) INCLUDE (CellId, Type, OperationCode);
        CREATE INDEX IX_CellHistory_TrayId_At ON dbo.CellHistory (TrayId, At) INCLUDE (CellId, Type, OperationCode);
        """;

    /// <summary>
    /// 집합 기반 생성(T-SQL). 하루 100트레이(14.4분 간격), 트레이당 32셀, 셀당 이력 12행(입고 + 5공정 시작/완료 + 등급).
    /// 충방전기 = 트레이 순번 % 4, 레시피 버전 = 30일마다 1 증가, 등급 = 셀 ID 해시(A 93%, B 5%, C 1%, NG 1%).
    /// </summary>
    private static string Generate(int days, string wo) => $"""
        SET NOCOUNT ON;
        DECLARE @base datetimeoffset(7) = '{Base:yyyy-MM-ddTHH:mm:ss}+00:00';
        WITH n AS (SELECT TOP ({days * 100}) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS k FROM sys.all_objects a CROSS JOIN sys.all_objects b),
        s AS (SELECT TOP (32) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS slot FROM sys.all_objects),
        cells AS (
            SELECT k / 100 AS d, k % 100 AS t, k AS seq, slot,
                   CONCAT('C', FORMAT(k / 100, 'D3'), FORMAT(k % 100, 'D3'), FORMAT(slot, 'D2')) AS Id
            FROM n CROSS JOIN s)
        SELECT Id, d, t, seq, slot,
               DATEADD(second, CAST(t * 864 AS int), DATEADD(day, d, @base)) AS FormAt,
               CONCAT('T', FORMAT((seq % 400) + 1, 'D4')) AS TrayId,
               CONCAT('CHG-0', (t % 4) + 1) AS Chg,
               CONCAT('AGR-0', (t % 2) + 1) AS Agr,
               1 + d / 30 AS RecipeVersion,
               CASE WHEN ABS(CHECKSUM(Id)) % 1000 < 930 THEN 1 WHEN ABS(CHECKSUM(Id)) % 1000 < 980 THEN 2
                    WHEN ABS(CHECKSUM(Id)) % 1000 < 990 THEN 3 ELSE 9 END AS Grade
        INTO #c FROM cells;

        INSERT INTO dbo.Cell (Id, ItemCode, WorkOrderNo, RoutingCode, Status, IsOnHold, ReworkCount, Grade, GradingCriteriaVersion, CreatedAt)
        SELECT Id, N'CELL-P55', N'{wo}', N'RT-FORM-STD', CASE WHEN Grade = 9 THEN 4 ELSE 3 END, 0, 0, Grade, N'GC-P55-v1', DATEADD(hour, -1, FormAt) FROM #c;

        INSERT INTO dbo.CellHistory (CellId, Seq, Type, OperationCode, At, EquipmentId, TrayId, Slot, RecipeCode, RecipeVersion, Actor, Detail)
        SELECT c.Id, v.Seq, v.Type, v.Op, DATEADD(minute, v.Min, c.FormAt),
               CASE v.Eq WHEN 'CHG' THEN c.Chg WHEN 'AGR' THEN c.Agr ELSE v.Eq END,
               CASE WHEN v.Seq BETWEEN 2 AND 9 THEN c.TrayId END,
               CASE WHEN v.Seq BETWEEN 2 AND 9 THEN c.slot END,
               CASE WHEN v.Seq = 2 THEN N'RCP-FORM-P55' END,
               CASE WHEN v.Seq = 2 THEN c.RecipeVersion END,
               CASE WHEN v.Seq = 1 THEN N'op.park' END,
               CASE WHEN v.Seq = 12 THEN CONCAT('grade=', c.Grade) END
        FROM #c c CROSS JOIN (VALUES
            (1, 1, N'FORMATION', -60, NULL), (2, 2, N'FORMATION', 0, 'CHG'), (3, 3, N'FORMATION', 360, 'CHG'),
            (4, 2, N'AGING', 390, 'AGR'), (5, 3, N'AGING', 4710, 'AGR'),
            (6, 2, N'DEGAS', 4740, 'DEG-EXT'), (7, 3, N'DEGAS', 4752, 'DEG-EXT'),
            (8, 2, N'OCV_IR', 4800, 'OCV-01'), (9, 3, N'OCV_IR', 4803, 'OCV-01'),
            (10, 2, N'GRADING', 4830, 'GRD-01'), (11, 3, N'GRADING', 4834, 'GRD-01'), (12, 8, N'GRADING', 4834, 'GRD-01')
        ) v(Seq, Type, Op, Min, Eq);
        DROP TABLE #c;
        """;
}
