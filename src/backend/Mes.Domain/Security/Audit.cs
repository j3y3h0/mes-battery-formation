using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mes.Domain.Security;

public enum AuditAction
{
    Create = 1,
    Update = 2,
    Delete = 3,
    Approve = 4,
    Reject = 5,
    StatusChange = 6,
    Correct = 7,   // 실적 수정
}

/// <summary>감사 로그 1건: 누가 / 언제 / 무엇을 / 전·후 값. 수정·삭제 불가(테이블 권한으로도 막는다 — 23단계).</summary>
public sealed record AuditEntry
{
    private AuditEntry() { Actor = EntityType = EntityKey = ""; }

    public AuditEntry(DateTimeOffset at, string actor, string entityType, string entityKey, AuditAction action,
        string? beforeJson, string? afterJson, string? reason = null, string? correlationId = null)
    {
        At = at;
        Actor = actor;
        EntityType = entityType;
        EntityKey = entityKey;
        Action = action;
        BeforeJson = beforeJson;
        AfterJson = afterJson;
        Reason = reason;
        CorrelationId = correlationId;
        ChangedFields = AuditDiff.ChangedFields(beforeJson, afterJson);
    }

    public long Id { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string Actor { get; private set; }
    public string EntityType { get; private set; }
    public string EntityKey { get; private set; }
    public AuditAction Action { get; private set; }
    public string? BeforeJson { get; private set; }
    public string? AfterJson { get; private set; }
    public string? Reason { get; private set; }
    public string? CorrelationId { get; private set; }

    /// <summary>바뀐 최상위 필드 이름(쉼표 구분) — 목록 화면 표시용.</summary>
    public string ChangedFields { get; private set; } = "";
}

public static class AuditDiff
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>최상위 속성 기준 변경 필드. 생성(전 없음)/삭제(후 없음)는 모든 필드.</summary>
    public static string ChangedFields(string? beforeJson, string? afterJson)
    {
        var before = Parse(beforeJson);
        var after = Parse(afterJson);
        var keys = before.Select(k => k.Key).Union(after.Select(k => k.Key)).OrderBy(k => k, StringComparer.Ordinal);
        var changed = keys.Where(k =>
        {
            before.TryGetPropertyValue(k, out var b);
            after.TryGetPropertyValue(k, out var a);
            return !JsonNode.DeepEquals(b, a);
        });
        return string.Join(",", changed);
    }

    private static JsonObject Parse(string? json) =>
        string.IsNullOrWhiteSpace(json) ? new JsonObject() : JsonNode.Parse(json) as JsonObject ?? new JsonObject();
}
