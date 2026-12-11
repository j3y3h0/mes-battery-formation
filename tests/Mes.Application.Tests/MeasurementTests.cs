using Mes.Application.Measurements;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Infrastructure.Measurements;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

/// <summary>22단계: 원시 측정 배치 수신(슬롯→셀, 멱등, 요약) + 보관 정책(압축 파일 → DB 삭제).</summary>
public class MeasurementTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private async Task<IReadOnlyList<string>> TrayAsync(string tray = "T0001")
    {
        var wo = await _f.ReleasedErpOrderAsync();
        var cells = MesFixture.CellIds("CF1261201");
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new(tray, wo, cells));
        return cells;
    }

    private static MeasurementBatchDto Batch(string id, DateTimeOffset start, int slots, int perSlot, float tempBump = 0, string tray = "T0001") =>
        new(id, "CHG-01", tray, Enumerable.Range(1, slots).SelectMany(s => Enumerable.Range(0, perSlot).Select(i =>
            new MeasurementPointDto(s, start.AddSeconds(i * 10), 3.0f + (i * 0.01f), 11f, 25f + tempBump + (s == 3 ? 5 : 0), i * 0.1f))).ToList());

    [Fact]
    public async Task 슬롯을_셀로_매핑해_저장하고_셀_요약을_갱신한다()
    {
        var cells = await TrayAsync();
        var r = await _f.Measurements().IngestAsync(Batch("f1#1", MesFixture.Start, 32, 10));
        Assert.Equal((EventHandleOutcome.Processed, 320, 0), (r.Outcome, r.Stored, r.Unmapped));
        await using var db = _f.NewDb();
        Assert.Equal(10, await db.MeasurementPoints.CountAsync(p => p.CellId == cells[2]));
        var s3 = await db.CellMeasurements.SingleAsync(m => m.CellId == cells[2]);
        Assert.Equal(10, s3.PointCount);
        Assert.Equal(30f, s3.MaxTemperatureC);
        Assert.Equal(3.0f, s3.MinVoltageV!.Value, 3);
        Assert.Equal(3.09f, s3.MaxVoltageV!.Value, 3);
    }

    [Fact]
    public async Task 같은_배치를_다시_보내면_중복으로_무시한다()
    {
        await TrayAsync();
        await _f.Measurements().IngestAsync(Batch("f1#1", MesFixture.Start, 2, 5));
        var again = await _f.Measurements().IngestAsync(Batch("f1#1", MesFixture.Start, 2, 5));
        Assert.Equal(EventHandleOutcome.Duplicate, again.Outcome);
        await using var db = _f.NewDb();
        Assert.Equal(10, await db.MeasurementPoints.CountAsync());
        Assert.Equal(10, await db.CellMeasurements.SumAsync(m => m.PointCount));
    }

    [Fact]
    public async Task 트레이에_없는_슬롯은_저장하지_않고_건수를_돌려준다()
    {
        await TrayAsync();
        var batch = Batch("f1#1", MesFixture.Start, 1, 3);
        batch = batch with { Points = batch.Points.Append(new MeasurementPointDto(40, MesFixture.Start, 3, 1, 25, 0)).ToList() };
        var r = await _f.Measurements().IngestAsync(batch);
        Assert.Equal((3, 1), (r.Stored, r.Unmapped));
    }

    [Fact]
    public async Task 너무_큰_배치와_모르는_트레이는_거절한다()
    {
        await TrayAsync();
        var big = new MeasurementBatchDto("big", "CHG-01", "T0001",
            Enumerable.Range(0, MeasurementIngestService.MaxPointsPerBatch + 1).Select(i => new MeasurementPointDto(1, MesFixture.Start, 3, 1, 25, 0)).ToList());
        Assert.Equal("batch_too_large", (await Assert.ThrowsAsync<DomainException>(() => _f.Measurements().IngestAsync(big))).Code);
        await Assert.ThrowsAsync<NotFoundException>(() => _f.Measurements().IngestAsync(Batch("x", MesFixture.Start, 1, 1, tray: "T9999")));
    }

    [Fact]
    public async Task 보관정책은_기준일_이전만_압축파일로_옮기고_DB에서_지우며_요약은_남긴다()
    {
        var cells = await TrayAsync();
        var oldStart = MesFixture.Start.AddDays(-100);
        var recentStart = MesFixture.Start.AddDays(-10);
        await _f.Measurements().IngestAsync(Batch("old#1", oldStart, 4, 50));
        await _f.Measurements().IngestAsync(Batch("old#2", oldStart.AddDays(1), 4, 50));
        await _f.Measurements().IngestAsync(Batch("new#1", recentStart, 4, 50));
        var root = Path.Combine(AppContext.BaseDirectory, "test-archive", Guid.NewGuid().ToString("N"));
        var archive = new FileMeasurementArchive(root);

        var r = await new MeasurementRetentionService(_f.NewDb(), _f.Clock, archive).RunAsync(RetentionPolicy.Default);

        Assert.Equal(400, r.ArchivedPoints);
        Assert.Equal(400, r.DeletedPoints);
        Assert.Equal(2, r.Files.Count); // 일자별 파일
        Assert.All(r.Files, f => Assert.EndsWith(".csv.gz", f, StringComparison.Ordinal));
        await using var db = _f.NewDb();
        Assert.Equal(200, await db.MeasurementPoints.CountAsync());
        Assert.True(await db.MeasurementPoints.AllAsync(p => p.At >= recentStart));
        Assert.Equal(150, (await db.CellMeasurements.SingleAsync(m => m.CellId == cells[0])).PointCount); // 요약은 그대로

        var restored = await archive.ReadAsync(r.Files[0], default);
        Assert.Equal(200, restored.Count);
        var first = restored.OrderBy(p => p.At).ThenBy(p => p.CellId, StringComparer.Ordinal).First();
        Assert.Equal((cells[0], oldStart, 3.0f, 11f), (first.CellId, first.At, first.VoltageV, first.CurrentA));

        var again = await new MeasurementRetentionService(_f.NewDb(), _f.Clock, archive).RunAsync(RetentionPolicy.Default);
        Assert.Equal(0, again.ArchivedPoints); // 멱등
    }
}
