using Mes.Application.Migration;
using Mes.Domain.Common;
using Mes.Domain.Quality;
using Mes.Domain.Tracking;

namespace Mes.Application.Tests;

/// <summary>
/// 25단계: 병행 운영 비교 도구의 정확성. 도구가 틀리면 '설명됨'이라는 판정 자체를 믿을 수 없다.
///  - quirk 없는 에뮬레이터 = 도메인 규칙(무작위 + 경계값 집중 2만 건)
///  - quirk 하나하나가 문서(MIGRATION.md R2~R5)대로 동작
///  - 어떤 조합으로도 재현 안 되는 레거시 결과는 '설명 안 됨'
/// </summary>
public class LegacyGradingTests
{
    private static readonly GradingCriteria Criteria = GradingCriteria.P55V1(DateTimeOffset.MinValue);
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 3, 0, 0, TimeSpan.Zero); // KST 12:00

    private static GradingCase Case(double cap = 55.6, double ocv0 = 3.6900, double ocv1 = 3.6885, double ir = 0.92, double hours = 72, DateTimeOffset? start = null) =>
        new("C1", "T1", "WO1", cap, ocv0, ocv1, ir, start ?? T0, (start ?? T0).AddHours(hours));

    [Fact]
    public void quirk_없는_에뮬레이터는_도메인_규칙과_같다_무작위와_경계값()
    {
        var rnd = new SeededRandom(2501);
        double Pick(double[] edges, double mean, double sd) => rnd.NextDouble() < 0.4 ? edges[rnd.Next(0, edges.Length)] : Math.Round(mean + (rnd.NextGaussian() * sd), 3);
        for (var i = 0; i < 20_000; i++)
        {
            var hours = rnd.NextDouble() < 0.3 ? 72 : 48 + (rnd.NextDouble() * 48);
            var ocv0 = Math.Round(3.69 + (rnd.NextGaussian() * 0.01), 4);
            var kTarget = Pick(new[] { 1.0, 2.0, 3.0 }, 1.0, 0.8);
            var ocv1 = rnd.NextDouble() < 0.05 ? Pick(new[] { 3.60, 3.75, 3.5999, 3.7501 }, 3.68, 0.05) : Math.Round(ocv0 - (kTarget * hours / 24 / 1000), 4);
            var x = Case(Pick(new[] { 53.0, 54.0, 55.0, 52.99, 54.99 }, 54.5, 1.0), ocv0, ocv1, Pick(new[] { 1.0, 1.2, 1.5, 1.001 }, 1.1, 0.2), hours, T0.AddMinutes(rnd.Next(0, 1440)));
            Assert.Equal(GradingEmulator.ClassifyNew(Criteria, x), GradingEmulator.Classify(Criteria, x, LegacyGradingQuirk.None));
        }
    }

    [Fact]
    public void R2_IR이_기준값과_같으면_새규칙은_포함_레거시는_한등급_아래() =>
        Assert.Equal((Grade.A, Grade.B), (GradingEmulator.ClassifyNew(Criteria, Case(ir: 1.000)), GradingEmulator.Classify(Criteria, Case(ir: 1.000), LegacyGradingQuirk.StrictIrLimit)));

    [Fact]
    public void R3_날짜경계로_센_일수는_실제_경과시간과_달라_K가_바뀐다()
    {
        // KST 00:30 화성 종료 → 79시간 뒤(KST 3일 뒤 07:30) 측정: 날짜 경계 3번 → 레거시 일수 3, 실제 3.29일
        // 전압 강하 3.2mV: 레거시 K = 3.2/3 = 1.067(B), 새 규칙 K = 3.2/3.29 = 0.972(A)
        var x = Case(ocv0: 3.6900, ocv1: 3.6868, hours: 79, start: new DateTimeOffset(2026, 11, 30, 15, 30, 0, TimeSpan.Zero));
        Assert.Equal(Grade.B, GradingEmulator.Classify(Criteria, x, LegacyGradingQuirk.CalendarDayAging));
        Assert.Equal(Grade.A, GradingEmulator.ClassifyNew(Criteria, x));
    }

    [Fact]
    public void R4_프로브_불량으로_OCV가_튀면_레거시는_양품으로_통과시킨다()
    {
        var x = Case(ocv1: 4.1500); // K 가 음수 → 모든 밴드 만족
        Assert.Equal(Grade.NG, GradingEmulator.ClassifyNew(Criteria, x));
        Assert.Equal(Grade.A, GradingEmulator.Classify(Criteria, x, LegacyGradingQuirk.NoOcvUpperLimit));
    }

    [Fact]
    public void R5_반올림없는_K는_경계값에서_부동소수점_오차로_한등급_아래()
    {
        // (3.6900 - 3.6870) × 1000 / 3 = 1.0000000000000377 (반올림하면 1.000)
        var x = Case(ocv0: 3.6900, ocv1: 3.6870, hours: 72);
        Assert.True((x.Ocv0V - x.Ocv1V) * 1000.0 / 3 > 1.0);
        Assert.Equal(Grade.A, GradingEmulator.ClassifyNew(Criteria, x));
        Assert.Equal(Grade.B, GradingEmulator.Classify(Criteria, x, LegacyGradingQuirk.UnroundedK));
    }

    [Fact]
    public void 비교는_최소_설명조합을_찾고_재현_안되는_결과는_설명안됨으로_남긴다()
    {
        var cases = new[]
        {
            Case(ir: 1.000) with { CellId = "IR" },
            Case(ocv1: 4.15) with { CellId = "OCV" },
            Case() with { CellId = "OK" },
            Case() with { CellId = "MYSTERY" },
        };
        var legacy = new Dictionary<string, Grade> { ["IR"] = Grade.B, ["OCV"] = Grade.A, ["OK"] = Grade.A, ["MYSTERY"] = Grade.C };
        var r = GradingParallelRun.Compare(Criteria, cases, legacy, new WorkOrderTotals(3, 1), 1);
        Assert.Equal((4, 1), (r.Total, r.Matched));
        Assert.Equal(LegacyGradingQuirk.StrictIrLimit, r.Mismatches.Single(m => m.Case.CellId == "IR").ExplainedBy);
        Assert.Equal(LegacyGradingQuirk.NoOcvUpperLimit, r.Mismatches.Single(m => m.Case.CellId == "OCV").ExplainedBy);
        Assert.Equal("MYSTERY", Assert.Single(r.Unexplained).Case.CellId);
        Assert.Contains("**1**", r.ToMarkdown());
    }
}
