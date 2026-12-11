using Mes.Aps;
using Mes.Domain.Planning;

namespace Mes.Aps.Tests;

/// <summary>B-2: CP-SAT 배정이 제약을 지키고, 기준선보다 나쁘지 않으며, 같은 입력이면 같은 답을 내는지.</summary>
public class CpSatSchedulerTests
{
    private static readonly ApsRecipe A = new("A", 390, ["CHG-01", "CHG-02"]);
    private static readonly ApsRecipe B = new("B", 480, ["CHG-01"]);

    /// <summary>
    /// 기준선이 손해 보는 작은 예: 베이 2개짜리 설비 2대. A 가 먼저 와서 CHG-01 을 잡으면 B(CHG-01 전용)는 A 가 끝나고 전환까지 기다린다.
    /// 최적은 A 를 CHG-02 로 보내 CHG-01 을 B 에 비워 두는 것.
    /// </summary>
    private static ApsProblem Trap() => new(
        [new ApsCharger("CHG-01", 2, [], [], null), new ApsCharger("CHG-02", 2, [], [], null)],
        [A, B],
        [new ApsJob("T1", "A", 0, 400), new ApsJob("T2", "B", 5, 500), new ApsJob("T3", "B", 10, 500), new ApsJob("T4", "A", 15, 420)],
        changeoverMinutes: 30, noLoad: []);

    [Fact]
    public void 기준선이_놓친_배정을_찾고_제약을_지킨다()
    {
        var p = Trap();
        var fifo = CpSatScheduler.Objective(p, FifoDispatcher.Plan(p).Assignments);
        var greedy = CpSatScheduler.Objective(p, GreedyDispatcher.Plan(p).Assignments);
        var r = CpSatScheduler.Solve(p, maxDeterministicTime: 2);
        Assert.Empty(ApsValidator.Violations(p, r.Plan.Assignments));
        Assert.Equal("Optimal", r.Info.Status);
        Assert.False(r.Info.FellBack);
        Assert.True(r.Info.Objective < Math.Min(fifo, greedy), $"cp {r.Info.Objective} fifo {fifo} greedy {greedy}");
        Assert.Equal(0, ApsMetrics.Of(p, r.Plan.Assignments).TotalTardinessMinutes);
        Assert.Equal(0, r.Info.Gap);
    }

    [Fact]
    public void 같은_입력이면_같은_계획()
    {
        var s = new ApsScenario(Seed: 5, Days: 1, TraysPerDay: 40).Build();
        var a = CpSatScheduler.Solve(s, 1.0);
        var b = CpSatScheduler.Solve(s, 1.0);
        Assert.Equal(a.Plan.Assignments, b.Plan.Assignments);
        Assert.Empty(ApsValidator.Violations(s, a.Plan.Assignments));
        Assert.True(a.Info.Objective <= a.Info.BaselineObjective);
    }

    [Fact]
    public void 롤링_계획의_확정_배정을_이어_붙여도_전체_문제의_제약을_지킨다()
    {
        var full = new ApsScenario(Seed: 3, Days: 2, TraysPerDay: 60).Build();
        var r = RollingPlanner.Run(full, p => CpSatScheduler.Solve(p, 0.5), CpSatScheduler.Name);
        Assert.Equal(full.Jobs.Count, r.Assignments.Count);
        Assert.Empty(ApsValidator.Violations(full, r.Assignments));
        Assert.True(r.Steps.Count >= 4);

        // 기준선을 같은 롤링 틀에 넣어도 제약을 지킨다(틀 자체 검증)
        var g = RollingPlanner.Run(full, p => new ApsSolveResult(GreedyDispatcher.Plan(p), new ApsSolveInfo("RULE", 0, 0, 0, 0, 0, p.Jobs.Count, 0, false)), GreedyDispatcher.Name);
        Assert.Empty(ApsValidator.Violations(full, g.Assignments));
    }

    [Fact]
    public void 시나리오는_가정대로_만들어지고_비교표를_낸다()
    {
        var sc = new ApsScenario(Seed: 1, Days: 7);
        var p = sc.Build();
        Assert.InRange(p.Jobs.Count, 7 * 85, 7 * 115);
        Assert.InRange(p.Jobs.Count(j => j.Recipe == ApsScenario.P60.Code) / (double)p.Jobs.Count, 0.15, 0.25);
        Assert.Single(p.Chargers[0].Downtime); // 일요일 PM 1번
        Assert.Equal(new TimeWindow((6 * 1440) + 480, (6 * 1440) + 720), p.Chargers[0].Downtime[0]);
        var rows = new[] { ApsReport.Evaluate(p, FifoDispatcher.Name, FifoDispatcher.Plan(p).Assignments, 7 * 1440) };
        var md = ApsReport.ToMarkdown(sc, rows, []);
        Assert.Contains("시뮬레이션", md, StringComparison.Ordinal);
        Assert.Contains($"| {FifoDispatcher.Name} |", md, StringComparison.Ordinal);
        Assert.Equal(0, rows[0].Violations);
    }
}
