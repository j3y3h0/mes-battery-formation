namespace Mes.Contracts;

/// <summary>단말 버전 확인(31단계). 최소 버전 미만이면 강제 업데이트.</summary>
public sealed record TerminalVersionInfo(string LatestVersion, string MinimumVersion, string DownloadUrl, string ReleaseNotes);

public sealed record TerminalConfigDto(string TerminalId, string LineCode, string? EquipmentId, int ScanTimeoutMs, string Language, IReadOnlyDictionary<string, string> Extra);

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
