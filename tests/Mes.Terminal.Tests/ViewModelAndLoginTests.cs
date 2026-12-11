using Mes.Contracts;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Demo;
using Mes.Terminal.Presentation.Login;
using Mes.Terminal.Presentation.Station;

namespace Mes.Terminal.Tests;

public class ViewModelAndLoginTests
{
    [Fact]
    public void 화면모델_상태_트레이_알람_비가동_문구()
    {
        var vm = StationViewModelBuilder.Build(Samples.Station(), null);
        Assert.Equal(("⛔ 알람 정지 · 1시간 35분", Tone.Critical), (vm.StateText, vm.StateTone));
        Assert.Equal("갱신 12:00", vm.Updated); // KST
        Assert.Equal(("TD007  ▶ 공정 중  (32셀)", Tone.Good), (vm.Trays[0].Text, vm.Trays[0].Tone));
        Assert.Equal(("TD009  ◷ 시작 대기  (32셀 · 보류 2)", Tone.Serious), (vm.Trays[1].Text, vm.Trays[1].Tone));
        Assert.Equal(("⛔ 치명  CHG_OVERTEMP  챔버 과온 ×3", "11:25", true), (vm.Alarms[0].Text, vm.Alarms[0].Since, vm.Alarms[0].CanAcknowledge));
        Assert.Equal(("⚠ 경고  DOOR_OPEN  도어 열림 · 확인됨", false), (vm.Alarms[1].Text, vm.Alarms[1].CanAcknowledge));
        Assert.Equal("⏰ 기한 지남 · 11:25 ~ 진행 중  35분  (알람)", vm.Downtime[0].Text); // 맨 앞: 폭이 모자라면 끝(원인)부터 잘리게(다듬기-화면, windows 캡처)
        Assert.Equal("11:40 ~ 11:48  8분  (대기)", vm.Downtime[1].Text);
        Assert.True(vm.Downtime[0].Selected);
        Assert.True(vm.ReasonsEnabled);
    }

    [Theory]
    [InlineData("Running", "▶ 가동", Tone.Good)]
    [InlineData("Idle", "◷ 대기", Tone.Neutral)]
    [InlineData("Completed", "⇥ 완료 · 배출 대기", Tone.Warning)]
    [InlineData("Maintenance", "🔧 정비", Tone.Serious)]
    [InlineData("Offline", "✖ 통신 두절", Tone.Serious)]
    [InlineData("Weird", "Weird", Tone.Neutral)]
    public void 설비상태는_아이콘과_글자를_함께(string state, string text, Tone tone) =>
        Assert.Equal((text, tone), StationViewModelBuilder.State(state));

    [Fact]
    public void 사유버튼은_최대_12개()
    {
        var many = Enumerable.Range(1, 20).Select(i => new StationReasonDto($"DT-X-{i:D2}", "DT-X", $"사유{i}")).ToList();
        Assert.Equal(StationViewModelBuilder.MaxReasonButtons, StationViewModelBuilder.Build(Samples.Station() with { Reasons = many }, null).Reasons.Count);
    }

    [Theory]
    [InlineData("tray_on_hold", Tone.Critical, "보류 셀이 있습니다")]
    [InlineData("tray_in_process", Tone.Serious, "아직 공정 중입니다")]
    [InlineData("tray_not_here", Tone.Serious, "이 설비의 트레이가 아닙니다")]
    [InlineData("tray_finished", Tone.Warning, "공정이 끝난 트레이입니다")]
    [InlineData("tray_empty", Tone.Warning, "빈 트레이입니다")]
    [InlineData("not_found", Tone.Serious, "등록되지 않은 바코드입니다")]
    [InlineData("unauthorized", Tone.Serious, "로그인이 만료되었습니다")]
    [InlineData("whatever", Tone.Serious, "처리하지 못했습니다")]
    public void 오류코드별_작업자_문구(string code, Tone tone, string title)
    {
        var f = OperatorMessages.ForError(new TerminalApiException(422, code, "상세"));
        Assert.Equal((tone, title), (f.Tone, f.Title));
        Assert.EndsWith("상세", f.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void 일시적_HTTP_오류는_재스캔_안내()
    {
        Assert.Equal("서버가 잠시 응답하지 않습니다", OperatorMessages.ForError(new TerminalApiException(503, "erp_unavailable", "x")).Title);
        Assert.True(new TerminalApiException(429, "x", "x").IsTransient);
        Assert.False(new TerminalApiException(422, "x", "x").IsTransient);
    }

    /// <summary>다듬기(화면): windows CI 데모 캡처에서 머리줄은 "데모(서버 없음)", 상태줄은 "서버 연결됨"으로 서로 어긋남.</summary>
    [Theory]
    [InlineData(true, false, "● 서버 연결됨 · 갱신 00:37 · 개인 프로젝트 / 가상 공장")]
    [InlineData(false, false, "✖ 서버 연결 끊김 — 스캔은 연결 후 다시 · 갱신 00:37 · 개인 프로젝트 / 가상 공장")]
    [InlineData(true, true, "● 데모 데이터(서버 없음) · 갱신 00:37 · 개인 프로젝트 / 가상 공장")]
    public void 상태줄은_데모일_때_서버_연결됨이라고_하지_않는다(bool online, bool demo, string expected) =>
        Assert.Equal(expected, OperatorMessages.StatusLine(online, demo, "갱신 00:37"));

    [Theory]
    [InlineData(StationOutcomes.Already, Tone.Warning, "TD1 이미 투입됨")]
    [InlineData(StationOutcomes.Started, Tone.Good, "✔ TD1 투입")]
    [InlineData(StationOutcomes.Completed, Tone.Good, "✔ TD1 배출 · 공정 완료")]
    [InlineData(StationOutcomes.Released, Tone.Good, "✔ TD1 배출")]
    public void 결과별_문구(string outcome, Tone tone, string title)
    {
        var f = OperatorMessages.ForResult(new StationTrackResult("TD1", "AGING", outcome, 32, "m"), ScanMode.TrackOut);
        Assert.Equal((tone, title), (f.Tone, f.Title));
    }

    [Fact]
    public async Task 사원증_스캔_로그인_권한없으면_거부()
    {
        var view = new FakeLoginView();
        var api = new FakeApi();
        var p = new LoginPresenter(view, api);
        long t = 0;
        foreach (var c in "U:op.park\r") await p.OnKeyAsync(c, t += 5);
        Assert.Equal("op.park", view.Session!.UserId);

        var view2 = new FakeLoginView();
        api.Next.Enqueue(() => new TerminalSession("qa.lee", "t", DateTimeOffset.MaxValue, new[] { "ViewDashboard" }));
        await new LoginPresenter(view2, api).LoginAsync("qa.lee");
        Assert.Null(view2.Session);
        Assert.Contains("권한이 없습니다", view2.Messages.Single().Text, StringComparison.Ordinal);

        var view3 = new FakeLoginView();
        var p3 = new LoginPresenter(view3, api);
        t = 0;
        foreach (var c in "TD005\r") await p3.OnKeyAsync(c, t += 5);
        Assert.Equal(("사원증 바코드가 아닙니다.", true), view3.Messages.Single());

        api.Next.Enqueue(() => throw Samples.Network());
        await p3.LoginAsync("op.park");
        Assert.StartsWith("서버에 연결할 수 없습니다", view3.Messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 데모_API로_전체_흐름이_돈다()
    {
        var clock = new Mes.Domain.Common.ManualClock(Samples.Now);
        var api = new DemoTerminalApi(clock);
        var view = new FakeView();
        var n = 0;
        var p = new StationPresenter(view, api, clock, () => $"D{++n}", StationOptions.For("CHG-03"));
        await p.StartAsync();
        Assert.Equal("⛔ 알람 정지 · 35분", view.Renders[^1].StateText);
        await p.HandleScanAsync("TD009");
        Assert.Equal("✔ TD009 도착 등록", view.LastFeedback.Title);
        await p.HandleScanAsync("TD004");
        Assert.Equal("보류 셀이 있습니다", view.LastFeedback.Title);
        await p.HandleScanAsync("CMD:OUT");
        await p.HandleScanAsync("TD007");
        Assert.Equal("아직 공정 중입니다", view.LastFeedback.Title);
        await p.HandleScanAsync("TD009");
        Assert.Equal("✔ TD009 배출", view.LastFeedback.Title);
        await p.ChooseReasonAsync("DT-EQ-02");
        await p.AcknowledgeAsync(view.Renders[^1].Alarms[0].Id);
        Assert.Empty(view.Renders[^1].Downtime);
        Assert.False(view.Renders[^1].Alarms[0].CanAcknowledge);
    }
}
