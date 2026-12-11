using Mes.BusinessCase.Simulation;

namespace Mes.BusinessCase.Tests;

/// <summary>35단계 전/후 시뮬레이션의 성질(숫자 자체가 아니라 규칙): 결정성, 같은 진실, 메커니즘이 만드는 차이.</summary>
public class ImpactSimulationTests
{
    private static readonly ImpactResult R34 = ImpactSimulation.Run(34);

    [Fact]
    public void 같은_시드면_같은_결과_다른_시드면_다른_결과()
    {
        Assert.Equal(R34.AsIs, ImpactSimulation.Run(34).AsIs);
        Assert.Equal(R34.ToBe, ImpactSimulation.Run(34).ToBe);
        Assert.NotEqual(R34.World, ImpactSimulation.Run(35).World);
    }

    [Fact]
    public void 두_모드는_같은_진실을_본다()
    {
        Assert.Equal((R34.AsIs.TrueStops, R34.AsIs.MicroStops), (R34.ToBe.TrueStops, R34.ToBe.MicroStops));
        Assert.Equal(R34.AsIs.AvailabilityTrue, R34.ToBe.AvailabilityTrue);
        Assert.Equal(R34.AsIs.OeeTrue, R34.ToBe.OeeTrue);
        Assert.True(R34.World.Stops > 100 && R34.World.RawAlarms > R34.World.Stops);
    }

    [Fact]
    public void TO_BE_가용률은_실제와_같고_AS_IS는_빠진_정지만큼_부풀려진다()
    {
        Assert.Equal(R34.ToBe.AvailabilityTrue, R34.ToBe.AvailabilityReported, 3);
        Assert.True(R34.AsIs.AvailabilityReported > R34.AsIs.AvailabilityTrue);
        // OEE 총량은 '양품 × 이상 사이클 ÷ 계획 시간'이라 비가동 기록과 무관 — 틀리는 건 손실의 분해(가용률 vs 성능)
        Assert.Equal(R34.AsIs.OeeTrue, R34.AsIs.OeeReported, 3);
        Assert.True(R34.AsIs.UnclassifiedLossRatio > R34.ToBe.UnclassifiedLossRatio);
    }

    [Fact]
    public void 인터록이_있으면_범위밖_레시피는_영향셀_0()
    {
        Assert.Equal(2, R34.World.RecipeIncidents);
        Assert.Equal((0, 0.0), (R34.ToBe.RecipeAffectedCells, R34.ToBe.RecipeDetectHoursAvg));
        Assert.True(R34.AsIs.RecipeDetectHoursAvg > 78, "AS-IS 는 첫 트레이가 OCV(약 79h)에 닿은 뒤 일보에서 발견");
        Assert.True(R34.AsIs.RecipeAffectedCells > 2000);
    }

    [Fact]
    public void SPC는_IR_드리프트를_일보보다_먼저_찾는다()
    {
        Assert.Equal(0, R34.ToBe.DriftUndetected);
        Assert.True(R34.ToBe.DriftDetectHoursAvg < R34.AsIs.DriftDetectHoursAvg);
        Assert.True(R34.ToBe.DriftAffectedCells < R34.AsIs.DriftAffectedCells);
        Assert.True(R34.ToBe.DriftDetectHoursAvg <= R34.Assumptions.DriftRampHours, "램프가 끝나기 전에 신호");
    }

    [Fact]
    public void 재고_차이와_알람_역추적()
    {
        Assert.True(R34.ToBe.InventoryMismatchPerDay < R34.AsIs.InventoryMismatchPerDay);
        Assert.True(R34.ToBe.AlarmsPer10Min < R34.AsIs.AlarmsPer10Min);
        Assert.True(R34.ToBe.AlarmPeakPer10Min < R34.AsIs.AlarmPeakPer10Min);
        Assert.Equal(1.0, R34.ToBe.TraceableBySystemRatio);
        Assert.True(R34.AsIs.TraceableBySystemRatio < 0.5, "클레임(14일+)이 올 때쯤 트레이는 이미 재사용(약 4.5일 주기)");
        Assert.True(double.IsNaN(R34.AsIs.DowntimeOnTimeRate), "AS-IS 는 기한 개념 없음");
    }

    [Fact]
    public void 여러_시드_요약표는_시뮬레이션임을_밝힌다()
    {
        var md = ImpactReport.ToMarkdown(Enumerable.Range(1, 3).Select(s => ImpactSimulation.Run(s)).ToList(), headlineSeed: 2);
        Assert.Contains("시뮬레이션", md, StringComparison.Ordinal);
        Assert.Contains("| 비가동 사유 기록률 |", md, StringComparison.Ordinal);
        Assert.Contains("시드 1~3", md, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3, 5, 34 }, "1~3, 5, 34")]
    [InlineData(new[] { 7 }, "7")]
    [InlineData(new[] { 1, 2 }, "1~2")]
    public void 시드_범위는_연속_구간으로_묶어_표기한다(int[] seeds, string expected)
        => Assert.Equal(expected, ImpactReport.SeedRuns(seeds));

    [Fact]
    public void RESULTS_문서의_표는_시뮬레이션_출력과_같다()
    {
        var seeds = Enumerable.Range(1, 10).Append(34);
        var table = ImpactReport.ToMarkdown(seeds.Select(s => ImpactSimulation.Run(s)).ToList(), 34).Replace("\r\n", "\n");
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        var doc = File.ReadAllText(Path.Combine(d!.FullName, "docs", "business", "RESULTS.md")).Replace("\r\n", "\n");
        Assert.Contains(table.TrimEnd(), doc);
    }
}
