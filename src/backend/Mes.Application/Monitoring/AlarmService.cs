using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Mes.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Monitoring;

public sealed record AlarmDto(Guid Id, string EquipmentId, string Code, string Severity, string Description, string State,
    DateTimeOffset RaisedAt, DateTimeOffset LastOccurredAt, int Count, Guid? ParentId, string? AcknowledgedBy,
    DateTimeOffset? AcknowledgedAt, string? ActionNote, int ChildCount);

public sealed record AlarmMetricsDto(int RawOccurrences, int Annunciated, double AveragePer10Min, int PeakPer10Min, double FloodTimeRatio,
    double? CriticalAckMinutesAvg, double? CriticalAckMinutesMax, IReadOnlyList<BadActorDto> TopBadActors, double ReductionRatio);

public sealed record BadActorDto(string Code, int Count);

/// <summary>알람 콘솔 유스케이스(16단계).</summary>
public sealed class AlarmService : AppServiceBase
{
    public AlarmService(IMesDbContext db, IClock clock, ICurrentUser user) : base(db, clock, user) { }

    public async Task<IReadOnlyList<AlarmDto>> GetActiveAsync(bool includeChildren, CancellationToken ct = default)
    {
        var list = await Db.Alarms.AsNoTracking().Where(a => a.State == AlarmState.Active || a.State == AlarmState.Acknowledged || a.State == AlarmState.Cleared).ToListAsync(ct);
        var children = list.Where(a => a.ParentId != null).GroupBy(a => a.ParentId!.Value).ToDictionary(g => g.Key, g => g.Count());
        return list.Where(a => includeChildren || a.ParentId is null)
            .OrderBy(a => a.Severity).ThenByDescending(a => a.RaisedAt)
            .Select(a => ToDto(a, children.GetValueOrDefault(a.Id))).ToList();
    }

    public async Task<IReadOnlyList<AlarmDto>> GetHistoryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
        (await Db.Alarms.AsNoTracking().Where(a => a.RaisedAt >= from && a.RaisedAt < to).ToListAsync(ct))
        .OrderByDescending(a => a.RaisedAt).Select(a => ToDto(a, 0)).ToList();

    public async Task<AlarmDto> AcknowledgeAsync(Guid id, CancellationToken ct = default)
    {
        User.Ensure(Permission.AcknowledgeAlarm);
        var a = await Db.Alarms.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("알람", id);
        a.Acknowledge(User.UserId, Now);
        await Db.SaveChangesAsync(ct);
        return ToDto(a, 0);
    }

    public async Task<AlarmDto> RecordActionAsync(Guid id, string note, CancellationToken ct = default)
    {
        User.Ensure(Permission.RecordAlarmAction);
        var a = await Db.Alarms.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("알람", id);
        var defs = await Db.AlarmDefinitions.AsNoTracking().ToListAsync(ct);
        var related = await Db.Alarms.Where(x => x.Id == id || x.ParentId == id).ToListAsync(ct);
        var mgr = new AlarmManager(defs, AlarmPolicy.Default, () => Guid.Empty, related);
        mgr.RecordAction(id, User.UserId, note, Now);
        await Db.SaveChangesAsync(ct);
        return ToDto(a, related.Count - 1);
    }

    public async Task<AlarmMetricsDto> GetMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var list = await Db.Alarms.AsNoTracking().Where(a => a.RaisedAt >= from && a.RaisedAt < to).ToListAsync(ct);
        var annunciated = list.Where(a => a.ParentId is null && a.Severity != AlarmSeverity.Info).Select(a => a.RaisedAt).ToList();
        var m = AlarmFloodMetrics.Calculate(annunciated, list, from, to);
        var raw = list.Sum(a => a.Count);
        return new AlarmMetricsDto(raw, m.Annunciated, Math.Round(m.AveragePer10Min, 2), m.PeakPer10Min, m.FloodTimeRatio,
            m.CriticalAckMinutesAvg, m.CriticalAckMinutesMax, m.TopBadActors.Select(t => new BadActorDto(t.Code, t.Count)).ToList(),
            raw == 0 ? 0 : 1.0 - ((double)m.Annunciated / raw));
    }

    public static AlarmDto ToDto(Alarm a, int childCount) => new(a.Id, a.EquipmentId, a.Code, a.Severity.ToString(), a.Description, a.State.ToString(),
        a.RaisedAt, a.LastOccurredAt, a.Count, a.ParentId, a.AcknowledgedBy, a.AcknowledgedAt, a.ActionNote, childCount);
}
