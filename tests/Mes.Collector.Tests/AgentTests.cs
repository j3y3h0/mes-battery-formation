using Mes.Collector.Agent;
using Mes.Collector.Channels;
using Mes.Collector.Configuration;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Equipment.Protocols;
using Mes.Equipment.Protocols.Modbus;
using Mes.Equipment.Simulator.Model;
using Mes.Equipment.Simulator.Plant;
using Mes.Equipment.Simulator.Plc;

namespace Mes.Collector.Tests;

public class ConfigTests
{
    [Fact]
    public void 기본_설정_파일의_태그_주소는_PLC_맵과_같다()
    {
        var cfg = CollectorConfig.Load(Path.Combine(AppContext.BaseDirectory, "config", "collector.F1.json"));
        var map = cfg.TagMaps["plc-v1"];
        Assert.Equal(RegisterMap.State, map[TagNames.State].Address);
        Assert.Equal(RegisterMap.AlarmCode, map[TagNames.AlarmCode].Address);
        Assert.Equal(RegisterMap.CycleCounter, map[TagNames.CycleCounter].Address);
        Assert.Equal(RegisterMap.EventSeq, map[TagNames.EventSeq].Address);
        Assert.Equal(RegisterMap.EquipTimeSec, map[TagNames.EquipTimeSec].Address);
        Assert.Equal(RegisterMap.TrayId, map[TagNames.TrayId].Address);
        Assert.Equal(RegisterMap.StartRequest, map[TagNames.StartRequest].Address);
        Assert.Equal(RegisterMap.StartPermit, map[TagNames.StartPermit].Address);
        Assert.Equal(RegisterMap.RecipeNo, map[TagNames.RecipeNo].Address);
        Assert.Equal(RegisterMap.RecipeVersion, map[TagNames.RecipeVersion].Address);
        Assert.Equal(RegisterMap.Heartbeat, map[TagNames.Heartbeat].Address);
        Assert.Equal(RegisterMap.ResultAck, map[TagNames.ResultAck].Address);
        Assert.Equal(RegisterMap.ResultTray, map[TagNames.ResultTray].Address);
        Assert.Equal(RegisterMap.SpChargeCutoff, map["SP_CHG_CUTOFF"].Address);
        Assert.Equal(RegisterMap.LiveCurrent, map[TagNames.LiveI].Address);
        Assert.True(map[TagNames.LiveI].Signed);
        Assert.Equal((RegisterMap.ResultBase, RegisterMap.ResultSlots, RegisterMap.ResultStride), (map.ResultBase, map.ResultSlots, map.ResultStride));
        Assert.Equal((RegisterMap.EventRingBase, RegisterMap.EventRingSize, RegisterMap.EventStride), (map.EventRingBase, map.EventRingSize, map.EventStride));
        Assert.Equal(8, cfg.Equipment.Count);
        foreach (var e in cfg.Equipment)
            Assert.Equal(5020 + Mes.Equipment.Simulator.SimulatorArgs.PortOffset(e.Id), e.Port);
    }

    [Fact]
    public void 필수_태그가_없으면_설정_검증_실패()
    {
        var map = new TagMap { Tags = new() { [TagNames.State] = new TagDef(0) }, ResultSlots = 1, ResultStride = 4, EventRingSize = 16, EventStride = 7 };
        var ex = Assert.Throws<InvalidDataException>(() => map.Validate());
        Assert.Contains("ALARM_CODE", ex.Message);
    }

    [Fact]
    public void 시계_보정은_중앙값으로_튀는_표본에_강하다()
    {
        var c = new ClockSync(5);
        var local = SimHarness.T0;
        foreach (var d in new[] { 90, 91, 89, 300, 90 }) c.AddSample(local.AddSeconds(d), local);
        Assert.Equal(TimeSpan.FromSeconds(90), c.Offset);
        Assert.Equal(local, c.Correct(local.AddSeconds(90)));
    }
}

public class AgentTests
{
    private static PlantOptions NoFaults(Func<PlcOptions, PlcOptions>? tweak = null) => new()
    {
        Seed = 42,
        Equipment = PlcOptions.F1Line().Select(o => o with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).Select(o => tweak?.Invoke(o) ?? o).ToList(),
    };

    [Fact]
    public async Task 시작_허가_결과_ACK까지_한_사이클이_흐른다()
    {
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults());
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1));

        var permit = Assert.Single(mes.PermitRequests);
        Assert.Equal(("CHG-01", "T0001", "RCP-FORM-P55", 1), (permit.EquipmentId, permit.TrayId, permit.RecipeCode, permit.RecipeVersion));
        Assert.Equal(4.20, permit.Setpoints["ChargeCutoffV"], 3);
        Assert.Equal(360, permit.Setpoints["DurationMin"]);
        Assert.Equal(EquipmentState.Running, h.Plc("CHG-01").State);

        await h.RunAsync(TimeSpan.FromHours(7), TimeSpan.FromMinutes(10));
        var done = Assert.Single(mes.Of("CHG-01", EquipmentEventType.CycleCompleted));
        Assert.Equal("T0001", done.TrayId);
        Assert.Equal(1, done.CycleCounter);
        Assert.Equal(32, done.Cells!.Count);
        var truth = h.Plant.Trays.Get("T0001").Cells[4];
        Assert.InRange(done.Cells[4].Values["CapacityAh"], truth.CapacityAh - 0.1, truth.CapacityAh + 0.1);
        Assert.False(done.Cells[4].Values.ContainsKey("IrMilliOhm")); // 충방전기는 IR 을 채우지 않는다
        // ACK 후 배출 → 에이징으로 이송 → AGR TrayLoaded
        Assert.Equal(1u, h.Plc("CHG-01").Bank.Get32(RegisterMap.ResultAck));
        Assert.Single(mes.Of("AGR-01", EquipmentEventType.TrayLoaded), e => e.TrayId == "T0001");
        var states = mes.Of("CHG-01", EquipmentEventType.StateChanged).Select(e => (EquipmentState)e.State!.Value).ToList();
        Assert.Equal(new[] { EquipmentState.Idle, EquipmentState.Running, EquipmentState.Completed, EquipmentState.Idle }, states);
        Assert.Empty(mes.Duplicates);
    }

    [Fact]
    public async Task 시작_거부면_PLC가_트레이를_돌려보내고_다시_묻지_않는다()
    {
        var mes = new FakeMes { Decide = r => new(false, new[] { "ParameterOutOfRange: ChargeCutoffV" }, null) };
        await using var h = new SimHarness(mes, NoFaults());
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(1));
        Assert.Single(mes.PermitRequests);
        Assert.Single(h.Plant.Rejected, r => r.TrayId == "T0001");
        Assert.Equal(EquipmentState.Idle, h.Plc("CHG-01").State);
        Assert.Equal(1, h.Agents["CHG-01"].Stats.PermitsRejected);
    }

    [Fact]
    public async Task MES_장애_동안_결과는_ACK되지_않고_설비에_남았다가_복구후_한번만_전달()
    {
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults());
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromHours(6), TimeSpan.FromMinutes(10));
        mes.Down = true;
        await h.RunAsync(TimeSpan.FromHours(2), TimeSpan.FromMinutes(10));
        Assert.Equal(EquipmentState.Completed, h.Plc("CHG-01").State); // ACK 없으니 배출 안 함
        Assert.Empty(mes.Of("CHG-01", EquipmentEventType.CycleCompleted));
        mes.Down = false;
        await h.RunAsync(TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(10));
        var done = Assert.Single(mes.Of("CHG-01", EquipmentEventType.CycleCompleted));
        Assert.Equal(32, done.Cells!.Count);
        Assert.Equal(EquipmentState.Idle, h.Plc("CHG-01").State);
        // 장애 중 놓친 상태 변화도 순서대로 전달(Completed → Idle)
        Assert.Equal(EquipmentState.Idle, (EquipmentState)mes.Of("CHG-01", EquipmentEventType.StateChanged).Last().State!.Value);
    }

    [Fact]
    public async Task 수집기_재시작으로_링을_다시_읽어도_멱등_키가_같아_중복으로_걸러진다()
    {
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults());
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(1));
        var before = mes.Events.Count;
        h.Agents["CHG-01"] = h.NewAgent("CHG-01"); // 체크포인트 없이 재시작
        await h.PollAllAsync();
        Assert.NotEmpty(mes.Duplicates);
        Assert.All(mes.Events.Skip(before), e => Assert.Contains(":RESYNC:", e.IdempotencyKey, StringComparison.Ordinal));
    }

    [Fact]
    public async Task 설비_시계_오차를_보정한_시각으로_보낸다()
    {
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults(o => o.EquipmentId == "CHG-01" ? o with { ClockSkew = TimeSpan.FromSeconds(90) } : o));
        await h.RunAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
        var loaded = Assert.Single(mes.Of("CHG-01", EquipmentEventType.TrayLoaded));
        var truth = h.Plc("CHG-01").Events.Single(e => e.Type == PlcEventType.TrayLoaded).At;
        Assert.Equal(TimeSpan.FromSeconds(90), loaded.EquipmentTime!.Value - truth);
        Assert.InRange((loaded.OccurredAt - truth).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task 통신_두절이_계속되면_Offline_복구되면_현재_상태로_재동기화()
    {
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults(), only: new[] { "OCV-01" });
        await h.RunAsync(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(1));
        h.Servers["OCV-01"].Paused = true;
        await h.RunAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
        var off = Assert.Single(mes.Of("OCV-01", EquipmentEventType.StateChanged), e => e.State == (int)EquipmentState.Offline);
        Assert.Equal(SimHarness.T0.AddMinutes(3), off.OccurredAt); // 첫 실패 시각
        Assert.True(h.Agents["OCV-01"].IsOffline);
        h.Servers["OCV-01"].Paused = false;
        await h.RunAsync(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        Assert.False(h.Agents["OCV-01"].IsOffline);
        Assert.Contains(mes.Of("OCV-01", EquipmentEventType.StateChanged), e => e.IdempotencyKey.Contains(":ONLINE:", StringComparison.Ordinal) && e.State == (int)EquipmentState.Idle);
    }

    [Fact]
    public async Task 링버퍼를_넘는_이벤트는_유실로_세고_상태를_재동기화한다()
    {
        // 에이징 랙에 트레이 20개를 한 번에 넣어 이벤트 21건(> 16칸)을 만든다
        var clock = new ManualClock(SimHarness.T0);
        var plc = new VirtualPlc(PlcOptions.Aging("AGR-01") with { FaultRatePerHour = 0 }, 1, clock.UtcNow, new TrayCatalog(1));
        await using var server = new ModbusTcpServer(plc.Bank, 0);
        server.Start();
        var mes = new FakeMes();
        var cfg = CollectorConfig.Load(Path.Combine(AppContext.BaseDirectory, "config", "collector.F1.json"));
        var ep = cfg.Equipment.Single(e => e.Id == "AGR-01") with { Port = server.Port };
        var agent = new EquipmentAgent("AGR-01", "AgingRack", new ModbusEquipmentChannel(ep, cfg.TagMapFor(ep)), new DirectSink(mes), mes, clock);
        Assert.True(await agent.PollOnceAsync(default));
        for (var i = 1; i <= 20; i++) plc.TryLoad(RegisterMap.TrayIdOf(i), clock.UtcNow);
        Assert.True(await agent.PollOnceAsync(default));
        Assert.Equal(5, agent.Stats.EventsLost);
        Assert.Equal(16, mes.Of("AGR-01", EquipmentEventType.TrayLoaded).Count() + mes.Of("AGR-01", EquipmentEventType.StateChanged).Count(e => !e.IdempotencyKey.Contains("RESYNC", StringComparison.Ordinal)));
        Assert.Equal(2, mes.Events.Count(e => e.IdempotencyKey.Contains(":RESYNC:", StringComparison.Ordinal))); // 최초 + 유실 후
        Assert.Equal(21, agent.LastSeq);
    }
}
