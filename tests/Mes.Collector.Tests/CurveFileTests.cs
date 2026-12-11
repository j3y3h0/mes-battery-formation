using Mes.Application.Tests;
using Mes.Collector.Measurements;
using Mes.Equipment.Simulator.Model;
using Mes.Equipment.Simulator.Plant;
using Mes.Equipment.Simulator.Plc;
using Microsoft.EntityFrameworkCore;

namespace Mes.Collector.Tests;

/// <summary>22단계: 충방전기 결과 파일 → 수집기 배치 업로드 → MES 저장.</summary>
public class CurveFileTests
{
    private static string NewDir() => Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "test-curves", Guid.NewGuid().ToString("N"))).FullName;

    private static PlantOptions Options(string dir, int interval = 10) => new()
    {
        Seed = 42,
        CurveDirectory = dir,
        CurveIntervalSeconds = interval,
        Equipment = PlcOptions.F1Line(autoAck: true).Select(o => o with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).ToList(),
    };

    private static string OneTrayCurve(string dir, int interval = 10)
    {
        var plant = new PlantSimulator(Options(dir, interval), SimHarness.T0);
        plant.EnqueueTray("T0001");
        plant.Tick(SimHarness.T0.AddHours(7));
        return Assert.Single(plant.CurveFiles);
    }

    [Fact]
    public void 충방전기는_사이클이_끝나면_셀별_원시_곡선_파일을_남긴다()
    {
        var file = OneTrayCurve(NewDir());
        var lines = File.ReadAllLines(file);
        Assert.StartsWith("# equipment=CHG-01;tray=T0001;", lines[0], StringComparison.Ordinal);
        Assert.Equal(CurveFileWriter.ColumnHeader, lines[1]);
        Assert.Equal(32 * ((360 * 60 / 10) + 1), lines.Length - 2);
        // 마지막 포인트의 누적 방전 용량 ≈ 셀 참값 용량(±2%)
        var truth = new TrayCatalog(42).Get("T0001").Cells[0];
        var lastOfSlot1 = lines.Skip(2).Where(l => l.StartsWith("1,", StringComparison.Ordinal)).Last().Split(',');
        Assert.InRange(double.Parse(lastOfSlot1[5], System.Globalization.CultureInfo.InvariantCulture), truth.CapacityAh * 0.98, truth.CapacityAh * 1.02);
    }

    [Fact]
    public async Task 결과_파일은_배치로_나눠_올리고_끝나면_processed로_옮긴다()
    {
        var dir = NewDir();
        OneTrayCurve(dir);
        var mes = new FakeMes();
        var r = await new CurveFileIngestor(dir, mes, batchSize: 5000).ProcessPendingAsync(default);
        Assert.Equal(69_152, r.Points);
        Assert.Equal(14, r.Batches);
        Assert.Equal(69_152, mes.Batches.Sum(b => b.Points.Count));
        Assert.All(mes.Batches, b => Assert.Equal("T0001", b.TrayId));
        Assert.Empty(Directory.GetFiles(dir, "*.csv"));
        Assert.Single(Directory.GetFiles(Path.Combine(dir, "processed"), "*.csv"));
    }

    [Fact]
    public async Task 업로드_도중_MES가_죽으면_다음_주기에_다시_보내고_중복은_걸러진다()
    {
        var dir = NewDir();
        OneTrayCurve(dir);
        var mes = new FakeMes { FailMeasurementCallAt = 5 };
        var first = await new CurveFileIngestor(dir, mes, batchSize: 5000).ProcessPendingAsync(default);
        Assert.Equal(0, first.Files);
        Assert.Single(Directory.GetFiles(dir, "*.csv")); // 아직 남아 있음
        var second = await new CurveFileIngestor(dir, mes, batchSize: 5000).ProcessPendingAsync(default);
        Assert.Equal(1, second.Files);
        Assert.Equal(14, mes.Batches.Count); // 처음 4개는 중복 처리
    }

    [Fact]
    public async Task MES가_거절한_파일은_failed로_옮긴다()
    {
        var dir = NewDir();
        OneTrayCurve(dir, interval: 600);
        var r = await new CurveFileIngestor(dir, new RejectingMes(-1)).ProcessPendingAsync(default);
        Assert.Equal(1, r.Failed);
        var failed = Assert.Single(Directory.GetFiles(Path.Combine(dir, "failed"), "*.csv"));
        Assert.Contains("404", File.ReadAllText(failed + ".error"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 실제_MES에_원시_곡선이_셀별로_저장되고_요약이_남는다()
    {
        using var f = new MesFixture();
        var wo = await f.ReleasedErpOrderAsync();
        await f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, MesFixture.CellIds("CF1261201")));
        var dir = NewDir();
        OneTrayCurve(dir, interval: 60);
        var r = await new CurveFileIngestor(dir, new InProcessMes(f), batchSize: 5000).ProcessPendingAsync(default);
        Assert.Equal(32 * 361, r.Points);
        await using var db = f.NewDb();
        Assert.Equal(32 * 361, await db.MeasurementPoints.CountAsync());
        var s = await db.CellMeasurements.AsNoTracking().ToListAsync();
        Assert.Equal(32, s.Count);
        Assert.All(s, x => Assert.Equal(361, x.PointCount));
        Assert.All(s, x => Assert.InRange(x.MaxVoltageV!.Value, 4.15f, 4.23f));
    }
}
