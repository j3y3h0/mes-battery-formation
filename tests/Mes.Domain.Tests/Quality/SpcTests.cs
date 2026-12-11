using Mes.Domain.Common;
using Mes.Domain.Quality;

namespace Mes.Domain.Tests.Quality;

public class SpcTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>CL=1.0, σx=0.01 이 되도록 만든 관리한계(n=5).</summary>
    private static readonly XbarRLimits L = new(5, 1.0, 1.03, 0.97, 0.05, 0.1057, 0);

    private static Subgroup At(int i, double mean, double spread = 0.01) =>
        new(T.AddMinutes(i), new[] { mean - (2 * spread), mean - spread, mean, mean + spread, mean + (2 * spread) }, "OCV-01");

    private static List<SpcSignal> Feed(SpcMonitor m, params double[] means) =>
        means.Select((x, i) => m.Add(At(i, x))).SelectMany(s => s).ToList();

    [Fact]
    public void 관리한계는_A2_D3_D4_로_계산된다()
    {
        var r = new SeededRandom(1);
        var baseline = Enumerable.Range(0, 25)
            .Select(i => new Subgroup(T.AddMinutes(i), Enumerable.Range(0, 5).Select(_ => 1.0 + (0.01 * r.NextGaussian())).ToArray()))
            .ToList();
        var l = XbarRLimits.FromBaseline(baseline);
        var xbb = baseline.Average(s => s.Mean);
        var rbar = baseline.Average(s => s.Range);
        Assert.Equal(xbb + (0.577 * rbar), l.UclX, 12);
        Assert.Equal(xbb - (0.577 * rbar), l.LclX, 12);
        Assert.Equal(2.114 * rbar, l.UclR, 12);
        Assert.Equal(0, l.LclR);
        // σ 추정치 ≈ Rbar/d2 ≈ 0.01
        Assert.InRange(rbar / 2.326, 0.007, 0.013);
    }

    [Fact]
    public void 기준_부분군이_부족하거나_크기가_다르면_거부()
    {
        Assert.Equal("spc_baseline", Assert.Throws<DomainException>(() => XbarRLimits.FromBaseline(new[] { At(0, 1) })).Code);
        var mixed = Enumerable.Range(0, 20).Select(i => At(i, 1)).ToList();
        mixed[3] = new Subgroup(T, new[] { 1.0, 1.0 });
        Assert.Equal("spc_subgroup_size", Assert.Throws<DomainException>(() => XbarRLimits.FromBaseline(mixed)).Code);
        Assert.Throws<DomainException>(() => ControlChartConstants.For(11));
    }

    [Fact]
    public void 안정_공정은_신호가_없다()
    {
        var m = new SpcMonitor("IR", L);
        Assert.Empty(Feed(m, 1.0, 1.005, 0.995, 1.0, 1.008, 0.992, 1.001, 0.999, 1.004, 0.996));
    }

    [Theory]
    [InlineData(1.031, true)]
    [InlineData(0.969, true)]
    [InlineData(1.029, false)]
    public void 규칙1_3시그마_밖(double x, bool fired)
    {
        var s = Feed(new SpcMonitor("IR", L), 1.0, x);
        Assert.Equal(fired, s.Any(z => z.Rule == WesternElectricRule.Rule1BeyondThreeSigma));
    }

    [Fact]
    public void 규칙2_3점중_2점이_같은쪽_2시그마_밖()
    {
        Assert.Contains(Feed(new SpcMonitor("IR", L), 1.0, 1.021, 1.0, 1.022), s => s.Rule == WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma);
        // 반대쪽이면 불발
        Assert.DoesNotContain(Feed(new SpcMonitor("IR", L), 1.0, 1.021, 0.979), s => s.Rule == WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma);
    }

    [Fact]
    public void 규칙3_5점중_4점이_같은쪽_1시그마_밖()
    {
        var sig = Feed(new SpcMonitor("IR", L), 1.011, 1.012, 1.0, 1.013, 1.015);
        Assert.Contains(sig, s => s.Rule == WesternElectricRule.Rule3FourOfFiveBeyondOneSigma && s.Index == 4);
        Assert.DoesNotContain(Feed(new SpcMonitor("IR", L), 1.011, 1.012, 1.0, 1.013, 0.99), s => s.Rule == WesternElectricRule.Rule3FourOfFiveBeyondOneSigma);
    }

    [Fact]
    public void 규칙4_8점_연속_한쪽_은_서서히_오르는_추세를_잡는다()
    {
        var m = new SpcMonitor("IR", L);
        var sig = Feed(m, 1.002, 1.003, 1.001, 1.004, 1.002, 1.003, 1.005, 1.002);
        var s = Assert.Single(sig);
        Assert.Equal(WesternElectricRule.Rule4EightOnOneSide, s.Rule);
        Assert.Equal(7, s.Index);
        // 다음 점이 같은 쪽이어도 같은 창과 겹치면 중복 경보 없음
        Assert.Empty(m.Add(At(8, 1.004)));
        var rec = m.ToHoldRecommendation(s, T.AddHours(1));
        Assert.Equal(T, rec.FirstAt);
        Assert.Equal("OCV-01", rec.Source);
    }

    [Fact]
    public void R_관리도_산포_증가()
    {
        var m = new SpcMonitor("IR", L);
        var sig = m.Add(At(0, 1.0, spread: 0.03)); // R = 0.12 > 0.1057
        Assert.Contains(sig, s => s.Rule == WesternElectricRule.RangeBeyondLimit);
        Assert.Throws<DomainException>(() => m.Add(new Subgroup(T, new[] { 1.0, 1.0 })));
    }

    /// <summary>시뮬레이션: 50번째 부분군부터 평균이 +1.5σ 이동 → 몇 점 안에 신호가 나오는가(35단계 '조기 발견 시간'의 근거).</summary>
    [Fact]
    public void 평균_이동은_수_점_이내에_감지된다()
    {
        var r = new SeededRandom(11);
        var m = new SpcMonitor("IR", L);
        int? first = null;
        for (var i = 0; i < 100; i++)
        {
            var mu = i < 50 ? 1.0 : 1.015;
            // 부분군 평균의 표준편차가 σx(0.01) 가 되도록 개별값 σ = 0.01·√5
            var vals = Enumerable.Range(0, 5).Select(_ => mu + (0.01 * Math.Sqrt(5) * r.NextGaussian())).ToArray();
            var sig = m.Add(new Subgroup(T.AddMinutes(i), vals));
            if (i >= 50 && first is null && sig.Any(s => s.Rule != WesternElectricRule.RangeBeyondLimit)) first = i;
        }
        Assert.NotNull(first);
        Assert.InRange(first!.Value - 50, 0, 15);
    }
}
