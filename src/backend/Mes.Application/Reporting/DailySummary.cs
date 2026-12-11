using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Reporting;

/// <summary>일별 생산 요약 생성기. 구현: LINQ(모든 제공자) / MSSQL 저장 프로시저(Infrastructure).</summary>
public interface IDailySummaryBuilder
{
    Task<IReadOnlyList<DailyProductionSummary>> BuildAsync(DateOnly day, DateTimeOffset asOf, CancellationToken ct = default);
}

public static class ProductionDay
{
    /// <summary>생산일 시작(UTC) = 그날 KST 08:00 = 전날 23:00 UTC.</summary>
    public static DateTimeOffset StartUtc(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddHours(-1);

    public static DateOnly Of(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime.AddHours(1));
}

/// <summary>
/// LINQ 구현(기준 구현). 비가동은 생산일 창으로 잘라서 합산, 열린 비가동은 asOf 까지.
/// 결과를 DailyProductionSummary 에 저장(같은 날 다시 만들면 교체 — 멱등).
/// </summary>
public sealed class LinqDailySummaryBuilder : IDailySummaryBuilder
{
    private readonly IMesDbContext _db;

    public LinqDailySummaryBuilder(IMesDbContext db) => _db = db;

    public async Task<IReadOnlyList<DailyProductionSummary>> BuildAsync(DateOnly day, DateTimeOffset asOf, CancellationToken ct = default)
    {
        var ws = ProductionDay.StartUtc(day);
        var we = ws.AddDays(1);
        var counts = await _db.ProductionCounts.AsNoTracking().Where(p => p.At >= ws && p.At < we)
            .GroupBy(p => p.EquipmentId).Select(g => new { g.Key, Cycles = g.Sum(x => x.Total), Good = g.Sum(x => x.Good) }).ToListAsync(ct);
        var downs = await _db.DowntimeEvents.AsNoTracking().Where(d => d.StartedAt < we && (d.EndedAt == null || d.EndedAt > ws)).ToListAsync(ct);
        var equipment = counts.Select(c => c.Key).Union(downs.Select(d => d.EquipmentId)).Distinct().Order(StringComparer.Ordinal).ToList();
        var result = new List<DailyProductionSummary>();
        foreach (var eq in equipment)
        {
            var c = counts.SingleOrDefault(x => x.Key == eq);
            var mine = downs.Where(d => d.EquipmentId == eq).ToList();
            int Seconds(Mes.Domain.Downtime.DowntimeEvent d)
            {
                var s = d.StartedAt > ws ? d.StartedAt : ws;
                var end = d.EndedAt ?? asOf;
                var e = end < we ? end : we;
                return e > s ? (int)(e - s).TotalSeconds : 0;
            }
            result.Add(new DailyProductionSummary
            {
                Day = day, EquipmentId = eq, Cycles = c?.Cycles ?? 0, GoodCycles = c?.Good ?? 0,
                DowntimeEvents = mine.Count, DowntimeSeconds = mine.Sum(Seconds),
                NoReasonDowntimeSeconds = mine.Where(d => d.ReasonCode == null).Sum(Seconds), BuiltAt = asOf,
            });
        }
        var old = await _db.DailyProductionSummaries.Where(x => x.Day == day).ToListAsync(ct);
        _db.DailyProductionSummaries.RemoveRange(old);
        await _db.SaveChangesAsync(ct);
        _db.DailyProductionSummaries.AddRange(result);
        await _db.SaveChangesAsync(ct);
        return result;
    }
}
