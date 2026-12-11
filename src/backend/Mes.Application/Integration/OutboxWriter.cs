using System.Text.Json;
using Mes.Application.Abstractions;
using Mes.Application.Persistence;

namespace Mes.Application.Integration;

public static class OutboxTypes
{
    public const string ProductionReport = "erp.production-report";
    public const string InventoryMovement = "erp.inventory-movement";
}

/// <summary>
/// 아웃박스 기록. 업무 변경과 **같은 SaveChanges** 로 저장되므로 "DB 에는 반영됐는데 ERP 메시지는 유실" 이 없다(ADR-005).
/// MessageKey 는 유니크 — 같은 실적을 두 번 아웃박스에 넣지 않는다.
/// </summary>
public static class OutboxWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static OutboxMessage Enqueue<T>(IMesDbContext db, IIdGenerator ids, string type, string messageKey, T payload, DateTimeOffset now, string? orderingKey = null)
    {
        var m = new OutboxMessage
        {
            Id = ids.NewId(),
            Type = type,
            MessageKey = messageKey,
            PayloadJson = JsonSerializer.Serialize(payload, Json),
            CreatedAt = now,
            NextAttemptAt = now,
            OrderingKey = orderingKey,
        };
        db.OutboxMessages.Add(m);
        return m;
    }

    public static T Read<T>(OutboxMessage m) => JsonSerializer.Deserialize<T>(m.PayloadJson, Json)
        ?? throw new InvalidOperationException($"outbox {m.Id} payload 가 비어 있습니다.");
}
