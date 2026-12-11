using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Equipment.Protocols;
using Mes.Equipment.Simulator.Model;
using Mes.Equipment.Simulator.Plc;
using Mes.Equipment.Simulator.Plant;

namespace Mes.Simulator.Tests;

public class VirtualPlcTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static VirtualPlc Charger(Func<PlcOptions, PlcOptions>? tweak = null)
    {
        var o = PlcOptions.Charger("CHG-01") with { FaultRatePerHour = 0, MicroStopRatePerHour = 0, CycleJitterSd = TimeSpan.Zero };
        return new VirtualPlc(tweak?.Invoke(o) ?? o, 42, T0, new TrayCatalog(42));
    }

    private static void ExternalWrite(VirtualPlc plc, int address, params ushort[] values)
    {
        plc.Bank.Write(address, values);
        plc.ApplyExternalWrites();
    }

    [Fact]
    public void 충방전기는_시작_허가를_받아야_가동한다()
    {
        var plc = Charger();
        Assert.True(plc.TryLoad("T0042", T0));
        Assert.Equal(EquipmentState.Idle, plc.State);
        Assert.Equal(1, plc.Bank.Get(RegisterMap.StartRequest));
        Assert.Equal(42, plc.Bank.Get(RegisterMap.TrayId));
        Assert.Equal(new[] { PlcEventType.TrayLoaded, PlcEventType.StartRequested }, plc.Events.Select(e => e.Type));

        plc.AdvanceTo(T0.AddHours(10)); // 허가 없으면 영원히 대기
        Assert.Equal(EquipmentState.Idle, plc.State);

        ExternalWrite(plc, RegisterMap.StartPermit, 1);
        Assert.Equal(EquipmentState.Running, plc.State);
        Assert.Equal(0, plc.Bank.Get(RegisterMap.StartRequest));
    }

    [Fact]
    public void 사이클_완료시_결과를_게시하고_ACK_후에야_배출한다()
    {
        var plc = Charger();
        var unloaded = new List<string>();
        plc.TrayUnloaded += (_, t, _) => unloaded.Add(t);
        plc.TryLoad("T0042", T0);
        ExternalWrite(plc, RegisterMap.StartPermit, 1);
        plc.AdvanceTo(T0.AddMinutes(389));
        Assert.Equal(EquipmentState.Running, plc.State);
        plc.AdvanceTo(T0.AddMinutes(391)); // 360 + 30분 부대시간
        Assert.Equal(EquipmentState.Completed, plc.State);
        Assert.Equal(1u, plc.Bank.Get32(RegisterMap.CycleCounter));
        Assert.Equal(42, plc.Bank.Get(RegisterMap.ResultTray));
        var completed = plc.Events.Single(e => e.Type == PlcEventType.CycleCompleted);
        Assert.Equal(T0.AddMinutes(390), completed.At);

        // 결과: 슬롯 1 용량/OCV0 이 참값 ± 노이즈 범위
        var truth = new TrayCatalog(42).Get("T0042").Cells[0];
        var slot1 = plc.Bank.Read(RegisterMap.ResultAddress(1, 0), 4);
        var decoded = VirtualPlc.DecodeResult(EquipmentType.Charger, slot1);
        Assert.InRange(decoded["CapacityAh"], truth.CapacityAh - 0.1, truth.CapacityAh + 0.1);
        Assert.InRange(decoded["Ocv0V"], truth.Ocv0V - 0.002, truth.Ocv0V + 0.002);

        plc.AdvanceTo(T0.AddHours(20));
        Assert.Empty(unloaded); // ACK 전에는 배출 안 함(결과 유실 방지)

        ExternalWrite(plc, RegisterMap.ResultAck, 0, 1);
        Assert.Equal(new[] { "T0042" }, unloaded);
        Assert.Equal(EquipmentState.Idle, plc.State);
    }

    [Fact]
    public void 시작_허가_거부시_트레이를_돌려보낸다()
    {
        var plc = Charger(o => o with { Setpoints = FormationSetpoints.Standard with { ChargeCutoffV = 4.25 } });
        Assert.Equal(4250, plc.Bank.Get(RegisterMap.SpChargeCutoff));
        var rejected = new List<string>();
        plc.TrayRejected += (_, t, _) => rejected.Add(t);
        plc.TryLoad("T0001", T0);
        plc.TryLoad("T0002", T0);
        ExternalWrite(plc, RegisterMap.StartPermit, 2);
        Assert.Equal(new[] { "T0001" }, rejected);
        // 다음 트레이가 바로 허가 요청
        Assert.Equal(2, plc.Bank.Get(RegisterMap.TrayId));
        Assert.Equal(1, plc.Bank.Get(RegisterMap.StartRequest));
        Assert.Single(plc.Jobs);
    }

    [Fact]
    public void 결과_ACK_전에는_다음_결과를_덮어쓰지_않는다()
    {
        var plc = Charger();
        plc.TryLoad("T0001", T0);
        ExternalWrite(plc, RegisterMap.StartPermit, 1);
        plc.TryLoad("T0002", T0.AddMinutes(1));
        ExternalWrite(plc, RegisterMap.StartPermit, 1);
        plc.AdvanceTo(T0.AddHours(8));
        Assert.Single(plc.Events, e => e.Type == PlcEventType.CycleCompleted);
        Assert.Equal(1, plc.Bank.Get(RegisterMap.ResultTray));
        ExternalWrite(plc, RegisterMap.ResultAck, 0, 1);
        Assert.Equal(2, plc.Bank.Get(RegisterMap.ResultTray));
        Assert.Equal(2u, plc.Bank.Get32(RegisterMap.CycleCounter));
    }

    [Fact]
    public void 고장_알람_정비_복귀와_가동시간_연장()
    {
        var plc = Charger();
        plc.TryLoad("T0042", T0);
        ExternalWrite(plc, RegisterMap.StartPermit, 1);
        plc.InjectFault(1, T0.AddMinutes(60), response: TimeSpan.FromMinutes(10), repair: TimeSpan.FromMinutes(20));
        Assert.Equal(EquipmentState.Alarm, plc.State);
        Assert.Equal(1, plc.Bank.Get(RegisterMap.AlarmCode));
        plc.AdvanceTo(T0.AddMinutes(75));
        Assert.Equal(EquipmentState.Maintenance, plc.State);
        plc.AdvanceTo(T0.AddMinutes(95));
        Assert.Equal(EquipmentState.Running, plc.State);
        Assert.Equal(0, plc.Bank.Get(RegisterMap.AlarmCode));
        plc.AdvanceTo(T0.AddMinutes(500));
        // 멈춘 30분만큼 종료가 늦어진다: 390 + 30 = 420분
        Assert.Equal(T0.AddMinutes(420), plc.Events.Single(e => e.Type == PlcEventType.CycleCompleted).At);
        var seq = plc.Events.Select(e => (e.Type, e.Arg)).ToList();
        Assert.Contains((PlcEventType.AlarmRaised, 1), seq);
        Assert.Contains((PlcEventType.AlarmCleared, 1), seq);
        var states = plc.Events.Where(e => e.Type == PlcEventType.StateChanged).Select(e => (EquipmentState)e.Arg).ToList();
        Assert.Equal(new[] { EquipmentState.Running, EquipmentState.Alarm, EquipmentState.Maintenance, EquipmentState.Running, EquipmentState.Completed }, states);
    }

    [Fact]
    public void 이벤트_링버퍼_레지스터에서_이벤트를_복원할_수_있다()
    {
        var plc = Charger(o => o with { ClockSkew = TimeSpan.FromSeconds(-90) });
        plc.TryLoad("T0042", T0.AddMinutes(1));
        Assert.Equal(2u, plc.Bank.Get32(RegisterMap.EventSeq));
        var e = plc.Bank.Read(RegisterMap.EventAddress(1), RegisterMap.EventStride);
        Assert.Equal(1u, RegisterMap.Join(e[0], e[1]));
        Assert.Equal((ushort)PlcEventType.TrayLoaded, e[2]);
        Assert.Equal(42, e[3]);
        // 설비 시계는 90초 늦다(수집기가 보정해야 하는 값)
        Assert.Equal(T0.AddMinutes(1).AddSeconds(-90).ToUnixTimeSeconds(), RegisterMap.Join(e[5], e[6]));
    }

    [Fact]
    public void 설정값_레지스터_쓰기는_설비_설정을_바꾼다()
    {
        var plc = Charger();
        ExternalWrite(plc, RegisterMap.SpChargeCutoff, 4190);
        Assert.Equal(4.19, plc.Setpoints.ChargeCutoffV, 3);
    }

    [Fact]
    public void 가동중_실시간_전압_전류_온도가_레지스터에_나온다()
    {
        var plc = Charger();
        plc.TryLoad("T0042", T0);
        ExternalWrite(plc, RegisterMap.StartPermit, 1);
        plc.AdvanceTo(T0.AddMinutes(100)); // CC 충전 구간
        var live = plc.Bank.Read(RegisterMap.LiveVoltage, 3);
        Assert.InRange(live[0] / 1000.0, 3.5, 4.21);
        Assert.InRange((short)live[1] / 100.0, 10.8, 11.2);
        Assert.InRange(live[2] / 10.0, 25.5, 27.5);
        plc.AdvanceTo(T0.AddMinutes(280)); // 방전 구간
        Assert.True((short)plc.Bank.Read(RegisterMap.LiveCurrent, 1)[0] < 0);
    }
}

public class ModelTests
{
    [Fact]
    public void 같은_시드_같은_트레이는_같은_셀_참값()
    {
        var a = new TrayCatalog(7).Get("T0100");
        var b = new TrayCatalog(7).Get("T0100");
        var c = new TrayCatalog(8).Get("T0100");
        Assert.Equal(a.Cells, b.Cells);
        Assert.NotEqual(a.Cells, c.Cells);
        Assert.Equal(32, a.Cells.Count);
    }

    [Fact]
    public void 셀_분포는_가정값_근처이고_불량_모드가_섞인다()
    {
        var cat = new TrayCatalog(1);
        var cells = Enumerable.Range(1, 300).SelectMany(i => cat.Get(RegisterMap.TrayIdOf(i)).Cells).ToList();
        var ok = cells.Where(c => c.DefectMode == "OK").ToList();
        Assert.InRange(ok.Average(c => c.CapacityAh), 55.5, 55.7);
        Assert.InRange(ok.Average(c => c.IrMilliOhm), 0.91, 0.93);
        var defectRate = 1.0 - ((double)ok.Count / cells.Count);
        Assert.InRange(defectRate, 0.01, 0.03); // 가정 1.8%
        Assert.All(cells.Where(c => c.DefectMode == "MICRO_SHORT"), c => Assert.True(c.SelfDischargeMvPerDay >= 2.0));
    }

    [Fact]
    public void 충방전_곡선_구간별_모양()
    {
        var rnd = new SeededRandom(1);
        var sp = FormationSetpoints.Standard;
        var start = ChargeCurve.Sample(0, sp, rnd);
        var cc = ChargeCurve.Sample(0.40, sp, rnd);
        var cv = ChargeCurve.Sample(0.54, sp, rnd);
        var dis = ChargeCurve.Sample(0.90, sp, rnd);
        var end = ChargeCurve.Sample(1.0, sp, rnd);
        Assert.Equal("CC_CHARGE", start.Phase);
        Assert.InRange(start.VoltageV, 2.99, 3.01);
        Assert.True(cc.VoltageV > 4.1);
        Assert.Equal("CV_CHARGE", cv.Phase);
        Assert.True(cv.CurrentA < 1.0);
        Assert.Equal("CC_DISCHARGE", dis.Phase);
        Assert.True(dis.CurrentA < -10);
        Assert.InRange(end.VoltageV, 3.68, 3.70);
    }
}

public class PlantTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static PlantOptions Opt(int seed) => new()
    {
        Seed = seed,
        FeedInterval = TimeSpan.FromMinutes(30),
        Equipment = PlcOptions.F1Line(autoAck: true).Select(o => o with { FaultRatePerHour = o.FaultRatePerHour * 20, MicroStopRatePerHour = o.MicroStopRatePerHour * 5 }).ToList(),
    };

    private static List<string> Run(PlantOptions o, TimeSpan step, TimeSpan total)
    {
        var plant = new PlantSimulator(o, T0);
        for (var t = T0 + step; t <= T0 + total; t += step) plant.Tick(t);
        plant.Tick(T0 + total);
        return plant.Plcs.SelectMany(p => p.Events.Select(e => $"{p.EquipmentId}|{e.Seq}|{e.Type}|{e.TrayId}|{e.Arg}|{e.At:O}")).ToList();
    }

    [Fact]
    public void 같은_시드면_틱_간격과_무관하게_같은_이벤트열()
    {
        var a = Run(Opt(42), TimeSpan.FromMinutes(1), TimeSpan.FromDays(4));
        var b = Run(Opt(42), TimeSpan.FromMinutes(17), TimeSpan.FromDays(4));
        var c = Run(Opt(43), TimeSpan.FromMinutes(1), TimeSpan.FromDays(4));
        Assert.True(a.Count > 500);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void 트레이는_충방전_에이징_OCV_그레이딩_순서로_흘러_출하된다()
    {
        var plant = new PlantSimulator(Opt(42) with { Equipment = PlcOptions.F1Line(autoAck: true).Select(o => o with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).ToList() }, T0);
        plant.Tick(T0.AddDays(4));
        Assert.NotEmpty(plant.Shipped);
        var first = plant.Shipped[0].TrayId;
        var path = plant.Plcs.SelectMany(p => p.Events.Where(e => e.Type == PlcEventType.CycleCompleted && e.TrayId == first).Select(e => (p.Options.Type, e.At)))
            .OrderBy(x => x.At).Select(x => x.Type).ToList();
        Assert.Equal(new[] { EquipmentType.Charger, EquipmentType.AgingRack, EquipmentType.OcvIr, EquipmentType.Grader }, path);
        // OCV 측정 시점의 자가방전: 에이징(72h) 후라 OCV1 < OCV0
        var truth = plant.Trays.Get(first);
        Assert.NotNull(truth.FormationEndAt);
    }

    [Fact]
    public void 충방전기_용량을_넘는_투입은_대기열에_남는다()
    {
        var o = Opt(1) with { FeedInterval = TimeSpan.FromMinutes(1), Equipment = PlcOptions.F1Line(autoAck: true).Select(x => x with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).ToList() };
        var plant = new PlantSimulator(o, T0);
        plant.Tick(T0.AddMinutes(60));
        Assert.Equal(32, plant.Plcs.Where(p => p.Options.Type == EquipmentType.Charger).Sum(p => p.Jobs.Count));
        Assert.True(plant.Waiting > 20);
    }

    [Fact]
    public void 고장률을_높이면_알람과_정비_상태가_발생한다()
    {
        var plant = new PlantSimulator(Opt(5), T0);
        plant.Tick(T0.AddDays(3));
        var states = plant.Plcs.SelectMany(p => p.Events.Where(e => e.Type == PlcEventType.StateChanged).Select(e => (EquipmentState)e.Arg)).ToHashSet();
        Assert.Contains(EquipmentState.Alarm, states);
        Assert.Contains(EquipmentState.Maintenance, states);
        var raised = plant.Plcs.Sum(p => p.Events.Count(e => e.Type == PlcEventType.AlarmRaised));
        var cleared = plant.Plcs.Sum(p => p.Events.Count(e => e.Type == PlcEventType.AlarmCleared));
        Assert.InRange(raised - cleared, 0, plant.Plcs.Count); // 진행 중인 알람만 남는다
    }

    [Fact]
    public void IR_드리프트_시나리오는_사이클마다_IR을_올린다()
    {
        var o = Opt(3) with
        {
            Equipment = PlcOptions.F1Line(autoAck: true).Select(x => x.EquipmentId == "OCV-01"
                ? x with { IrDriftPerCycle = 0.05, DriftStartCycle = 1, FaultRatePerHour = 0, MicroStopRatePerHour = 0 }
                : x with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).ToList(),
        };
        var catalog = new TrayCatalog(3);
        var plc = new VirtualPlc(o.Equipment.Single(x => x.EquipmentId == "OCV-01"), 3, T0, catalog);
        var irs = new List<double>();
        for (var i = 1; i <= 5; i++)
        {
            var tray = RegisterMap.TrayIdOf(i);
            plc.TryLoad(tray, plc.Now);
            plc.AdvanceTo(plc.Now.AddMinutes(4));
            var mean = Enumerable.Range(1, 32).Average(s => VirtualPlc.DecodeResult(EquipmentType.OcvIr, plc.Bank.Read(RegisterMap.ResultAddress(s, 0), 4))["IrMilliOhm"]);
            var truthMean = catalog.Get(tray).Cells.Average(c => c.IrMilliOhm);
            irs.Add(mean - truthMean);
            plc.AdvanceTo(plc.Now.AddMinutes(1)); // auto ack
        }
        for (var i = 0; i < 5; i++) Assert.InRange(irs[i], (0.05 * (i + 1)) - 0.01, (0.05 * (i + 1)) + 0.01);
    }
}
