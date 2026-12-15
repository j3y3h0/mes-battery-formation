using Mes.Application.Abstractions;
using Mes.Application.Inventory;
using Mes.Application.MasterData;
using Mes.Application.Monitoring;
using Mes.Application.Quality;
using Mes.Application.Shopfloor;
using Mes.Application.Terminals;
using Mes.Application.Tracking;
using Mes.Application.WorkOrders;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Security;
using Mes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Mes.Infrastructure.Seed;

/// <summary>
/// 데모용 가동 이력(29·34단계). 실제 유스케이스를 '지난 며칠' 시각으로 호출해 화면·리포트에 보일 데이터를 만든다.
/// 결정적: 같은 seed·같은 끝 시각이면 같은 데이터(System.Random(seed) — 인프라 계층, 시뮬레이션 전용).
/// 내용: ERP 지시 2건 → 트레이 8개(4개는 그레이딩까지, 4개는 화성 중/완료), 알람(과온·도어), 비가동(사유 입력/미입력),
/// 레시피 v2 승인 대기, SPC 관리한계 + 이탈 → 홀드 권고, 아웃박스(ERP 미연결이면 대기).
/// 이 데이터는 시뮬레이션이다(가상 공장).
/// </summary>
public static class DemoScenario
{
    public enum Mode { Mixed, Normal, Spike, Fault, Stale }

    public sealed record Result(int Trays, int Cells, int Events);

    private sealed class Ctx(Func<MesDbContext> newDb, ManualClock clock, Random rnd, Mode mode)
    {
        public Func<MesDbContext> NewDb { get; } = newDb;
        public ManualClock Clock { get; } = clock;
        public Random Rnd { get; } = rnd;
        public FixedCurrentUser User { get; } = new(UserContext.System);
        public SequentialIdGenerator Ids { get; } = new(space: 0xD);  // 데모 이력 전용 ID 구간(이후 다른 생성기와 충돌 없음)
        public Mode Scenario { get; } = mode;
        public int Events { get; set; }
        private int _seq;

        public async Task<T> As<T>(string userId, Role role, Func<MesDbContext, Task<T>> f)
        {
            User.User = new UserContext(userId, new HashSet<Role> { role });
            await using var db = NewDb();
            return await f(db);
        }

        public async Task Evt(string eq, EquipmentEventType t, int? state = null, string? alarm = null, string? tray = null,
            IReadOnlyList<CellValues>? cells = null, long? cycle = null)
        {
            await using var db = NewDb();
            User.User = UserContext.System;
            var s = new EquipmentEventService(db, Clock, Ids, new TrackingService(db, Clock, User, new InventoryService(db, Ids), new SpcService(db, Clock, User, Ids)),
                NullRealtimeNotifier.Instance);
            var n = Interlocked.Increment(ref _seq);
            await s.HandleAsync(new EquipmentEventDto($"demo:{eq}:{t}:{n}", eq, t, Clock.UtcNow, Clock.UtcNow, n, state, alarm, cycle, tray, cells));
            Events++;
        }

        public async Task<StartPermitResponse> Permit(string eq, string tray)
        {
            await using var db = NewDb();
            User.User = UserContext.System;
            var s = new EquipmentEventService(db, Clock, Ids, new TrackingService(db, Clock, User, new InventoryService(db, Ids), new SpcService(db, Clock, User, Ids)),
                NullRealtimeNotifier.Instance);
            return await s.StartPermitAsync(new StartPermitRequest(eq, tray, FactorySeed.FormationRecipe, 1,
                FormationRecipeParameters.StandardP55().ToDictionary(p => p.Name, p => p.Target)));
        }
    }

    /// <summary>DB 가 시드만 된 상태(작업지시 없음)일 때만 실행. 끝 시각 = end(보통 현재), 이력은 end − 5일부터.</summary>
    public static async Task<Result?> RunIfEmptyAsync(Func<MesDbContext> newDb, DateTimeOffset end, int seed = 34, CancellationToken ct = default, Mode mode = Mode.Mixed)
    {
        await using (var db = newDb())
            if (await db.WorkOrders.AnyAsync(ct)) return null;

        // 시작 시각을 분 단위로 맞춘 뒤 4일 전부터
        var t0 = new DateTimeOffset(end.Year, end.Month, end.Day, end.Hour, end.Minute, 0, TimeSpan.Zero).AddDays(-5);
        // 비교용 이력은 첫 두 트레이를 24시간 창 이전에, 나머지를 창 안에서 판정한다.
        if (mode != Mode.Mixed) t0 = t0.AddHours(-8);
        var c = new Ctx(newDb, new ManualClock(t0), new Random(seed), mode);
        var wo1 = await NewWorkOrder(c, "PO-DEMO-0001", 3200);
        var wo2 = await NewWorkOrder(c, "PO-DEMO-0002", 1600);

        // 0) SPC 기준 구간: 이전 로트 부분군 25개(가상) → 관리한계 확정(품질)
        foreach (var (code, mean, sd) in new[] { ("IR@OCV-01", 0.90, 0.02), ("CAP@OCV-01", 55.6, 0.25) })
        {
            for (var k = 0; k < 25; k++)
            {
                var values = Enumerable.Range(0, 5).Select(_ => Math.Round(mean + Noise(c, sd), 4)).ToList();
                await c.As("qa.lee", Role.Quality, db => new SpcService(db, c.Clock, c.User, c.Ids).AddSampleAsync(code, values, "기준 구간(데모)"));
                c.Clock.Advance(TimeSpan.FromMinutes(6));
            }
            await c.As("qa.lee", Role.Quality, db => new SpcService(db, c.Clock, c.User, c.Ids).EstablishLimitsAsync(code));
        }

        // 1) 트레이 4개: 화성 → 에이징 72h → OCV → 그레이딩 (5일 전 시작 → 약 22시간 전 완료)
        var chargers = new[] { "CHG-01", "CHG-02", "CHG-03", "CHG-04" };
        for (var i = 0; i < 4; i++)
        {
            var tray = $"TD{i + 1:D3}";
            await Receive(c, tray, wo1, i);
            await Formation(c, chargers[i], tray, cycle: 1);
            c.Clock.Advance(TimeSpan.FromMinutes(20));
        }
        await c.Evt("AGR-01", EquipmentEventType.StateChanged, state: 1);
        for (var i = 0; i < 4; i++) await c.Evt("AGR-01", EquipmentEventType.TrayLoaded, tray: $"TD{i + 1:D3}");
        c.Clock.Advance(TimeSpan.FromHours(72));
        for (var i = 0; i < 4; i++)
        {
            var tray = $"TD{i + 1:D3}";
            if (mode != Mode.Mixed && i == 2) c.Clock.Advance(TimeSpan.FromHours(4));
            await c.Evt("AGR-01", EquipmentEventType.CycleCompleted, tray: tray);
            await c.Evt("OCV-01", EquipmentEventType.TrayLoaded, tray: tray);
            c.Clock.Advance(TimeSpan.FromMinutes(3));
            var drift = mode == Mode.Mixed && i == 3 ? 0.12 : 0.0; // 마지막 트레이는 IR 이 올라감 → SPC 이탈
            await c.Evt("OCV-01", EquipmentEventType.CycleCompleted, tray: tray,
                cells: Values(s => new() { ["Ocv1V"] = 3.698 - Noise(c, 0.0012), ["IrMilliOhm"] = 0.90 + drift + Noise(c, 0.02) }));
            await c.Evt("GRD-01", EquipmentEventType.TrayLoaded, tray: tray);
            c.Clock.Advance(TimeSpan.FromMinutes(4));
            await c.Evt("GRD-01", EquipmentEventType.CycleCompleted, tray: tray);
        }
        await c.Evt("AGR-01", EquipmentEventType.StateChanged, state: 0);

        // 2) 현재 교대: 트레이 4개 화성(2개 완료, 2개 진행 중), 과온 알람 → 비가동(사유 미입력), 도어 열림 짧은 정지(사유 입력)
        c.Clock.Set(end.AddHours(-7));
        for (var i = 0; i < 4; i++)
        {
            var tray = $"TD{i + 5:D3}";
            await Receive(c, tray, wo2, i + 4);
        }
        // CHG-03만 가동 시작 후 7시간 동안 후속 이벤트가 없다. 현황판의 통신 지연 기준을 그대로 적용한다.
        if (mode == Mode.Stale) await StartOnly(c, "CHG-03", "TD007");
        await StartOnly(c, "CHG-01", "TD005");
        c.Clock.Advance(TimeSpan.FromMinutes(10));
        await StartOnly(c, "CHG-02", "TD006");
        if (mode == Mode.Mixed)
        {
            c.Clock.Set(end.AddHours(-5));
            await c.Evt("CHG-02", EquipmentEventType.AlarmRaised, alarm: "DOOR_OPEN");
            await c.Evt("CHG-02", EquipmentEventType.StateChanged, state: 3);
            c.Clock.Advance(TimeSpan.FromMinutes(12));
            await c.Evt("CHG-02", EquipmentEventType.AlarmCleared, alarm: "DOOR_OPEN");
            await c.Evt("CHG-02", EquipmentEventType.StateChanged, state: 1);
        }
        c.Clock.Set(end.AddHours(-3));
        if (mode != Mode.Stale) await StartOnly(c, "CHG-03", "TD007");
        await StartOnly(c, "CHG-04", "TD008");
        if (mode is Mode.Mixed or Mode.Fault)
        {
            c.Clock.Set(end.AddMinutes(-155));
            await c.Evt("CHG-03", EquipmentEventType.AlarmRaised, alarm: "CHG_OVERTEMP");
            await c.Evt("CHG-03", EquipmentEventType.StateChanged, state: 3); // 사유 미입력 비가동으로 남김
        }
        c.Clock.Set(end.AddHours(-1));
        await Complete(c, "CHG-01", "TD005", cycle: 2);
        c.Clock.Set(end.AddMinutes(-50));
        await Complete(c, "CHG-02", "TD006", cycle: 2);
        var pending = await c.As("op.park", Role.Operator, db => new DowntimeService(db, c.Clock, c.User).GetPendingAsync("CHG-02"));
        if (pending.Count > 0)
            await c.As("op.park", Role.Operator, db => new DowntimeService(db, c.Clock, c.User).RecordReasonAsync(pending[0].Id, "DT-EQ-03", "도어 인터록 센서 재체결"));

        // 3) 레시피 v2 초안 → 제출(품질 승인 대기)
        await c.As("maint.kim", Role.Maintenance, async db =>
        {
            var s = new MasterDataService(db, c.Clock, c.User);
            var v = await s.CreateDraftAsync(FactorySeed.FormationRecipe, "CC 전류 0.5C → 0.45C(과온 대책 검토)", null);
            await s.SubmitAsync(FactorySeed.FormationRecipe, v.Version);
            return v;
        });

        // 4) 단말 체크인(31단계, 가상): 7대 중 2대가 구버전(1.1.0, 1.0.0) → 구버전 단말 비율 2/7
        c.Clock.Set(end.AddMinutes(-10));
        foreach (var (id, eq, _) in FactorySeed.Terminals)
        {
            var version = id switch { "TERM-F1-AGR01" => "1.1.0", "TERM-F1-GRD01" => "1.0.0", _ => "1.2.0" };
            await c.As("op.park", Role.Operator, db => new TerminalService(db, c.Clock, c.User).CheckInAsync(id, new TerminalCheckInRequest(version, eq)));
        }

        c.Clock.Set(end);
        await using var final = newDb();
        return new Result(8, await final.Cells.CountAsync(ct), c.Events);
    }

    private static double Noise(Ctx c, double sd) => (c.Rnd.NextDouble() + c.Rnd.NextDouble() + c.Rnd.NextDouble() - 1.5) * sd * 2;

    private static IReadOnlyList<CellValues> Values(Func<int, Dictionary<string, double>> make) =>
        Enumerable.Range(1, 32).Select(i => new CellValues(i, make(i))).ToList();

    private static async Task<string> NewWorkOrder(Ctx c, string erpNo, int qty)
    {
        var wo = await c.As("sv.choi", Role.Supervisor, db => new WorkOrderService(db, c.Clock, c.User, c.Ids)
            .ReceiveFromErpAsync(new ErpWorkOrderDto(erpNo, FactorySeed.Item, qty, DateOnly.FromDateTime(c.Clock.UtcNow.AddDays(5).DateTime), "F1", "RELEASED")));
        await c.As("sv.choi", Role.Supervisor, db => new WorkOrderService(db, c.Clock, c.User, c.Ids).ReleaseAsync(wo.No));
        return wo.No;
    }

    private static Task Receive(Ctx c, string tray, string wo, int n) =>
        c.As("op.park", Role.Operator, db => new TrackingService(db, c.Clock, c.User, new InventoryService(db, c.Ids), new SpcService(db, c.Clock, c.User, c.Ids))
            .ReceiveTrayAsync(new TrayReceiveRequest(tray, wo, Enumerable.Range(1, 32).Select(i => $"CD{n + 1:D2}{i:D6}").ToList())));

    private static async Task StartOnly(Ctx c, string eq, string tray)
    {
        var p = await c.Permit(eq, tray);
        if (!p.Allowed) throw new InvalidOperationException($"데모 시작 허가 거부: {string.Join(", ", p.Violations)}");
        await c.Evt(eq, EquipmentEventType.StateChanged, state: 1);
    }

    private static async Task Formation(Ctx c, string eq, string tray, long cycle)
    {
        await StartOnly(c, eq, tray);
        c.Clock.Advance(TimeSpan.FromHours(6));
        await Complete(c, eq, tray, cycle);
    }

    private static async Task Complete(Ctx c, string eq, string tray, long cycle)
    {
        // 등급을 직접 지정하지 않고 P55 최저 용량(53 Ah)보다 작은 측정값을 주입한다.
        var lowSlots = c.Scenario == Mode.Spike && cycle == 1
            ? eq switch { "CHG-03" => 16, "CHG-04" => 1, _ => 0 }
            : 0;
        double Capacity(int slot) => slot <= lowSlots ? 52.5 :
            slot == 7 && cycle == 1 ? 53.9 : 55.6 + Noise(c, 0.25);
        await c.Evt(eq, EquipmentEventType.CycleCompleted, tray: tray, cycle: cycle,
            cells: Values(s => new() { ["CapacityAh"] = Capacity(s), ["Ocv0V"] = 3.700 + Noise(c, c.Scenario == Mode.Mixed ? 0.002 : 0.001) }));
        await c.Evt(eq, EquipmentEventType.StateChanged, state: 0);
    }
}
