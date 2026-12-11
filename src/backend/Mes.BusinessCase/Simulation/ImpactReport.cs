using System.Globalization;
using System.Text;

namespace Mes.BusinessCase.Simulation;

/// <summary>전/후 시뮬레이션 결과 → 마크다운 표(docs/business/RESULTS.md 에 붙여 넣는 원본).</summary>
public static class ImpactReport
{
    private sealed record Row(string Kpi, string Unit, Func<ModeKpis, double> Get, string Format, string Target, string Basis);

    private static readonly Row[] Rows =
    {
        new("비가동 사유 기록률", "%", k => k.DowntimeRecordedRate * 100, "0.0", "AS-02: 55 → 95", "AS-IS 가정(교대 끝 기억 기록) / TO-BE: DowntimeTracker 가 모든 정지를 열고 사유 요청 + 응답 확률 가정"),
        new("기한(30분) 안 사유 기록률", "%", k => k.DowntimeOnTimeRate * 100, "0.0", "—", "TO-BE 만 해당(AS-IS 는 기한 개념 없음)"),
        new("미분류 손실 비율(OEE 신뢰도)", "%", k => k.UnclassifiedLossRatio * 100, "0.0", "AS-02: 45 → ≤ 5", "실제 비가동 시간 중 원인 사유가 없는(미기록·'기타') 비율"),
        new("가용률 보고 오차(보고 − 실제)", "%p", k => (k.AvailabilityReported - k.AvailabilityTrue) * 100, "+0.0;-0.0;0.0", "—", "충방전기 4대 평균, OeeCalculator(14단계)로 같은 생산 카운트에 기록된 비가동만 넣어 계산"),
        new("OEE 보고값(실제값)", "%", k => k.OeeReported * 100, "0.0", "—", "총 OEE 는 기록과 무관(양품×이상 사이클÷계획 시간) — 틀리는 건 손실의 분해"),
        new("레시피 오설정 발견 시간(주입 2건 평균)", "h", k => k.RecipeDetectHoursAvg, "0.0", "AS-05: 60 → 0", "AS-IS: 첫 트레이가 OCV(약 79h) 후 다음 09:00 일보 / TO-BE: RecipeInterlock(10단계)이 첫 시작에서 거부"),
        new("레시피 오설정 영향 셀(합계)", "셀", k => k.RecipeAffectedCells, "#,0", "AS-05: 2,000/회 → 0", "발견까지 그 충방전기에 투입된 트레이 × 32"),
        new("IR 드리프트 발견 시간(주입 3건 평균)", "h", k => k.DriftDetectHoursAvg, "0.0", "AS-06: 36 → ≤ 1", "AS-IS: 일보 NG 율 > 2% / TO-BE: SpcMonitor(15단계) X̄-R + Western Electric. 기간 내 미발견은 기간 끝까지로 계산(하한)"),
        new("IR 드리프트 영향 셀(합계)", "셀", k => k.DriftAffectedCells, "#,0", "—", "드리프트 중 측정된 셀(조치 1h 포함)"),
        new("IR 드리프트 기간 내 미발견", "건", k => k.DriftUndetected, "0", "—", ""),
        new("품질 오경보(드리프트 없는데 신호)", "건", k => k.QualityFalseAlarms, "0", "—", "SPC 의 비용: 조사 공수"),
        new("시스템만으로 역추적 가능한 클레임", "%", k => k.TraceableBySystemRatio * 100, "0", "AS-04", "AS-IS: 트레이 재투입 시 셀 매핑 덮어씀 / TO-BE: 셀 이력 append-only(9단계)"),
        new("클레임 1건 역추적 소요", "분", k => k.TraceMinutesAvg, "0.0", "AS-04: 180 → 수 초(조회)", "AS-IS 가정(30분/180분) / TO-BE: 조회 0.8 ms(24단계 실측) + 확인 5분 가정"),
        new("재고 차이 키(07:30 확인, 일 평균)", "건/일", k => k.InventoryMismatchPerDay, "0.00", "AS-07: 4 → 0", "AS-IS: 06:00 배치·무재시도·월말 정정 / TO-BE: 아웃박스 재시도(24h 창)·멱등, 전송 중은 차이 아님"),
        new("재고 차이 키(최대)", "건", k => k.InventoryMismatchMax, "0", "—", ""),
        new("알람(운전원 알림) 10분당 평균", "건", k => k.AlarmsPer10Min, "0.00", "AS-03: 28 → ≤ 10(피크)", "AS-IS: PLC 알람 전부 / TO-BE: AlarmManager(16단계) 중복·채터링·연쇄·정보 억제"),
        new("알람 10분당 피크", "건", k => k.AlarmPeakPer10Min, "0", "AS-03", ""),
        new("알람 홍수 시간 비율(10분 10건 초과)", "%", k => k.AlarmFloodRatio * 100, "0.00", "AS-03: 35 → ≤ 5", ""),
    };

    public static string ToMarkdown(IReadOnlyList<ImpactResult> results, int headlineSeed)
    {
        ArgumentNullException.ThrowIfNull(results);
        var head = results.Single(r => r.Seed == headlineSeed);
        var seeds = results.Select(r => r.Seed).Order().ToList();
        var range = "시드 " + SeedRuns(seeds);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"> **시뮬레이션 결과(가상 공장, {head.Assumptions.Days}일).** 실제 공장 측정값이 아님. 대표 = 시드 {headlineSeed}, 범위 = {range}(최소~최대).\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"| KPI | 단위 | AS-IS (시드 {headlineSeed}) | TO-BE (시드 {headlineSeed}) | AS-IS 범위 | TO-BE 범위 | 4단계 목표(TO_BE.md) | 계산 근거 |\n");
        sb.Append("|---|---|---:|---:|---:|---:|---|---|\n");
        foreach (var row in Rows)
        {
            string F(double v) => double.IsNaN(v) ? "—" : v.ToString(row.Format, CultureInfo.InvariantCulture);
            string Range(Func<ImpactResult, ModeKpis> pick)
            {
                var vs = results.Select(r => row.Get(pick(r))).Where(v => !double.IsNaN(v)).ToList();
                return vs.Count == 0 ? "—" : vs.Min() == vs.Max() ? F(vs.Min()) : $"{F(vs.Min())}~{F(vs.Max())}";
            }
            var oee = row.Kpi.StartsWith("OEE", StringComparison.Ordinal);
            var asIs = oee ? $"{F(row.Get(head.AsIs))} ({F(head.AsIs.OeeTrue * 100)})" : F(row.Get(head.AsIs));
            var toBe = oee ? $"{F(row.Get(head.ToBe))} ({F(head.ToBe.OeeTrue * 100)})" : F(row.Get(head.ToBe));
            sb.Append(CultureInfo.InvariantCulture, $"| {row.Kpi} | {row.Unit} | {asIs} | {toBe} | {Range(r => r.AsIs)} | {Range(r => r.ToBe)} | {row.Target} | {row.Basis} |\n");
        }
        var w = head.World;
        sb.Append(CultureInfo.InvariantCulture, $"\n시드 {headlineSeed}의 '실제로 일어난 일': 정지 {w.Stops}건(+순간정지 {w.MicroStops:#,0}), PLC 알람 {w.RawAlarms:#,0}건, 레시피 오설정 {w.RecipeIncidents}건, IR 드리프트 {w.DriftEpisodes}건, ERP 장애 {w.ErpOutages}회 {w.ErpOutageHours}h, 클레임 {w.Claims}건.\n");
        return sb.ToString();
    }

    /// <summary>정렬된 시드를 연속 구간으로 묶는다: 1,2,3,5,34 → "1~3, 5, 34".</summary>
    public static string SeedRuns(IReadOnlyList<int> sorted)
    {
        var parts = new List<string>();
        for (var i = 0; i < sorted.Count;)
        {
            var j = i;
            while (j + 1 < sorted.Count && sorted[j + 1] == sorted[j] + 1) j++;
            parts.Add(j > i ? $"{sorted[i]}~{sorted[j]}" : sorted[i].ToString(CultureInfo.InvariantCulture));
            i = j + 1;
        }
        return string.Join(", ", parts);
    }
}
