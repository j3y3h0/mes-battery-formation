namespace Mes.Application.Persistence;

/// <summary>현재고(원장 합계의 물질화). RowVersion 으로 동시 갱신 충돌 감지.</summary>
public sealed class StockBalance
{
    public string ItemCode { get; set; } = "";
    public string Location { get; set; } = "";
    public int Quantity { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public byte[]? RowVersion { get; set; }
}

public enum OutboxStatus
{
    Pending = 1,
    Sent = 2,
    Failed = 3,       // 재시도 대기
    DeadLetter = 4,   // 실패 큐(사람 확인 필요)
    Resolved = 5,     // 실패 큐에서 사람이 '보내지 않고 해결'로 처리(예: ERP 에서 직접 조정)
}

/// <summary>아웃박스(27단계). 업무 데이터와 같은 트랜잭션으로 저장되고, 디스패처가 ERP 로 보낸다.</summary>
public sealed class OutboxMessage
{
    /// <summary>DB 가 매기는 순번(PK). 같은 순서 그룹 안에서 '생성 순서'의 기준.</summary>
    public long Seq { get; set; }
    public Guid Id { get; set; }
    public string Type { get; set; } = "";
    public string MessageKey { get; set; } = ""; // 멱등 키(ERP 측 MessageId)
    public string PayloadJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string? LastError { get; set; }
    /// <summary>순서 보장 그룹(재고 이동은 품목별). 같은 그룹은 생성 순서대로만 보내고, 앞의 메시지가 실패 큐에 있으면 뒤는 막힌다.</summary>
    public string? OrderingKey { get; set; }
    /// <summary>ERP 응답 상태(ACCEPTED/DUPLICATE/STALE/REJECTED)와 오류 코드.</summary>
    public string? AckStatus { get; set; }
    public string? AckErrorCode { get; set; }
}

/// <summary>일일 재고 대사 결과 한 줄(27단계). MES 현재고 vs ERP 재고(IF-04), 전송 중 차이 반영.</summary>
public sealed class StockReconciliationLine
{
    public long Id { get; set; }
    public DateTimeOffset RunAt { get; set; }
    public string ItemCode { get; set; } = "";
    public string Location { get; set; } = "";
    public int MesQty { get; set; }
    public int ErpQty { get; set; }
    /// <summary>아직 ERP 에 반영 안 된 MES 이동(대기·재시도·실패 큐)의 효과.</summary>
    public int InFlightQty { get; set; }
    /// <summary>MES − (ERP + 전송 중). 0 이 아니면 설명 안 되는 차이.</summary>
    public int UnexplainedQty { get; set; }
    public string Status { get; set; } = "";
}

/// <summary>처리한 설비 이벤트 멱등 키. PK 충돌 = 중복.</summary>
public sealed class ProcessedEquipmentEvent
{
    public string IdempotencyKey { get; set; } = "";
    public string EquipmentId { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

/// <summary>설비 사이클 완료 카운트(OEE 성능·품질 입력).</summary>
public sealed class ProductionCountRecord
{
    public string EventId { get; set; } = "";
    public string EquipmentId { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public int Total { get; set; }
    public int Good { get; set; }
    public string? TrayId { get; set; }
}

/// <summary>셀별 측정 요약(그레이딩 입력 + 원본 곡선 통계, 22단계).</summary>
public sealed class CellMeasurementSummary
{
    public string CellId { get; set; } = "";
    public double? CapacityAh { get; set; }
    public double? Ocv0V { get; set; }
    public double? Ocv1V { get; set; }
    public double? IrMilliOhm { get; set; }
    public DateTimeOffset? FormationEndAt { get; set; }
    public DateTimeOffset? OcvMeasuredAt { get; set; }
    public int PointCount { get; set; }
    public float? MaxTemperatureC { get; set; }
    public float? MinVoltageV { get; set; }
    public float? MaxVoltageV { get; set; }
}

/// <summary>원시 측정 포인트(대용량, 보관 정책 대상 — 22단계).</summary>
public sealed class MeasurementPoint
{
    public long Id { get; set; }
    public string CellId { get; set; } = "";
    public string EquipmentId { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public float VoltageV { get; set; }
    public float CurrentA { get; set; }
    public float TemperatureC { get; set; }
    public float CapacityAh { get; set; }
}

/// <summary>SPC 관리 특성과 관리한계.</summary>
public sealed class SpcCharacteristic
{
    public string Code { get; set; } = "";       // 예: IR@OCV-01
    public string Measure { get; set; } = "";    // IrMilliOhm
    public string EquipmentId { get; set; } = "";
    public int SubgroupSize { get; set; }
    public double? CenterX { get; set; }
    public double? UclX { get; set; }
    public double? LclX { get; set; }
    public double? CenterR { get; set; }
    public double? UclR { get; set; }
    public double? LclR { get; set; }
}

public sealed class SpcSample
{
    public long Id { get; set; }
    public string CharacteristicCode { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string ValuesCsv { get; set; } = "";
    public double Mean { get; set; }
    public double Range { get; set; }
    public string? Source { get; set; }
    public string? Signals { get; set; }
}

public enum HoldRecommendationStatus
{
    Open = 1,
    Accepted = 2,
    Dismissed = 3,
}

public sealed class HoldRecommendation
{
    public Guid Id { get; set; }
    public string CharacteristicCode { get; set; } = "";
    public string? Source { get; set; }
    public string Rule { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTimeOffset FirstAt { get; set; }
    public DateTimeOffset At { get; set; }
    public HoldRecommendationStatus Status { get; set; } = HoldRecommendationStatus.Open;
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public int AffectedCells { get; set; }
}

/// <summary>현장 단말 배포 정보(31단계).</summary>
public sealed class TerminalRelease
{
    public string Version { get; set; } = "";
    public bool IsMinimum { get; set; }
    public bool IsLatest { get; set; }
    public string DownloadUrl { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public DateTimeOffset ReleasedAt { get; set; }

    /// <summary>회수(결함 배포): 이 버전 단말은 필수 업데이트 대상.</summary>
    public bool IsWithdrawn { get; set; }

    /// <summary>최신 버전의 단계 배포 비율(1~100). RolloutRing 으로 단말별 포함 여부 결정.</summary>
    public int RolloutPercent { get; set; } = 100;

    /// <summary>배포 패키지 SHA-256(hex). 단말 업데이트 도구가 내려받은 파일을 검증.</summary>
    public string? Sha256 { get; set; }

    public Mes.Domain.Terminals.ReleaseInfo ToInfo() => new(Version, IsMinimum, IsLatest, IsWithdrawn, RolloutPercent, DownloadUrl, Sha256, ReleaseNotes);
}

/// <summary>등록된 단말과 원격 설정(31단계). 설정을 바꾸면 ConfigVersion 이 오르고 단말은 다음 체크인 때 받는다.</summary>
public sealed class TerminalProfile
{
    public string TerminalId { get; set; } = "";
    public string LineCode { get; set; } = "";
    public string? EquipmentId { get; set; }
    public string Description { get; set; } = "";
    public int RefreshSeconds { get; set; } = 15;
    public bool AllowManualEntry { get; set; }
    public int MaxInterKeyMs { get; set; } = 50;
    public int ConfigVersion { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>단말 최근 체크인(단말당 1행). 구버전 단말 비율(AS-08 지표)의 근거.</summary>
public sealed class TerminalCheckIn
{
    public string TerminalId { get; set; } = "";
    public string Version { get; set; } = "";
    public string? UserId { get; set; }
    public string? EquipmentId { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public string Decision { get; set; } = "";
    public int ConfigVersion { get; set; }
}

/// <summary>
/// 일별 생산 요약(23단계, 리포트·ERP 대사용 집계 테이블). 생산일 = KST 08:00 ~ 다음날 08:00(주간 교대 시작 기준, FACTORY.md).
/// MSSQL 은 저장 프로시저(usp_BuildDailyProductionSummary), 그 외는 LINQ 로 같은 값을 만든다(동등성 테스트).
/// </summary>
public sealed class DailyProductionSummary
{
    public DateOnly Day { get; set; }
    public string EquipmentId { get; set; } = "";
    public int Cycles { get; set; }
    public int GoodCycles { get; set; }
    public int DowntimeEvents { get; set; }
    public int DowntimeSeconds { get; set; }
    /// <summary>사유가 아직 없는 비가동 시간(초) — 기록률 지표.</summary>
    public int NoReasonDowntimeSeconds { get; set; }
    public DateTimeOffset BuiltAt { get; set; }
}

/// <summary>
/// 셀 추적 요약(24단계): 셀당 1행, 공정별 '마지막' 실행 경로 + 등급. CellHistory(이벤트 로그)의 물질화.
/// 쓰기 시점(SaveChanges)에 같은 트랜잭션으로 갱신 → 원본과 어긋나지 않음. 리워크 '이전' 경로는 원본 이력으로 조회.
/// 용도: 대량 이력 리포트(설비·기간별 등급 분포, 트레이·레시피 리콜 목록)에서 이력 자기조인 제거.
/// </summary>
public sealed class CellTraceSummary
{
    public string CellId { get; set; } = "";
    public string WorkOrderNo { get; set; } = "";
    public int Status { get; set; }
    public int? Grade { get; set; }
    public string? GradingCriteriaVersion { get; set; }
    public int ReworkCount { get; set; }
    public DateTimeOffset RegisteredAt { get; set; }
    public string? FormationEquipmentId { get; set; }
    public string? FormationTrayId { get; set; }
    public int? FormationSlot { get; set; }
    public string? RecipeCode { get; set; }
    public int? RecipeVersion { get; set; }
    public DateTimeOffset? FormationStartedAt { get; set; }
    public DateTimeOffset? FormationCompletedAt { get; set; }
    public string? AgingEquipmentId { get; set; }
    public DateTimeOffset? AgingStartedAt { get; set; }
    public string? OcvEquipmentId { get; set; }
    public DateTimeOffset? OcvCompletedAt { get; set; }
    public DateTimeOffset? GradedAt { get; set; }
    public int HistoryCount { get; set; }
}

/// <summary>외부 연동 상태(커서 등) 키-값. 예: erp.work-orders.cursor.</summary>
public sealed class IntegrationState
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}
