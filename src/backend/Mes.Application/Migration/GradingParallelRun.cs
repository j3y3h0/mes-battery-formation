using System.Globalization;
using System.Text;
using Mes.Domain.Quality;
using Mes.Domain.Tracking;

namespace Mes.Application.Migration;

/// <summary>
/// 25단계 레거시 마이그레이션 도구: 레거시 등급 판정 SP 와 새 도메인 규칙의 병행 운영(Parallel Run) 비교.
/// 전환 기간에만 쓰는 코드다 — 전환 완료(docs/MIGRATION.md 의 종료 조건) 후 삭제 대상.
/// </summary>
[Flags]
public enum LegacyGradingQuirk
{
    None = 0,
    /// <summary>R2: IR 을 '&lt;' 로 비교(경계값이 한 등급 아래로). 새 규칙: '≤'(경계 포함).</summary>
    StrictIrLimit = 1,
    /// <summary>R3: 에이징 일수 = DATEDIFF(day) 정수(날짜 경계 수). 새 규칙: 실제 경과 시간.</summary>
    CalendarDayAging = 2,
    /// <summary>R4: OCV 상한(3.75V) 검사 없음. 새 규칙: 범위 [하한, 상한].</summary>
    NoOcvUpperLimit = 4,
    /// <summary>R5: K 를 반올림 없이 float 비교(1.0000000000000002 &gt; 1.0). 새 규칙: 분해능 0.001 반올림.</summary>
    UnroundedK = 8,
}

/// <summary>병행 비교 입력 1건. 레거시 테이블은 KST 문자열 시각을 쓰므로 KST 로컬 시각도 함께 둔다.</summary>
public sealed record GradingCase(string CellId, string TrayId, string WorkOrderNo, double CapacityAh, double Ocv0V, double Ocv1V,
    double IrMilliOhm, DateTimeOffset Ocv0At, DateTimeOffset Ocv1At)
{
    public static readonly TimeSpan Kst = TimeSpan.FromHours(9);
    public DateTime Ocv0Kst => Ocv0At.ToOffset(Kst).DateTime;
    public DateTime Ocv1Kst => Ocv1At.ToOffset(Kst).DateTime;
    public double AgingDays => (Ocv1At - Ocv0At).TotalDays;
}

public static class GradingEmulator
{
    /// <summary>
    /// 새 도메인 규칙(GradingCriteria.Classify)을 레거시 차이(quirk)를 켜고 끌 수 있게 다시 쓴 것.
    /// quirk 없음 = 도메인과 같음(속성 테스트), 모든 quirk = 레거시 SP 와 같음(MsSql 특성화 테스트).
    /// </summary>
    public static Grade Classify(GradingCriteria c, GradingCase x, LegacyGradingQuirk q)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(x);
        if (x.Ocv1V < c.MinOcvV || (!q.HasFlag(LegacyGradingQuirk.NoOcvUpperLimit) && x.Ocv1V > c.MaxOcvV)) return Grade.NG;
        var days = q.HasFlag(LegacyGradingQuirk.CalendarDayAging)
            ? Math.Max(1, (x.Ocv1Kst.Date - x.Ocv0Kst.Date).Days)
            : x.AgingDays;
        var kRaw = (x.Ocv0V - x.Ocv1V) * 1000.0 / days;
        var k = q.HasFlag(LegacyGradingQuirk.UnroundedK) ? kRaw : Math.Round(kRaw, 3, MidpointRounding.AwayFromZero);
        foreach (var b in c.Bands)
        {
            var irOk = q.HasFlag(LegacyGradingQuirk.StrictIrLimit) ? x.IrMilliOhm < b.MaxIrMilliOhm : x.IrMilliOhm <= b.MaxIrMilliOhm;
            if (x.CapacityAh >= b.MinCapacityAh && irOk && k <= b.MaxSelfDischarge) return b.Grade;
        }
        return Grade.NG;
    }

    /// <summary>새 시스템 판정 = 도메인 그대로(에뮬레이터가 아니라 운영 코드 경로).</summary>
    public static Grade ClassifyNew(GradingCriteria c, GradingCase x) =>
        c.Classify(new CellMeasurement(x.CapacityAh, x.Ocv0V, x.Ocv1V, x.IrMilliOhm, x.AgingDays)).Grade;
}

public sealed record GradingMismatch(GradingCase Case, Grade Legacy, Grade New, LegacyGradingQuirk? ExplainedBy);

public sealed record WorkOrderTotals(int Good, int Defect);

public sealed record ParallelRunReport(
    int Total, int Matched, IReadOnlyList<GradingMismatch> Mismatches,
    IReadOnlyDictionary<Grade, int> LegacyGrades, IReadOnlyDictionary<Grade, int> NewGrades,
    WorkOrderTotals LegacyWorkOrder, WorkOrderTotals NewWorkOrder, int LegacyStockFgC)
{
    public IEnumerable<GradingMismatch> Unexplained => Mismatches.Where(m => m.ExplainedBy is null);

    public string ToMarkdown()
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(inv, $"| 항목 | 값 |");
        sb.AppendLine("|---|---:|");
        sb.AppendLine(inv, $"| 비교 셀 | {Total:N0} |");
        sb.AppendLine(inv, $"| 등급 일치 | {Matched:N0} ({100.0 * Matched / Math.Max(1, Total):F2}%) |");
        sb.AppendLine(inv, $"| 등급 불일치 | {Mismatches.Count:N0} |");
        sb.AppendLine(inv, $"| └ 알려진 차이로 설명됨 | {Mismatches.Count(m => m.ExplainedBy is not null):N0} |");
        sb.AppendLine(inv, $"| └ **설명 안 됨(전환 차단)** | **{Unexplained.Count():N0}** |");
        sb.AppendLine();
        sb.AppendLine("| 불일치 원인(최소 설명 조합) | 셀 수 | 레거시 → 새 등급(건수) |");
        sb.AppendLine("|---|---:|---|");
        foreach (var g in Mismatches.GroupBy(m => m.ExplainedBy?.ToString() ?? "설명 안 됨").OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var moves = string.Join(", ", g.GroupBy(m => $"{m.Legacy}→{m.New}").OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} {x.Count()}"));
            sb.AppendLine(inv, $"| {g.Key} | {g.Count():N0} | {moves} |");
        }
        sb.AppendLine();
        sb.AppendLine("| 등급 | 레거시 | 새 시스템 |");
        sb.AppendLine("|---|---:|---:|");
        foreach (var gr in new[] { Grade.A, Grade.B, Grade.C, Grade.NG })
            sb.AppendLine(inv, $"| {gr} | {LegacyGrades.GetValueOrDefault(gr):N0} | {NewGrades.GetValueOrDefault(gr):N0} |");
        sb.AppendLine();
        sb.AppendLine("| 작업지시 실적 | 양품 | 불량 |");
        sb.AppendLine("|---|---:|---:|");
        sb.AppendLine(inv, $"| 레거시 TB_WO | {LegacyWorkOrder.Good:N0} | {LegacyWorkOrder.Defect:N0} |");
        sb.AppendLine(inv, $"| 새 시스템 | {NewWorkOrder.Good:N0} | {NewWorkOrder.Defect:N0} |");
        sb.AppendLine(inv, $"| (레거시 재고 FG-C 입고 수량) | {LegacyStockFgC:N0} | — |");
        return sb.ToString();
    }
}

public static class GradingParallelRun
{
    private static readonly LegacyGradingQuirk[] Subsets = Enumerable.Range(1, 15)
        .Select(i => (LegacyGradingQuirk)i)
        .OrderBy(q => System.Numerics.BitOperations.PopCount((uint)q))
        .ThenBy(q => (int)q)
        .ToArray();

    /// <summary>
    /// 비교 + 설명: 불일치마다 '새 규칙에 어떤 레거시 차이를 켜야 레거시 결과가 재현되는가'의 최소 조합을 찾는다.
    /// 어느 조합으로도 재현이 안 되면 '설명 안 됨' — 모르는 규칙이 레거시에 있다는 뜻이라 전환을 멈춘다.
    /// </summary>
    public static ParallelRunReport Compare(GradingCriteria criteria, IReadOnlyList<GradingCase> cases,
        IReadOnlyDictionary<string, Grade> legacy, WorkOrderTotals legacyWorkOrder, int legacyStockFgC)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(legacy);
        var mismatches = new List<GradingMismatch>();
        var newGrades = new Dictionary<Grade, int>();
        var legacyGrades = new Dictionary<Grade, int>();
        var matched = 0;
        foreach (var x in cases)
        {
            var n = GradingEmulator.ClassifyNew(criteria, x);
            var l = legacy[x.CellId];
            newGrades[n] = newGrades.GetValueOrDefault(n) + 1;
            legacyGrades[l] = legacyGrades.GetValueOrDefault(l) + 1;
            if (n == l)
            {
                matched++;
                continue;
            }
            LegacyGradingQuirk? why = null;
            foreach (var q in Subsets)
            {
                if (GradingEmulator.Classify(criteria, x, q) == l)
                {
                    why = q;
                    break;
                }
            }
            mismatches.Add(new GradingMismatch(x, l, n, why));
        }
        var newWo = new WorkOrderTotals(cases.Count - newGrades.GetValueOrDefault(Grade.NG), newGrades.GetValueOrDefault(Grade.NG));
        return new ParallelRunReport(cases.Count, matched, mismatches, legacyGrades, newGrades, legacyWorkOrder, newWo, legacyStockFgC);
    }
}
