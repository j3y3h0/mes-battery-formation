using Mes.Domain.Common;

namespace Mes.Domain.Quality;

/// <summary>X̄-R 관리도 상수(ASTM/AIAG 표준 표, n=2..10).</summary>
public static class ControlChartConstants
{
    private static readonly Dictionary<int, (double A2, double D3, double D4, double D2)> Table = new()
    {
        [2] = (1.880, 0, 3.267, 1.128),
        [3] = (1.023, 0, 2.574, 1.693),
        [4] = (0.729, 0, 2.282, 2.059),
        [5] = (0.577, 0, 2.114, 2.326),
        [6] = (0.483, 0, 2.004, 2.534),
        [7] = (0.419, 0.076, 1.924, 2.704),
        [8] = (0.373, 0.136, 1.864, 2.847),
        [9] = (0.337, 0.184, 1.816, 2.970),
        [10] = (0.308, 0.223, 1.777, 3.078),
    };

    public static (double A2, double D3, double D4, double D2) For(int n) =>
        Table.TryGetValue(n, out var c) ? c : throw new DomainException("spc_subgroup_size", $"부분군 크기는 2~10 이어야 합니다({n}).");
}

public sealed record Subgroup(DateTimeOffset At, IReadOnlyList<double> Values, string? Source = null)
{
    public double Mean => Values.Average();
    public double Range => Values.Max() - Values.Min();
}

public sealed record XbarRLimits(int SubgroupSize, double CenterX, double UclX, double LclX, double CenterR, double UclR, double LclR)
{
    public double SigmaX => (UclX - CenterX) / 3.0;

    /// <summary>Phase I: 안정 상태 기준 부분군으로 관리한계 계산.</summary>
    public static XbarRLimits FromBaseline(IReadOnlyList<Subgroup> baseline)
    {
        if (baseline.Count < 20)
            throw new DomainException("spc_baseline", $"관리한계 산출에는 부분군 20개 이상이 필요합니다({baseline.Count}).");
        var n = baseline[0].Values.Count;
        if (baseline.Any(s => s.Values.Count != n))
            throw new DomainException("spc_subgroup_size", "부분군 크기가 일정하지 않습니다.");
        var (a2, d3, d4, _) = ControlChartConstants.For(n);
        var xbb = baseline.Average(s => s.Mean);
        var rbar = baseline.Average(s => s.Range);
        return new XbarRLimits(n, xbb, xbb + (a2 * rbar), xbb - (a2 * rbar), rbar, d4 * rbar, d3 * rbar);
    }
}

public enum WesternElectricRule
{
    /// <summary>규칙1: 1점이 3σ 밖</summary>
    Rule1BeyondThreeSigma = 1,
    /// <summary>규칙2: 연속 3점 중 2점이 같은 쪽 2σ 밖</summary>
    Rule2TwoOfThreeBeyondTwoSigma = 2,
    /// <summary>규칙3: 연속 5점 중 4점이 같은 쪽 1σ 밖</summary>
    Rule3FourOfFiveBeyondOneSigma = 3,
    /// <summary>규칙4: 연속 8점이 중심선 같은 쪽</summary>
    Rule4EightOnOneSide = 4,
    /// <summary>R 관리도 1점이 UCL 밖(산포 증가)</summary>
    RangeBeyondLimit = 10,
}

public sealed record SpcSignal(WesternElectricRule Rule, int Index, DateTimeOffset At, double Value, string Description);

public sealed record AutoHoldRecommended(string Characteristic, string? Source, WesternElectricRule Rule,
    DateTimeOffset FirstAt, DateTimeOffset At, string Description, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// SPC 판정기(AS-06 해결). 새 부분군이 들어올 때마다 마지막 점에서 끝나는 패턴을 검사한다.
/// 같은 규칙이 연속으로 다시 걸리는 경우 중복 경보를 내지 않도록, 규칙별로 마지막 신호 이후 새로 쌓인 점만 본다.
/// </summary>
public sealed class SpcMonitor
{
    private readonly XbarRLimits _limits;
    private readonly List<Subgroup> _points = new();
    private readonly Dictionary<WesternElectricRule, int> _lastSignal = new();

    public SpcMonitor(string characteristic, XbarRLimits limits)
    {
        Characteristic = Guard.NotBlank(characteristic, "특성");
        _limits = limits;
    }

    public string Characteristic { get; }
    public IReadOnlyList<Subgroup> Points => _points;

    public IReadOnlyList<SpcSignal> Add(Subgroup s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Values.Count != _limits.SubgroupSize)
            throw new DomainException("spc_subgroup_size", $"부분군 크기 {_limits.SubgroupSize} 가 필요합니다.");
        _points.Add(s);
        var i = _points.Count - 1;
        var signals = new List<SpcSignal>();
        var cl = _limits.CenterX;
        var sigma = _limits.SigmaX;
        double Z(int k) => (_points[k].Mean - cl) / sigma;

        void Check(WesternElectricRule rule, int window, Func<int, bool> fired, string desc)
        {
            if (i + 1 < window) return;
            var since = _lastSignal.GetValueOrDefault(rule, -1);
            if (i - window + 1 <= since) return; // 이미 신호 낸 점과 겹치는 창은 무시
            if (!fired(i)) return;
            _lastSignal[rule] = i;
            signals.Add(new SpcSignal(rule, i, s.At, s.Mean, desc));
        }

        Check(WesternElectricRule.Rule1BeyondThreeSigma, 1, k => Math.Abs(Z(k)) > 3, "1점이 관리한계(3σ) 밖");
        Check(WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma, 3, k => SameSide(k, 3, 2, z => z > 2) || SameSide(k, 3, 2, z => z < -2), "연속 3점 중 2점이 같은 쪽 2σ 밖");
        Check(WesternElectricRule.Rule3FourOfFiveBeyondOneSigma, 5, k => SameSide(k, 5, 4, z => z > 1) || SameSide(k, 5, 4, z => z < -1), "연속 5점 중 4점이 같은 쪽 1σ 밖");
        Check(WesternElectricRule.Rule4EightOnOneSide, 8, k => SameSide(k, 8, 8, z => z > 0) || SameSide(k, 8, 8, z => z < 0), "연속 8점이 중심선 한쪽");
        Check(WesternElectricRule.RangeBeyondLimit, 1, k => _points[k].Range > _limits.UclR, "범위(R)가 관리한계 밖(산포 증가)");
        return signals;

        bool SameSide(int end, int window, int need, Func<double, bool> pred)
        {
            var c = 0;
            for (var k = end - window + 1; k <= end; k++)
                if (pred(Z(k))) c++;
            // 마지막 점이 패턴에 포함되어야 '지금' 새로 생긴 신호
            return c >= need && pred(Z(end));
        }
    }

    /// <summary>신호 → 자동 홀드 권고(품질 담당이 승인해야 실제 홀드. 자동 홀드가 아니라 '권고'인 이유는 ADR-007).</summary>
    public AutoHoldRecommended ToHoldRecommendation(SpcSignal sig, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sig);
        var window = sig.Rule switch
        {
            WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma => 3,
            WesternElectricRule.Rule3FourOfFiveBeyondOneSigma => 5,
            WesternElectricRule.Rule4EightOnOneSide => 8,
            _ => 1,
        };
        var first = _points[Math.Max(0, sig.Index - window + 1)];
        return new AutoHoldRecommended(Characteristic, _points[sig.Index].Source, sig.Rule, first.At, sig.At, sig.Description, now);
    }
}
