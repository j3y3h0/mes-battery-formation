using Mes.Domain.Common;
using Mes.Domain.Quality;

namespace Mes.Domain.Tests.Quality;

/// <summary>
/// B-1: 공정능력(Cp·Cpk·Pp·Ppk)과 정규성(Anderson-Darling). AS-06(품질 사후 대응)·AS-13(판정 기준)의 다음 단계 —
/// 관리 상태(SPC)와 별개로 "규격을 얼마나 여유 있게 만족하는가"를 숫자로.
/// </summary>
public class CapabilityTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NIST_핸드북_예제와_같은_지수를_낸다()
    {
        // NIST/SEMATECH e-Handbook 6.1.6 "Capability Index Example": USL 20, LSL 8, x̄ 16, s 2
        var c = ProcessCapability.Indices(mean: 16, sigma: 2, lsl: 8, usl: 20);
        Assert.Equal(1.0, c.Cp!.Value, 4);
        Assert.Equal(0.6667, c.Cpk!.Value, 4);
        Assert.Equal(0.6667, c.Cpu!.Value, 4);
        Assert.Equal(1.3333, c.Cpl!.Value, 4);
    }

    [Fact]
    public void 규격이_한쪽만_있으면_Cp는_없고_Cpk는_있는_쪽으로()
    {
        var upperOnly = ProcessCapability.Indices(mean: 16, sigma: 2, lsl: null, usl: 20); // 예: IR 상한만 있는 특성
        Assert.Null(upperOnly.Cp);
        Assert.Null(upperOnly.Cpl);
        Assert.Equal(0.6667, upperOnly.Cpk!.Value, 4);
        var lowerOnly = ProcessCapability.Indices(mean: 16, sigma: 2, lsl: 8, usl: null);
        Assert.Equal(1.3333, lowerOnly.Cpk!.Value, 4);
        Assert.Equal("capability_no_spec", Assert.Throws<DomainException>(() => ProcessCapability.Indices(16, 2, null, null)).Code);
        Assert.Equal("capability_spec", Assert.Throws<DomainException>(() => ProcessCapability.Indices(16, 2, 20, 8)).Code);
        Assert.Equal("capability_sigma", Assert.Throws<DomainException>(() => ProcessCapability.Indices(16, 0, 8, 20)).Code);
    }

    // 기준값: scipy.stats.anderson(x, dist='norm') 1.18.1 의 statistic(보정 전 A²). 보정 A²* = A²(1 + 0.75/n + 2.25/n²)
    private static readonly double[] NearNormalOcv =
    [
        3.7012, 3.6981, 3.6995, 3.7003, 3.6978, 3.7020, 3.6990, 3.7008, 3.6985, 3.6999,
        3.7015, 3.6972, 3.7001, 3.6993, 3.7006, 3.6988, 3.7010, 3.6996, 3.6983, 3.7004,
    ];

    private static readonly double[] RightSkewed =
    [
        0.12, 0.05, 0.33, 1.80, 0.07, 0.21, 0.02, 0.95, 0.15, 0.40,
        0.03, 2.70, 0.09, 0.61, 0.26, 0.01, 0.48, 0.11, 1.15, 0.06,
    ];

    [Fact]
    public void Anderson_Darling_통계량은_scipy와_같다()
    {
        var a = AndersonDarling.Normal(NearNormalOcv);
        Assert.Equal(0.12165041, a.A2, 5);
        Assert.Equal(0.12689659, a.A2Adjusted, 5);
        Assert.False(a.RejectNormal);

        var b = AndersonDarling.Normal(RightSkewed);
        Assert.Equal(2.31814932, b.A2, 5);
        Assert.Equal(2.41811951, b.A2Adjusted, 5);
        Assert.True(b.RejectNormal); // NIST 1.3.5.14: α=0.05 임계값 0.752
    }

    [Fact]
    public void 큰_표본에서_정규는_기각하지_않고_로그정규는_기각한다()
    {
        var rnd = new SeededRandom(7);
        var normal = Enumerable.Range(0, 1000).Select(_ => 3.7 + (0.001 * rnd.NextGaussian())).ToArray();
        var lognormal = Enumerable.Range(0, 1000).Select(_ => Math.Exp(rnd.NextGaussian())).ToArray();
        Assert.False(AndersonDarling.Normal(normal).RejectNormal);
        Assert.True(AndersonDarling.Normal(lognormal).RejectNormal);
        Assert.Equal("normality_sample", Assert.Throws<DomainException>(() => AndersonDarling.Normal([1, 2, 3, 4, 5, 6, 7])).Code);
    }

    private static Subgroup Sg(int i, double mean) =>
        new(T.AddHours(i), [mean - 0.002, mean - 0.001, mean, mean + 0.001, mean + 0.002], "OCV-01");

    [Fact]
    public void 연구는_군내_시그마는_R바_나누기_d2_전체_시그마는_표본표준편차로_낸다()
    {
        // 부분군 안 산포는 같고(R=0.004), 부분군 평균이 오르내린다 → 전체 σ > 군내 σ → Ppk < Cpk
        var groups = Enumerable.Range(0, 30).Select(i => Sg(i, 3.700 + (i % 2 == 0 ? 0.002 : -0.002))).ToList();
        var s = ProcessCapability.Study(groups, lsl: 3.690, usl: 3.710);
        Assert.Equal(30, s.Subgroups);
        Assert.Equal(150, s.N);
        Assert.Equal(0.004 / 2.326, s.SigmaWithin, 9);
        var all = groups.SelectMany(g => g.Values).ToArray();
        var sd = Math.Sqrt(all.Sum(v => Math.Pow(v - all.Average(), 2)) / (all.Length - 1));
        Assert.Equal(sd, s.SigmaOverall, 9);
        Assert.True(s.Overall.Cpk < s.Within.Cpk); // Ppk < Cpk: 부분군 사이 변동
        Assert.Equal((3.710 - 3.690) / (6 * s.SigmaWithin), s.Within.Cp!.Value, 9);
        Assert.DoesNotContain(s.Warnings, w => w.Contains("표본", StringComparison.Ordinal));
    }

    [Fact]
    public void 표본이_적거나_정규가_아니면_경고를_붙인다()
    {
        var few = Enumerable.Range(0, 20).Select(i => Sg(i, 3.700)).ToList(); // 부분군 20 < 25, 개별값 100
        Assert.Contains(ProcessCapability.Study(few, 3.690, 3.710).Warnings, w => w.Contains("표본", StringComparison.Ordinal));

        var skew = Enumerable.Range(0, 30).Select(i => new Subgroup(T.AddHours(i), RightSkewed.Skip(i % 4 * 5).Take(5).ToArray())).ToList();
        var st = ProcessCapability.Study(skew, lsl: null, usl: 5.0);
        Assert.True(st.Normality.RejectNormal);
        Assert.Contains(st.Warnings, w => w.Contains("정규", StringComparison.Ordinal));
        Assert.Null(st.Within.Cp);
    }

    [Fact]
    public void 규격은_그레이딩_기준의_합격_경계에서_가져온다()
    {
        var gc = GradingCriteria.P55V1(T); // A/B/C 밴드: 용량 55/54/53 Ah 이상, IR 1.00/1.20/1.50 mΩ 이하, OCV 3.60~3.75 V
        var ir = CapabilitySpec.FromGrading(gc, "IrMilliOhm");
        Assert.Equal((null, 1.50), (ir.Lsl, ir.Usl));
        Assert.Contains("GC-P55-v1", ir.Basis, StringComparison.Ordinal);
        var cap = CapabilitySpec.FromGrading(gc, "CapacityAh");
        Assert.Equal((53.0, null), (cap.Lsl, cap.Usl));
        var ocv = CapabilitySpec.FromGrading(gc, "Ocv1V");
        Assert.Equal((3.60, 3.75), (ocv.Lsl, ocv.Usl));
        Assert.Equal("capability_measure", Assert.Throws<DomainException>(() => CapabilitySpec.FromGrading(gc, "Temp")).Code);
    }

    [Fact]
    public void 히스토그램은_구간을_같은_폭으로_나누고_모든_값을_센다()
    {
        var bins = Histogram.Build([1.0, 1.1, 1.2, 1.3, 1.9, 2.0], 4);
        Assert.Equal(4, bins.Count);
        Assert.Equal(1.0, bins[0].Lower, 9);
        Assert.Equal(2.0, bins[^1].Upper, 9);
        Assert.Equal([3, 1, 0, 2], bins.Select(b => b.Count)); // 1.3 은 [1.25,1.5), 최댓값 2.0 은 마지막 구간에 포함
        Assert.Equal(6, bins.Sum(b => b.Count));
        var flat = Histogram.Build([3.0, 3.0, 3.0], 5); // 값이 모두 같으면 구간 하나에
        Assert.Equal(3, Assert.Single(flat).Count);
        Assert.Empty(Histogram.Build([], 5));
        Assert.Equal(8, Histogram.SturgesBins(100)); // ⌈log2(100)⌉ + 1
    }
}
