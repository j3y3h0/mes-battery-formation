using Mes.Application.Tests;
using Mes.Collector.MesApi;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Mes.Domain.Tracking;
using Mes.Equipment.Simulator.Plant;
using Mes.Equipment.Simulator.Plc;
using Microsoft.EntityFrameworkCore;

namespace Mes.Collector.Tests;

/// <summary>인프로세스 MES 게이트웨이: HTTP 대신 유스케이스를 직접 호출(요청마다 새 DbContext).</summary>
public sealed class InProcessMes : IMesGateway
{
    private readonly MesFixture _f;

    public InProcessMes(MesFixture f) => _f = f;

    public List<string> Rejections { get; } = new();

    public Task<EquipmentEventResult> SendEventAsync(EquipmentEventDto e, CancellationToken ct) => _f.Events().HandleAsync(e, ct);

    public Task<MeasurementBatchResult> SendMeasurementsAsync(MeasurementBatchDto batch, CancellationToken ct) => _f.Measurements().IngestAsync(batch, ct);

    public async Task<StartPermitResponse> RequestStartPermitAsync(StartPermitRequest req, CancellationToken ct)
    {
        try
        {
            var r = await _f.Events().StartPermitAsync(req, ct);
            if (!r.Allowed) Rejections.AddRange(r.Violations);
            return r;
        }
        catch (DomainException ex)
        {
            // HTTP 게이트웨이의 404/422 → 거부와 같은 처리
            Rejections.Add(ex.Message);
            return new StartPermitResponse(false, new[] { ex.Message }, null);
        }
    }
}

/// <summary>
/// 시뮬레이터 → Modbus TCP → 수집기 → MES 유스케이스(SQLite) 전 구간.
/// 설비 데이터만으로(수기 입력 없이) 공정 이력·측정값·등급·생산 카운트·비가동이 쌓이는지 확인한다(AS-01/AS-12).
/// </summary>
public class EndToEndWithMesTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private static PlantOptions Options(Func<PlcOptions, PlcOptions>? tweak = null) => new()
    {
        Seed = 42,
        Equipment = PlcOptions.F1Line().Select(o => o with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).Select(o => tweak?.Invoke(o) ?? o).ToList(),
    };

    private async Task ReceiveAsync(string wo, string trayId, int n)
    {
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new(trayId, wo, Enumerable.Range(1, 32).Select(slot => CellId(n, slot)).ToList()));
    }

    private static string CellId(int n, int slot) => $"CF1261201{n:D2}{slot:D4}";

    [Fact]
    public async Task 설비_데이터만으로_트레이가_화성부터_그레이딩까지_기록된다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await ReceiveAsync(wo, "T0001", 1);
        await ReceiveAsync(wo, "T0002", 2);
        var mes = new InProcessMes(_f);
        await using var h = new SimHarness(mes, Options(), clock: _f.Clock);
        h.Plant.EnqueueTray("T0001");
        h.Plant.EnqueueTray("T0002");
        // 6.5h 화성 + 5분 이송 + 72h 에이징 + OCV 3분 + 그레이딩 4분 ≈ 79h
        await h.RunAsync(TimeSpan.FromHours(82), TimeSpan.FromMinutes(10));

        Assert.Equal(new[] { "T0001", "T0002" }, h.Plant.Shipped.Select(s => s.TrayId).Order());
        Assert.Empty(mes.Rejections);
        Assert.DoesNotContain(h.Logs, l => l.Contains("Exception", StringComparison.Ordinal));

        await using var db = _f.NewDb();
        var cells = await db.Cells.AsNoTracking().ToListAsync();
        Assert.Equal(64, cells.Count);
        Assert.All(cells, c => Assert.True(c.Status is CellStatus.Finished or CellStatus.Scrapped, $"{c.Id} {c.Status}"));
        Assert.True(cells.Count(c => c.Grade == Grade.A) >= 50, "대부분 A 등급(가정 분포)");

        // 등급은 시뮬레이터 참값과 일치하는가(측정 노이즈 범위 안에서): 미세단락 셀은 A 가 아니다
        foreach (var (tray, n) in new[] { ("T0001", 1), ("T0002", 2) })
        {
            foreach (var t in h.Plant.Trays.Get(tray).Cells.Where(t => t.DefectMode != "OK"))
                Assert.NotEqual(Grade.A, cells.Single(c => c.Id == CellId(n, t.Slot)).Grade);
        }

        var m = await db.CellMeasurements.AsNoTracking().ToListAsync();
        Assert.Equal(64, m.Count);
        Assert.All(m, x => Assert.True(x.CapacityAh > 0 && x.Ocv0V > 0 && x.Ocv1V > 0 && x.IrMilliOhm > 0));

        // 생산 카운트(OEE 입력): 설비별 사이클 완료
        var counts = await db.ProductionCounts.AsNoTracking().GroupBy(p => p.EquipmentId).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
        Assert.Equal(2, counts.Where(c => c.Key.StartsWith("CHG", StringComparison.Ordinal)).Sum(c => c.N));
        Assert.Equal(2, counts.Single(c => c.Key == "GRD-01").N);

        // 셀 이력: 공정 순서
        var hist = await db.CellHistory.AsNoTracking().Where(x => x.CellId == cells[0].Id).OrderBy(x => x.Seq).Select(x => x.OperationCode).ToListAsync();
        Assert.Equal(new[] { "FORMATION", "AGING", "DEGAS", "OCV_IR", "GRADING" }, hist.Where(o => o is not null).Distinct().ToList());

        // 설비 상태가 MES 에 반영
        var status = await db.EquipmentStatuses.AsNoTracking().SingleAsync(s => s.EquipmentId == "GRD-01");
        Assert.Equal(EquipmentState.Idle, status.State);
    }

    [Fact]
    public async Task 정비후_설정값이_틀린_충방전기는_인터록에_걸려_시작하지_못한다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await ReceiveAsync(wo, "T0001", 1);
        var mes = new InProcessMes(_f);
        await using var h = new SimHarness(mes, Options(o => o with { Setpoints = o.Setpoints with { ChargeCutoffV = 4.25 } }), clock: _f.Clock);
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(1));

        Assert.Contains(mes.Rejections, v => v.Contains("ChargeCutoffV", StringComparison.Ordinal));
        Assert.Single(h.Plant.Rejected);
        await using var db = _f.NewDb();
        Assert.Single(await db.Alarms.AsNoTracking().Where(a => a.Code == "INTERLOCK_REJECT").ToListAsync());
        Assert.All(await db.Cells.AsNoTracking().ToListAsync(), c => Assert.Equal(CellStatus.Waiting, c.Status));
    }

    [Fact]
    public async Task MES에_등록되지_않은_트레이는_시작_거부된다()
    {
        var mes = new InProcessMes(_f);
        await using var h = new SimHarness(mes, Options(), clock: _f.Clock);
        h.Plant.EnqueueTray("T0999");
        await h.RunAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
        Assert.Single(h.Plant.Rejected);
        Assert.NotEmpty(mes.Rejections);
    }

    [Fact]
    public async Task 설비_고장은_MES_알람과_비가동으로_기록된다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await ReceiveAsync(wo, "T0001", 1);
        var mes = new InProcessMes(_f);
        await using var h = new SimHarness(mes, Options(), clock: _f.Clock);
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(1));
        h.Plc("CHG-01").InjectFault(2, _f.Clock.UtcNow, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(25));
        await h.RunAsync(TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(1));

        await using var db = _f.NewDb();
        var alarm = await db.Alarms.AsNoTracking().SingleAsync(a => a.Code == "CHG_COOLING_FAIL");
        Assert.Equal(AlarmState.Cleared, alarm.State);
        var down = await db.DowntimeEvents.AsNoTracking().SingleAsync(d => d.EquipmentId == "CHG-01");
        Assert.NotNull(down.EndedAt);
        Assert.InRange((down.EndedAt!.Value - down.StartedAt).TotalMinutes, 34, 36); // 알람 10 + 정비 25
        Assert.Contains(_f.Notifier.Calls, c => c == "downtime:CHG-01");
    }
}
