using Mes.Contracts;
using Mes.Domain.Inventory;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Tracking;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

/// <summary>
/// 셀 32개 트레이 1개가 ERP 지시부터 그레이딩까지 가는 전체 흐름(설비 이벤트 기반).
/// 검증: 공정 순서, 인터록, 측정값 → 등급, 재고 이동, 작업지시 실적, 추적, 아웃박스.
/// </summary>
public class EndToEndFlowTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private static IReadOnlyList<CellValues> Values(int n, Func<int, Dictionary<string, double>> make) =>
        Enumerable.Range(1, n).Select(i => new CellValues(i, make(i))).ToList();

    [Fact]
    public async Task 트레이가_ERP지시부터_그레이딩까지_흐른다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        var cells = MesFixture.CellIds("CF1261201");
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, cells));

        // 1) 충방전기: 인터록 → FORMATION 시작
        var permit = await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-01", "T0001", FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()));
        Assert.True(permit.Allowed);
        _f.Clock.Advance(TimeSpan.FromHours(6));
        // 셀 1번은 용량 미달(NG), 2번은 B 등급 용량
        var r = await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.CycleCompleted, tray: "T0001", cycle: 1,
            cells: Values(32, i => new() { ["CapacityAh"] = i == 1 ? 52.0 : i == 2 ? 54.5 : 55.6, ["Ocv0V"] = 3.700 })));
        Assert.Equal(EventHandleOutcome.Processed, r.Outcome);

        // 2) 에이징 랙 72h (완료 시 디개싱 이력 자동)
        await _f.Events().HandleAsync(_f.Evt("AGR-01", EquipmentEventType.TrayLoaded, tray: "T0001"));
        _f.Clock.Advance(TimeSpan.FromHours(72));
        await _f.Events().HandleAsync(_f.Evt("AGR-01", EquipmentEventType.CycleCompleted, tray: "T0001"));

        // 3) OCV/IR
        await _f.Events().HandleAsync(_f.Evt("OCV-01", EquipmentEventType.TrayLoaded, tray: "T0001"));
        _f.Clock.Advance(TimeSpan.FromMinutes(3));
        await _f.Events().HandleAsync(_f.Evt("OCV-01", EquipmentEventType.CycleCompleted, tray: "T0001",
            cells: Values(32, i => new() { ["Ocv1V"] = 3.698, ["IrMilliOhm"] = 0.9 })));

        // 4) 그레이딩
        await _f.Events().HandleAsync(_f.Evt("GRD-01", EquipmentEventType.TrayLoaded, tray: "T0001"));
        _f.Clock.Advance(TimeSpan.FromMinutes(4));
        await _f.Events().HandleAsync(_f.Evt("GRD-01", EquipmentEventType.CycleCompleted, tray: "T0001"));

        await using var db = _f.NewDb();
        var all = await db.Cells.AsNoTracking().ToListAsync();
        Assert.Equal(CellStatus.Scrapped, all.Single(c => c.Id == cells[0]).Status);
        Assert.Equal(Grade.B, all.Single(c => c.Id == cells[1]).Grade);
        Assert.Equal(30, all.Count(c => c.Grade == Grade.A));
        Assert.All(all.Where(c => c.Grade is not null), c => Assert.Equal("GC-P55-v1", c.GradingCriteriaVersion));

        // 재고: 입고 32 → 투입 32 → A 30, B 1, 폐기 1
        var stock = await _f.Inventory().GetStockAsync();
        Assert.Equal(30, stock.Single(s => s.Location == "FG-A").Quantity);
        Assert.Equal(1, stock.Single(s => s.Location == "FG-B").Quantity);
        Assert.Equal(1, stock.Single(s => s.Location == Locations.Scrap).Quantity);
        Assert.Equal(0, stock.Single(s => s.Location == Locations.Wip).Quantity);
        Assert.Empty(await _f.Inventory().VerifyAsync());

        // 작업지시 실적 자동 반영
        var w = await _f.WorkOrders().GetAsync(wo);
        Assert.Equal("InProgress", w.Status);
        Assert.Equal((31, 1), (w.GoodQty, w.DefectQty));

        // 역추적: 셀 → 설비·레시피·트레이 + 같은 트레이 동료 31개
        var trace = await _f.Tracking().TraceBackwardAsync(cells[5]);
        Assert.Equal(new[] { "FORMATION", "AGING", "DEGAS", "OCV_IR", "GRADING" }, trace.Steps.Select(s => s.OperationCode));
        Assert.Equal(("CHG-01", 1), (trace.Steps[0].EquipmentId, trace.Steps[0].RecipeVersion));
        Assert.Equal(31, trace.FormationTrayMates.Count);
        Assert.Equal(0.9, trace.Measurement!.IrMilliOhm);

        // 정방향: 레시피 v1 로 CHG-01 에서 만든 셀 = 32개
        var fwd = await _f.Tracking().TraceForwardAsync(new ForwardTraceQuery(EquipmentId: "CHG-01", RecipeCode: FactorySeed.FormationRecipe, RecipeVersion: 1));
        Assert.Equal(32, fwd.Count);

        // ERP 아웃박스: 재고 이동(입고, 투입, 생산입고 A/B, 폐기) 5건
        Assert.Equal(5, await db.OutboxMessages.CountAsync());
        // 생산 카운트(OEE 입력)
        Assert.Equal(4, await db.ProductionCounts.CountAsync());
    }

    [Fact]
    public async Task 인터록_거부시_공정이_시작되지_않고_치명알람과_감사로그가_남는다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0002", wo, MesFixture.CellIds("CF1261202")));
        var sp = MesFixture.GoodSetpoints().ToDictionary(k => k.Key, v => v.Value);
        sp[FormationRecipeParameters.ChargeCurrentA] = 22; // 0.4C 로 잘못 설정
        var permit = await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-02", "T0002", FactorySeed.FormationRecipe, 1, sp));
        Assert.False(permit.Allowed);
        Assert.Contains(permit.Violations, v => v.Contains("ChargeCurrentA"));

        await using var db = _f.NewDb();
        Assert.All(await db.Cells.ToListAsync(), c => Assert.Equal(CellStatus.Waiting, c.Status));
        var alarm = await db.Alarms.SingleAsync();
        Assert.Equal(("INTERLOCK_REJECT", AlarmSeverity.Critical), (alarm.Code, alarm.Severity));
        Assert.Contains("alarm:CHG-02:INTERLOCK_REJECT", _f.Notifier.Calls);
        Assert.Equal(1, await db.AuditEntries.CountAsync(a => a.EntityType == "Interlock"));
        Assert.Equal(0, await db.InventoryTransactions.CountAsync(t => t.Type == MovementType.Issue));

        // 설정 고친 뒤 재요청 → 허용
        Assert.True((await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-02", "T0002", FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()))).Allowed);
    }

    [Fact]
    public async Task 미승인_새버전이_설비에_로드되면_거부된다()
    {
        await _f.MasterData(Users.Maintenance).CreateDraftAsync(FactorySeed.FormationRecipe, "전류 상향 시험", null);
        var wo = await _f.ReleasedErpOrderAsync();
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0003", wo, MesFixture.CellIds("CF1261203")));
        var p = await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-03", "T0003", FactorySeed.FormationRecipe, 2, MesFixture.GoodSetpoints()));
        Assert.False(p.Allowed);
        Assert.Contains(p.Violations, v => v.StartsWith("RecipeNotApproved"));
    }

    [Fact]
    public async Task 같은_설비_이벤트가_다시_와도_한번만_처리된다()
    {
        var e = _f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Alarm, key: "CHG-01:STATE:77");
        Assert.Equal(EventHandleOutcome.Processed, (await _f.Events().HandleAsync(e)).Outcome);
        Assert.Equal(EventHandleOutcome.Duplicate, (await _f.Events().HandleAsync(e)).Outcome);
        await using var db = _f.NewDb();
        Assert.Equal(1, await db.DowntimeEvents.CountAsync());
    }

    [Fact]
    public async Task 충방전기_트레이로드는_무시되고_StartPermit_경로로만_시작한다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0004", wo, MesFixture.CellIds("CF1261204")));
        var r = await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.TrayLoaded, tray: "T0004"));
        Assert.Equal(EventHandleOutcome.Ignored, r.Outcome);
    }

    [Fact]
    public async Task 공정을_건너뛴_설비_이벤트는_거부된다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0005", wo, MesFixture.CellIds("CF1261205")));
        var ex = await Assert.ThrowsAsync<Mes.Domain.Common.DomainException>(() =>
            _f.Events().HandleAsync(_f.Evt("OCV-01", EquipmentEventType.TrayLoaded, tray: "T0005")));
        Assert.Equal("tray_nothing_to_start", ex.Code);
    }
}
