namespace Mes.Contracts;

/// <summary>단말 버전 확인(31단계). 최소 버전 미만이면 강제 업데이트.</summary>
public sealed record TerminalVersionInfo(string LatestVersion, string MinimumVersion, string DownloadUrl, string ReleaseNotes);

public sealed record TerminalConfigDto(string TerminalId, string LineCode, string? EquipmentId, int ScanTimeoutMs, string Language, IReadOnlyDictionary<string, string> Extra);
