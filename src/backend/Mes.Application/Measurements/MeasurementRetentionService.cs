using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Measurements;

/// <summary>원본 보관소(파일·오브젝트 스토리지). 파일 구현은 Infrastructure.</summary>
public interface IMeasurementArchive
{
    /// <summary>하루·설비 단위 묶음을 쓰고 저장 위치를 돌려준다. 반환 후에는 내구성이 보장되어야 한다.</summary>
    Task<string> WriteAsync(DateOnly day, string equipmentId, IReadOnlyList<MeasurementPoint> points, CancellationToken ct);
    Task<IReadOnlyList<MeasurementPoint>> ReadAsync(string location, CancellationToken ct);
}

public sealed record RetentionPolicy(TimeSpan HotRetention, int ChunkSize = 50_000)
{
    /// <summary>기본: DB 에 90일(역추적·불량 분석 대부분이 출하 후 3개월 안), 이후 압축 파일 보관.</summary>
    public static RetentionPolicy Default { get; } = new(TimeSpan.FromDays(90));
}

public sealed record RetentionResult(int ArchivedPoints, int DeletedPoints, IReadOnlyList<string> Files);

/// <summary>
/// 원시 측정 데이터 보관 정책(22단계): 기준일 이전 포인트를 하루·설비 단위로 압축 파일에 쓰고 → 파일 쓰기가 끝난 범위만 DB 에서 지운다.
/// 셀 요약(CellMeasurement)은 지우지 않는다. 중간에 실패해도 '파일에 없는데 DB 에서 지워진' 포인트는 생기지 않는다(쓰기 → 삭제 순서).
/// </summary>
public sealed class MeasurementRetentionService
{
    private readonly IMesDbContext _db;
    private readonly IClock _clock;
    private readonly IMeasurementArchive _archive;

    public MeasurementRetentionService(IMesDbContext db, IClock clock, IMeasurementArchive archive)
    {
        _db = db;
        _clock = clock;
        _archive = archive;
    }

    public async Task<RetentionResult> RunAsync(RetentionPolicy policy, CancellationToken ct = default)
    {
        var cutoff = _clock.UtcNow - policy.HotRetention;
        var files = new List<string>();
        var archived = 0;
        var deleted = 0;
        while (true)
        {
            // 가장 오래된 (일자, 설비) 묶음부터 하나씩
            var oldest = await _db.MeasurementPoints.AsNoTracking().Where(p => p.At < cutoff).OrderBy(p => p.At).Select(p => new { p.At, p.EquipmentId }).FirstOrDefaultAsync(ct);
            if (oldest is null) break;
            var dayStart = new DateTimeOffset(oldest.At.UtcDateTime.Date, TimeSpan.Zero);
            var dayEnd = dayStart.AddDays(1) < cutoff ? dayStart.AddDays(1) : cutoff;
            var eq = oldest.EquipmentId;
            var chunk = await _db.MeasurementPoints.AsNoTracking()
                .Where(p => p.EquipmentId == eq && p.At >= dayStart && p.At < dayEnd)
                .OrderBy(p => p.Id).ToListAsync(ct);
            if (chunk.Count == 0) break;
            files.Add(await _archive.WriteAsync(DateOnly.FromDateTime(dayStart.UtcDateTime), eq, chunk, ct));
            archived += chunk.Count;
            var maxId = chunk[^1].Id;
            deleted += await _db.MeasurementPoints.Where(p => p.EquipmentId == eq && p.At >= dayStart && p.At < dayEnd && p.Id <= maxId).ExecuteDeleteAsync(ct);
        }
        return new RetentionResult(archived, deleted, files);
    }
}
