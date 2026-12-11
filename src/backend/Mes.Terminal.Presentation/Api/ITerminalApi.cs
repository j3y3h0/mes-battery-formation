using Mes.Contracts;

namespace Mes.Terminal.Presentation.Api;

public sealed record TerminalSession(string UserId, string AccessToken, DateTimeOffset ExpiresAt, IReadOnlyList<string> Permissions);

/// <summary>단말이 쓰는 서버 기능만 모은 포트. 구현: HttpTerminalApi(실서버), DemoTerminalApi(오프라인 데모·화면 캡처), 테스트 가짜.</summary>
public interface ITerminalApi
{
    /// <summary>로그인 전(익명) 버전 확인.</summary>
    Task<TerminalVersionCheckDto> CheckVersionAsync(string terminalId, string currentVersion, CancellationToken ct = default);
    Task<TerminalSession> LoginAsync(string userId, CancellationToken ct = default);
    /// <summary>로그인 후 체크인: 버전·사용자 기록 + 판정 + 원격 설정.</summary>
    Task<TerminalCheckInResponse> CheckInAsync(string terminalId, TerminalCheckInRequest request, CancellationToken ct = default);
    Task<StationDto> GetStationAsync(string equipmentId, CancellationToken ct = default);
    Task<StationTrackResult> TrackInAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default);
    Task<StationTrackResult> TrackOutAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default);
    Task RecordDowntimeReasonAsync(Guid downtimeId, string reasonCode, CancellationToken ct = default);
    Task AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default);
}

/// <summary>서버 거절(ProblemDetails code) 또는 통신 실패(Status 0, Code "network").</summary>
public sealed class TerminalApiException : Exception
{
    public const string NetworkCode = "network";

    public TerminalApiException(int status, string code, string message, Exception? inner = null) : base(message, inner)
    {
        Status = status;
        Code = code;
    }

    public int Status { get; }
    public string Code { get; }

    /// <summary>같은 요청을 다시 보내도 되는 실패(통신·타임아웃·503). 이때는 같은 ScanId 로 재시도해야 중복 처리가 없다.</summary>
    public bool IsTransient => Status is 0 or 408 or 429 or 502 or 503 or 504;
}
