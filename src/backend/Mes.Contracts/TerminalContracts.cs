namespace Mes.Contracts;

// ---- 단말 배포·버전·원격 설정(31단계) ----

/// <summary>Decision: UpToDate / Optional / Required. Required 면 단말은 실행을 막고 업데이트를 안내한다.</summary>
public sealed record TerminalVersionCheckDto(string Decision, string Current, string LatestVersion, string MinimumVersion,
    string DownloadUrl, string? Sha256, string ReleaseNotes, string Reason);

/// <summary>원격 설정. ConfigVersion 이 바뀌면 단말이 다음 체크인 때 적용한다.</summary>
public sealed record TerminalConfigDto(string TerminalId, string LineCode, string? EquipmentId, int RefreshSeconds,
    bool AllowManualEntry, int MaxInterKeyMs, int ConfigVersion);

public sealed record TerminalCheckInRequest(string Version, string? EquipmentId);

public sealed record TerminalCheckInResponse(TerminalVersionCheckDto Version, TerminalConfigDto Config);

public static class TerminalDecisions
{
    public const string UpToDate = "UpToDate";
    public const string Optional = "Optional";
    public const string Required = "Required";
}

// ---- 현장 단말 스테이션(30단계). 단말은 이 계약만 안다(Application·EF 비참조). ----

/// <summary>단말 한 화면에 필요한 설비 스냅샷(한 번의 왕복).</summary>
public sealed record StationDto(
    string EquipmentId, string Name, string Type, string OperationCode, string State, DateTimeOffset? Since,
    IReadOnlyList<StationTrayDto> Trays, IReadOnlyList<StationAlarmDto> Alarms,
    IReadOnlyList<StationDowntimeDto> PendingDowntime, IReadOnlyList<StationReasonDto> Reasons, DateTimeOffset ServerTime);

/// <summary>Status: IN_PROCESS(공정 중) / DONE(완료, 배출 대기) / WAITING(도착, 시작 전).</summary>
public sealed record StationTrayDto(string TrayId, int Cells, string? Operation, string Status, int OnHold);

public sealed record StationAlarmDto(Guid Id, string Code, string Severity, string Description, string State, DateTimeOffset RaisedAt, int Count, bool Acknowledged);

public sealed record StationDowntimeDto(Guid Id, string Cause, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, double DurationMinutes, DateTimeOffset DueAt, bool IsOverdue);

public sealed record StationReasonDto(string Code, string GroupCode, string Name);

/// <summary>ScanId: 단말이 스캔마다 만드는 키. 같은 스캔의 재시도는 같은 ScanId → 서버가 한 번만 처리.</summary>
public sealed record StationScanRequest(string TrayId, string ScanId);

/// <summary>Outcome: STARTED / ARRIVED / ALREADY / COMPLETED / RELEASED.</summary>
public sealed record StationTrackResult(string TrayId, string Operation, string Outcome, int Cells, string Message);

public static class StationOutcomes
{
    public const string Started = "STARTED";
    public const string Arrived = "ARRIVED";
    public const string Already = "ALREADY";
    public const string Completed = "COMPLETED";
    public const string Released = "RELEASED";
}
