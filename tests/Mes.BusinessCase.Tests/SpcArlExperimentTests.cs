using Mes.BusinessCase.Simulation;

namespace Mes.BusinessCase.Tests;

/// <summary>
/// B-1(report §5-2): 규칙 조합·부분군 크기별 ARL 실험. 숫자 자체가 아니라 이론값과의 일치·단조성을 확인한다.
/// 이론값: 규칙1 단독 ARL0 = 1/0.0027 ≈ 370.4, 규칙1~4 ARL0 ≈ 91.75(Champ &amp; Woodall 1987),
/// 규칙1 단독·n=5·1σ 이동 ARL = 1/[Φ(−3+√5) + Φ(−3−√5)] ≈ 4.49.
/// </summary>
public class SpcArlExperimentTests
{
    private static readonly IReadOnlyList<ArlCell> N5 = SpcArlExperiment.Run(seed: 3, runs: 3000, sizes: [5], shifts: [0, 1.0]);

    private static ArlCell Cell(IReadOnlyList<ArlCell> cells, string rules, int n, double shift) =>
        cells.Single(c => c.RuleSet == rules && c.SubgroupSize == n && c.ShiftSigma == shift);

    [Fact]
    public void 이론_ARL과_몬테카를로_결과가_맞는다()
    {
        Assert.InRange(Cell(N5, "규칙1", 5, 0).Arl, 345, 400);
        Assert.InRange(Cell(N5, "규칙1~4", 5, 0).Arl, 84, 100);
        Assert.InRange(Cell(N5, "규칙1", 5, 1.0).Arl, 4.2, 4.8);
        Assert.All(N5, c => Assert.Equal(0, c.Censored));
    }

    [Fact]
    public void 규칙을_더하면_빨리_찾는_대신_오경보가_는다()
    {
        string[] order = ["규칙1", "규칙1+2", "규칙1~4", "규칙1~4+범위"];
        for (var i = 1; i < order.Length; i++)
        {
            Assert.True(Cell(N5, order[i], 5, 0).Arl < Cell(N5, order[i - 1], 5, 0).Arl, $"{order[i]} ARL0");
            Assert.True(Cell(N5, order[i], 5, 0).FalseAlarmsPer1000 > Cell(N5, order[i - 1], 5, 0).FalseAlarmsPer1000);
        }
        Assert.True(Cell(N5, "규칙1~4", 5, 1.0).Arl < Cell(N5, "규칙1", 5, 1.0).Arl);
        // 범위(R) 규칙은 평균 이동과 무관 → 이동 감지는 거의 같고 오경보만 는다
        Assert.InRange(Cell(N5, "규칙1~4+범위", 5, 1.0).Arl, Cell(N5, "규칙1~4", 5, 1.0).Arl * 0.9, Cell(N5, "규칙1~4", 5, 1.0).Arl);
    }

    [Fact]
    public void 부분군이_크면_같은_이동을_빨리_찾고_결과는_시드로_재현된다()
    {
        var a = SpcArlExperiment.Run(seed: 9, runs: 400, sizes: [3, 8], shifts: [1.0]);
        Assert.True(Cell(a, "규칙1", 8, 1.0).Arl < Cell(a, "규칙1", 3, 1.0).Arl);
        Assert.Equal(a, SpcArlExperiment.Run(seed: 9, runs: 400, sizes: [3, 8], shifts: [1.0]));
        Assert.NotEqual(a, SpcArlExperiment.Run(seed: 10, runs: 400, sizes: [3, 8], shifts: [1.0]));
    }

    [Fact]
    public void 마크다운과_SVG에_시뮬레이션_표시와_모든_조합이_들어간다()
    {
        var md = SpcArlExperiment.ToMarkdown(N5, seed: 3, runs: 3000);
        Assert.Contains("시뮬레이션", md, StringComparison.Ordinal);
        Assert.All(SpcArlExperiment.RuleSets, r => Assert.Contains($"| {r.Name} |", md, StringComparison.Ordinal));
        var svg = SpcArlExperiment.ToSvg(N5, shift: 1.0);
        Assert.StartsWith("<svg", svg, StringComparison.Ordinal);
        Assert.Contains("시뮬레이션", svg, StringComparison.Ordinal);
        Assert.Throws<ArgumentOutOfRangeException>(() => SpcArlExperiment.Run(1, 0, [5], [0]));
    }
}
