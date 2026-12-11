using System.Globalization;
using Mes.Application.Abstractions;
using Mes.Application.Reporting;
using Mes.Domain.Common;
using Mes.Domain.Downtime;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Insights;

/// <summary>
/// 규칙·통계 기반 인사이트(36단계). 외부 API 없음, 같은 데이터면 같은 문장(결정적).
/// 문장은 템플릿으로 만들고, 모든 숫자를 근거(<see cref="Evidence"/>)에 함께 담는다.
/// </summary>
public sealed class RuleBasedInsightProvider : IInsightProvider
{
    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);
    private readonly IMesDbContext _db;
    private readonly IClock _clock;
    private readonly InsightOptions _o;

    public RuleBasedInsightProvider(IMesDbContext db, IClock clock, InsightOptions? options = null)
    {
        _db = db;
        _clock = clock;
        _o = options ?? new InsightOptions();
    }

    public string Name => "rules-v1";

    // ---------------- 불량 ----------------

    public async Task<DefectSpikeInsight> AnalyzeDefectsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        if (to <= from) throw new DomainException("insight_range", "분석 구간의 끝이 시작보다 늦어야 합니다.");
        var bFrom = from.AddDays(-_o.BaselineDays);
        var rows = await _db.CellTraceSummaries.AsNoTracking()
            .Where(c => c.GradedAt != null && c.Grade != null && c.GradedAt >= bFrom && c.GradedAt < to)
            .Select(c => new { c.CellId, c.FormationEquipmentId, c.RecipeCode, c.RecipeVersion, c.FormationStartedAt, c.GradedAt, c.Grade })
            .ToListAsync(ct);
        var all = rows.Select(r => new CellOutcome(r.CellId, r.FormationEquipmentId,
            r.RecipeCode is null ? null : $"{r.RecipeCode} v{r.RecipeVersion}", r.FormationStartedAt, r.GradedAt!.Value, r.Grade == (int)Grade.NG)).ToList();
        var window = all.Where(c => c.At >= from).OrderBy(c => c.CellId, StringComparer.Ordinal).ToList();
        var baseline = all.Where(c => c.At < from).ToList();
        return Defects(from, to, window, baseline);
    }

    private DefectSpikeInsight Defects(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<CellOutcome> window, IReadOnlyList<CellOutcome> baseline)
    {
        var s = InsightAnalytics.Spike(window, baseline, _o);
        var factors = InsightAnalytics.RankFactors(window, _o);
        var ng = window.Count(c => c.Ng);
        var sentences = new List<InsightSentence>();
        if (window.Count == 0)
        {
            sentences.Add(new("quality", "판정된 셀이 없어 NG 분석을 하지 않았다.", [new("판정 셀", "0")]));
        }
        else
        {
            var ev = new List<Evidence> { new("NG 율", Fmt.Pct(s.Rate!.Value)), new("NG", Fmt.I(ng)), new("판정 셀", Fmt.I(window.Count)), new("기준 기간", $"{Fmt.I(_o.BaselineDays)}일") };
            string text;
            if (s.BaselineRate is null)
                text = $"NG 율 {Fmt.Pct(s.Rate.Value)}({Fmt.I(ng)}/{Fmt.I(window.Count)}). 직전 {Fmt.I(_o.BaselineDays)}일 판정 이력이 없어 급증 여부는 판단하지 않았다.";
            else
            {
                ev.Add(new("기준 NG 율", Fmt.Pct(s.BaselineRate.Value)));
                ev.Add(new("z", Fmt.N(s.Z!.Value)));
                ev.Add(new("급증 기준", $"z ≥ {Fmt.N(_o.SpikeZ)}"));
                text = s.Spike
                    ? $"NG 율 {Fmt.Pct(s.Rate.Value)}({Fmt.I(ng)}/{Fmt.I(window.Count)})로 직전 {Fmt.I(_o.BaselineDays)}일 {Fmt.Pct(s.BaselineRate.Value)} 대비 급증(z {Fmt.N(s.Z.Value)})."
                    : $"NG 율 {Fmt.Pct(s.Rate.Value)}({Fmt.I(ng)}/{Fmt.I(window.Count)}), 직전 {Fmt.I(_o.BaselineDays)}일 {Fmt.Pct(s.BaselineRate.Value)}와 통계적으로 다르지 않다(z {Fmt.N(s.Z.Value)}).";
            }
            sentences.Add(new("quality", text, ev));
            foreach (var f in factors) sentences.Add(FactorSentence(f));
            if (factors.Count > 0)
                sentences.Add(new("caution", "위 후보는 NG 가 몰린 곳(상관)이지 원인이 아니다. 홀드·레시피 변경 같은 조치는 현장 확인 후 사람이 결정한다.",
                    [new("후보 조건", $"z ≥ {Fmt.N(_o.MinFactorZ)}, 배수 ≥ {Fmt.N(_o.MinLift)}, 셀 ≥ {Fmt.I(_o.MinCellsPerFactor)}, NG ≥ {Fmt.I(_o.MinNgPerFactor)}")]));
        }
        return new DefectSpikeInsight(from, to, window.Count, ng, s.Rate, s.BaselineCells, s.BaselineNg, s.BaselineRate, s.Z, s.Spike, factors, sentences);
    }

    private static InsightSentence FactorSentence(DefectFactor f)
    {
        var lift = double.IsPositiveInfinity(f.Lift) ? "나머지 NG 0 이라 배수 계산 불가" : Fmt.N(f.Lift);
        var ev = new List<Evidence>
        {
            new(f.Dimension, f.Value), new("NG 율", Fmt.Pct(f.Rate)), new("나머지 NG 율", Fmt.Pct(f.RateOthers)),
            new("배수", lift), new("NG", Fmt.I(f.Ng)), new("셀", Fmt.I(f.Cells)), new("z", Fmt.N(f.Z)),
        };
        var text = double.IsPositiveInfinity(f.Lift)
            ? $"원인 후보 — {f.Dimension} {f.Value}: NG 율 {Fmt.Pct(f.Rate)}({Fmt.I(f.Ng)}/{Fmt.I(f.Cells)}), 나머지는 NG 가 없다(z {Fmt.N(f.Z)})."
            : $"원인 후보 — {f.Dimension} {f.Value}: NG 율 {Fmt.Pct(f.Rate)}({Fmt.I(f.Ng)}/{Fmt.I(f.Cells)}), 나머지 {Fmt.Pct(f.RateOthers)}의 {lift}배(z {Fmt.N(f.Z)}).";
        if (f.ConfoundedWith is { } c)
        {
            ev.Add(new("겹치는 후보", c));
            text += $" 단, {c}와 NG 셀이 대부분 겹쳐 둘 중 무엇이 원인인지 데이터만으로는 가를 수 없다.";
        }
        return new("defect-candidate", text, ev);
    }

    // ---------------- 비가동 ----------------

    public async Task<DowntimePatternInsight> SummarizeDowntimeAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        if (to <= from) throw new DomainException("insight_range", "분석 구간의 끝이 시작보다 늦어야 합니다.");
        var asOf = _clock.UtcNow;
        var rows = await _db.DowntimeEvents.AsNoTracking()
            .Where(d => d.StartedAt < to && (d.EndedAt == null || d.EndedAt > from)).ToListAsync(ct);
        var input = rows.Select(d => new DowntimeInput(d.EquipmentId, d.StartedAt, d.EndedAt, d.ReasonCode, d.IsMicroStop, d.IsPlanned,
            d.IsUnclassifiedReason, d.DueAt, d.RecordedAt)).ToList();
        var equipment = await _db.Equipment.AsNoTracking().Select(e => e.Id).ToListAsync(ct);
        return Downtime(from, to, asOf, input, equipment);
    }

    private DowntimePatternInsight Downtime(DateTimeOffset from, DateTimeOffset to, DateTimeOffset asOf, IReadOnlyList<DowntimeInput> input, IReadOnlyList<string> equipment)
    {
        var d = InsightAnalytics.Downtime(input, from, to, asOf, equipment, _o);
        var sentences = new List<InsightSentence>();
        if (d.Stops == 0)
        {
            sentences.Add(new("downtime", $"비가동(순간정지 제외) 없음. 순간정지 {Fmt.I(d.Micro)}건.", [new("정지", "0"), new("순간정지", Fmt.I(d.Micro))]));
        }
        else
        {
            var ev = new List<Evidence> { new("정지", Fmt.I(d.Stops)), new("비가동 분", Fmt.N(d.Minutes)), new("순간정지", Fmt.I(d.Micro)) };
            var text = $"비가동 {Fmt.I(d.Stops)}건 {Fmt.N(d.Minutes)}분(순간정지 {Fmt.I(d.Micro)}건 별도)";
            if (d.NoReasonShare is { } nr)
            {
                ev.Add(new("사유 없음·미분류 손실 비율", Fmt.Pct(nr)));
                text += $", 비계획 손실 중 사유 없음·미분류 {Fmt.Pct(nr)}";
            }
            sentences.Add(new("downtime", text + ".", ev));

            var top = d.ByReason[0];
            sentences.Add(new("downtime",
                $"가장 큰 손실은 '{top.Key}' {Fmt.N(top.Minutes)}분({Fmt.Pct(top.Share)}, {Fmt.I(top.Count)}건).",
                [new("사유", top.Key), new("분", Fmt.N(top.Minutes)), new("비중", Fmt.Pct(top.Share)), new("건", Fmt.I(top.Count))]));

            var band = d.ByBand[0];
            if (d.ByBand.Count > 1 && band.Share >= 0.4 && band.Count >= 3) // 1~2건이면 우연(긴 정지 하나)일 수 있어 패턴이라 부르지 않음
                sentences.Add(new("downtime",
                    $"비가동의 {Fmt.Pct(band.Share)}가 {band.Key}시(KST)에 몰렸다 — 교대·작업 패턴 확인 후보.",
                    [new("시간대", band.Key), new("비중", Fmt.Pct(band.Share))]));

            var worst = d.Reliability.Where(r => r.MttrMinutes is not null).OrderByDescending(r => r.DowntimeMinutes).ThenBy(r => r.EquipmentId, StringComparer.Ordinal).First();
            sentences.Add(new("downtime",
                $"설비별로는 {worst.EquipmentId} 이 {Fmt.N(worst.DowntimeMinutes)}분으로 가장 길다(정지 {Fmt.I(worst.Stops)}건, MTTR {Fmt.N(worst.MttrMinutes!.Value)}분).",
                [new("설비", worst.EquipmentId), new("분", Fmt.N(worst.DowntimeMinutes)), new("정지", Fmt.I(worst.Stops)), new("MTTR 분", Fmt.N(worst.MttrMinutes.Value))]));
        }
        foreach (var r in d.Repeats)
        {
            var first = Local(r.First); var last = Local(r.Last);
            sentences.Add(new("repeat",
                $"{r.EquipmentId} 에서 '{r.ReasonCode}' 정지가 {Fmt.N(_o.RepeatWindow.TotalHours)}시간 안에 {Fmt.I(r.Count)}번 반복됐다({first} ~ {last}) — 임시 조치가 아닌 근본 원인 점검 후보.",
                [new("설비", r.EquipmentId), new("사유", r.ReasonCode), new("반복", Fmt.I(r.Count)), new("창", $"{Fmt.N(_o.RepeatWindow.TotalHours)}시간"),
                 new("처음", first), new("마지막", last)]));
        }
        if (d.Overdue > 0)
            sentences.Add(new("overdue",
                $"사유 입력 기한({Fmt.N(DowntimePolicy.Default.ReasonDeadline.TotalMinutes)}분)을 넘긴 미입력 정지 {Fmt.I(d.Overdue)}건 — 반장 확인 필요.",
                [new("기한 분", Fmt.N(DowntimePolicy.Default.ReasonDeadline.TotalMinutes)), new("기한 초과", Fmt.I(d.Overdue))]));
        return new DowntimePatternInsight(from, to, d.Stops, d.Micro, d.Minutes, d.NoReasonShare, d.Overdue,
            d.ByReason, d.ByEquipment, d.ByBand, d.Repeats, d.Reliability, sentences);
    }

    private static string Local(DateTimeOffset t) => t.ToOffset(Kst).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);

    // ---------------- 일일 리포트 ----------------

    public async Task<DailyInsightReport> DailyReportAsync(DateOnly day, CancellationToken ct = default)
    {
        var from = ProductionDay.StartUtc(day);
        var to = from.AddDays(1);
        var now = _clock.UtcNow;
        var counts = await _db.ProductionCounts.AsNoTracking().Where(p => p.At >= from && p.At < to)
            .GroupBy(p => 1).Select(g => new { Total = g.Sum(x => x.Total), Good = g.Sum(x => x.Good) }).SingleOrDefaultAsync(ct);
        var sentences = new List<InsightSentence>();
        var dayText = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var partial = now < to;
        var asOfText = Local(now < to ? now : to);
        sentences.Add(new("production",
            partial
                ? $"{dayText} 생산일(진행 중, {asOfText} 기준): 화성 사이클 {Fmt.I(counts?.Total ?? 0)}회, 양품 {Fmt.I(counts?.Good ?? 0)}회."
                : $"{dayText} 생산일: 화성 사이클 {Fmt.I(counts?.Total ?? 0)}회, 양품 {Fmt.I(counts?.Good ?? 0)}회.",
            [new("생산일", dayText), new("기준 시각", asOfText), new("사이클", Fmt.I(counts?.Total ?? 0)), new("양품", Fmt.I(counts?.Good ?? 0))]));
        var defects = await AnalyzeDefectsAsync(from, to, ct);
        sentences.AddRange(defects.IsSpike ? defects.Sentences : defects.Sentences.Where(s => s.Kind == "quality"));
        var downtime = await SummarizeDowntimeAsync(from, to, ct);
        sentences.AddRange(downtime.Sentences);
        return new DailyInsightReport(day, now, Name, sentences);
    }
}
