using Mes.Application.Abstractions;
using Mes.Domain.Common;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Shopfloor;

/// <summary>트레이 1개의 현재 위치(B-5 디지털 트윈). Location 은 설비 ID·BUFFER, null 이면 입고만 되고 아직 배치 전.</summary>
public sealed record TwinTrayDto(string TrayId, string? Location, int Cells, int InProcess, int OnHold, string? NextOperation, string? WorkOrderNo);

/// <summary>디지털 트윈 한 화면: 현황판과 같은 설비 상태 + 셀이 실린 트레이의 위치.</summary>
public sealed record TwinDto(DateTimeOffset At, IReadOnlyList<EquipmentBoardDto> Equipment, IReadOnlyList<TwinTrayDto> Trays);

/// <summary>
/// 디지털 트윈 조회(B-5). 설비 상태는 현황판(<see cref="DashboardService"/>)과 같은 계산을 그대로 쓰고, 트레이 위치만 더한다.
/// 실시간 갱신은 기존 SignalR 이벤트로 받고, 트레이 이동은 이벤트를 받을 때 이 조회를 다시 불러 맞춘다(새 이벤트를 만들지 않음).
/// </summary>
public sealed class TwinService
{
    private readonly IMesDbContext _db;
    private readonly IClock _clock;

    public TwinService(IMesDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<TwinDto> GetAsync(CancellationToken ct = default)
    {
        var board = await new DashboardService(_db, _clock).GetAsync(ct);
        var rows = await (from l in _db.TrayLoads.AsNoTracking()
                          where l.UnloadedAt == null
                          join c in _db.Cells.AsNoTracking() on l.CellId equals c.Id
                          join t in _db.Trays.AsNoTracking() on l.TrayId equals t.Id
                          select new { l.TrayId, t.Location, c.Status, c.IsOnHold, c.NextOperation, c.WorkOrderNo }).ToListAsync(ct);
        var trays = rows.GroupBy(r => r.TrayId).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var alive = g.Where(r => r.Status is CellStatus.Waiting or CellStatus.InProcess).ToList();
            var next = alive.GroupBy(r => r.NextOperation).OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => x.Key).FirstOrDefault();
            return new TwinTrayDto(g.Key, g.First().Location, g.Count(), g.Count(r => r.Status == CellStatus.InProcess), g.Count(r => r.IsOnHold),
                next, g.Select(r => r.WorkOrderNo).Min(StringComparer.Ordinal));
        }).ToList();
        return new TwinDto(board.At, board.Equipment, trays);
    }
}
