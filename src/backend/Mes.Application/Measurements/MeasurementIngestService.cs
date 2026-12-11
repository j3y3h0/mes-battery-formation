using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Contracts;
using Mes.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Measurements;

/// <summary>원시 포인트 쓰기 전략(EF 기본, MSSQL 은 SqlBulkCopy — 23단계). 같은 트랜잭션 범위는 호출자가 정한다.</summary>
public interface IMeasurementWriter
{
    /// <summary>true 면 SaveChanges 와 별개로 즉시 쓴다(벌크). false 면 DbContext 에 추가만 하고 SaveChanges 에 맡긴다.</summary>
    bool WritesImmediately { get; }
    Task WriteAsync(IMesDbContext db, IReadOnlyList<MeasurementPoint> points, CancellationToken ct);
}

public sealed class EfMeasurementWriter : IMeasurementWriter
{
    public bool WritesImmediately => false;

    public Task WriteAsync(IMesDbContext db, IReadOnlyList<MeasurementPoint> points, CancellationToken ct)
    {
        db.MeasurementPoints.AddRange(points);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 충방전 원시 곡선 배치 수신(22단계).
///  - 멱등: BatchId → ProcessedEquipmentEvents("MEAS:{BatchId}")
///  - 슬롯 → 셀: 트레이 적재 이력(해당 시각에 그 슬롯에 있던 셀)
///  - 셀 요약(포인트 수, 최고 온도, 최저/최고 전압)은 원본이 보관 정책으로 지워져도 남는다
/// </summary>
public sealed class MeasurementIngestService
{
    private readonly IMesDbContext _db;
    private readonly IClock _clock;
    private readonly IMeasurementWriter _writer;

    public MeasurementIngestService(IMesDbContext db, IClock clock, IMeasurementWriter? writer = null)
    {
        _db = db;
        _clock = clock;
        _writer = writer ?? new EfMeasurementWriter();
    }

    public const int MaxPointsPerBatch = 50_000;

    public async Task<MeasurementBatchResult> IngestAsync(MeasurementBatchDto batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (string.IsNullOrWhiteSpace(batch.BatchId)) throw new DomainException("validation", "BatchId 가 필요합니다.");
        if (batch.Points.Count == 0) throw new DomainException("validation", "포인트가 없습니다.");
        if (batch.Points.Count > MaxPointsPerBatch) throw new DomainException("batch_too_large", $"배치당 최대 {MaxPointsPerBatch}개입니다({batch.Points.Count}).");
        var key = "MEAS:" + batch.BatchId;
        if (await _db.ProcessedEquipmentEvents.AnyAsync(p => p.IdempotencyKey == key, ct))
            return new(batch.BatchId, EventHandleOutcome.Duplicate, 0, 0);

        var tray = await _db.Trays.Include(t => t.Loads).AsNoTracking().SingleOrDefaultAsync(t => t.Id == batch.TrayId, ct)
                   ?? throw new NotFoundException("트레이", batch.TrayId);
        var at = batch.Points[0].At;
        var bySlot = tray.At(at).ToDictionary(l => l.Slot, l => l.CellId);
        if (bySlot.Count == 0) bySlot = tray.Current.ToDictionary(l => l.Slot, l => l.CellId);

        var points = new List<MeasurementPoint>(batch.Points.Count);
        var unmapped = 0;
        foreach (var p in batch.Points)
        {
            if (!bySlot.TryGetValue(p.Slot, out var cellId))
            {
                unmapped++;
                continue;
            }
            points.Add(new MeasurementPoint
            {
                CellId = cellId, EquipmentId = batch.EquipmentId, At = p.At,
                VoltageV = p.VoltageV, CurrentA = p.CurrentA, TemperatureC = p.TemperatureC, CapacityAh = p.CapacityAh,
            });
        }

        var cellIds = points.Select(p => p.CellId).Distinct().ToList();
        var summaries = await _db.CellMeasurements.Where(m => cellIds.Contains(m.CellId)).ToDictionaryAsync(m => m.CellId, ct);
        foreach (var g in points.GroupBy(p => p.CellId))
        {
            if (!summaries.TryGetValue(g.Key, out var s))
            {
                s = new CellMeasurementSummary { CellId = g.Key };
                _db.CellMeasurements.Add(s);
            }
            s.PointCount += g.Count();
            s.MaxTemperatureC = Max(s.MaxTemperatureC, g.Max(x => x.TemperatureC));
            s.MaxVoltageV = Max(s.MaxVoltageV, g.Max(x => x.VoltageV));
            s.MinVoltageV = Min(s.MinVoltageV, g.Min(x => x.VoltageV));
        }

        _db.ProcessedEquipmentEvents.Add(new ProcessedEquipmentEvent { IdempotencyKey = key, EquipmentId = batch.EquipmentId, OccurredAt = at, ReceivedAt = _clock.UtcNow });
        if (_writer.WritesImmediately)
        {
            // 벌크 쓰기는 별도 연결로 바로 들어가므로, 멱등 키를 먼저 저장해 '포인트만 두 번' 들어가는 일을 막는다.
            // (키 저장 후 벌크 실패 → 재전송 시 Duplicate 로 빠짐 = 그 배치 유실 위험 → 벌크 실패 시 키를 되돌린다)
            await _db.SaveChangesAsync(ct);
            try
            {
                await _writer.WriteAsync(_db, points, ct);
            }
            catch
            {
                await _db.ProcessedEquipmentEvents.Where(p => p.IdempotencyKey == key).ExecuteDeleteAsync(CancellationToken.None);
                throw;
            }
        }
        else
        {
            await _writer.WriteAsync(_db, points, ct);
            await _db.SaveChangesAsync(ct);
        }
        return new(batch.BatchId, EventHandleOutcome.Processed, points.Count, unmapped);
    }

    private static float? Max(float? a, float b) => a is { } x ? Math.Max(x, b) : b;

    private static float? Min(float? a, float b) => a is { } x ? Math.Min(x, b) : b;
}
