namespace Mes.Application.Insights;

/// <summary>인사이트 판정 기준(설정 바인딩 Mes:Insights).</summary>
public sealed record InsightOptions
{
    /// <summary>NG 급증 비교 기준 기간(분석 창 바로 앞).</summary>
    public int BaselineDays { get; init; } = 7;
    /// <summary>급증 판정: 기준 NG 율 대비 단측 z 이상.</summary>
    public double SpikeZ { get; init; } = 3.0;
    /// <summary>요인 후보 최소 조건.</summary>
    public int MinCellsPerFactor { get; init; } = 20;
    public int MinNgPerFactor { get; init; } = 3;
    /// <summary>
    /// 3.0: 축 3개 × 값 십여 개를 한꺼번에 비교하므로(다중 비교) z ≥ 2 로는 우연한 몰림이 자주 후보가 된다.
    /// 테스트 데이터에서 고르게 퍼진 NG 4건이 한 시간대에 겹쳐 z 2.2 로 후보가 된 것을 보고 올렸다(대략 본페로니 보정 수준).
    /// </summary>
    public double MinFactorZ { get; init; } = 3.0;
    public double MinLift { get; init; } = 1.5;
    /// <summary>다른 축 후보와 NG 셀이 이 비율 이상 겹치면 교락으로 표시.</summary>
    public double ConfoundOverlap { get; init; } = 0.8;
    public int MaxCandidates { get; init; } = 5;
    /// <summary>반복 정지: 같은 설비·사유가 이 시간 안에 이 횟수 이상.</summary>
    public TimeSpan RepeatWindow { get; init; } = TimeSpan.FromHours(24);
    public int RepeatCount { get; init; } = 3;
}

/// <summary>순수 통계 함수(DB 없음, 결정적). 제공자는 데이터를 읽어 여기에 넘기기만 한다.</summary>
public static class InsightAnalytics
{
    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);

    /// <summary>KST 4시간 구간(생산일 08:00 기준): "08-12", "12-16", …, "04-08".</summary>
    public static string TimeBand(DateTimeOffset at)
    {
        var h = at.ToOffset(Kst).Hour;
        var k = ((h - 8 + 24) % 24) / 4;
        var s = (8 + 4 * k) % 24;
        return $"{s:00}-{(s + 4) % 24:00}".Replace("-00", "-24", StringComparison.Ordinal);
    }

    /// <summary>두 비율 차이 z(합동 분산). 분산 0 이면 0.</summary>
    public static double TwoProportionZ(int x1, int n1, int x2, int n2)
    {
        if (n1 == 0 || n2 == 0) return 0;
        var p1 = (double)x1 / n1; var p2 = (double)x2 / n2;
        var p = (double)(x1 + x2) / (n1 + n2);
        var se = Math.Sqrt(p * (1 - p) * (1.0 / n1 + 1.0 / n2));
        return se == 0 ? 0 : (p1 - p2) / se;
    }

    /// <summary>기준 비율 p0 대비 관측 x/n 의 단측 z. p0 가 0 이면 관측 NG 가 있을 때 +∞ 대신 x(건수)를 쓴다.</summary>
    public static double OneProportionZ(int x, int n, double p0)
    {
        if (n == 0) return 0;
        var p = (double)x / n;
        if (p0 <= 0) return x;
        return (p - p0) / Math.Sqrt(p0 * (1 - p0) / n);
    }

    public static (double? Rate, int BaselineCells, int BaselineNg, double? BaselineRate, double? Z, bool Spike) Spike(
        IReadOnlyList<CellOutcome> window, IReadOnlyList<CellOutcome> baseline, InsightOptions o)
    {
        ArgumentNullException.ThrowIfNull(window); ArgumentNullException.ThrowIfNull(baseline); ArgumentNullException.ThrowIfNull(o);
        int n = window.Count, x = window.Count(c => c.Ng);
        int bn = baseline.Count, bx = baseline.Count(c => c.Ng);
        double? rate = n == 0 ? null : (double)x / n;
        double? brate = bn == 0 ? null : (double)bx / bn;
        double? z = rate is null || brate is null ? null : OneProportionZ(x, n, brate.Value);
        return (rate, bn, bx, brate, z, z is { } zz && zz >= o.SpikeZ && rate > brate);
    }

    /// <summary>설비·레시피·시간대 각 값에 대해 '그 값 vs 나머지' NG 율을 비교해 후보를 고른다. z 내림차순.</summary>
    public static IReadOnlyList<DefectFactor> RankFactors(IReadOnlyList<CellOutcome> cells, InsightOptions o)
    {
        ArgumentNullException.ThrowIfNull(cells); ArgumentNullException.ThrowIfNull(o);
        var dims = new (string Name, Func<CellOutcome, string?> Key)[]
        {
            ("설비", c => c.EquipmentId),
            ("레시피", c => c.Recipe),
            ("시간대", c => c.FormationStartedAt is { } t ? TimeBand(t) : null),
        };
        int total = cells.Count, totalNg = cells.Count(c => c.Ng);
        var found = new List<(DefectFactor F, HashSet<string> NgCells)>();
        foreach (var (name, key) in dims)
        {
            foreach (var g in cells.Where(c => key(c) is not null).GroupBy(c => key(c)!, StringComparer.Ordinal))
            {
                int n = g.Count(), x = g.Count(c => c.Ng);
                int on = total - n, ox = totalNg - x;
                if (n < o.MinCellsPerFactor || x < o.MinNgPerFactor || on == 0) continue;
                double rate = (double)x / n, other = (double)ox / on;
                var lift = other == 0 ? double.PositiveInfinity : rate / other;
                var z = TwoProportionZ(x, n, ox, on);
                if (z < o.MinFactorZ || lift < o.MinLift) continue;
                found.Add((new DefectFactor(name, g.Key, n, x, rate, other, lift, z, null),
                    g.Where(c => c.Ng).Select(c => c.CellId).ToHashSet(StringComparer.Ordinal)));
            }
        }
        var result = new List<DefectFactor>();
        foreach (var (f, ng) in found)
        {
            var conf = found.Where(other => other.F.Dimension != f.Dimension)
                .Select(other => (other.F, Overlap: ng.Count == 0 ? 0 : (double)ng.Count(other.NgCells.Contains) / ng.Count))
                .Where(t => t.Overlap >= o.ConfoundOverlap)
                .OrderByDescending(t => t.Overlap).ThenByDescending(t => t.F.Z)
                .Select(t => $"{t.F.Dimension} {t.F.Value}")
                .FirstOrDefault();
            result.Add(f with { ConfoundedWith = conf });
        }
        return result.OrderByDescending(f => f.Z).ThenBy(f => f.Dimension, StringComparer.Ordinal).ThenBy(f => f.Value, StringComparer.Ordinal)
            .Take(o.MaxCandidates).ToList();
    }

    /// <summary>비가동 패턴 집계. 열린 비가동은 asOf 까지, 창 밖은 잘라서 합산.</summary>
    public static (int Stops, int Micro, double Minutes, double? NoReasonShare, int Overdue,
        IReadOnlyList<ParetoItem> ByReason, IReadOnlyList<ParetoItem> ByEquipment, IReadOnlyList<ParetoItem> ByBand,
        IReadOnlyList<RepeatPattern> Repeats, IReadOnlyList<EquipmentReliability> Reliability)
        Downtime(IReadOnlyList<DowntimeInput> all, DateTimeOffset from, DateTimeOffset to, DateTimeOffset asOf, IReadOnlyList<string> equipment, InsightOptions o)
    {
        ArgumentNullException.ThrowIfNull(all); ArgumentNullException.ThrowIfNull(equipment); ArgumentNullException.ThrowIfNull(o);
        var end = asOf < to ? asOf : to;
        double Minutes(DowntimeInput d)
        {
            var s = d.StartedAt > from ? d.StartedAt : from;
            var e = d.EndedAt ?? asOf;
            if (e > end) e = end;
            return e > s ? (e - s).TotalMinutes : 0;
        }
        var inWin = all.Where(d => d.StartedAt < end && (d.EndedAt ?? asOf) > from).ToList();
        var micro = inWin.Count(d => d.IsMicroStop);
        var stops = inWin.Where(d => !d.IsMicroStop).ToList();
        var mins = stops.Sum(Minutes);
        var unplanned = stops.Where(d => !d.IsPlanned).ToList();
        var unplannedMin = unplanned.Sum(Minutes);
        double? noReason = unplannedMin <= 0 ? null : unplanned.Where(d => d.ReasonCode is null || d.IsUnclassified).Sum(Minutes) / unplannedMin;
        var overdue = stops.Count(d => d.ReasonCode is null && asOf > d.DueAt);

        IReadOnlyList<ParetoItem> Pareto(Func<DowntimeInput, string> key) => stops.GroupBy(key, StringComparer.Ordinal)
            .Select(g => new ParetoItem(g.Key, g.Count(), g.Sum(Minutes), mins <= 0 ? 0 : g.Sum(Minutes) / mins))
            .OrderByDescending(p => p.Minutes).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();

        var repeats = new List<RepeatPattern>();
        foreach (var g in stops.Where(d => d.ReasonCode is not null && !d.IsUnclassified && !d.IsPlanned)
                     .GroupBy(d => (d.EquipmentId, d.ReasonCode!)).OrderBy(g => g.Key.EquipmentId, StringComparer.Ordinal).ThenBy(g => g.Key.Item2, StringComparer.Ordinal))
        {
            var ts = g.Select(d => d.StartedAt).Order().ToList();
            (int Count, int I, int J) best = (0, 0, 0);
            for (int i = 0, j = 0; j < ts.Count; j++)
            {
                while (ts[j] - ts[i] > o.RepeatWindow) i++;
                if (j - i + 1 > best.Count) best = (j - i + 1, i, j);
            }
            if (best.Count >= o.RepeatCount) repeats.Add(new RepeatPattern(g.Key.EquipmentId, g.Key.Item2, best.Count, ts[best.I], ts[best.J]));
        }

        var hours = Math.Max(0, (end - from).TotalHours);
        var reliability = equipment.Union(stops.Select(d => d.EquipmentId), StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(eq =>
        {
            var mine = stops.Where(d => d.EquipmentId == eq).ToList();
            var m = mine.Sum(Minutes);
            return new EquipmentReliability(eq, mine.Count, m,
                mine.Count == 0 ? null : m / mine.Count,
                mine.Count == 0 ? null : Math.Max(0, hours - m / 60) / mine.Count);
        }).ToList();

        return (stops.Count, micro, mins, noReason, overdue,
            Pareto(d => d.ReasonCode ?? "(미입력)"), Pareto(d => d.EquipmentId), Pareto(d => TimeBand(d.StartedAt)),
            repeats.OrderByDescending(r => r.Count).ToList(), reliability);
    }
}
