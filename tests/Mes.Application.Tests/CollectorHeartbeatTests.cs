using Mes.Application.Monitoring;
using Mes.Contracts;
using Mes.Domain.Common;

namespace Mes.Application.Tests;

/// <summary>report §5-4: 수집기 하트비트 → 운영 지표·헬스. 받은 시각은 MES 시계.</summary>
public class CollectorHeartbeatTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private OpsMetricsService Ops() => new(_f.NewDb(), _f.Clock, _f.User);

    [Fact]
    public async Task 하트비트가_끊기거나_실패_큐가_있으면_수집기_구성요소가_저하된다()
    {
        var none = await Ops().GetAsync();
        Assert.Equal(0, none.Collectors);
        Assert.Equal(OpsStatus.Healthy, OpsHealth.Evaluate(none, OpsThresholds.Default).Single(x => x.Component == "collector").Status);

        var hb = new CollectorHeartbeatService(_f.NewDb(), _f.Clock);
        // 수집기 시계가 1시간 틀려도 MES 가 받은 시각으로 판단
        await hb.RecordAsync(new CollectorHeartbeatDto("COL-F1", _f.Clock.UtcNow.AddHours(-1), 12, 0, 40, 8, 1, "1.0"));
        await new CollectorHeartbeatService(_f.NewDb(), _f.Clock).RecordAsync(new CollectorHeartbeatDto("COL-F1", _f.Clock.UtcNow, 3, 0, 20, 8, 0, "1.0")); // 덮어씀
        var m = await Ops().GetAsync();
        Assert.Equal((1, 0, 3, 0, 20.0), (m.Collectors, m.CollectorsStale, m.CollectorBufferPending, m.CollectorDeadLetters, m.CollectorOldestPendingSeconds));
        Assert.Equal(OpsStatus.Healthy, OpsHealth.Evaluate(m, OpsThresholds.Default).Single(x => x.Component == "collector").Status);

        await new CollectorHeartbeatService(_f.NewDb(), _f.Clock).RecordAsync(new CollectorHeartbeatDto("COL-F2", _f.Clock.UtcNow, 0, 2, null, 4, 0, null));
        var dead = OpsHealth.Evaluate(await Ops().GetAsync(), OpsThresholds.Default).Single(x => x.Component == "collector");
        Assert.Equal(OpsStatus.Degraded, dead.Status);
        Assert.Contains("실패 큐 2건", dead.Message, StringComparison.Ordinal);

        _f.Clock.Advance(TimeSpan.FromSeconds(91));
        var stale = await Ops().GetAsync();
        Assert.Equal(2, stale.CollectorsStale);
        Assert.Contains("하트비트 끊긴 수집기 2대", OpsHealth.Evaluate(stale, OpsThresholds.Default).Single(x => x.Component == "collector").Message, StringComparison.Ordinal);
        var list = await new CollectorHeartbeatService(_f.NewDb(), _f.Clock).ListAsync();
        Assert.Equal(["COL-F1", "COL-F2"], list.Select(c => c.CollectorId));
        Assert.Equal(91, list[0].AgeSeconds);
    }

    [Fact]
    public async Task 하트비트_값이_틀리면_거부한다()
    {
        var s = new CollectorHeartbeatService(_f.NewDb(), _f.Clock);
        Assert.Equal("heartbeat_collector", (await Assert.ThrowsAsync<DomainException>(() => s.RecordAsync(new(" ", _f.Clock.UtcNow, 0, 0, null, 1, 0, null)))).Code);
        Assert.Equal("heartbeat_counts", (await Assert.ThrowsAsync<DomainException>(() => s.RecordAsync(new("C", _f.Clock.UtcNow, -1, 0, null, 1, 0, null)))).Code);
        Assert.Equal("heartbeat_counts", (await Assert.ThrowsAsync<DomainException>(() => s.RecordAsync(new("C", _f.Clock.UtcNow, 0, 0, null, 1, 2, null)))).Code);
    }
}
