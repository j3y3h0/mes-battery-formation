using Mes.Domain.Common;
using Mes.Domain.Planning;

namespace Mes.Domain.Tests.Planning;

/// <summary>
/// B-2: 충방전기 배정 문제의 제약 검증기와 기준선 디스패처(현재 규칙).
/// 시간 단위 = 분(계획 원점 기준). 가정: 충방전기 한 대는 한 번에 한 레시피만(챔버 프로그램 공유), 레시피를 바꾸면 전환 시간.
/// </summary>
public class ApsTests
{
    private static readonly ApsRecipe P55 = new("P55", 390, ["CHG-01", "CHG-02"]);
    private static readonly ApsRecipe P60 = new("P60", 480, ["CHG-01"]);

    private static ApsProblem Problem(IReadOnlyList<ApsJob> jobs, int bays = 2, IReadOnlyList<TimeWindow>? noLoad = null,
        IReadOnlyList<TimeWindow>? down1 = null, IReadOnlyList<RunningTray>? running1 = null, string? last1 = null) =>
        new([
                new ApsCharger("CHG-01", bays, down1 ?? [], running1 ?? [], last1 is null ? null : new LastRecipe(last1, 0)),
                new ApsCharger("CHG-02", bays, [], [], null),
            ],
            [P55, P60], jobs, changeoverMinutes: 30, noLoad: noLoad ?? []);

    [Fact]
    public void 검증기는_제약_위반을_하나씩_찾아낸다()
    {
        var p = Problem([new("T1", "P55", 0, 600), new("T2", "P60", 0, 600), new("T3", "P55", 100, 600)], bays: 1,
            noLoad: [new TimeWindow(700, 760)], down1: [new TimeWindow(2000, 2100)]);
        var ok = new List<ApsAssignment>
        {
            new("T1", "CHG-02", 0, 390),
            new("T2", "CHG-01", 0, 480),
            new("T3", "CHG-02", 390, 780),
        };
        Assert.Empty(ApsValidator.Violations(p, ok));

        Assert.Contains(ApsValidator.Violations(p, [ok[0], ok[1], ok[2] with { Start = 50, End = 440 }]), v => v.Contains("도착 전", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [ok[0], ok[1] with { ChargerId = "CHG-02" }, ok[2]]), v => v.Contains("호환", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [ok[0], ok[1], ok[2] with { Start = 300, End = 690 }]), v => v.Contains("베이", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [ok[0], ok[1], ok[2] with { Start = 720, End = 1110 }]), v => v.Contains("로딩 금지", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [ok[0], ok[1] with { Start = 1700, End = 2180 }, ok[2]]), v => v.Contains("정비", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [ok[0], ok[1], ok[2] with { End = 700 }]), v => v.Contains("공정 시간", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [ok[0], ok[1]]), v => v.Contains("T3", StringComparison.Ordinal) && v.Contains("배정 안", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [.. ok, ok[2]]), v => v.Contains("두 번", StringComparison.Ordinal));
    }

    [Fact]
    public void 한_충방전기에서_다른_레시피는_겹칠_수_없고_전환_시간이_필요하다()
    {
        var p = Problem([new("T1", "P55", 0, 9999), new("T2", "P60", 0, 9999)], bays: 2);
        Assert.Contains(ApsValidator.Violations(p, [new("T1", "CHG-01", 0, 390), new("T2", "CHG-01", 0, 480)]), v => v.Contains("레시피", StringComparison.Ordinal));
        Assert.Contains(ApsValidator.Violations(p, [new("T1", "CHG-01", 0, 390), new("T2", "CHG-01", 400, 880)]), v => v.Contains("전환", StringComparison.Ordinal));
        Assert.Empty(ApsValidator.Violations(p, [new("T1", "CHG-01", 0, 390), new("T2", "CHG-01", 420, 900)]));

        // 계획 시작 때 이미 돌고 있는 트레이(P55, 200분에 끝남)와 직전 레시피도 같은 규칙
        var running = Problem([new("T2", "P60", 0, 9999)], running1: [new RunningTray("T0", "P55", 200)]);
        Assert.Contains(ApsValidator.Violations(running, [new("T2", "CHG-01", 210, 690)]), v => v.Contains("전환", StringComparison.Ordinal));
        Assert.Empty(ApsValidator.Violations(running, [new("T2", "CHG-01", 230, 710)]));
        var last = Problem([new("T2", "P60", 0, 9999)], last1: "P55");
        Assert.Contains(ApsValidator.Violations(last, [new("T2", "CHG-01", 10, 490)]), v => v.Contains("전환", StringComparison.Ordinal));
    }

    [Fact]
    public void 선착순_디스패처는_추월하지_않고_가장_빠른_빈_설비에_넣는다()
    {
        // 베이 1개씩. T1(P55)·T2(P60)·T3(P55) 순서로 도착. T2 는 CHG-01 만 → T1 이 CHG-01 을 잡으면 T2 는 기다리고, T3 은 추월 못 함
        var p = Problem([new("T1", "P55", 0, 600), new("T2", "P60", 10, 600), new("T3", "P55", 20, 600)], bays: 1);
        var plan = FifoDispatcher.Plan(p);
        Assert.Empty(ApsValidator.Violations(p, plan.Assignments));
        var a = plan.Assignments.ToDictionary(x => x.TrayId);
        Assert.Equal(("CHG-01", 0), (a["T1"].ChargerId, a["T1"].Start));
        Assert.Equal(("CHG-01", 420), (a["T2"].ChargerId, a["T2"].Start)); // 390 + 전환 30
        Assert.True(a["T3"].Start >= a["T2"].Start); // 추월 없음 — CHG-02 가 비어 있어도 앞 트레이보다 먼저 못 들어감
        Assert.Equal("선착순(추월 없음)", plan.Method);
    }

    [Fact]
    public void 빈_설비_우선_디스패처는_추월을_허용한다()
    {
        var p = Problem([new("T1", "P55", 0, 600), new("T2", "P60", 10, 600), new("T3", "P55", 20, 600)], bays: 1);
        var plan = GreedyDispatcher.Plan(p);
        Assert.Empty(ApsValidator.Violations(p, plan.Assignments));
        var a = plan.Assignments.ToDictionary(x => x.TrayId);
        Assert.Equal(("CHG-02", 20), (a["T3"].ChargerId, a["T3"].Start)); // 빈 CHG-02 에 바로
        Assert.Equal(420, a["T2"].Start);
    }

    [Fact]
    public void 장기_대기_예약은_굶는_레시피를_위해_설비를_비운다()
    {
        // 베이 1개씩. CHG-02 가 T2 로 바쁠 때 T3(P55)이 오면, 예약 없는 규칙은 비어 있는 CHG-01 에 넣어 P60(B1)을 또 밀어낸다.
        var p = Problem([new("T1", "P55", 0, 9999), new("T2", "P55", 5, 9999), new("B1", "P60", 10, 9999), new("T3", "P55", 400, 9999)], bays: 1);
        var plain = GreedyDispatcher.Plan(p).Assignments.ToDictionary(a => a.TrayId);
        Assert.Equal(("CHG-01", 400), (plain["T3"].ChargerId, plain["T3"].Start));
        Assert.Equal(820, plain["B1"].Start); // T3 끝(790) + 전환 30

        var reserved = GreedyDispatcher.Plan(p, reserveAfterMinutes: 120);
        Assert.Empty(ApsValidator.Violations(p, reserved.Assignments));
        var a = reserved.Assignments.ToDictionary(x => x.TrayId);
        Assert.Equal(("CHG-01", 420), (a["B1"].ChargerId, a["B1"].Start)); // T1 끝(390) + 전환 30
        Assert.Equal("CHG-02", a["T3"].ChargerId);
        Assert.Equal(GreedyDispatcher.ReservedName(120), reserved.Method);
        Assert.Contains("2 h", reserved.Method, StringComparison.Ordinal);
    }

    [Fact]
    public void 디스패처는_로딩_금지_시간과_정비_창을_피한다()
    {
        var p = Problem([new("T1", "P55", 700, 2000), new("T2", "P55", 0, 2000)], bays: 1,
            noLoad: [new TimeWindow(690, 780)], down1: [new TimeWindow(0, 100)]);
        foreach (var plan in new[] { FifoDispatcher.Plan(p), GreedyDispatcher.Plan(p) })
        {
            Assert.Empty(ApsValidator.Violations(p, plan.Assignments));
            var a = plan.Assignments.ToDictionary(x => x.TrayId);
            Assert.True(a["T1"].Start >= 780, plan.Method);
        }
    }

    [Fact]
    public void 지표는_지연_대기_전환_가동률을_계산한다()
    {
        var p = Problem([new("T1", "P55", 0, 390), new("T2", "P60", 0, 500)], bays: 1);
        var m = ApsMetrics.Of(p, [new("T1", "CHG-01", 0, 390), new("T2", "CHG-01", 420, 900)]);
        Assert.Equal(2, m.Trays);
        Assert.Equal(900, m.Makespan);
        Assert.Equal(400, m.TotalTardinessMinutes);
        Assert.Equal(1, m.LateTrays);
        Assert.Equal(210, m.AvgWaitMinutes, 6);
        Assert.Equal(420, m.MaxWaitMinutes);
        Assert.Equal(1, m.Changeovers);
        Assert.Equal((390.0 + 480) / (2 * 900), m.BayUtilization, 6); // 베이 2개(충방전기 2대 × 1) × 900분
    }

    [Fact]
    public void 문제_정의가_틀리면_거부한다()
    {
        Assert.Equal("aps_recipe", Assert.Throws<DomainException>(() => Problem([new("T1", "X", 0, 10)])).Code);
        Assert.Equal("aps_tray", Assert.Throws<DomainException>(() => Problem([new("T1", "P55", 0, 10), new("T1", "P55", 0, 10)])).Code);
        Assert.Equal("aps_charger", Assert.Throws<DomainException>(() =>
            new ApsProblem([new ApsCharger("CHG-01", 0, [], [], null)], [P55], [], 30, [])).Code);
        var orphan = new ApsProblem([new ApsCharger("CHG-09", 1, [], [], null)], [P55], [new ApsJob("T1", "P55", 0, 10)], 30, []);
        Assert.Equal("aps_infeasible", Assert.Throws<DomainException>(() => FifoDispatcher.Plan(orphan)).Code);
        Assert.Equal("aps_infeasible", Assert.Throws<DomainException>(() => GreedyDispatcher.Plan(orphan)).Code);
    }
}
