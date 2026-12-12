using Mes.Application.Abstractions;
using Mes.Application.Integration;
using Mes.Application.Shopfloor;
using Mes.Application.Terminals;
using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Monitoring;

public sealed record LatencyStats(int Samples, double? P50Seconds, double? P95Seconds, double? MaxSeconds);

/// <summary>
/// 운영 지표 스냅샷(32단계). 대시보드·Prometheus·헬스체크가 같은 값을 본다.
/// - 수집 지연: 설비 발생 시각(수집기가 시계 보정한 OccurredAt) → MES 수신(ReceivedAt). 수집기 버퍼·재전송·네트워크를 모두 포함한 끝단 지연.
/// - 처리량: 창 안에 수신한 설비 이벤트 수 / 분.
/// - 실패 큐: 아웃박스 대기·재시도·실패 큐 + 가장 오래된 미전송 나이.
/// </summary>
public sealed record OpsMetricsDto(
    DateTimeOffset At, int WindowMinutes,
    LatencyStats CollectionLatency, int EventsInWindow, double EventsPerMinute, int StaleEquipment, int OfflineEquipment,
    int OutboxPending, int OutboxFailed, int OutboxDeadLetter, double? OutboxOldestUnsentSeconds,
    int ActiveCriticalAlarms, int DowntimeAwaitingReason, int DowntimeOverdue,
    int ActiveTerminals, double? TerminalOutdatedRatio, int TerminalRequiredUpdate,
    int Collectors = 0, int CollectorsStale = 0, int CollectorBufferPending = 0, int CollectorDeadLetters = 0, double? CollectorOldestPendingSeconds = null);

public sealed class OpsMetricsService
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(15);
    private readonly IMesDbContext _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;

    public OpsMetricsService(IMesDbContext db, IClock clock, ICurrentUser user)
    {
        _db = db;
        _clock = clock;
        _user = user;
    }

    public async Task<OpsMetricsDto> GetAsync(TimeSpan? window = null, CancellationToken ct = default)
    {
        var w = window ?? DefaultWindow;
        var now = _clock.UtcNow;
        var from = now - w;
        var events = await _db.ProcessedEquipmentEvents.AsNoTracking().Where(e => e.ReceivedAt >= from && e.ReceivedAt <= now)
            .Select(e => new { e.OccurredAt, e.ReceivedAt }).ToListAsync(ct);
        var latency = Percentiles.Latency(events.Select(e => Math.Max(0, (e.ReceivedAt - e.OccurredAt).TotalSeconds)));

        var board = await new DashboardService(_db, _clock).GetAsync(ct);
        var outbox = await new OutboxAdminService(_db, _clock, _user).StatsAsync(ct);
        var critical = await _db.Alarms.AsNoTracking().CountAsync(a => a.Severity == AlarmSeverity.Critical && a.ParentId == null &&
            (a.State == AlarmState.Active || a.State == AlarmState.Acknowledged), ct);
        var pending = (await _db.DowntimeEvents.AsNoTracking().Where(d => d.ReasonCode == null && !d.IsMicroStop).ToListAsync(ct));
        var fleet = await new TerminalService(_db, _clock, _user).FleetStatsAsync(ct);
        var collectors = await new CollectorHeartbeatService(_db, _clock).ListAsync(ct);

        return new OpsMetricsDto(now, (int)w.TotalMinutes, latency, events.Count, Math.Round(events.Count / w.TotalMinutes, 2),
            board.Equipment.Count(e => e.CommunicationStale), board.Equipment.Count(e => e.State == nameof(EquipmentState.Offline)),
            outbox.Pending, outbox.Failed, outbox.DeadLetter, outbox.OldestUnsentAge?.TotalSeconds is { } s ? Math.Round(s, 1) : null,
            critical, pending.Count, pending.Count(d => d.IsOverdue(now)),
            fleet.Active, fleet.OutdatedRatio, fleet.RequiredUpdate,
            collectors.Count, collectors.Count(c => c.Stale), collectors.Sum(c => c.BufferPending), collectors.Sum(c => c.BufferDeadLetters),
            collectors.Select(c => c.OldestPendingSeconds).Max());
    }
}

/// <summary>최근접 순위(nearest-rank) 백분위. 표본이 없으면 null.</summary>
public static class Percentiles
{
    public static double? Of(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return null;
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Count);
        return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
    }

    public static LatencyStats Latency(IEnumerable<double> seconds)
    {
        var s = seconds.OrderBy(x => x).ToList();
        return new LatencyStats(s.Count, R(Of(s, 50)), R(Of(s, 95)), R(s.Count == 0 ? null : s[^1]));
        static double? R(double? v) => v is { } x ? Math.Round(x, 3) : null;
    }
}

public enum OpsStatus
{
    Healthy = 0,
    Degraded = 1,
    Unhealthy = 2,
}

public sealed record OpsFinding(string Component, OpsStatus Status, string Message);

/// <summary>헬스 임계값. 기본값은 가상 공장 기준 가정(RUNBOOK 에서 근거·조정 방법).</summary>
public sealed record OpsThresholds(
    double CollectionP95DegradedSeconds = 30, double CollectionP95UnhealthySeconds = 300,
    int StaleEquipmentDegraded = 1,
    int DeadLetterDegraded = 1, double OldestUnsentDegradedSeconds = 1800, double OldestUnsentUnhealthySeconds = 4 * 3600,
    int DowntimeOverdueDegraded = 1, int TerminalRequiredDegraded = 1,
    int CollectorDeadLetterDegraded = 1, double CollectorOldestPendingDegradedSeconds = 300)
{
    public static OpsThresholds Default { get; } = new();
}

/// <summary>
/// 지표 → 구성요소별 상태(순수 함수). '준비(ready)' 와 분리: ERP 가 죽어도 MES 는 계속 서비스해야 하므로
/// 여기 결과는 /api/v1/ops/health·/metrics(운영자용)에만 쓰고, 오케스트레이터 재시작 판단(/health/ready)은 DB 만 본다.
/// </summary>
public static class OpsHealth
{
    public static IReadOnlyList<OpsFinding> Evaluate(OpsMetricsDto m, OpsThresholds t)
    {
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(t);
        var f = new List<OpsFinding>();
        var p95 = m.CollectionLatency.P95Seconds;
        f.Add(p95 is null
            ? new("collection", m.StaleEquipment > 0 ? OpsStatus.Degraded : OpsStatus.Healthy, $"최근 {m.WindowMinutes}분 수신 이벤트 없음")
            : p95 >= t.CollectionP95UnhealthySeconds ? new("collection", OpsStatus.Unhealthy, $"수집 지연 p95 {p95:0.#}s ≥ {t.CollectionP95UnhealthySeconds}s")
            : p95 >= t.CollectionP95DegradedSeconds ? new("collection", OpsStatus.Degraded, $"수집 지연 p95 {p95:0.#}s ≥ {t.CollectionP95DegradedSeconds}s")
            : new("collection", OpsStatus.Healthy, $"수집 지연 p95 {p95:0.#}s, {m.EventsPerMinute}건/분"));
        if (m.StaleEquipment >= t.StaleEquipmentDegraded || m.OfflineEquipment > 0)
            f.Add(new("equipment-link", OpsStatus.Degraded, $"통신 확인 필요 {m.StaleEquipment}대, 통신 두절 {m.OfflineEquipment}대"));
        else f.Add(new("equipment-link", OpsStatus.Healthy, "설비 통신 정상"));

        var age = m.OutboxOldestUnsentSeconds ?? 0;
        f.Add(age >= t.OldestUnsentUnhealthySeconds ? new("erp-outbox", OpsStatus.Unhealthy, $"가장 오래된 미전송 {age / 60:0}분")
            : m.OutboxDeadLetter >= t.DeadLetterDegraded ? new("erp-outbox", OpsStatus.Degraded, $"실패 큐 {m.OutboxDeadLetter}건(재처리 필요)")
            : age >= t.OldestUnsentDegradedSeconds ? new("erp-outbox", OpsStatus.Degraded, $"가장 오래된 미전송 {age / 60:0}분")
            : new("erp-outbox", OpsStatus.Healthy, $"대기 {m.OutboxPending}, 재시도 {m.OutboxFailed}"));

        f.Add(m.DowntimeOverdue >= t.DowntimeOverdueDegraded
            ? new("downtime-reason", OpsStatus.Degraded, $"사유 입력 기한 지남 {m.DowntimeOverdue}건")
            : new("downtime-reason", OpsStatus.Healthy, $"사유 입력 대기 {m.DowntimeAwaitingReason}건"));
        // 수집기 자신(report §5-4): 하트비트 끊김 = 설비 통신과 별개로 수집기 프로세스·네트워크 문제. 버퍼가 쌓이면 MES 반영이 늦어진다
        f.Add(m.Collectors == 0 ? new("collector", OpsStatus.Healthy, "하트비트 보내는 수집기 없음(미배포 또는 구버전)")
            : m.CollectorsStale > 0 ? new("collector", OpsStatus.Degraded, $"하트비트 끊긴 수집기 {m.CollectorsStale}대")
            : m.CollectorDeadLetters >= t.CollectorDeadLetterDegraded ? new("collector", OpsStatus.Degraded, $"수집기 실패 큐 {m.CollectorDeadLetters}건(--status 로 사유 확인)")
            : (m.CollectorOldestPendingSeconds ?? 0) >= t.CollectorOldestPendingDegradedSeconds
                ? new("collector", OpsStatus.Degraded, $"수집기 버퍼 대기 {m.CollectorBufferPending}건, 가장 오래된 {m.CollectorOldestPendingSeconds:0}s")
            : new("collector", OpsStatus.Healthy, $"수집기 {m.Collectors}대, 버퍼 대기 {m.CollectorBufferPending}건"));
        f.Add(m.TerminalRequiredUpdate >= t.TerminalRequiredDegraded
            ? new("terminals", OpsStatus.Degraded, $"필수 업데이트 대상 단말 {m.TerminalRequiredUpdate}대")
            : new("terminals", OpsStatus.Healthy, m.TerminalOutdatedRatio is { } r ? $"구버전 단말 비율 {r:P1}" : "활성 단말 없음"));
        return f;
    }

    public static OpsStatus Overall(IEnumerable<OpsFinding> findings) => findings.Select(x => x.Status).DefaultIfEmpty(OpsStatus.Healthy).Max();
}
