namespace Mes.Domain.Performance;

/// <summary>비가동 구간(종료가 없으면 진행 중). IsPlanned=true 면 계획정지로 취급.</summary>
public sealed record DowntimeSpan(DateTimeOffset Start, DateTimeOffset? End, bool IsPlanned, string? ReasonCode = null);

/// <summary>생산 카운트 이벤트(트레이 1개 완료 등). EventId 로 중복 제거.</summary>
public sealed record ProductionCount(string EventId, DateTimeOffset At, int Total, int Good);

public sealed record OeeInput(
    Interval Window,
    TimeSpan IdealCycleTimePerUnit,
    IReadOnlyList<Interval> CalendarPlannedStops,
    IReadOnlyList<DowntimeSpan> Downtimes,
    IReadOnlyList<ProductionCount> Counts,
    DateTimeOffset? Now = null);

public sealed record OeeResult(
    TimeSpan PlannedProductionTime,
    TimeSpan UnplannedDowntime,
    TimeSpan RunTime,
    int TotalCount,
    int GoodCount,
    double Availability,
    double Performance,
    double Quality,
    IReadOnlyList<string> Warnings)
{
    public double Oee => Availability * Performance * Quality;
}

/// <summary>
/// OEE = 가용률 × 성능 × 품질.
/// 처리 규칙(시험 대상):
///  1. 교대 경계: 구간을 창(Window)으로 자른다. 자정 넘김은 Interval 이 DateTimeOffset 이라 자연스럽게 처리.
///  2. 이벤트 누락: 종료 없는 정지는 min(Now, 창 끝)까지로 본다(경고).
///  3. 이벤트 중복: 비가동은 구간 합집합, 카운트는 EventId 중복 제거(경고).
///  4. 계획정지 제외: 달력 계획정지 + 계획 사유 비가동은 계획가동시간에서 뺀다. 계획정지와 겹친 비계획 정지는 이중 차감하지 않는다.
///  5. 성능 100% 초과는 데이터 문제(사이클타임 기준·카운트 중복)로 보고 1.0 으로 자르고 경고.
/// </summary>
public static class OeeCalculator
{
    public static OeeResult Calculate(OeeInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var warnings = new List<string>();
        var w = input.Window;
        var effectiveEnd = input.Now is { } now && now < w.End ? now : w.End;
        var evalWindow = new Interval(w.Start, effectiveEnd);

        var downs = new List<(Interval Span, bool Planned)>();
        foreach (var d in input.Downtimes)
        {
            if (d.End is { } e && e < d.Start)
            {
                warnings.Add($"종료가 시작보다 이른 비가동 무시({d.Start:u})");
                continue;
            }
            if (d.End is null) warnings.Add($"종료 없는 비가동({d.Start:u})은 평가 시점까지로 계산");
            var span = new Interval(d.Start, d.End ?? effectiveEnd).Clip(evalWindow);
            if (!span.IsEmpty) downs.Add((span, d.IsPlanned));
        }

        var planned = Interval.Union(input.CalendarPlannedStops.Select(i => i.Clip(evalWindow))
            .Concat(downs.Where(x => x.Planned).Select(x => x.Span)));
        var plannedProduction = Interval.Subtract(new[] { evalWindow }, planned);
        var unplanned = Interval.Subtract(downs.Where(x => !x.Planned).Select(x => x.Span), planned);

        var unplannedSpans = downs.Where(x => !x.Planned).Select(x => x.Span).ToList();
        if (Interval.TotalLength(unplannedSpans) > Interval.TotalLength(Interval.Union(unplannedSpans)))
            warnings.Add("겹치는(중복) 비가동 구간을 합집합으로 처리");
        var unplannedLen = Interval.TotalLength(unplanned);

        var ppt = Interval.TotalLength(plannedProduction);
        var run = ppt - unplannedLen;

        var counts = input.Counts.Where(c => c.At >= evalWindow.Start && c.At < evalWindow.End).ToList();
        var distinct = counts.GroupBy(c => c.EventId).Select(g => g.First()).ToList();
        if (distinct.Count != counts.Count)
            warnings.Add($"중복 카운트 이벤트 {counts.Count - distinct.Count}건 제거");
        var total = distinct.Sum(c => c.Total);
        var good = distinct.Sum(c => c.Good);
        if (good > total) warnings.Add("양품 수가 총 수보다 많음");

        var availability = ppt <= TimeSpan.Zero ? 0 : run / ppt;
        var performance = run <= TimeSpan.Zero ? 0 : input.IdealCycleTimePerUnit * total / run;
        if (performance > 1.0)
        {
            warnings.Add($"성능 {performance:P1} > 100% — 이상 사이클타임 기준 또는 카운트 중복 의심");
            performance = 1.0;
        }
        var quality = total == 0 ? 0 : Math.Min(1.0, (double)good / total);
        return new OeeResult(ppt, unplannedLen, run, total, good, availability, performance, quality, warnings);
    }
}
