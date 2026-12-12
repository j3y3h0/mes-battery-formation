using System.Globalization;
using System.Text;
using Mes.Domain.Common;
using Mes.Domain.Quality;

namespace Mes.BusinessCase.Simulation;

/// <summary>규칙 조합 × 부분군 크기 × 평균 이동 한 칸의 결과. Arl·중앙값 단위 = 부분군 수, 이동 단위 = 공정 σ(개별값).</summary>
public sealed record ArlCell(string RuleSet, int SubgroupSize, double ShiftSigma, int Runs, double Arl, double CiHalfWidth, double MedianRl, int Censored)
{
    /// <summary>이동 0(관리 상태)일 때만 의미: 부분군 1,000개당 오경보 수 = 1000 / ARL0.</summary>
    public double FalseAlarmsPer1000 => 1000.0 / Arl;
}

/// <summary>
/// B-1 / report §5-2: Western Electric 규칙 조합과 부분군 크기별 ARL(평균 발견 시점) 몬테카를로 실험.
/// 공정은 정규 N(μ, σ²), 관리한계는 참값(μ, σ)으로 고정(Phase II, 추정 오차 없음), 이동은 첫 부분군부터(zero-state).
/// 판정은 실제 SpcMonitor(15단계) 코드를 그대로 쓴다 — 시스템이 내는 신호의 ARL 이다.
/// </summary>
public static class SpcArlExperiment
{
    public sealed record RuleSetDef(string Name, WesternElectricRule[] Rules);

    public static readonly IReadOnlyList<RuleSetDef> RuleSets =
    [
        new("규칙1", [WesternElectricRule.Rule1BeyondThreeSigma]),
        new("규칙1+2", [WesternElectricRule.Rule1BeyondThreeSigma, WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma]),
        new("규칙1+4", [WesternElectricRule.Rule1BeyondThreeSigma, WesternElectricRule.Rule4EightOnOneSide]),
        new("규칙1~4", [WesternElectricRule.Rule1BeyondThreeSigma, WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma,
            WesternElectricRule.Rule3FourOfFiveBeyondOneSigma, WesternElectricRule.Rule4EightOnOneSide]),
        new("규칙1~4+범위", [WesternElectricRule.Rule1BeyondThreeSigma, WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma,
            WesternElectricRule.Rule3FourOfFiveBeyondOneSigma, WesternElectricRule.Rule4EightOnOneSide, WesternElectricRule.RangeBeyondLimit]),
    ];

    /// <summary>지금 시스템(SpcMonitor)이 켜 둔 조합.</summary>
    public const string CurrentRuleSet = "규칙1~4+범위";

    public static IReadOnlyList<ArlCell> Run(int seed, int runs, IReadOnlyList<int> sizes, IReadOnlyList<double> shifts, int cap = 20_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(runs, 1);
        ArgumentNullException.ThrowIfNull(sizes);
        ArgumentNullException.ThrowIfNull(shifts);
        var cells = new List<ArlCell>();
        foreach (var n in sizes)
        {
            var c = ControlChartConstants.For(n);
            var se = 1.0 / Math.Sqrt(n);
            var limits = new XbarRLimits(n, 0, 3 * se, -3 * se, c.D2, c.D4 * c.D2, c.D3 * c.D2);
            foreach (var shift in shifts)
            {
                // 같은 n 안에서는 이동 크기마다 같은 난수열(공통 난수) → 이동 크기 간 비교의 잡음이 줄어든다
                var rnd = new SeededRandom(unchecked((seed * 1_000) + n));
                var lengths = RuleSets.Select(_ => new int[runs]).ToArray();
                for (var r = 0; r < runs; r++)
                {
                    var rl = RunOnce(limits, shift, rnd, cap);
                    for (var k = 0; k < RuleSets.Count; k++)
                        lengths[k][r] = rl[k];
                }
                for (var k = 0; k < RuleSets.Count; k++)
                    cells.Add(Summarize(RuleSets[k].Name, n, shift, lengths[k]));
            }
        }
        return cells;
    }

    /// <summary>한 번 돌려 규칙 조합별 첫 신호 시점(1부터)을 낸다. 모든 조합이 신호를 낼 때까지(또는 cap).</summary>
    private static int[] RunOnce(XbarRLimits limits, double shift, IRandom rnd, int cap)
    {
        var monitor = new SpcMonitor("ARL", limits);
        var first = new Dictionary<WesternElectricRule, int>();
        var result = new int[RuleSets.Count];
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var t = 1; t <= cap; t++)
        {
            var values = new double[limits.SubgroupSize];
            for (var j = 0; j < values.Length; j++)
                values[j] = shift + rnd.NextGaussian();
            foreach (var s in monitor.Add(new Subgroup(t0.AddMinutes(t), values)))
                first.TryAdd(s.Rule, t);
            var done = true;
            for (var k = 0; k < RuleSets.Count; k++)
            {
                if (result[k] != 0) continue;
                var hit = RuleSets[k].Rules.Where(first.ContainsKey).Select(x => first[x]).DefaultIfEmpty(0).Min();
                if (hit > 0) result[k] = hit;
                else done = false;
            }
            if (done) return result;
        }
        for (var k = 0; k < result.Length; k++)
            if (result[k] == 0) result[k] = -cap; // 표시: 중도절단
        return result;
    }

    private static ArlCell Summarize(string name, int n, double shift, int[] raw)
    {
        var censored = raw.Count(x => x < 0);
        var xs = raw.Select(x => (double)Math.Abs(x)).ToArray();
        var mean = xs.Average();
        var sd = Math.Sqrt(xs.Sum(x => (x - mean) * (x - mean)) / Math.Max(xs.Length - 1, 1));
        var sorted = xs.Order().ToArray();
        var median = sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
        return new ArlCell(name, n, shift, xs.Length, mean, 1.96 * sd / Math.Sqrt(xs.Length), median, censored);
    }

    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    public static string ToMarkdown(IReadOnlyList<ArlCell> cells, int seed, int runs)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"> **시뮬레이션 결과(가상 공정).** 정규분포 N(μ, σ²), 관리한계 참값 고정, 이동은 첫 부분군부터. 시드 {seed}, 칸마다 {runs:#,0}회. 판정 = SpcMonitor(15단계) 실제 코드.\n\n");
        var shifts = cells.Select(c => c.ShiftSigma).Distinct().Order().ToList();
        foreach (var n in cells.Select(c => c.SubgroupSize).Distinct().Order())
        {
            sb.Append(CultureInfo.InvariantCulture, $"**부분군 크기 n = {n}** — 칸 = ARL(부분군 수, ±95 % 구간 반폭)\n\n");
            sb.Append("| 규칙 조합 |");
            foreach (var s in shifts)
                sb.Append(s == 0 ? " 이동 0 (ARL0) | 오경보 /1,000 부분군 |" : $" 이동 {F(s, "0.0")}σ |");
            sb.Append('\n').Append("|---|");
            foreach (var s in shifts)
                sb.Append(s == 0 ? "---:|---:|" : "---:|");
            sb.Append('\n');
            foreach (var rs in RuleSets)
            {
                sb.Append(CultureInfo.InvariantCulture, $"| {rs.Name} |");
                foreach (var s in shifts)
                {
                    var c = cells.Single(x => x.SubgroupSize == n && x.ShiftSigma == s && x.RuleSet == rs.Name);
                    var cell = $" {F(c.Arl, c.Arl >= 100 ? "0" : "0.0")} ± {F(c.CiHalfWidth, c.CiHalfWidth >= 10 ? "0" : "0.0")}{(c.Censored > 0 ? $" (중도절단 {c.Censored})" : "")} |";
                    sb.Append(cell);
                    if (s == 0) sb.Append(CultureInfo.InvariantCulture, $" {F(c.FalseAlarmsPer1000, "0.0")} |");
                }
                sb.Append('\n');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    // 계열색: 검증된 기본 팔레트(dataviz 레퍼런스) 범주 1~3(파랑·주황·청록), 3개는 모든 쌍 CVD 구분 통과. 글자는 글자색.
    private static readonly string[] Series = ["#257de0", "#f47230", "#00b894"];

    /// <summary>교환 곡선: 가로 = 오경보(부분군 1,000개당, 이동 0), 세로 = 주어진 이동의 ARL. 부분군 크기마다 선 하나.</summary>
    public static string ToSvg(IReadOnlyList<ArlCell> cells, double shift)
    {
        ArgumentNullException.ThrowIfNull(cells);
        const int W = 720, H = 420, left = 56, right = 132, top = 56, bottom = 52;
        var sizes = cells.Select(c => c.SubgroupSize).Distinct().Order().ToList();
        var pts = sizes.Select(n => RuleSets.Select(rs => (
            Rule: rs.Name,
            X: cells.Single(c => c.SubgroupSize == n && c.ShiftSigma == 0 && c.RuleSet == rs.Name).FalseAlarmsPer1000,
            Y: cells.Single(c => c.SubgroupSize == n && c.ShiftSigma == shift && c.RuleSet == rs.Name).Arl)).OrderBy(p => p.X).ToList()).ToList();
        var xMax = NiceCeil(pts.SelectMany(p => p).Max(p => p.X));
        var yMax = NiceCeil(pts.SelectMany(p => p).Max(p => p.Y));
        double Sx(double v) => left + (v / xMax * (W - left - right));
        double Sy(double v) => H - bottom - (v / yMax * (H - top - bottom));

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {W} {H}\" width=\"{W}\" height=\"{H}\" font-family=\"system-ui, 'Apple SD Gothic Neo', 'Malgun Gothic', sans-serif\" font-size=\"12\" role=\"img\" aria-label=\"규칙 조합별 오경보와 {F(shift, "0.0")}σ 이동 ARL 교환 곡선\">\n");
        sb.Append(CultureInfo.InvariantCulture, $"<rect width=\"{W}\" height=\"{H}\" fill=\"#ffffff\"/>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{left}\" y=\"22\" fill=\"#191919\" font-size=\"14\" font-weight=\"600\">규칙을 더하면: 오경보 ↑ · {F(shift, "0.0")}σ 이동 발견까지 부분군 수 ↓</text>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{left}\" y=\"40\" fill=\"#666666\">시뮬레이션(가상 공정, 정규분포·관리한계 참값). 아래·왼쪽일수록 좋음. 점 = 규칙 조합</text>\n");
        foreach (var t in Ticks(xMax))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<line x1=\"{F(Sx(t), "0.#")}\" x2=\"{F(Sx(t), "0.#")}\" y1=\"{top}\" y2=\"{H - bottom}\" stroke=\"#e7e7e7\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{F(Sx(t), "0.#")}\" y=\"{H - bottom + 16}\" fill=\"#666666\" text-anchor=\"middle\">{F(t, "0.#")}</text>\n");
        }
        foreach (var t in Ticks(yMax))
        {
            sb.Append(CultureInfo.InvariantCulture, $"<line x1=\"{left}\" x2=\"{W - right}\" y1=\"{F(Sy(t), "0.#")}\" y2=\"{F(Sy(t), "0.#")}\" stroke=\"#e7e7e7\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{left - 8}\" y=\"{F(Sy(t) + 4, "0.#")}\" fill=\"#666666\" text-anchor=\"end\">{F(t, "0.#")}</text>\n");
        }
        sb.Append(CultureInfo.InvariantCulture, $"<line x1=\"{left}\" x2=\"{W - right}\" y1=\"{H - bottom}\" y2=\"{H - bottom}\" stroke=\"#c2c2c2\"/>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{(left + W - right) / 2}\" y=\"{H - 12}\" fill=\"#666666\" text-anchor=\"middle\">오경보 (부분군 1,000개당, 이동 없음)</text>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<text x=\"14\" y=\"{(top + H - bottom) / 2}\" fill=\"#666666\" text-anchor=\"middle\" transform=\"rotate(-90 14 {(top + H - bottom) / 2})\">ARL ({F(shift, "0.0")}σ 이동, 부분군 수)</text>\n");
        for (var i = 0; i < sizes.Count; i++)
        {
            var color = Series[i % Series.Length];
            var path = string.Join(" ", pts[i].Select((p, k) => $"{(k == 0 ? "M" : "L")}{F(Sx(p.X), "0.#")},{F(Sy(p.Y), "0.#")}"));
            sb.Append(CultureInfo.InvariantCulture, $"<path d=\"{path}\" fill=\"none\" stroke=\"{color}\" stroke-width=\"2\"/>\n");
            foreach (var p in pts[i])
            {
                var current = p.Rule == CurrentRuleSet;
                sb.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{F(Sx(p.X), "0.#")}\" cy=\"{F(Sy(p.Y), "0.#")}\" r=\"{(current ? 6 : 4)}\" fill=\"{color}\" stroke=\"#ffffff\" stroke-width=\"2\"><title>n={sizes[i]} {p.Rule}: 오경보 {F(p.X, "0.0")}/1,000, ARL {F(p.Y, "0.0")}</title></circle>\n");
            }
            var end = pts[i][^1];
            sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{F(Sx(end.X) + 10, "0.#")}\" y=\"{F(Sy(end.Y) + 4, "0.#")}\" fill=\"#191919\">n = {sizes[i]}</text>\n");
        }
        // 규칙 조합 이름은 가운데 계열(대표 n)에만 붙인다 — 모든 점에 붙이면 겹친다
        var mid = pts[sizes.Count / 2];
        foreach (var p in mid)
            sb.Append(CultureInfo.InvariantCulture, $"<text x=\"{F(Sx(p.X), "0.#")}\" y=\"{F(Sy(p.Y) - 10, "0.#")}\" fill=\"#666666\" font-size=\"11\" text-anchor=\"middle\">{p.Rule}{(p.Rule == CurrentRuleSet ? "(현재)" : "")}</text>\n");
        sb.Append("</svg>\n");
        return sb.ToString();
    }

    private static double NiceCeil(double v)
    {
        var p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1.0, 2, 2.5, 5, 10 })
            if (m * p >= v) return m * p;
        return 10 * p;
    }

    private static IEnumerable<double> Ticks(double max)
    {
        var step = max / 5;
        for (var i = 0; i <= 5; i++)
            yield return Math.Round(i * step, 6);
    }
}
