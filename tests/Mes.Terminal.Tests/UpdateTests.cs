using System.Security.Cryptography;
using System.Text;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Terminal.Presentation.Startup;
using Mes.Terminal.Presentation.Station;

namespace Mes.Terminal.Tests;

/// <summary>31단계: 단말 쪽 업데이트 게이트·원격 설정 반영·패키지 검증.</summary>
public class UpdateTests
{
    [Fact]
    public void 시작시_필수는_차단_선택은_안내_최신은_통과()
    {
        var block = UpdateGate.AtStartup(Samples.Version(TerminalDecisions.Required, "0.9.0"));
        Assert.Equal(GateAction.Block, block.Action);
        Assert.Contains("현재 0.9.0 → 1.2.0", block.Detail, StringComparison.Ordinal);
        Assert.Contains("/downloads/terminal-1.2.0.zip", block.Detail, StringComparison.Ordinal);
        Assert.Equal(GateAction.Notify, UpdateGate.AtStartup(Samples.Version(TerminalDecisions.Optional, "1.1.0")).Action);
        Assert.Equal(GateAction.Pass, UpdateGate.AtStartup(Samples.Version(TerminalDecisions.UpToDate, "1.2.0")).Action);
        Assert.Contains("(알 수 없음)", UpdateGate.AtStartup(Samples.Version(TerminalDecisions.Required, "")).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void 작업중_필수는_끊지_않고_안내만()
    {
        var g = UpdateGate.WhileRunning(Samples.Version(TerminalDecisions.Required, "1.1.0"));
        Assert.Equal(GateAction.Notify, g.Action);
        Assert.Contains("작업을 마친 뒤", g.Detail, StringComparison.Ordinal);
        Assert.Equal(GateAction.Block, UpdateGate.Unreachable("x").Action);
    }

    [Fact]
    public void 원격설정은_스캐너_기준과_주기로_매핑되고_범위를_벗어나면_잘린다()
    {
        var o = TerminalConfigMapper.ToOptions(new TerminalConfigDto("T", "F1", null, 30, true, 500, 3), "AGR-01");
        Assert.Equal(("AGR-01", true, 200), (o.EquipmentId, o.Wedge.AllowManualEntry, o.Wedge.MaxInterKeyMs));
        Assert.Equal(5, TerminalConfigMapper.RefreshSeconds(new TerminalConfigDto("T", "F1", null, 1, false, 50, 1)));
    }

    [Fact]
    public async Task 체크인으로_설정이_바뀌면_스캐너_판정이_즉시_바뀐다()
    {
        var view = new FakeView();
        var api = new FakeApi();
        var p = new StationPresenter(view, api, new ManualClock(Samples.Now), () => "S", StationOptions.For("CHG-03"));
        foreach (var (c, i) in "TD010\r".Select((c, i) => (c, i))) await p.OnKeyAsync(c, i * 120L);
        Assert.Equal("스캐너로 읽어 주세요", view.LastFeedback.Title);

        api.Config = new TerminalConfigDto("TERM-F1-CHG03", "F1", "CHG-03", 30, AllowManualEntry: true, 50, 2);
        await p.CheckInAsync("TERM-F1-CHG03", "1.2.0");
        Assert.Equal("checkin:TERM-F1-CHG03:1.2.0:CHG-03", api.Calls[^1]);
        Assert.Equal(new[] { 30 }, view.RefreshSeconds);
        Assert.Equal((null, Tone.Neutral), view.Notices[^1]);

        foreach (var (c, i) in "TD010\r".Select((c, i) => (c, i))) await p.OnKeyAsync(c, 10_000 + i * 120L);
        Assert.Contains(api.Calls, c => c.StartsWith("in:CHG-03:TD010", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 체크인_필수판정과_담당설비_변경은_안내만()
    {
        var view = new FakeView();
        var api = new FakeApi { Decision = TerminalDecisions.Required };
        var p = new StationPresenter(view, api, new ManualClock(Samples.Now), () => "S", StationOptions.For("CHG-03"));
        await p.CheckInAsync("T", "0.9.0");
        Assert.Equal(Tone.Serious, view.Notices[^1].Tone);
        Assert.StartsWith("업데이트 필요", view.Notices[^1].Text, StringComparison.Ordinal);

        api.Config = api.Config with { EquipmentId = "CHG-04", ConfigVersion = 2 };
        await p.CheckInAsync("T", "1.2.0");
        Assert.Contains("CHG-04", view.Notices[^1].Text, StringComparison.Ordinal);
        Assert.Equal("CHG-03", p.Options.EquipmentId); // 실행 중에는 대상 설비를 바꾸지 않는다

        api.Next.Enqueue(() => throw Samples.Network());
        await p.CheckInAsync("T", "1.2.0"); // 실패해도 예외 없이 오프라인 표시만
        Assert.False(p.IsOnline);
    }

    [Fact]
    public void 패키지_해시가_맞을_때만_설치_허용()
    {
        var bytes = Encoding.UTF8.GetBytes("terminal-1.2.0 package");
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Assert.True(UpdatePackageVerifier.Verify(new MemoryStream(bytes), sha));
        Assert.True(UpdatePackageVerifier.Verify(new MemoryStream(bytes), sha.ToUpperInvariant()));
        Assert.False(UpdatePackageVerifier.Verify(new MemoryStream(bytes), new string('0', 64)));
        Assert.False(UpdatePackageVerifier.Verify(new MemoryStream(bytes), null));
        Assert.False(UpdatePackageVerifier.Verify(new MemoryStream(bytes), "abc"));
    }
}
