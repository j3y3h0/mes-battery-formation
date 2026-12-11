using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Terminals;
using Mes.Terminal.Presentation.Api;

namespace Mes.Terminal.Presentation.Demo;

/// <summary>
/// 서버 없이 단말을 띄우는 메모리 구현(--demo). 화면 캡처(CI windows 잡: --capture, Form.DrawToBitmap)와 오프라인 시연용.
/// 데이터는 DemoScenario 현재 교대의 CHG-03 모양(과온 알람 + 사유 미입력 비가동 + 화성 중 TD007)을 흉내낸 가상 값이다.
/// 규칙은 서버의 '대표 응답'만 흉내낸다 — 실제 업무 규칙의 근거는 서버(StationService)와 그 테스트다.
/// </summary>
public sealed class DemoTerminalApi : ITerminalApi
{
    private readonly IClock _clock;
    private readonly object _gate = new();
    private readonly List<StationTrayDto> _trays = new() { new("TD007", 32, "FORMATION", "IN_PROCESS", 0) };
    private readonly List<StationAlarmDto> _alarms;
    private readonly List<StationDowntimeDto> _downtime;
    private readonly HashSet<string> _scans = new(StringComparer.Ordinal);

    public static readonly IReadOnlyList<StationReasonDto> Reasons = new StationReasonDto[]
    {
        new("DT-CH-01", "DT-CH", "레시피 교체/인터록 조치"),
        new("DT-EQ-01", "DT-EQ", "충방전 채널 고장"),
        new("DT-EQ-02", "DT-EQ", "챔버 온도 이상"),
        new("DT-EQ-03", "DT-EQ", "프로브/지그 접촉 불량"),
        new("DT-IT-01", "DT-IT", "통신 두절"),
        new("DT-MT-01", "DT-MT", "자재(트레이) 대기"),
        new("DT-MT-02", "DT-MT", "후공정 만재(배출 대기)"),
        new("DT-QA-01", "DT-QA", "품질 홀드 대기"),
    };

    public DemoTerminalApi(IClock clock)
    {
        _clock = clock;
        var now = clock.UtcNow;
        _alarms = new() { new(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "CHG_OVERTEMP", "Critical", "충방전기 챔버 과온", "Active", now.AddMinutes(-35), 3, false) };
        _downtime = new() { new(Guid.Parse("00000000-0000-0000-0000-0000000000d1"), "Alarm", now.AddMinutes(-35), null, 35, now.AddMinutes(-5), true) };
    }

    /// <summary>데모 서버가 가정하는 배포 상태(시드와 같은 값): 최소 1.0.0, 최신 1.2.0.</summary>
    public Task<TerminalVersionCheckDto> CheckVersionAsync(string terminalId, string currentVersion, CancellationToken ct = default) =>
        Task.FromResult(Check(terminalId, currentVersion));

    public Task<TerminalCheckInResponse> CheckInAsync(string terminalId, TerminalCheckInRequest request, CancellationToken ct = default) =>
        Task.FromResult(new TerminalCheckInResponse(Check(terminalId, request.Version),
            new TerminalConfigDto(terminalId, "F1", request.EquipmentId ?? "CHG-03", 15, false, 50, 1)));

    private static TerminalVersionCheckDto Check(string terminalId, string current)
    {
        var releases = new[]
        {
            new ReleaseInfo("1.0.0", true, false, false, 100, "/downloads/terminal-1.0.0.zip", null, "최초 배포"),
            new ReleaseInfo("1.2.0", false, true, false, 100, "/downloads/terminal-1.2.0.zip", null, "비가동 사유 큰 버튼, 스캔 타임아웃 설정"),
        };
        var r = TerminalUpdatePolicy.Decide(current, terminalId, releases);
        return new(r.Decision.ToString(), r.Current, r.Latest.Version, r.Minimum.Version, r.Latest.DownloadUrl, r.Latest.Sha256, r.Latest.ReleaseNotes, r.Reason);
    }

    public Task<TerminalSession> LoginAsync(string userId, CancellationToken ct = default) =>
        Task.FromResult(new TerminalSession(userId, "demo-token", _clock.UtcNow.AddHours(12),
            userId.StartsWith("qa.", StringComparison.Ordinal) ? new[] { "ViewDashboard" } : new[] { "ViewDashboard", "ScanTray", "RecordDowntimeReason", "AcknowledgeAlarm" }));

    public Task<StationDto> GetStationAsync(string equipmentId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;
            var state = _alarms.Count > 0 ? "Alarm" : "Running"; // 확인(ack)해도 해제 전까지는 알람 정지
            return Task.FromResult(new StationDto(equipmentId, "충방전기 3호", "Charger", "FORMATION", state, now.AddMinutes(-35),
                _trays.ToList(), _alarms.ToList(), _downtime.Select(d => d with { DurationMinutes = Math.Round((now - d.StartedAt).TotalMinutes, 1) }).ToList(),
                Reasons, now));
        }
    }

    public Task<StationTrackResult> TrackInAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var t = Find(request.TrayId);
            if (t is not null)
                return Task.FromResult(new StationTrackResult(t.TrayId, "FORMATION", StationOutcomes.Already, t.Cells, "이미 투입된 트레이입니다."));
            if (!request.TrayId.StartsWith("TD", StringComparison.Ordinal))
                throw new TerminalApiException(404, "not_found", $"트레이 '{request.TrayId}' 을(를) 찾을 수 없습니다.");
            if (request.TrayId == "TD004")
                throw new TerminalApiException(422, "tray_on_hold", "트레이 TD004 에 보류 셀 32개가 있습니다. 품질 확인 후 투입하세요.");
            if (_scans.Add(request.ScanId)) _trays.Add(new(request.TrayId, 32, "FORMATION", "WAITING", 0));
            return Task.FromResult(new StationTrackResult(request.TrayId, "FORMATION", StationOutcomes.Arrived, 32,
                $"{equipmentId} 도착 등록 · 설비 시작 시 레시피 인터록을 확인합니다"));
        }
    }

    public Task<StationTrackResult> TrackOutAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var t = Find(request.TrayId) ?? throw new TerminalApiException(422, "tray_not_here", $"트레이 {request.TrayId} 는 {equipmentId} 에 없습니다.");
            if (t.Status == "IN_PROCESS")
                throw new TerminalApiException(422, "tray_in_process", $"트레이 {t.TrayId} 는 아직 FORMATION 진행 중입니다. 설비 완료 후 배출하세요.");
            _trays.Remove(t);
            return Task.FromResult(new StationTrackResult(t.TrayId, "FORMATION", StationOutcomes.Released, t.Cells, $"{equipmentId} 배출 완료 → BUFFER"));
        }
    }

    public Task RecordDowntimeReasonAsync(Guid downtimeId, string reasonCode, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_downtime.RemoveAll(d => d.Id == downtimeId) == 0) throw new TerminalApiException(404, "not_found", "비가동 건을 찾을 수 없습니다.");
        }
        return Task.CompletedTask;
    }

    public Task AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var i = _alarms.FindIndex(a => a.Id == alarmId);
            if (i < 0) throw new TerminalApiException(404, "not_found", "알람을 찾을 수 없습니다.");
            _alarms[i] = _alarms[i] with { Acknowledged = true, State = "Acknowledged" };
        }
        return Task.CompletedTask;
    }

    private StationTrayDto? Find(string tray) => _trays.FirstOrDefault(t => t.TrayId == tray);
}
