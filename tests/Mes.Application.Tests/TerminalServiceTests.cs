using Mes.Application.Terminals;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

/// <summary>31단계: 단말 버전 확인·체크인·원격 설정·배포 관리(AS-08).</summary>
public class TerminalServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private Task<TerminalCheckInResponse> CheckIn(string id, string version) =>
        _f.Terminals(Users.Operator).CheckInAsync(id, new TerminalCheckInRequest(version, null));

    [Fact]
    public async Task 로그인전_버전확인_최소미만은_필수_최신미만은_선택()
    {
        var t = _f.Terminals(Users.Operator);
        Assert.Equal((TerminalDecisions.Required, "1.2.0", "1.0.0"), Pick(await t.CheckVersionAsync("TERM-F1-CHG01", "0.9.0")));
        Assert.Equal(TerminalDecisions.Optional, (await _f.Terminals().CheckVersionAsync("TERM-F1-CHG01", "1.0.0")).Decision);
        var up = await _f.Terminals().CheckVersionAsync("TERM-F1-CHG01", "1.2.0");
        Assert.Equal((TerminalDecisions.UpToDate, "/downloads/terminal-1.2.0.zip"), (up.Decision, up.DownloadUrl));
        await using var db = _f.NewDb();
        Assert.Empty(await db.TerminalCheckIns.ToListAsync()); // 익명 확인은 기록하지 않는다
        static (string, string, string) Pick(TerminalVersionCheckDto d) => (d.Decision, d.LatestVersion, d.MinimumVersion);
    }

    [Fact]
    public async Task 체크인은_설정을_돌려주고_미등록_단말은_거절()
    {
        var r = await CheckIn("TERM-F1-CHG03", "1.2.0");
        Assert.Equal(("CHG-03", 15, false, 50, 1), (r.Config.EquipmentId, r.Config.RefreshSeconds, r.Config.AllowManualEntry, r.Config.MaxInterKeyMs, r.Config.ConfigVersion));
        Assert.Equal(TerminalDecisions.UpToDate, r.Version.Decision);
        Assert.IsType<NotFoundException>(await Assert.ThrowsAnyAsync<DomainException>(() => CheckIn("ROGUE-PC", "1.2.0")));

        await using var db = _f.NewDb();
        var c = await db.TerminalCheckIns.SingleAsync();
        Assert.Equal(("1.2.0", "op.park", "CHG-03"), (c.Version, c.UserId, c.EquipmentId));
    }

    [Fact]
    public async Task 원격설정_변경은_버전이_오르고_감사기록_다음_체크인때_적용()
    {
        await CheckIn("TERM-F1-AGR01", "1.2.0");
        var cfg = await _f.Terminals().UpdateConfigAsync("TERM-F1-AGR01", new UpdateTerminalConfigRequest("AGR-01", 30, true, 80, "에이징 랙은 수기 입력 허용(라벨 훼손 잦음)"));
        Assert.Equal((2, true, 30), (cfg.ConfigVersion, cfg.AllowManualEntry, cfg.RefreshSeconds));
        Assert.True((await _f.Terminals().ListAsync()).Single(t => t.TerminalId == "TERM-F1-AGR01").ConfigPending);
        Assert.Equal(2, (await CheckIn("TERM-F1-AGR01", "1.2.0")).Config.ConfigVersion);
        Assert.False((await _f.Terminals().ListAsync()).Single(t => t.TerminalId == "TERM-F1-AGR01").ConfigPending);

        var audit = await _f.Audit(Users.Admin).SearchAsync(new("TerminalProfile", "TERM-F1-AGR01", null, null, null));
        Assert.Contains("수기 입력 허용", audit.Items.Single().Reason, StringComparison.Ordinal);

        Assert.Equal("terminal_config", (await Assert.ThrowsAnyAsync<DomainException>(() =>
            _f.Terminals().UpdateConfigAsync("TERM-F1-AGR01", new UpdateTerminalConfigRequest("AGR-01", 1, false, 50, "x")))).Code);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _f.Terminals(Users.Supervisor).UpdateConfigAsync("TERM-F1-AGR01", new UpdateTerminalConfigRequest("AGR-01", 30, false, 50, "x")));
    }

    [Fact]
    public async Task 구버전_단말_비율_지표는_활성_단말만_센다()
    {
        await CheckIn("TERM-F1-CHG01", "1.2.0");
        await CheckIn("TERM-F1-CHG02", "1.2.0");
        await CheckIn("TERM-F1-AGR01", "1.1.0");
        await CheckIn("TERM-F1-GRD01", "1.0.0");
        _f.Clock.Advance(TerminalService.ActiveWindow + TimeSpan.FromHours(1));
        await CheckIn("TERM-F1-CHG01", "1.2.0");
        await CheckIn("TERM-F1-CHG02", "1.2.0");
        await CheckIn("TERM-F1-AGR01", "1.1.0"); // GRD01 은 7일 넘게 안 보임 → 비활성

        var s = await _f.Terminals().StatsAsync();
        Assert.Equal((7, 3, 2, 1, 0), (s.Registered, s.Active, s.OnLatest, s.Outdated, s.RequiredUpdate));
        Assert.Equal(0.3333, s.OutdatedRatio);
        Assert.Equal(("1.2.0", 100, "1.0.0"), (s.LatestVersion, s.LatestRolloutPercent, s.MinimumVersion));
    }

    [Fact]
    public async Task 새버전_등록_단계배포_최소상향_그리고_결함시_롤백과_회수()
    {
        var admin = _f.Terminals();
        var pub = await admin.PublishAsync(new PublishReleaseRequest("1.3.0", "/downloads/terminal-1.3.0.zip", new string('a', 64), "알람 소리 구분"));
        Assert.Equal((false, 0), (pub.IsLatest, pub.RolloutPercent));
        Assert.Equal("terminal_release_order", (await Assert.ThrowsAnyAsync<DomainException>(() =>
            _f.Terminals().PublishAsync(new PublishReleaseRequest("1.2.5", "/x.zip", null, "")))).Code);
        Assert.Equal("terminal_sha256", (await Assert.ThrowsAnyAsync<DomainException>(() =>
            _f.Terminals().PublishAsync(new PublishReleaseRequest("1.4.0", "/x.zip", "zz", "")))).Code);

        // 10% 파일럿 → 일부 단말만 선택 업데이트
        await _f.Terminals().PromoteAsync("1.3.0", new PromoteReleaseRequest(10, "파일럿"));
        var ids = Mes.Infrastructure.Seed.FactorySeed.Terminals.Select(t => t.Id).ToList();
        var optional = new List<string>();
        foreach (var id in ids)
            if ((await _f.Terminals(Users.Operator).CheckVersionAsync(id, "1.2.0")).Decision == TerminalDecisions.Optional) optional.Add(id);
        Assert.Equal(ids.Where(id => Mes.Domain.Terminals.RolloutRing.Contains(id, 10)).ToList(), optional);
        Assert.Equal("terminal_minimum_partial_rollout", (await Assert.ThrowsAnyAsync<DomainException>(() => _f.Terminals().SetMinimumAsync("1.3.0", "강제")) ).Code);

        // 결함 발견: 1.2.0 으로 롤백 + 1.3.0 회수 → 1.3.0 단말은 필수(되돌림)
        await _f.Terminals().PromoteAsync("1.2.0", new PromoteReleaseRequest(100, "1.3.0 스캔 누락 결함 롤백"));
        await _f.Terminals().WithdrawAsync("1.3.0", "스캔 누락 결함");
        Assert.Equal(TerminalDecisions.Required, (await _f.Terminals(Users.Operator).CheckVersionAsync("TERM-F1-CHG01", "1.3.0")).Decision);
        Assert.Equal("terminal_withdraw_latest", (await Assert.ThrowsAnyAsync<DomainException>(() => _f.Terminals().WithdrawAsync("1.2.0", "x"))).Code);

        // 최소 버전 상향 → 1.0.0 단말 필수
        await _f.Terminals().SetMinimumAsync("1.2.0", "1.0.0 의 사유 코드 누락 결함");
        Assert.Equal(TerminalDecisions.Required, (await _f.Terminals(Users.Operator).CheckVersionAsync("TERM-F1-CHG01", "1.0.0")).Decision);

        var rel = await _f.Terminals().ListReleasesAsync();
        Assert.Equal(new[] { "1.3.0", "1.2.0", "1.0.0" }, rel.Select(r => r.Version));
        Assert.True(rel[0].IsWithdrawn);
        Assert.True(rel[1].IsLatest && rel[1].IsMinimum);
        var audit = await _f.Audit(Users.Admin).SearchAsync(new("TerminalRelease", null, null, null, null));
        Assert.Equal(5, audit.Total);
    }
}
