using Mes.Application.Abstractions;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Performance;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Performance;

public sealed record OeeDto(string EquipmentId, string ShiftKey, DateTimeOffset From, DateTimeOffset To,
    double PlannedMinutes, double DowntimeMinutes, double RunMinutes, int Total, int Good,
    double Availability, double Performance, double Quality, double Oee, IReadOnlyList<string> Warnings);

/// <summary>
/// OEE 조회(14단계). 저장된 비가동·카운트를 OeeCalculator 입력으로 바꾼다.
/// 계획정지 달력: 매주 일요일 08:00~12:00 PM(FACTORY.md).
/// </summary>
public sealed class OeeService
{
    private readonly IMesDbContext _db;
    private readonly IClock _clock;
    private readonly ShiftCalendar _calendar;

    public OeeService(IMesDbContext db, IClock clock, ShiftCalendar? calendar = null)
    {
        _db = db;
        _clock = clock;
        _calendar = calendar ?? ShiftCalendar.Default;
    }

    public async Task<IReadOnlyList<OeeDto>> ForShiftAsync(DateOnly date, string shiftCode, CancellationToken ct = default)
    {
        var w = _calendar.Window(date, shiftCode);
        return await ForWindowAsync(w.Key, w.Range, ct);
    }

    public async Task<IReadOnlyList<OeeDto>> CurrentShiftAsync(CancellationToken ct = default)
    {
        var w = _calendar.ShiftOf(_clock.UtcNow);
        return await ForWindowAsync(w.Key, w.Range, ct);
    }

    public async Task<IReadOnlyList<OeeDto>> ForWindowAsync(string key, Interval range, CancellationToken ct = default)
    {
        var equipment = await _db.Equipment.AsNoTracking().Where(e => e.Type == EquipmentType.Charger && e.IsActive).ToListAsync(ct);
        var start = range.Start;
        var end = range.End;
        var downs = await _db.DowntimeEvents.AsNoTracking()
            .Where(d => d.StartedAt < end && (d.EndedAt == null || d.EndedAt > start)).ToListAsync(ct);
        var counts = await _db.ProductionCounts.AsNoTracking().Where(c => c.At >= start && c.At < end).ToListAsync(ct);
        var planned = PlannedStops(range);
        var now = _clock.UtcNow;
        return equipment.OrderBy(e => e.Id).Select(e =>
        {
            var r = OeeCalculator.Calculate(new OeeInput(range, e.IdealCycleTime / e.Capacity, planned,
                downs.Where(d => d.EquipmentId == e.Id && !d.IsMicroStop).Select(d => new DowntimeSpan(d.StartedAt, d.EndedAt, d.IsPlanned, d.ReasonCode)).ToList(),
                counts.Where(c => c.EquipmentId == e.Id).Select(c => new ProductionCount(c.EventId, c.At, c.Total, c.Good)).ToList(),
                now < end ? now : null));
            return new OeeDto(e.Id, key, start, end, r.PlannedProductionTime.TotalMinutes, r.UnplannedDowntime.TotalMinutes, r.RunTime.TotalMinutes,
                r.TotalCount, r.GoodCount, r.Availability, r.Performance, r.Quality, r.Oee, r.Warnings);
        }).ToList();
    }

    /// <summary>일요일 08~12시(현지) 계획정지와 겹치는 구간.</summary>
    public IReadOnlyList<Interval> PlannedStops(Interval range)
    {
        var result = new List<Interval>();
        var local = range.Start.ToOffset(_calendar.UtcOffset);
        for (var d = DateOnly.FromDateTime(local.DateTime).AddDays(-1); d.ToDateTime(TimeOnly.MinValue) <= range.End.ToOffset(_calendar.UtcOffset).DateTime; d = d.AddDays(1))
        {
            if (d.DayOfWeek != DayOfWeek.Sunday) continue;
            var s = new DateTimeOffset(d.ToDateTime(new TimeOnly(8, 0)), _calendar.UtcOffset);
            var i = new Interval(s, s.AddHours(4)).Clip(range);
            if (!i.IsEmpty) result.Add(i);
        }
        return result;
    }
}
