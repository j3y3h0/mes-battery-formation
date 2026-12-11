using Mes.Domain.Common;
using Mes.Domain.Terminals;

namespace Mes.Domain.Tests.Terminals;

/// <summary>31단계: 단말 버전 판정(최소 버전 강제, 회수 버전, 단계 배포 링).</summary>
public class TerminalUpdatePolicyTests
{
    private static ReleaseInfo R(string v, bool min = false, bool latest = false, bool withdrawn = false, int pct = 100) =>
        new(v, min, latest, withdrawn, pct, $"/downloads/terminal-{v}.zip", null, "");

    private static readonly ReleaseInfo[] Std = { R("1.0.0", min: true), R("1.1.0"), R("1.2.0", latest: true) };

    [Theory]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("1.2.0", "1.2", 0)]
    [InlineData("1.2.0+abc123", "1.2.0", 0)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.2.0.7", "1.2.0", 0)] // 4번째 자리(빌드 번호)는 비교 제외
    public void 버전은_숫자로_비교(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(TerminalVersion.Parse(a).CompareTo(TerminalVersion.Parse(b))));

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("v1.2.0")]
    [InlineData("1.x.0")]
    [InlineData("1.-2.0")]
    public void 버전_형식이_아니면_파싱_실패(string s)
    {
        Assert.False(TerminalVersion.TryParse(s, out _));
        Assert.Equal("terminal_version", Assert.Throws<DomainException>(() => TerminalVersion.Parse(s)).Code);
    }

    [Theory]
    [InlineData("0.9.0", UpdateDecision.Required, "최소 버전 1.0.0 미만")]
    [InlineData("garbage", UpdateDecision.Required, "버전을 확인할 수 없습니다")]
    [InlineData(null, UpdateDecision.Required, "버전을 확인할 수 없습니다")]
    [InlineData("1.0.0", UpdateDecision.Optional, "1.2.0 배포 중(100%)")]
    [InlineData("1.1.5", UpdateDecision.Optional, "1.2.0 배포 중(100%)")]
    [InlineData("1.2.0", UpdateDecision.UpToDate, "최신")]
    [InlineData("1.3.0", UpdateDecision.UpToDate, "최신")] // 파일럿 단말이 앞선 버전
    public void 판정(string? current, UpdateDecision d, string reason)
    {
        var r = TerminalUpdatePolicy.Decide(current, "TERM-1", Std);
        Assert.Equal((d, reason), (r.Decision, r.Reason));
        Assert.Equal(("1.2.0", "1.0.0"), (r.Latest.Version, r.Minimum.Version));
    }

    [Fact]
    public void 회수된_버전은_최소버전_이상이어도_필수_업데이트()
    {
        var rs = new[] { R("1.0.0", min: true), R("1.1.0", withdrawn: true), R("1.2.0", latest: true) };
        var r = TerminalUpdatePolicy.Decide("1.1.0", "TERM-1", rs);
        Assert.Equal((UpdateDecision.Required, "1.1.0 는 회수된 버전"), (r.Decision, r.Reason));
    }

    [Fact]
    public void 결함배포_롤백_최신을_이전버전으로_되돌리면_결함버전_단말은_필수로_내려감()
    {
        var rs = new[] { R("1.0.0", min: true), R("1.1.0", latest: true), R("1.2.0", withdrawn: true) };
        Assert.Equal(UpdateDecision.Required, TerminalUpdatePolicy.Decide("1.2.0", "TERM-1", rs).Decision);
        Assert.Equal(UpdateDecision.UpToDate, TerminalUpdatePolicy.Decide("1.1.0", "TERM-1", rs).Decision);
    }

    [Fact]
    public void 단계배포_링은_결정적이고_비율이_커지면_포함만_늘어난다()
    {
        var ids = Enumerable.Range(1, 1000).Select(i => $"TERM-F1-{i:D4}").ToList();
        foreach (var id in ids.Take(20))
            Assert.Equal(RolloutRing.Bucket(id), RolloutRing.Bucket(id.ToLowerInvariant())); // 대소문자 무관·재현
        var in10 = ids.Where(id => RolloutRing.Contains(id, 10)).ToHashSet();
        var in50 = ids.Where(id => RolloutRing.Contains(id, 50)).ToHashSet();
        Assert.True(in10.IsSubsetOf(in50));
        Assert.InRange(in10.Count, 60, 140);   // 대략 10%
        Assert.InRange(in50.Count, 440, 560);  // 대략 50%
        Assert.DoesNotContain(ids, id => RolloutRing.Contains(id, 0));
        Assert.All(ids, id => Assert.True(RolloutRing.Contains(id, 100)));
    }

    [Fact]
    public void 링_밖_단말은_최신이_있어도_현행_유지_단_최소버전_미만이면_필수()
    {
        var rs = new[] { R("1.0.0", min: true), R("1.2.0", latest: true, pct: 10) };
        var outside = Enumerable.Range(1, 200).Select(i => $"T{i}").First(id => !RolloutRing.Contains(id, 10));
        var inside = Enumerable.Range(1, 200).Select(i => $"T{i}").First(id => RolloutRing.Contains(id, 10));
        Assert.Equal(UpdateDecision.UpToDate, TerminalUpdatePolicy.Decide("1.0.0", outside, rs).Decision);
        Assert.Equal(UpdateDecision.Optional, TerminalUpdatePolicy.Decide("1.0.0", inside, rs).Decision);
        Assert.Equal(UpdateDecision.Required, TerminalUpdatePolicy.Decide("0.9.9", outside, rs).Decision);
    }

    [Fact]
    public void 최신이나_최소가_하나가_아니면_설정_오류()
    {
        Assert.Equal("terminal_release_config", Assert.Throws<DomainException>(() =>
            TerminalUpdatePolicy.Decide("1.0.0", "T", new[] { R("1.0.0", min: true, latest: true), R("1.2.0", latest: true) })).Code);
        Assert.Equal("terminal_release_config", Assert.Throws<DomainException>(() =>
            TerminalUpdatePolicy.Decide("1.0.0", "T", new[] { R("1.2.0", latest: true) })).Code);
    }

    [Fact]
    public void 배포관리_규칙()
    {
        Assert.Equal("terminal_release_order", Assert.Throws<DomainException>(() => ReleaseRules.EnsureCanPublish(TerminalVersion.Parse("1.2.0"), Std)).Code);
        ReleaseRules.EnsureCanPublish(TerminalVersion.Parse("1.2.1"), Std);

        Assert.Equal("terminal_rollout_percent", Assert.Throws<DomainException>(() => ReleaseRules.EnsureCanPromote(R("1.3.0"), Std[0], 0)).Code);
        Assert.Equal("terminal_release_withdrawn", Assert.Throws<DomainException>(() => ReleaseRules.EnsureCanPromote(R("1.3.0", withdrawn: true), Std[0], 50)).Code);
        Assert.Equal("terminal_release_below_minimum", Assert.Throws<DomainException>(() => ReleaseRules.EnsureCanPromote(R("0.9.0"), Std[0], 50)).Code);

        Assert.Equal("terminal_minimum_above_latest", Assert.Throws<DomainException>(() => ReleaseRules.EnsureCanSetMinimum(R("1.3.0"), Std[2])).Code);
        Assert.Equal("terminal_minimum_partial_rollout", Assert.Throws<DomainException>(() =>
            ReleaseRules.EnsureCanSetMinimum(R("1.2.0", latest: true, pct: 30), R("1.2.0", latest: true, pct: 30))).Code);
        ReleaseRules.EnsureCanSetMinimum(Std[1], Std[2]);

        Assert.Equal("terminal_withdraw_latest", Assert.Throws<DomainException>(() => ReleaseRules.EnsureCanWithdraw(Std[2])).Code);
        Assert.Equal("terminal_withdraw_minimum", Assert.Throws<DomainException>(() => ReleaseRules.EnsureCanWithdraw(Std[0])).Code);
        ReleaseRules.EnsureCanWithdraw(Std[1]);
    }
}
