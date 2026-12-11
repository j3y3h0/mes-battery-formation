using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Scanning;

namespace Mes.Terminal.Presentation.Station;

public sealed record StationOptions(string EquipmentId, TimeSpan DuplicateWindow, WedgeOptions Wedge)
{
    public static StationOptions For(string equipmentId) => new(equipmentId, TimeSpan.FromSeconds(3), WedgeOptions.Default);
}

/// <summary>
/// 설비 앞 단말 Presenter. 뷰·HTTP·시계·ID 를 주입받아 UI 없이 테스트한다.
/// 현장 규칙:
/// - 스캔 처리 중 들어온 스캔은 버린다(이중 투입 방지) — 대기열에 쌓지 않는다: 작업자가 결과를 보고 다음 동작을 하게.
/// - 같은 트레이·같은 모드가 DuplicateWindow 안에 다시 성공 스캔되면 무시(스캐너 이중 읽기).
/// - 통신 실패한 스캔은 ScanId 를 기억했다가 같은 트레이를 다시 스캔하면 같은 ScanId 로 재전송 → 서버 멱등으로 한 번만 처리.
/// - 오프라인 큐(나중에 일괄 전송)는 두지 않는다: 트레이가 이미 물리적으로 움직였는데 거절되면 되돌릴 수 없어서(판단 기록 [30]).
/// </summary>
public sealed class StationPresenter
{
    private readonly IStationView _view;
    private readonly ITerminalApi _api;
    private readonly IClock _clock;
    private readonly Func<string> _newScanId;
    private StationOptions _o;
    private KeyboardWedgeDecoder _decoder;
    private int _configVersion;
    private (string Tray, ScanMode Mode, DateTimeOffset At)? _lastSuccess;
    private (string Tray, ScanMode Mode, string ScanId)? _pendingRetry;
    private Guid? _selectedDowntime;

    public StationPresenter(IStationView view, ITerminalApi api, IClock clock, Func<string> newScanId, StationOptions options)
    {
        _view = view;
        _api = api;
        _clock = clock;
        _newScanId = newScanId;
        _o = options;
        _decoder = new KeyboardWedgeDecoder(options.Wedge);
    }

    public ScanMode Mode { get; private set; } = ScanMode.TrackIn;
    public StationDto? Station { get; private set; }
    public bool IsBusy { get; private set; }
    public bool IsOnline { get; private set; } = true;
    public Guid? SelectedDowntime => Station is null ? null : StationViewModelBuilder.DefaultSelection(Station, _selectedDowntime);

    public StationOptions Options => _o;

    /// <summary>
    /// 주기 체크인(31단계): 버전 판정은 안내만(작업 중 강제 종료 없음), 설정이 바뀌었으면 스캐너 판정 기준·새로고침 주기를 즉시 반영.
    /// 담당 설비가 바뀌면 화면 대상이 달라지므로 재시작 안내만 한다.
    /// </summary>
    public async Task CheckInAsync(string terminalId, string version)
    {
        try
        {
            var r = await _api.CheckInAsync(terminalId, new TerminalCheckInRequest(version, _o.EquipmentId));
            var gate = Startup.UpdateGate.WhileRunning(r.Version);
            if (r.Config.ConfigVersion != _configVersion)
            {
                var next = Startup.TerminalConfigMapper.ToOptions(r.Config, _o.EquipmentId);
                var equipmentChanged = _configVersion != 0 && next.EquipmentId != _o.EquipmentId;
                _configVersion = r.Config.ConfigVersion;
                if (equipmentChanged)
                {
                    _view.ShowNotice($"담당 설비가 {next.EquipmentId} 로 바뀌었습니다. 작업을 마친 뒤 단말을 재시작하세요.", Tone.Warning);
                    return;
                }
                _o = next with { EquipmentId = _o.EquipmentId };
                _decoder = new KeyboardWedgeDecoder(_o.Wedge);
                _view.SetRefreshSeconds(Startup.TerminalConfigMapper.RefreshSeconds(r.Config));
            }
            _view.ShowNotice(gate.Action == Startup.GateAction.Pass ? null : $"{gate.Title} — {gate.Detail}",
                r.Version.Decision == TerminalDecisions.Required ? Tone.Serious : Tone.Neutral);
        }
        catch (TerminalApiException e)
        {
            if (e.IsTransient) SetOnline(false); // 체크인 실패는 작업을 막지 않는다
        }
    }

    public async Task StartAsync()
    {
        _view.SetMode(Mode);
        await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        try
        {
            Station = await _api.GetStationAsync(_o.EquipmentId);
            SetOnline(true);
            _view.Render(StationViewModelBuilder.Build(Station, _selectedDowntime));
        }
        catch (TerminalApiException e)
        {
            if (e.IsTransient) SetOnline(false);
            _view.ShowFeedback(OperatorMessages.ForError(e));
        }
    }

    public void SetMode(ScanMode mode)
    {
        Mode = mode;
        _view.SetMode(mode);
    }

    /// <summary>키보드 웨지 입력 한 글자. timestampMs 는 단조 증가 시계(뷰의 Stopwatch).</summary>
    public Task OnKeyAsync(char c, long timestampMs)
    {
        var r = _decoder.Feed(c, timestampMs);
        if (r is null) return Task.CompletedTask;
        if (!r.IsAccepted)
        {
            _view.ShowFeedback(OperatorMessages.ForRejectedInput(r.RejectReason!.Value));
            return Task.CompletedTask;
        }
        return HandleScanAsync(r.Text!);
    }

    public async Task HandleScanAsync(string raw)
    {
        var b = BarcodeParser.Parse(raw);
        switch (b.Kind)
        {
            case BarcodeKind.Command when b.Value == BarcodeParser.CmdIn:
                SetMode(ScanMode.TrackIn);
                return;
            case BarcodeKind.Command when b.Value == BarcodeParser.CmdOut:
                SetMode(ScanMode.TrackOut);
                return;
            case BarcodeKind.Command:
                await RefreshAsync();
                return;
            case BarcodeKind.Tray:
                await TrackAsync(b.Value);
                return;
            default:
                _view.ShowFeedback(OperatorMessages.ForBarcode(b));
                return;
        }
    }

    private async Task TrackAsync(string tray)
    {
        if (IsBusy)
        {
            _view.ShowFeedback(new Feedback(Tone.Warning, "처리 중입니다", $"{tray} 스캔은 무시했습니다. 결과 표시 후 다시 스캔하세요."));
            return;
        }
        var mode = Mode;
        if (_lastSuccess is { } last && last.Tray == tray && last.Mode == mode && _clock.UtcNow - last.At < _o.DuplicateWindow)
        {
            _view.ShowFeedback(new Feedback(Tone.Neutral, $"{tray} 중복 스캔", "방금 처리한 트레이입니다. 무시했습니다."));
            return;
        }
        var scanId = _pendingRetry is { } p && p.Tray == tray && p.Mode == mode ? p.ScanId : _newScanId();
        SetBusy(true);
        try
        {
            var req = new StationScanRequest(tray, scanId);
            var r = mode == ScanMode.TrackIn ? await _api.TrackInAsync(_o.EquipmentId, req) : await _api.TrackOutAsync(_o.EquipmentId, req);
            _pendingRetry = null;
            _lastSuccess = (tray, mode, _clock.UtcNow);
            SetOnline(true);
            _view.ShowFeedback(OperatorMessages.ForResult(r, mode));
        }
        catch (TerminalApiException e)
        {
            _pendingRetry = e.IsTransient ? (tray, mode, scanId) : null;
            if (e.IsTransient) SetOnline(false);
            _view.ShowFeedback(OperatorMessages.ForError(e));
            return;
        }
        finally
        {
            SetBusy(false);
        }
        await RefreshAsync();
    }

    public void SelectDowntime(Guid id)
    {
        _selectedDowntime = id;
        if (Station is not null) _view.Render(StationViewModelBuilder.Build(Station, _selectedDowntime));
    }

    public async Task ChooseReasonAsync(string reasonCode)
    {
        var target = SelectedDowntime;
        if (target is null)
        {
            _view.ShowFeedback(new Feedback(Tone.Neutral, "입력할 비가동이 없습니다", "사유 입력 대기 건이 없습니다."));
            return;
        }
        var name = Station?.Reasons.FirstOrDefault(r => r.Code == reasonCode)?.Name ?? reasonCode;
        await RunAsync(() => _api.RecordDowntimeReasonAsync(target.Value, reasonCode),
            new Feedback(Tone.Good, $"✔ 비가동 사유 입력: {name}", $"{reasonCode} 로 기록했습니다."));
        _selectedDowntime = null;
    }

    public Task AcknowledgeAsync(Guid alarmId)
    {
        var code = Station?.Alarms.FirstOrDefault(a => a.Id == alarmId)?.Code ?? "";
        return RunAsync(() => _api.AcknowledgeAlarmAsync(alarmId), new Feedback(Tone.Good, $"✔ 알람 확인: {code}", "확인자와 시각이 기록되었습니다. 조치 내용은 설비 담당자가 입력합니다."));
    }

    private async Task RunAsync(Func<Task> call, Feedback ok)
    {
        if (IsBusy) return;
        SetBusy(true);
        try
        {
            await call();
            SetOnline(true);
            _view.ShowFeedback(ok);
        }
        catch (TerminalApiException e)
        {
            if (e.IsTransient) SetOnline(false);
            _view.ShowFeedback(OperatorMessages.ForError(e));
            return;
        }
        finally
        {
            SetBusy(false);
        }
        await RefreshAsync();
    }

    private void SetBusy(bool b)
    {
        IsBusy = b;
        _view.SetBusy(b);
    }

    private void SetOnline(bool online)
    {
        if (IsOnline == online) return;
        IsOnline = online;
        _view.SetConnection(online);
    }
}
