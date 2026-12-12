using Mes.Application.Monitoring;
using Mes.Application.Persistence;
using Mes.Contracts;

namespace Mes.Application.Tests;

/// <summary>32단계: 운영 지표(수집 지연 백분위·처리량·실패 큐·단말)와 구성요소 헬스 판정.</summary>
public class OpsMetricsTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private async Task<OpsMetricsDto> Metrics(TimeSpan? window = null)
    {
        await using var db = _f.NewDb();
        return await new OpsMetricsService(db, _f.Clock, _f.User).GetAsync(window);
    }

    private static OpsMetricsDto Empty(DateTimeOffset at) => new(at, 15, new LatencyStats(0, null, null, null), 0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, null, 0);

    [Fact]
    public void 백분위는_최근접순위_표본없으면_null()
    {
        var s = Enumerable.Range(1, 100).Select(i => (double)i).ToList();
        Assert.Equal((50d, 95d, 100d), (Percentiles.Of(s, 50)!.Value, Percentiles.Of(s, 95)!.Value, Percentiles.Of(s, 100)!.Value));
        Assert.Equal(1d, Percentiles.Of(s, 0));
        Assert.Null(Percentiles.Of(Array.Empty<double>(), 50));
        var l = Percentiles.Latency(new[] { 3d, 1d, 2d });
        Assert.Equal((3, 2d, 3d, 3d), (l.Samples, l.P50Seconds!.Value, l.P95Seconds!.Value, l.MaxSeconds!.Value));
        Assert.Equal(new LatencyStats(0, null, null, null), Percentiles.Latency(Array.Empty<double>()));
    }

    [Fact]
    public async Task 수집지연은_발생시각_대비_수신시각_창밖은_제외()
    {
        // 창 밖(20분 전 수신) 1건
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: 1));
        _f.Clock.Advance(TimeSpan.FromMinutes(20));
        var now = _f.Clock.UtcNow;
        // 지연 1·2·…·20초짜리 20건 (수집기 버퍼에서 늦게 도착한 것 포함)
        for (var i = 1; i <= 20; i++)
            await _f.Events().HandleAsync(_f.Evt("AGR-01", EquipmentEventType.StateChanged, state: i % 2 == 0 ? 1 : 2) with { OccurredAt = now.AddSeconds(-i) });

        var m = await Metrics();
        Assert.Equal(20, m.EventsInWindow);
        Assert.Equal(20, m.CollectionLatency.Samples);
        Assert.Equal((10d, 19d, 20d), (m.CollectionLatency.P50Seconds!.Value, m.CollectionLatency.P95Seconds!.Value, m.CollectionLatency.MaxSeconds!.Value));
        Assert.Equal(Math.Round(20 / 15d, 2), m.EventsPerMinute);
        Assert.Equal(21, (await Metrics(TimeSpan.FromMinutes(30))).EventsInWindow);
    }

    [Fact]
    public async Task 아웃박스_실패큐와_가장오래된_미전송_나이()
    {
        await using (var db = _f.NewDb())
        {
            db.OutboxMessages.Add(new OutboxMessage { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), Type = "T", MessageKey = "k1", PayloadJson = "{}", CreatedAt = _f.Clock.UtcNow, Status = OutboxStatus.DeadLetter });
            db.OutboxMessages.Add(new OutboxMessage { Id = Guid.Parse("00000000-0000-0000-0000-000000000002"), Type = "T", MessageKey = "k2", PayloadJson = "{}", CreatedAt = _f.Clock.UtcNow.AddMinutes(10), Status = OutboxStatus.Pending });
            await db.SaveChangesAsync();
        }
        _f.Clock.Advance(TimeSpan.FromHours(1));
        var m = await Metrics();
        Assert.Equal((1, 1, 3600d), (m.OutboxPending, m.OutboxDeadLetter, m.OutboxOldestUnsentSeconds!.Value));
        var h = OpsHealth.Evaluate(m, OpsThresholds.Default);
        var erp = h.Single(x => x.Component == "erp-outbox");
        Assert.Equal(OpsStatus.Degraded, erp.Status);
        Assert.Equal(OpsStatus.Degraded, OpsHealth.Overall(h));
    }

    [Fact]
    public void 헬스판정_임계값_경계()
    {
        var at = MesFixture.Start;
        var ok = OpsHealth.Evaluate(Empty(at), OpsThresholds.Default);
        Assert.All(ok, x => Assert.Equal(OpsStatus.Healthy, x.Status));
        Assert.Equal(new[] { "collection", "equipment-link", "erp-outbox", "downtime-reason", "collector", "terminals" }, ok.Select(x => x.Component));
        Assert.Equal(OpsStatus.Healthy, OpsHealth.Overall(Array.Empty<OpsFinding>()));

        OpsStatus Of(OpsMetricsDto m, string c) => OpsHealth.Evaluate(m, OpsThresholds.Default).Single(x => x.Component == c).Status;
        var lat = (double p95) => Empty(at) with { CollectionLatency = new LatencyStats(10, 1, p95, p95) };
        Assert.Equal(OpsStatus.Healthy, Of(lat(29.9), "collection"));
        Assert.Equal(OpsStatus.Degraded, Of(lat(30), "collection"));
        Assert.Equal(OpsStatus.Unhealthy, Of(lat(300), "collection"));
        Assert.Equal(OpsStatus.Degraded, Of(Empty(at) with { StaleEquipment = 1 }, "equipment-link"));
        Assert.Equal(OpsStatus.Unhealthy, Of(Empty(at) with { OutboxOldestUnsentSeconds = 4 * 3600 }, "erp-outbox"));
        Assert.Equal(OpsStatus.Degraded, Of(Empty(at) with { DowntimeAwaitingReason = 2, DowntimeOverdue = 1 }, "downtime-reason"));
        Assert.Equal(OpsStatus.Degraded, Of(Empty(at) with { TerminalRequiredUpdate = 1 }, "terminals"));
        // B-4: 하트비트 보낸 수집기가 없으면 정상(구버전 수집기 환경), 있으면 끊김·실패 큐·버퍼 나이로 판정.
        var col = Empty(at) with { Collectors = 1 };
        Assert.Equal(OpsStatus.Healthy, Of(col, "collector"));
        Assert.Equal(OpsStatus.Degraded, Of(col with { CollectorsStale = 1 }, "collector"));
        Assert.Equal(OpsStatus.Degraded, Of(col with { CollectorDeadLetters = 1 }, "collector"));
        Assert.Equal(OpsStatus.Healthy, Of(col with { CollectorOldestPendingSeconds = 299.9 }, "collector"));
        Assert.Equal(OpsStatus.Degraded, Of(col with { CollectorOldestPendingSeconds = 300 }, "collector"));
        var strict = OpsThresholds.Default with { CollectionP95DegradedSeconds = 5 };
        Assert.Equal(OpsStatus.Degraded, OpsHealth.Evaluate(lat(6), strict).Single(x => x.Component == "collection").Status);
    }
}
