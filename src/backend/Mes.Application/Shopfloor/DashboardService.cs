using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Shopfloor;

public sealed record EquipmentBoardDto(string Id, string Name, string Type, string State, DateTimeOffset Since, TimeSpan InState,
    string? LoadedRecipe, long CycleCount, int ActiveAlarms, int DowntimeNeedingReason, bool CommunicationStale);

public sealed record DashboardDto(DateTimeOffset At, IReadOnlyList<EquipmentBoardDto> Equipment, int WipCells, int OnHoldCells,
    int OpenAlarms, int DowntimeNeedingReason, int OverdueDowntimeReasons, int OutboxUnsent, int OutboxDeadLetter);

/// <summary>
/// 현황판 한 화면 데이터(28·29단계). 화면이 API 를 여러 번 부르지 않도록 한 번에 모은다.
/// 실시간 변화는 SignalR 로 밀어 주고, 이 조회는 첫 로드·재연결 때만 쓴다.
/// </summary>
public sealed class DashboardService
{
    /// <summary>
    /// 가동 중인데 '이상 사이클 시간 + 이 여유' 동안 이벤트가 없으면 '통신 확인 필요'. 충방전기는 사이클(6h) 중 상태 이벤트가 없으므로
    /// 고정 5분 기준은 오탐(29단계 화면 캡처에서 발견) → 설비별 사이클 기준으로.
    /// </summary>
    public static readonly TimeSpan StaleMargin = TimeSpan.FromMinutes(15);
    private readonly IMesDbContext _db;
    private readonly IClock _clock;

    public DashboardService(IMesDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<DashboardDto> GetAsync(CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var eq = await _db.Equipment.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.Id).ToListAsync(ct);
        var status = await _db.EquipmentStatuses.AsNoTracking().ToDictionaryAsync(s => s.EquipmentId, ct);
        var alarms = await _db.Alarms.AsNoTracking().Where(a => a.State == AlarmState.Active || a.State == AlarmState.Acknowledged)
            .GroupBy(a => a.EquipmentId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var downs = await _db.DowntimeEvents.AsNoTracking().Where(d => d.ReasonCode == null && !d.IsMicroStop)
            .Select(d => new { d.EquipmentId, d.DueAt }).ToListAsync(ct);

        var board = eq.Select(e =>
        {
            var s = status.GetValueOrDefault(e.Id);
            var state = s?.State ?? EquipmentState.Idle;
            var since = s?.Since ?? now;
            var stale = s is not null && state == EquipmentState.Running && now - s.LastEventAt > e.IdealCycleTime + StaleMargin;
            return new EquipmentBoardDto(e.Id, e.Name, e.Type.ToString(), state.ToString(), since, now - since,
                s?.LoadedRecipeCode is { } rc ? $"{rc} v{s.LoadedRecipeVersion}" : null, s?.CycleCount ?? 0,
                alarms.GetValueOrDefault(e.Id), downs.Count(d => d.EquipmentId == e.Id), stale);
        }).ToList();

        var wip = await _db.Cells.CountAsync(c => c.Status == CellStatus.Waiting || c.Status == CellStatus.InProcess, ct);
        var hold = await _db.Cells.CountAsync(c => c.IsOnHold, ct);
        var unsent = await _db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.Pending || m.Status == OutboxStatus.Failed, ct);
        var dead = await _db.OutboxMessages.CountAsync(m => m.Status == OutboxStatus.DeadLetter, ct);
        return new DashboardDto(now, board, wip, hold, alarms.Values.Sum(), downs.Count, downs.Count(d => d.DueAt < now), unsent, dead);
    }
}
