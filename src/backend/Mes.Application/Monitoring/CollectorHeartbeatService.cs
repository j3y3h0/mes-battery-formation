using System.Text.Json;
using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Contracts;
using Mes.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Monitoring;

/// <summary>수집기 하나의 마지막 상태. Stale = 하트비트 간격의 3배(기본 90 s) 넘게 소식 없음.</summary>
public sealed record CollectorStatusDto(string CollectorId, DateTimeOffset LastSeenAt, double AgeSeconds, bool Stale,
    int BufferPending, int BufferDeadLetters, double? OldestPendingSeconds, int EquipmentTotal, int EquipmentOffline, string? Version);

/// <summary>
/// 수집기 하트비트(report §5-4). 수집기마다 마지막 하트비트 1건만 둔다(키-값 표 IntegrationState, 스키마 변경 없음).
/// 받은 시각은 MES 시계 — 수집기 시계가 틀려도 '끊김' 판단이 흔들리지 않게(설비 시계 보정 20단계와 같은 이유).
/// </summary>
public sealed class CollectorHeartbeatService(IMesDbContext db, IClock clock)
{
    public const string KeyPrefix = "collector-heartbeat:";
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(90);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RecordAsync(CollectorHeartbeatDto hb, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hb);
        if (string.IsNullOrWhiteSpace(hb.CollectorId) || hb.CollectorId.Length > 64)
            throw new DomainException("heartbeat_collector", "수집기 ID 는 1~64자여야 합니다.");
        if (hb.BufferPending < 0 || hb.BufferDeadLetters < 0 || hb.EquipmentTotal < 0 || hb.EquipmentOffline < 0 || hb.EquipmentOffline > hb.EquipmentTotal)
            throw new DomainException("heartbeat_counts", "하트비트 건수가 올바르지 않습니다.");
        var key = KeyPrefix + hb.CollectorId;
        var row = await db.IntegrationStates.SingleOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.IntegrationStates.Add(row = new IntegrationState { Key = key });
        row.Value = JsonSerializer.Serialize(hb, Json);
        row.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CollectorStatusDto>> ListAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var rows = await db.IntegrationStates.AsNoTracking().Where(s => s.Key.StartsWith(KeyPrefix)).ToListAsync(ct);
        return rows.Select(r =>
        {
            var hb = JsonSerializer.Deserialize<CollectorHeartbeatDto>(r.Value, Json)!;
            var age = Math.Max(0, (now - r.UpdatedAt).TotalSeconds);
            return new CollectorStatusDto(hb.CollectorId, r.UpdatedAt, Math.Round(age, 1), now - r.UpdatedAt > StaleAfter,
                hb.BufferPending, hb.BufferDeadLetters, hb.OldestPendingSeconds, hb.EquipmentTotal, hb.EquipmentOffline, hb.Version);
        }).OrderBy(c => c.CollectorId, StringComparer.Ordinal).ToList();
    }
}
