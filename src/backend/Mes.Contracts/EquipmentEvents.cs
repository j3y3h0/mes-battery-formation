namespace Mes.Contracts;

/// <summary>수집기(EAP)가 MES 로 보내는 설비 이벤트 종류.</summary>
public enum EquipmentEventType
{
    StateChanged = 1,
    TrayLoaded = 2,
    CycleCompleted = 3,
    AlarmRaised = 4,
    AlarmCleared = 5,
    Measurement = 6,
}

/// <summary>
/// 설비 이벤트. IdempotencyKey = {설비}:{종류}:{설비 시퀀스/사이클 카운터} — 재전송·중복 폴링이 와도 MES 는 한 번만 처리한다(ADR-003).
/// OccurredAt 은 수집기가 설비 시계 오차를 보정한 시각, EquipmentTime 은 설비가 보고한 원래 시각.
/// </summary>
public sealed record EquipmentEventDto(
    string IdempotencyKey,
    string EquipmentId,
    EquipmentEventType Type,
    DateTimeOffset OccurredAt,
    DateTimeOffset? EquipmentTime = null,
    long Sequence = 0,
    int? State = null,
    string? AlarmCode = null,
    long? CycleCounter = null,
    string? TrayId = null,
    IReadOnlyList<CellValues>? Cells = null);

/// <summary>셀(채널) 단위 측정값. 키 예: CapacityAh, Ocv0V, Ocv1V, IrMilliOhm.</summary>
public sealed record CellValues(int Slot, IReadOnlyDictionary<string, double> Values);

public enum EventHandleOutcome
{
    Processed = 1,
    Duplicate = 2,
    Ignored = 3,
}

public sealed record EquipmentEventResult(string IdempotencyKey, EventHandleOutcome Outcome, string? Message = null);

/// <summary>설비가 공정 시작 전에 요청하는 시작 허가(레시피 인터록).</summary>
public sealed record StartPermitRequest(
    string EquipmentId, string TrayId, string? RecipeCode, int? RecipeVersion, IReadOnlyDictionary<string, double> Setpoints);

public sealed record StartPermitResponse(bool Allowed, IReadOnlyList<string> Violations, int? AppliedRecipeVersion);

/// <summary>
/// 설비 원시 측정 포인트(충방전 곡선) 배치 업로드(22단계). BatchId 로 멱등 — 같은 배치를 다시 보내도 한 번만 저장.
/// 설비는 셀 ID 를 모르고 슬롯만 안다 → MES 가 트레이 적재 이력으로 슬롯 → 셀을 매핑한다.
/// </summary>
public sealed record MeasurementBatchDto(string BatchId, string EquipmentId, string TrayId, IReadOnlyList<MeasurementPointDto> Points);

public sealed record MeasurementPointDto(int Slot, DateTimeOffset At, float VoltageV, float CurrentA, float TemperatureC, float CapacityAh);

public sealed record MeasurementBatchResult(string BatchId, EventHandleOutcome Outcome, int Stored, int Unmapped);

/// <summary>수집기 → MES API 경로(28단계 API 와 공유).</summary>
public static class EquipmentRoutes
{
    public const string Events = "api/v1/equipment/events";
    public const string StartPermit = "api/v1/equipment/start-permit";
    public const string Measurements = "api/v1/equipment/measurements";
    public const string Heartbeat = "api/v1/equipment/collector-heartbeat";
}

/// <summary>
/// 수집기 하트비트(report §5-4, TODO B-4). 수집기 자신의 상태 — 설비 통신 상태(이벤트)와 별개로, 버퍼가 쌓이는지·실패 큐가 있는지를 MES 가 본다.
/// </summary>
/// <param name="OldestPendingSeconds">가장 오래된 미전송 이벤트의 나이(초). 버퍼가 비면 null.</param>
public sealed record CollectorHeartbeatDto(string CollectorId, DateTimeOffset SentAt, int BufferPending, int BufferDeadLetters,
    double? OldestPendingSeconds, int EquipmentTotal, int EquipmentOffline, string? Version);
