using Mes.Contracts;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Login;
using Mes.Terminal.Presentation.Station;

namespace Mes.Terminal.Tests;

internal sealed class FakeView : IStationView
{
    public List<StationViewModel> Renders { get; } = new();
    public List<Feedback> Feedbacks { get; } = new();
    public List<bool> Busy { get; } = new();
    public List<bool> Connection { get; } = new();
    public ScanMode? Mode { get; private set; }
    public Feedback LastFeedback => Feedbacks[^1];

    public void Render(StationViewModel model) => Renders.Add(model);
    public void ShowFeedback(Feedback feedback) => Feedbacks.Add(feedback);
    public void SetMode(ScanMode mode) => Mode = mode;
    public void SetBusy(bool busy) => Busy.Add(busy);
    public void SetConnection(bool online) => Connection.Add(online);
    public List<(string? Text, Tone Tone)> Notices { get; } = new();
    public List<int> RefreshSeconds { get; } = new();
    public void ShowNotice(string? text, Tone tone) => Notices.Add((text, tone));
    public void SetRefreshSeconds(int seconds) => RefreshSeconds.Add(seconds);
}

internal sealed class FakeLoginView : ILoginView
{
    public List<(string Text, bool Error)> Messages { get; } = new();
    public TerminalSession? Session { get; private set; }
    public void ShowMessage(string text, bool isError) => Messages.Add((text, isError));
    public void SetBusy(bool busy) { }
    public void Complete(TerminalSession session) => Session = session;
}

/// <summary>호출 기록 + 다음 응답을 큐로 지정하는 가짜 API.</summary>
internal sealed class FakeApi : ITerminalApi
{
    public List<string> Calls { get; } = new();
    public Queue<Func<object>> Next { get; } = new();
    public StationDto Station { get; set; } = Samples.Station();
    public TaskCompletionSource? Gate { get; set; }

    public TerminalConfigDto Config { get; set; } = new("TERM-1", "F1", "CHG-03", 15, false, 50, 1);
    public string Decision { get; set; } = TerminalDecisions.UpToDate;

    public Task<TerminalVersionCheckDto> CheckVersionAsync(string terminalId, string currentVersion, CancellationToken ct = default)
    {
        Calls.Add($"version:{terminalId}:{currentVersion}");
        return Task.FromResult(Dequeue<TerminalVersionCheckDto>() ?? Samples.Version(Decision, currentVersion));
    }

    public Task<TerminalCheckInResponse> CheckInAsync(string terminalId, TerminalCheckInRequest request, CancellationToken ct = default)
    {
        Calls.Add($"checkin:{terminalId}:{request.Version}:{request.EquipmentId}");
        return Task.FromResult(Dequeue<TerminalCheckInResponse>() ?? new TerminalCheckInResponse(Samples.Version(Decision, request.Version), Config));
    }

    public Task<TerminalSession> LoginAsync(string userId, CancellationToken ct = default)
    {
        Calls.Add($"login:{userId}");
        return Task.FromResult(Dequeue<TerminalSession>() ?? new TerminalSession(userId, "t", DateTimeOffset.MaxValue, new[] { "ScanTray" }));
    }

    public Task<StationDto> GetStationAsync(string equipmentId, CancellationToken ct = default)
    {
        Calls.Add($"get:{equipmentId}");
        return Task.FromResult(Dequeue<StationDto>() ?? Station);
    }

    public async Task<StationTrackResult> TrackInAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default)
    {
        Calls.Add($"in:{equipmentId}:{request.TrayId}:{request.ScanId}");
        if (Gate is not null) await Gate.Task;
        return Dequeue<StationTrackResult>() ?? new StationTrackResult(request.TrayId, "FORMATION", StationOutcomes.Arrived, 32, "도착 등록");
    }

    public Task<StationTrackResult> TrackOutAsync(string equipmentId, StationScanRequest request, CancellationToken ct = default)
    {
        Calls.Add($"out:{equipmentId}:{request.TrayId}:{request.ScanId}");
        return Task.FromResult(Dequeue<StationTrackResult>() ?? new StationTrackResult(request.TrayId, "FORMATION", StationOutcomes.Released, 32, "배출 완료"));
    }

    public Task RecordDowntimeReasonAsync(Guid downtimeId, string reasonCode, CancellationToken ct = default)
    {
        Calls.Add($"reason:{downtimeId}:{reasonCode}");
        Dequeue<object>();
        return Task.CompletedTask;
    }

    public Task AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default)
    {
        Calls.Add($"ack:{alarmId}");
        Dequeue<object>();
        return Task.CompletedTask;
    }

    private T? Dequeue<T>() where T : class
    {
        if (Next.Count == 0) return null;
        var v = Next.Dequeue()();
        return v as T; // Func 안에서 throw 하면 예외가 그대로 나간다
    }
}

internal static class Samples
{
    public static readonly DateTimeOffset Now = new(2026, 12, 11, 3, 0, 0, TimeSpan.Zero); // KST 12:00
    public static readonly Guid Alarm = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    public static readonly Guid Dt1 = Guid.Parse("00000000-0000-0000-0000-0000000000d1");
    public static readonly Guid Dt2 = Guid.Parse("00000000-0000-0000-0000-0000000000d2");

    public static StationDto Station(params StationDowntimeDto[] downtime) => new(
        "CHG-03", "충방전기 3호", "Charger", "FORMATION", "Alarm", Now.AddMinutes(-95),
        new[] { new StationTrayDto("TD007", 32, "FORMATION", "IN_PROCESS", 0), new StationTrayDto("TD009", 32, "FORMATION", "WAITING", 2) },
        new[]
        {
            new StationAlarmDto(Alarm, "CHG_OVERTEMP", "Critical", "챔버 과온", "Active", Now.AddMinutes(-35), 3, false),
            new StationAlarmDto(Guid.Parse("00000000-0000-0000-0000-0000000000a2"), "DOOR_OPEN", "Warning", "도어 열림", "Cleared", Now.AddMinutes(-80), 1, true),
        },
        downtime.Length > 0 ? downtime : new[]
        {
            new StationDowntimeDto(Dt1, "Alarm", Now.AddMinutes(-35), null, 35, Now.AddMinutes(-5), true),
            new StationDowntimeDto(Dt2, "Idle", Now.AddMinutes(-20), Now.AddMinutes(-12), 8, Now.AddMinutes(10), false),
        },
        new[] { new StationReasonDto("DT-EQ-02", "DT-EQ", "챔버 온도 이상"), new StationReasonDto("DT-MT-01", "DT-MT", "자재(트레이) 대기") },
        Now);

    public static TerminalVersionCheckDto Version(string decision, string current) =>
        new(decision, current, "1.2.0", "1.0.0", "/downloads/terminal-1.2.0.zip", null, "사유 큰 버튼", decision == TerminalDecisions.Required ? "최소 버전 1.0.0 미만" : "최신");

    public static TerminalApiException Network() => new(0, TerminalApiException.NetworkCode, "서버에 연결할 수 없습니다.");
    public static TerminalApiException Rule(string code, string msg = "업무 규칙") => new(422, code, msg);
}
