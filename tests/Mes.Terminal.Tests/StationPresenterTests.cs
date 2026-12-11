using Mes.Domain.Common;
using Mes.Terminal.Presentation.Station;

namespace Mes.Terminal.Tests;

public class StationPresenterTests
{
    private readonly FakeView _view = new();
    private readonly FakeApi _api = new();
    private readonly ManualClock _clock = new(Samples.Now);
    private int _ids;
    private readonly StationPresenter _p;

    public StationPresenterTests() => _p = new StationPresenter(_view, _api, _clock, () => $"S{++_ids}", StationOptions.For("CHG-03"));

    private async Task Scan(string text, long start = 0)
    {
        var t = start;
        foreach (var c in text + "\r") await _p.OnKeyAsync(c, t += 7);
    }

    [Fact]
    public async Task 시작하면_모드를_표시하고_스냅샷을_그린다()
    {
        await _p.StartAsync();
        Assert.Equal(ScanMode.TrackIn, _view.Mode);
        Assert.Equal("CHG-03  충방전기 3호  [FORMATION]", _view.Renders.Single().Header);
    }

    [Fact]
    public async Task 스캐너_입력이_투입_호출로_이어지고_결과후_새로고침()
    {
        await _p.StartAsync();
        await Scan("TD010");
        Assert.Equal(new[] { "get:CHG-03", "in:CHG-03:TD010:S1", "get:CHG-03" }, _api.Calls);
        Assert.Equal((Tone.Good, "✔ TD010 도착 등록"), (_view.LastFeedback.Tone, _view.LastFeedback.Title));
        Assert.Equal(new[] { true, false }, _view.Busy);
    }

    [Fact]
    public async Task 명령_바코드로_배출모드_전환()
    {
        await Scan("CMD:OUT");
        Assert.Equal((ScanMode.TrackOut, ScanMode.TrackOut), (_p.Mode, _view.Mode));
        await Scan("TD007", 5000);
        Assert.StartsWith("out:CHG-03:TD007", _api.Calls[0], StringComparison.Ordinal);
        Assert.Equal("✔ TD007 배출", _view.LastFeedback.Title);
    }

    [Fact]
    public async Task 같은_트레이_이중읽기는_창_안에서만_무시()
    {
        await _p.HandleScanAsync("TD010");
        await _p.HandleScanAsync("TD010");
        Assert.Single(_api.Calls, c => c.StartsWith("in:", StringComparison.Ordinal));
        Assert.Equal("TD010 중복 스캔", _view.LastFeedback.Title);

        _clock.Advance(TimeSpan.FromSeconds(3));
        await _p.HandleScanAsync("TD010");
        Assert.Equal(2, _api.Calls.Count(c => c.StartsWith("in:", StringComparison.Ordinal)));

        _p.SetMode(ScanMode.TrackOut); // 모드가 다르면 중복 아님
        await _p.HandleScanAsync("TD010");
        Assert.Single(_api.Calls, c => c.StartsWith("out:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 통신실패한_스캔은_같은_ScanId로_재전송되어_서버가_한번만_처리()
    {
        _api.Next.Enqueue(() => throw Samples.Network());
        await _p.HandleScanAsync("TD010");
        Assert.Equal((Tone.Serious, "서버 연결이 끊겼습니다"), (_view.LastFeedback.Tone, _view.LastFeedback.Title));
        Assert.Equal(new[] { false }, _view.Connection);
        Assert.False(_p.IsOnline);

        await _p.HandleScanAsync("TD010");
        var ins = _api.Calls.Where(c => c.StartsWith("in:", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { "in:CHG-03:TD010:S1", "in:CHG-03:TD010:S1" }, ins);
        Assert.True(_p.IsOnline);

        await _p.HandleScanAsync("TD011"); // 다른 트레이는 새 키
        Assert.EndsWith(":S2", _api.Calls.Last(c => c.StartsWith("in:", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 업무규칙_거절은_재시도키를_남기지_않고_작업자_문구로()
    {
        _api.Next.Enqueue(() => throw Samples.Rule("station_wrong_operation", "다음 공정은 AGING"));
        await _p.HandleScanAsync("TD001");
        Assert.Equal((Tone.Critical, "공정이 맞지 않습니다"), (_view.LastFeedback.Tone, _view.LastFeedback.Title));
        Assert.Contains("다음 공정은 AGING", _view.LastFeedback.Detail, StringComparison.Ordinal);
        Assert.Empty(_view.Connection);

        await _p.HandleScanAsync("TD001");
        Assert.EndsWith(":S2", _api.Calls.Last(c => c.StartsWith("in:", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 처리중_들어온_스캔은_버린다()
    {
        _api.Gate = new TaskCompletionSource();
        var first = _p.HandleScanAsync("TD010");
        Assert.True(_p.IsBusy);
        await _p.HandleScanAsync("TD011");
        Assert.Equal("처리 중입니다", _view.LastFeedback.Title);
        _api.Gate.SetResult();
        await first;
        Assert.DoesNotContain(_api.Calls, c => c.Contains("TD011", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CD05000001", "셀 바코드입니다")]
    [InlineData("HELLO", "알 수 없는 바코드")]
    [InlineData("U:op.park", "이미 로그인되어 있습니다")]
    public async Task 트레이가_아닌_바코드는_서버를_부르지_않고_안내(string code, string title)
    {
        await _p.HandleScanAsync(code);
        Assert.Empty(_api.Calls);
        Assert.Equal(title, _view.LastFeedback.Title);
    }

    [Fact]
    public async Task 키보드로_친_입력은_거부_안내()
    {
        foreach (var (c, i) in "TD010\r".Select((c, i) => (c, i))) await _p.OnKeyAsync(c, i * 200L);
        Assert.Empty(_api.Calls);
        Assert.Equal("스캐너로 읽어 주세요", _view.LastFeedback.Title);
    }

    [Fact]
    public async Task 사유버튼은_선택된_비가동에_기본은_가장_오래된_건()
    {
        await _p.StartAsync();
        Assert.Equal(Samples.Dt1, _p.SelectedDowntime);
        await _p.ChooseReasonAsync("DT-EQ-02");
        Assert.Contains($"reason:{Samples.Dt1}:DT-EQ-02", _api.Calls);
        Assert.Equal("✔ 비가동 사유 입력: 챔버 온도 이상", _view.LastFeedback.Title);

        _p.SelectDowntime(Samples.Dt2);
        Assert.True(_view.Renders[^1].Downtime.Single(d => d.Id == Samples.Dt2).Selected);
        await _p.ChooseReasonAsync("DT-MT-01");
        Assert.Contains($"reason:{Samples.Dt2}:DT-MT-01", _api.Calls);
    }

    [Fact]
    public async Task 사유입력_대기가_없으면_호출하지_않는다()
    {
        _api.Station = Samples.Station() with { PendingDowntime = Array.Empty<Mes.Contracts.StationDowntimeDto>() };
        await _p.StartAsync();
        await _p.ChooseReasonAsync("DT-EQ-02");
        Assert.DoesNotContain(_api.Calls, c => c.StartsWith("reason:", StringComparison.Ordinal));
        Assert.False(_view.Renders.Single().ReasonsEnabled);
    }

    [Fact]
    public async Task 알람_확인_후_새로고침_실패하면_안내()
    {
        await _p.StartAsync();
        await _p.AcknowledgeAsync(Samples.Alarm);
        Assert.Contains($"ack:{Samples.Alarm}", _api.Calls);
        Assert.Equal("✔ 알람 확인: CHG_OVERTEMP", _view.LastFeedback.Title);

        _api.Next.Enqueue(() => throw Samples.Rule("forbidden"));
        await _p.AcknowledgeAsync(Samples.Alarm);
        Assert.Equal("권한이 없습니다", _view.LastFeedback.Title);
    }

    [Fact]
    public async Task 새로고침이_통신실패하면_오프라인_표시_복구되면_온라인()
    {
        _api.Next.Enqueue(() => throw Samples.Network());
        await _p.RefreshAsync();
        await _p.RefreshAsync();
        Assert.Equal(new[] { false, true }, _view.Connection);
        Assert.Single(_view.Renders);
    }
}
