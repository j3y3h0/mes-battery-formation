using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Domain.Common;
using Mes.Domain.Downtime;
using Mes.Domain.MasterData;
using Mes.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Monitoring;

public sealed record DowntimeDto(Guid Id, string EquipmentId, string Cause, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, DateTimeOffset DueAt,
    double DurationMinutes, string? ReasonCode, bool IsPlanned, bool IsMicroStop, bool IsOverdue, string? RecordedBy, DateTimeOffset? RecordedAt, string? Comment);

public sealed record ParetoItemDto(string Key, string Name, double Minutes, int Count, double CumulativeRatio);

/// <summary>비가동 유스케이스(13단계): 미입력 목록·사유 입력·기록률·파레토.</summary>
public sealed class DowntimeService : AppServiceBase
{
    public DowntimeService(IMesDbContext db, IClock clock, ICurrentUser user) : base(db, clock, user) { }

    public async Task<IReadOnlyList<DowntimeDto>> GetPendingAsync(string? equipmentId, CancellationToken ct = default)
    {
        var q = Db.DowntimeEvents.AsNoTracking().Where(d => d.ReasonCode == null && !d.IsMicroStop);
        if (equipmentId is not null) q = q.Where(d => d.EquipmentId == equipmentId);
        return (await q.ToListAsync(ct)).OrderBy(d => d.DueAt).Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<DowntimeDto>> ListAsync(DateTimeOffset from, DateTimeOffset to, string? equipmentId, CancellationToken ct = default)
    {
        var q = Db.DowntimeEvents.AsNoTracking().Where(d => d.StartedAt >= from && d.StartedAt < to);
        if (equipmentId is not null) q = q.Where(d => d.EquipmentId == equipmentId);
        return (await q.ToListAsync(ct)).OrderByDescending(d => d.StartedAt).Select(ToDto).ToList();
    }

    public async Task<DowntimeDto> RecordReasonAsync(Guid id, string reasonCode, string? comment, CancellationToken ct = default)
    {
        User.Ensure(Permission.RecordDowntimeReason);
        var d = await Db.DowntimeEvents.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("비가동", id);
        var reason = await Db.ReasonCodes.SingleOrDefaultAsync(r => r.Code == reasonCode, ct) ?? throw new NotFoundException("사유 코드", reasonCode);
        var before = d.ReasonCode;
        d.RecordReason(reason, User.UserId, Now, comment);
        if (before is not null)
            Audit("Downtime", id.ToString(), Mes.Domain.Security.AuditAction.Update, new { ReasonCode = before }, new { ReasonCode = reasonCode });
        await Db.SaveChangesAsync(ct);
        return ToDto(d);
    }

    public async Task<DowntimeRecordingMetrics> GetMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var list = await Db.DowntimeEvents.AsNoTracking().Where(d => d.StartedAt >= from && d.StartedAt < to).ToListAsync(ct);
        return DowntimeRecordingMetrics.Calculate(list, Now);
    }

    /// <summary>사유별 비가동 시간 파레토(계획정지·순간정지 제외). 미입력은 '(미입력)'.</summary>
    public async Task<IReadOnlyList<ParetoItemDto>> GetParetoAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var list = await Db.DowntimeEvents.AsNoTracking().Where(d => d.StartedAt >= from && d.StartedAt < to && !d.IsPlanned && !d.IsMicroStop).ToListAsync(ct);
        var names = await Db.ReasonCodes.AsNoTracking().Where(r => r.Category == ReasonCategory.Downtime).ToDictionaryAsync(r => r.Code, r => r.Name, ct);
        var groups = list.GroupBy(d => d.ReasonCode ?? "(미입력)")
            .Select(g => (Key: g.Key, Minutes: g.Sum(d => d.Duration(Now).TotalMinutes), Count: g.Count()))
            .OrderByDescending(x => x.Minutes).ToList();
        var total = groups.Sum(g => g.Minutes);
        var acc = 0.0;
        return groups.Select(g =>
        {
            acc += g.Minutes;
            return new ParetoItemDto(g.Key, names.GetValueOrDefault(g.Key, g.Key), Math.Round(g.Minutes, 1), g.Count, total == 0 ? 0 : acc / total);
        }).ToList();
    }

    private DowntimeDto ToDto(DowntimeEvent d) => new(d.Id, d.EquipmentId, d.Cause.ToString(), d.StartedAt, d.EndedAt, d.DueAt,
        Math.Round(d.Duration(Now).TotalMinutes, 1), d.ReasonCode, d.IsPlanned, d.IsMicroStop, d.IsOverdue(Now), d.RecordedBy, d.RecordedAt, d.Comment);
}
