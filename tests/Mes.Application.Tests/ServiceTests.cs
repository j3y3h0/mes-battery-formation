using Mes.Application.Audit;
using Mes.Application.MasterData;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

public class RecipeServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task 레시피_작성_제출_승인_흐름과_권한_감사로그()
    {
        var maint = _f.MasterData(Users.Maintenance);
        var v = await maint.CreateDraftAsync(FactorySeed.FormationRecipe, "충전 전류 상향", new[]
        {
            new RecipeParameterDto("ChargeCurrentA", "A", 11.5, 11.0, 12.0),
        });
        Assert.Equal(2, v.Version);
        await _f.MasterData(Users.Maintenance).SubmitAsync(FactorySeed.FormationRecipe, 2);

        await Assert.ThrowsAsync<ForbiddenException>(() => _f.MasterData(Users.Maintenance).ApproveAsync(FactorySeed.FormationRecipe, 2));
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.MasterData(Users.Operator).CreateDraftAsync(FactorySeed.FormationRecipe, "x", null));
        await _f.MasterData(Users.Quality).ApproveAsync(FactorySeed.FormationRecipe, 2);

        var r = await _f.MasterData(Users.Operator).GetRecipeAsync(FactorySeed.FormationRecipe);
        Assert.Equal(2, r.ActiveVersion);
        Assert.Equal("Superseded", r.Versions[0].Status);

        var audit = await _f.Audit(Users.Quality).SearchAsync(new AuditQuery("Recipe", FactorySeed.FormationRecipe, null, null, null));
        Assert.Equal(3, audit.Total);
        var approve = audit.Items.Single(a => a.Action == "Approve");
        Assert.Equal("qa.lee", approve.Actor);
        Assert.Contains("ActiveVersion", approve.ChangedFields);
        Assert.Contains("\"ActiveVersion\":1", approve.BeforeJson);
    }

    [Fact]
    public async Task 사안눈_원칙은_역할이_있어도_자기_레시피는_승인불가()
    {
        var both = new UserContext("dual.user", new HashSet<Role> { Role.Maintenance, Role.Quality });
        await _f.MasterData(both).CreateRecipeAsync("RCP-FORM-P60", OperationCodes.Formation, "CELL-P55");
        await _f.MasterData(both).CreateDraftAsync("RCP-FORM-P60", "init", new[] { new RecipeParameterDto("A", "", 1, 0, 2) });
        await _f.MasterData(both).SubmitAsync("RCP-FORM-P60", 1);
        var ex = await Assert.ThrowsAsync<DomainException>(() => _f.MasterData(both).ApproveAsync("RCP-FORM-P60", 1));
        Assert.Equal("recipe_four_eyes", ex.Code);
        await _f.MasterData(Users.Quality).RejectAsync("RCP-FORM-P60", 1, "근거 부족");
        Assert.Equal("Rejected", (await _f.MasterData(Users.Quality).GetRecipeAsync("RCP-FORM-P60")).Versions[0].Status);
        await Assert.ThrowsAsync<DomainException>(() => _f.MasterData(both).CreateRecipeAsync("RCP-FORM-P60", OperationCodes.Formation, "CELL-P55"));
    }

    [Fact]
    public async Task 설비_사이클타임_변경은_감사로그에_전후값이_남는다()
    {
        await _f.MasterData(Users.Maintenance).UpdateIdealCycleTimeAsync("CHG-01", 380, "프로그램 개선");
        var a = (await _f.Audit(Users.Admin).SearchAsync(new AuditQuery("Equipment", "CHG-01", "maint.kim", null, null))).Items.Single();
        Assert.Equal("IdealCycleMinutes", a.ChangedFields);
        Assert.Equal("프로그램 개선", a.Reason);
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Audit(Users.Operator).SearchAsync(new AuditQuery(null, null, null, null, null)));
        await Assert.ThrowsAsync<NotFoundException>(() => _f.MasterData(Users.Maintenance).UpdateIdealCycleTimeAsync("NOPE", 1, "x"));
        Assert.Equal(9, (await _f.MasterData(Users.Operator).GetEquipmentAsync()).Count);
        Assert.Equal(5, (await _f.MasterData(Users.Operator).GetReasonCodesAsync(ReasonCategory.Defect)).Count);
        Assert.Single(await _f.MasterData(Users.Operator).GetRecipesAsync());
    }
}

public class WorkOrderServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task ERP_수신은_멱등이고_ERP_취소_메시지로_취소된다()
    {
        var dto = new ErpWorkOrderDto("PO-9", FactorySeed.Item, 3200, new DateOnly(2026, 12, 2), "F1", "RELEASED");
        var a = await _f.WorkOrders().ReceiveFromErpAsync(dto);
        var b = await _f.WorkOrders().ReceiveFromErpAsync(dto);
        Assert.Equal(a.No, b.No);
        Assert.Equal(1, (await _f.WorkOrders().ListAsync(null)).Total);
        await Assert.ThrowsAsync<DomainException>(() => _f.WorkOrders().CancelAsync(a.No));
        var c = await _f.WorkOrders().ReceiveFromErpAsync(dto with { Status = "CANCELLED" });
        Assert.Equal("Cancelled", c.Status);
        await Assert.ThrowsAsync<NotFoundException>(() => _f.WorkOrders().ReceiveFromErpAsync(dto with { ErpOrderNo = "PO-10", ItemCode = "NOPE" }));
    }

    [Fact]
    public async Task 분할_완료_실적수정_마감()
    {
        var no = await _f.ReleasedErpOrderAsync("PO-11", 3200);
        var child = await _f.WorkOrders().SplitAsync(no, 1600);
        Assert.Equal($"{no}-S1", child.No);
        Assert.Equal("Split", child.Source);
        Assert.Equal(1600, (await _f.WorkOrders().GetAsync(no)).PlannedQty);
        await _f.WorkOrders().StartAsync(no);
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.WorkOrders(Users.Operator).CorrectOutputAsync(no, 10, 0, "x"));
        await _f.WorkOrders().CorrectOutputAsync(no, 1590, 10, "수기 일보와 대조 후 보정");
        var done = await _f.WorkOrders().CompleteAsync(no);
        Assert.Contains("Close", done.AllowedActions);
        await using (var db = _f.NewDb())
        {
            var outbox = await db.OutboxMessages.SingleAsync();
            Assert.Equal("erp.production-report", outbox.Type);
            Assert.Contains("PO-11", outbox.PayloadJson);
            Assert.Contains("\"goodQty\":1590", outbox.PayloadJson);
        }
        Assert.Equal("Closed", (await _f.WorkOrders().CloseAsync(no)).Status);
        var audit = await _f.Audit(Users.Supervisor).SearchAsync(new AuditQuery("WorkOrder", no, null, null, null, PageSize: 100));
        Assert.Contains(audit.Items, x => x.Action == "Correct" && x.Reason!.Contains("대조"));
        Assert.Equal(1, (await _f.WorkOrders().ListAsync("Closed")).Total);
    }
}

public class TrackingServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task 입고_규칙과_홀드_해제_폐기_리워크()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        var ids = MesFixture.CellIds("CF1261210", 4);
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0100", wo, ids));
        Assert.Equal("cell_exists", (await Assert.ThrowsAsync<DomainException>(() => _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0101", wo, ids)))).Code);

        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Tracking(Users.Supervisor).HoldAsync(new[] { ids[0] }, "외관 의심"));
        await _f.Tracking(Users.Quality).HoldAsync(new[] { ids[0] }, "외관 의심");
        Assert.True((await _f.Tracking().GetCellAsync(ids[0])).IsOnHold);
        await _f.Tracking(Users.Quality).ReleaseAsync(new[] { ids[0] }, "재검 OK");
        await _f.Tracking(Users.Quality).ScrapAsync(ids[1], "DF-APP-01");
        Assert.Equal("Scrapped", (await _f.Tracking().GetCellAsync(ids[1])).Status);
        Assert.Equal("cell_rework_state", (await Assert.ThrowsAsync<DomainException>(() => _f.Tracking(Users.Supervisor).ReworkAsync(ids[2], OperationCodes.Formation))).Code);
        Assert.Equal(4, (await _f.Tracking().GetTrayCellsAsync("T0100")).Count);
        await _f.Tracking(Users.Operator).UnloadTrayAsync("T0100");
        await Assert.ThrowsAsync<DomainException>(() => _f.Tracking().GetTrayCellsAsync("T0100"));
    }

    [Fact]
    public async Task 확정되지_않은_지시로는_입고_불가()
    {
        var wo = await _f.WorkOrders().ReceiveFromErpAsync(new ErpWorkOrderDto("PO-77", FactorySeed.Item, 10, new DateOnly(2026, 12, 2), "F1", "RELEASED"));
        Assert.Equal("wo_not_released", (await Assert.ThrowsAsync<DomainException>(() => _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0200", wo.No, MesFixture.CellIds("CF1261220", 2))))).Code);
    }
}

public class DowntimeAndAlarmServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task 정지_감지부터_사유입력_기록률_파레토까지()
    {
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Running));
        _f.Clock.Advance(TimeSpan.FromMinutes(10));
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Alarm));
        Assert.Contains("downtime:CHG-01", _f.Notifier.Calls);
        var pending = Assert.Single(await _f.Downtime().GetPendingAsync("CHG-01"));
        _f.Clock.Advance(TimeSpan.FromMinutes(20));
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Running));
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Downtime(Users.Quality).RecordReasonAsync(pending.Id, "DT-EQ-01", null));
        var d = await _f.Downtime().RecordReasonAsync(pending.Id, "DT-EQ-01", "채널 7 교체");
        Assert.Equal(20, d.DurationMinutes);
        Assert.False(d.IsOverdue);

        // 두 번째 정지는 사유 미입력으로 기한 초과
        await _f.Events().HandleAsync(_f.Evt("CHG-02", EquipmentEventType.StateChanged, state: (int)EquipmentState.Maintenance));
        _f.Clock.Advance(TimeSpan.FromMinutes(45));
        var m = await _f.Downtime().GetMetricsAsync(MesFixture.Start, _f.Clock.UtcNow.AddMinutes(1));
        Assert.Equal((2, 1, 1), (m.Eligible, m.RecordedOnTime, m.Missing));
        var pareto = await _f.Downtime().GetParetoAsync(MesFixture.Start, _f.Clock.UtcNow.AddMinutes(1));
        Assert.Equal("(미입력)", pareto[0].Key);
        Assert.Equal(1.0, pareto[^1].CumulativeRatio, 9);
        Assert.Equal(2, (await _f.Downtime().ListAsync(MesFixture.Start, _f.Clock.UtcNow, null)).Count);
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Downtime().RecordReasonAsync(pending.Id, "NOPE", null));
    }

    [Fact]
    public async Task 알람_중복은_1건_연쇄는_묶이고_확인_조치_지표()
    {
        for (var i = 0; i < 5; i++)
        {
            await _f.Events().HandleAsync(_f.Evt("CHG-03", EquipmentEventType.AlarmRaised, alarm: "CHG_CH_VOLT_DEV"));
            _f.Clock.Advance(TimeSpan.FromSeconds(5));
        }
        await _f.Events().HandleAsync(_f.Evt("CHG-04", EquipmentEventType.AlarmRaised, alarm: "CHG_OVERTEMP"));
        _f.Clock.Advance(TimeSpan.FromSeconds(3));
        await _f.Events().HandleAsync(_f.Evt("CHG-04", EquipmentEventType.AlarmRaised, alarm: "CHG_CH_CURR_DEV"));
        await _f.Events().HandleAsync(_f.Evt("CHG-03", EquipmentEventType.AlarmRaised, alarm: "DOOR_OPEN"));

        var active = await _f.Alarms().GetActiveAsync(includeChildren: false);
        Assert.Equal(3, active.Count); // 편차(5회 누적), 과온(자식 1), 도어(정보)
        Assert.Equal("Critical", active[0].Severity);
        Assert.Equal(1, active[0].ChildCount);
        Assert.Equal(5, active.Single(a => a.Code == "CHG_CH_VOLT_DEV").Count);
        Assert.Equal(2, _f.Notifier.Calls.Count(c => c.StartsWith("alarm:")));

        var crit = active[0];
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Alarms(Users.Operator).RecordActionAsync(crit.Id, "x"));
        _f.Clock.Advance(TimeSpan.FromMinutes(2));
        await _f.Alarms(Users.Operator).AcknowledgeAsync(crit.Id);
        await _f.Alarms(Users.Maintenance).RecordActionAsync(crit.Id, "냉각팬 교체");
        Assert.Equal(2, (await _f.Alarms().GetActiveAsync(includeChildren: true)).Count);

        await _f.Events().HandleAsync(_f.Evt("CHG-03", EquipmentEventType.AlarmCleared, alarm: "CHG_CH_VOLT_DEV"));
        var m = await _f.Alarms().GetMetricsAsync(MesFixture.Start, _f.Clock.UtcNow.AddMinutes(1));
        Assert.Equal(8, m.RawOccurrences);
        Assert.Equal(2, m.Annunciated);
        Assert.Equal(0.75, m.ReductionRatio, 9);
        Assert.NotNull(m.CriticalAckMinutesAvg);
        Assert.Equal(4, (await _f.Alarms().GetHistoryAsync(MesFixture.Start, _f.Clock.UtcNow.AddMinutes(1))).Count);
    }
}

public class OeeServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task 교대_OEE는_저장된_비가동과_카운트로_계산된다()
    {
        // 2026-12-01 주간(KST 08~20 = UTC 23:00 전날 ~ 11:00)
        _f.Clock.Set(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)); // KST 09:00
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Alarm));
        _f.Clock.Advance(TimeSpan.FromMinutes(72));
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: (int)EquipmentState.Running));
        await using (var db = _f.NewDb())
        {
            for (var i = 0; i < 12; i++)
                db.ProductionCounts.Add(new Mes.Application.Persistence.ProductionCountRecord { EventId = $"c{i}", EquipmentId = "CHG-01", At = MesFixture.Start.AddMinutes(100 + i), Total = 1, Good = i == 0 ? 0 : 1 });
            await db.SaveChangesAsync();
        }
        _f.Clock.Set(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)); // 교대 종료 후
        var list = await _f.Oee().ForShiftAsync(new DateOnly(2026, 12, 1), "D");
        var chg1 = list.Single(x => x.EquipmentId == "CHG-01");
        Assert.Equal(4, list.Count);
        Assert.Equal(720, chg1.PlannedMinutes);
        Assert.Equal(72, chg1.DowntimeMinutes);
        Assert.Equal(0.9, chg1.Availability, 9);
        // 이상 CT = 390분/8 = 48.75분 × 12 / 648분
        Assert.Equal(48.75 * 12 / 648, chg1.Performance, 9);
        Assert.Equal(11.0 / 12, chg1.Quality, 9);
        Assert.Equal(1.0, list.Single(x => x.EquipmentId == "CHG-02").Availability);
        Assert.Equal(4, (await _f.Oee().CurrentShiftAsync()).Count);
    }

    [Fact]
    public void 일요일_PM은_계획정지로_잡힌다()
    {
        var oee = _f.Oee();
        var sunday = Mes.Domain.Performance.ShiftCalendar.Default.Window(new DateOnly(2026, 12, 6), "D"); // 2026-12-06 일요일
        var stops = oee.PlannedStops(sunday.Range);
        Assert.Equal(TimeSpan.FromHours(4), Assert.Single(stops).Length);
        Assert.Empty(oee.PlannedStops(Mes.Domain.Performance.ShiftCalendar.Default.Window(new DateOnly(2026, 12, 7), "D").Range));
    }
}

public class SpcServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task 관리한계_확정후_이상이_나면_홀드권고_수락시_해당구간_셀_홀드()
    {
        var r = new SeededRandom(5);
        for (var i = 0; i < 25; i++)
        {
            await _f.Spc().AddSampleAsync("IR@OCV-01", Enumerable.Range(0, 5).Select(_ => 0.9 + (0.01 * r.NextGaussian())).ToArray(), "OCV-01");
            _f.Clock.Advance(TimeSpan.FromMinutes(3));
        }
        Assert.Equal("spc_baseline", (await Assert.ThrowsAsync<DomainException>(async () =>
        {
            await using var db = _f.NewDb();
            await new Mes.Application.Quality.SpcService(db, _f.Clock, new Mes.Application.Abstractions.FixedCurrentUser(Users.Quality), _f.Ids).EstablishLimitsAsync("CAP@OCV-01");
        })).Code);
        var chart = await _f.Spc().EstablishLimitsAsync("IR@OCV-01");
        Assert.NotNull(chart.UclX);
        Assert.Equal(25, chart.Points.Count);
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Spc(Users.Operator).EstablishLimitsAsync("IR@OCV-01"));

        // 해당 구간에 OCV-01 에서 측정된 셀 준비
        var wo = await _f.ReleasedErpOrderAsync();
        var ids = MesFixture.CellIds("CF1261230", 3);
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0300", wo, ids));
        await using (var db = _f.NewDb())
        {
            foreach (var c in await db.Cells.Include(c => c.History).ToListAsync())
                c.Start(OperationCodes.Formation, new ProcessContext("CHG-01", "T0300", 1, null, null), _f.Clock.UtcNow);
            await db.SaveChangesAsync();
        }
        // 프로브 마모: IR 이 크게 증가 → 규칙1
        var sig = await _f.Spc().AddSampleAsync("IR@OCV-01", new[] { 1.2, 1.21, 1.19, 1.2, 1.22 }, "OCV-01");
        Assert.Contains(sig, s => s.Rule == Mes.Domain.Quality.WesternElectricRule.Rule1BeyondThreeSigma);
        var rec = (await _f.Spc().GetRecommendationsAsync(openOnly: true))[0];
        Assert.Equal("Open", rec.Status);

        // 설비 CHG-01 이 아니라 OCV-01 기준이라 해당 셀 없음 → 0 셀 홀드로 수락(정방향 추적 범위 정확성)
        var accepted = await _f.Spc().AcceptAsync(rec.Id);
        Assert.Equal(0, accepted.AffectedCells);
        Assert.Equal("recommendation_decided", (await Assert.ThrowsAsync<DomainException>(() => _f.Spc().AcceptAsync(rec.Id))).Code);
        Assert.Contains("IR@OCV-01", await _f.Spc().GetCharacteristicsAsync());
    }

    [Fact]
    public async Task 공정능력은_최근_부분군과_그레이딩_기준_규격으로_낸다()
    {
        var empty = await _f.Spc().GetCapabilityAsync("IR@OCV-01");
        Assert.Null(empty.Cpk);
        Assert.Contains(empty.Warnings, w => w.Contains("부분군", StringComparison.Ordinal));

        var r = new SeededRandom(11);
        for (var i = 0; i < 30; i++)
        {
            await _f.Spc().AddSampleAsync("IR@OCV-01", Enumerable.Range(0, 5).Select(_ => 0.9 + (0.05 * r.NextGaussian())).ToArray(), "OCV-01");
            _f.Clock.Advance(TimeSpan.FromMinutes(3));
        }
        var c = await _f.Spc().GetCapabilityAsync("IR@OCV-01", last: 25);
        Assert.Equal(25, c.Subgroups);
        Assert.Equal(125, c.N);
        Assert.Null(c.Lsl);
        Assert.Equal(1.50, c.Usl); // GC-P55-v1 C 등급 IR 상한
        Assert.Contains("GC-P55-v1", c.SpecBasis, StringComparison.Ordinal);
        Assert.Null(c.Cp); // 단측 규격
        Assert.InRange(c.Cpk!.Value, 3.0, 5.0); // (1.50 − 0.9) / (3 × 0.05) = 4 근처
        Assert.NotNull(c.Ppk);
        Assert.False(c.NormalityRejected);
        Assert.Equal(125, c.Bins.Sum(b => b.Count));
        Assert.Equal(Mes.Domain.Quality.Histogram.SturgesBins(125), c.Bins.Count);

        var manual = await _f.Spc().GetCapabilityAsync("IR@OCV-01", lsl: 0.8, usl: 1.0);
        Assert.Equal("요청 값", manual.SpecBasis);
        Assert.NotNull(manual.Cp);
        Assert.Equal("capability_spec", (await Assert.ThrowsAsync<DomainException>(() => _f.Spc().GetCapabilityAsync("IR@OCV-01", lsl: 2, usl: 1))).Code);
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Spc().GetCapabilityAsync("NOPE"));
    }

    [Fact]
    public async Task 관리한계_전에는_샘플만_쌓이고_기각도_가능()
    {
        Assert.Empty(await _f.Spc().AddSampleAsync("CAP@OCV-01", new[] { 55.0, 55.1, 55.2, 55.0, 54.9 }, null));
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Spc().AddSampleAsync("NOPE", new[] { 1.0 }, null));
        await using (var db = _f.NewDb())
        {
            db.HoldRecommendations.Add(new Mes.Application.Persistence.HoldRecommendation { Id = new Guid(9, 9, 9, new byte[8]), CharacteristicCode = "CAP@OCV-01", Rule = "Rule4EightOnOneSide", Description = "x", FirstAt = _f.Clock.UtcNow, At = _f.Clock.UtcNow });
            await db.SaveChangesAsync();
        }
        var d = await _f.Spc().DismissAsync(new Guid(9, 9, 9, new byte[8]), "측정기 교정 직후 정상 변동");
        Assert.Equal("Dismissed", d.Status);
        Assert.Empty(await _f.Spc().GetRecommendationsAsync(openOnly: true));
    }
}
