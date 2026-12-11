using System.Globalization;
using Mes.Domain.Common;

namespace Mes.Domain.Quality;

/// <summary>
/// 공정능력 지수 한 벌. 군내 σ(R̄/d2)로 낸 값이면 Cp·Cpk, 전체 σ(표본표준편차)로 낸 값이면 Pp·Ppk 로 읽는다.
/// 규격이 한쪽만 있으면 Cp 와 없는 쪽 지수는 null 이고 Cpk = 있는 쪽 지수.
/// </summary>
public sealed record CapabilityIndices(double? Cp, double? Cpk, double? Cpu, double? Cpl);

/// <summary>Anderson-Darling 정규성 검정 결과. A2Adjusted = A²(1 + 0.75/n + 2.25/n²), 임계값은 α=0.05 의 0.752.</summary>
public sealed record NormalityTest(int N, double A2, double A2Adjusted, double Critical, bool RejectNormal);

public sealed record CapabilityStudy(
    int Subgroups,
    int N,
    double Mean,
    double SigmaWithin,
    double SigmaOverall,
    double? Lsl,
    double? Usl,
    CapabilityIndices Within,
    CapabilityIndices Overall,
    NormalityTest Normality,
    IReadOnlyList<string> Warnings);

public static class ProcessCapability
{
    /// <summary>표본 부족 경고 기준. NIST e-Handbook 6.1.6 은 능력 연구에 개별값 100개 안팎을 권한다; 부분군은 AIAG 관행대로 25개.</summary>
    public const int MinSubgroups = 25;

    public const int MinValues = 100;

    public static CapabilityIndices Indices(double mean, double sigma, double? lsl, double? usl)
    {
        if (lsl is null && usl is null)
            throw new DomainException("capability_no_spec", "공정능력 계산에는 상한·하한 규격 중 하나 이상이 필요합니다.");
        if (lsl is { } l0 && usl is { } u0 && l0 >= u0)
            throw new DomainException("capability_spec", $"하한 규격({l0})이 상한 규격({u0})보다 작아야 합니다.");
        if (!(sigma > 0) || double.IsInfinity(sigma))
            throw new DomainException("capability_sigma", "표준편차가 0 이하라 지수를 계산할 수 없습니다(측정 분해능 확인).");

        double? cpu = usl is { } u ? (u - mean) / (3 * sigma) : null;
        double? cpl = lsl is { } l ? (mean - l) / (3 * sigma) : null;
        double? cp = lsl is { } l2 && usl is { } u2 ? (u2 - l2) / (6 * sigma) : null;
        var cpk = cpu is { } a && cpl is { } b ? Math.Min(a, b) : cpu ?? cpl;
        return new CapabilityIndices(cp, cpk, cpu, cpl);
    }

    /// <summary>X̄-R 부분군으로 능력 연구. 부분군 크기는 일정해야 한다(2~10, d2 표).</summary>
    public static CapabilityStudy Study(IReadOnlyList<Subgroup> subgroups, double? lsl, double? usl)
    {
        if (subgroups.Count < 2)
            throw new DomainException("capability_sample", $"부분군이 2개 이상 필요합니다({subgroups.Count}).");
        var n = subgroups[0].Values.Count;
        if (subgroups.Any(g => g.Values.Count != n))
            throw new DomainException("spc_subgroup_size", "부분군 크기가 일정하지 않습니다.");
        var d2 = ControlChartConstants.For(n).D2;

        var all = subgroups.SelectMany(g => g.Values).ToArray();
        var mean = all.Average();
        var sigmaWithin = subgroups.Average(g => g.Range) / d2;
        var sigmaOverall = SampleStdDev(all, mean);
        var within = Indices(mean, sigmaWithin, lsl, usl);
        var overall = Indices(mean, sigmaOverall, lsl, usl);
        var normality = AndersonDarling.Normal(all);

        var warnings = new List<string>();
        if (subgroups.Count < MinSubgroups || all.Length < MinValues)
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"표본 부족: 부분군 {subgroups.Count}개·값 {all.Length}개(권장 {MinSubgroups}개·{MinValues}개 이상). 지수의 신뢰구간이 넓습니다."));
        if (normality.RejectNormal)
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"정규분포로 보기 어렵습니다(Anderson-Darling A²*={normality.A2Adjusted:0.###} > {normality.Critical}). 지수를 불량률(ppm)로 환산하지 말고 분포를 먼저 확인하세요."));
        if (sigmaOverall > sigmaWithin * 1.33)
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"전체 σ가 군내 σ의 {sigmaOverall / sigmaWithin:0.00}배입니다. 부분군 사이 변동(이동·주기)이 있어 Ppk 가 Cpk 보다 낮습니다."));

        return new CapabilityStudy(subgroups.Count, all.Length, mean, sigmaWithin, sigmaOverall, lsl, usl, within, overall, normality, warnings);
    }

    internal static double SampleStdDev(IReadOnlyList<double> values, double mean)
    {
        var ss = 0.0;
        foreach (var v in values)
            ss += (v - mean) * (v - mean);
        return Math.Sqrt(ss / (values.Count - 1));
    }
}

/// <summary>
/// Anderson-Darling 정규성 검정(모수 추정형, NIST e-Handbook 1.3.5.14).
/// A² = −N − Σ (2i−1)/N · [ln F(Yi) + ln(1 − F(Y_{N+1−i}))], F 는 표본 평균·표본표준편차(n−1)의 정규 CDF.
/// </summary>
public static class AndersonDarling
{
    public const double Critical05 = 0.752;
    public const int MinSample = 8;

    public static NormalityTest Normal(IReadOnlyList<double> values)
    {
        var n = values.Count;
        if (n < MinSample)
            throw new DomainException("normality_sample", $"정규성 검정에는 값 {MinSample}개 이상이 필요합니다({n}).");
        var y = values.OrderBy(v => v).ToArray();
        var mean = y.Average();
        var sd = ProcessCapability.SampleStdDev(y, mean);
        if (!(sd > 0))
            throw new DomainException("normality_sample", "값이 모두 같아 정규성을 검정할 수 없습니다.");

        var z = y.Select(v => (v - mean) / sd).ToArray();
        var s = 0.0;
        for (var i = 0; i < n; i++)
            s += (2.0 * (i + 1) - 1) / n * (LogCdf(z[i]) + LogSurvival(z[n - 1 - i]));
        var a2 = -n - s;
        var adjusted = a2 * (1 + (0.75 / n) + (2.25 / ((double)n * n)));
        return new NormalityTest(n, a2, adjusted, Critical05, adjusted > Critical05);
    }

    /// <summary>ln Φ(z). 꼬리에서 정밀도를 지키려고 erfc 로 계산한다.</summary>
    private static double LogCdf(double z) => Math.Log(0.5 * Erfc(-z / Math.Sqrt(2)));

    /// <summary>ln(1 − Φ(z)).</summary>
    private static double LogSurvival(double z) => Math.Log(0.5 * Erfc(z / Math.Sqrt(2)));

    /// <summary>상보 오차함수. Chebyshev 근사(Numerical Recipes erfcc 형식), 상대오차 1.2e-7 이하.</summary>
    private static readonly double[] Coefficients =
        [0.17087277, -0.82215223, 1.48851587, -1.13520398, 0.27886807, -0.18628806, 0.09678418, 0.37409196, 1.00002368];

    internal static double Erfc(double x)
    {
        var z = Math.Abs(x);
        var t = 1.0 / (1.0 + (0.5 * z));
        // Horner: -z² - 1.26551223 + t(c0 + t(c1 + ...))
        var poly = 0.0;
        foreach (var c in Coefficients)
            poly = (poly * t) + c;
        var r = t * Math.Exp(-(z * z) - 1.26551223 + (t * poly));
        return x >= 0 ? r : 2.0 - r;
    }
}

/// <summary>능력 연구에 쓸 규격. Basis = 규격을 어디서 가져왔는지(감사·화면 표시용).</summary>
public sealed record SpecLimits(double? Lsl, double? Usl, string Basis);

public static class CapabilitySpec
{
    /// <summary>
    /// 그레이딩 기준(AS-13)의 합격 경계를 규격으로 쓴다: 출하 가능한 가장 낮은 등급까지가 규격 안.
    /// IR 은 상한만, 용량은 하한만(단측), OCV 는 양측.
    /// </summary>
    public static SpecLimits FromGrading(GradingCriteria criteria, string measure)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        return measure switch
        {
            "IrMilliOhm" => new(null, criteria.Bands.Max(b => b.MaxIrMilliOhm), $"{criteria.Version} 최저 합격 등급 IR 상한"),
            "CapacityAh" => new(criteria.Bands.Min(b => b.MinCapacityAh), null, $"{criteria.Version} 최저 합격 등급 용량 하한"),
            "Ocv1V" => new(criteria.MinOcvV, criteria.MaxOcvV, $"{criteria.Version} OCV 범위"),
            _ => throw new DomainException("capability_measure", $"규격을 정할 수 없는 측정 항목입니다({measure})."),
        };
    }
}

public sealed record HistogramBin(double Lower, double Upper, int Count);

public static class Histogram
{
    /// <summary>Sturges 규칙: ⌈log2 n⌉ + 1.</summary>
    public static int SturgesBins(int n) => n <= 1 ? 1 : (int)Math.Ceiling(Math.Log2(n)) + 1;

    /// <summary>최솟값~최댓값을 같은 폭으로 나눈다. 구간은 [하한, 상한), 마지막 구간만 최댓값 포함.</summary>
    public static IReadOnlyList<HistogramBin> Build(IReadOnlyList<double> values, int bins)
    {
        if (values.Count == 0) return [];
        if (bins < 1) throw new DomainException("histogram_bins", "구간 수는 1 이상이어야 합니다.");
        var min = values.Min();
        var max = values.Max();
        if (max <= min) return [new HistogramBin(min, max, values.Count)];
        var width = (max - min) / bins;
        var counts = new int[bins];
        foreach (var v in values)
            counts[Math.Min(bins - 1, (int)((v - min) / width))]++;
        return Enumerable.Range(0, bins)
            .Select(i => new HistogramBin(min + (i * width), i == bins - 1 ? max : min + ((i + 1) * width), counts[i])).ToList();
    }
}
