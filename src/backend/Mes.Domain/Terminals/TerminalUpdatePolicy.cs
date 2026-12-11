using System.Text;
using Mes.Domain.Common;

namespace Mes.Domain.Terminals;

/// <summary>배포 정보 한 건(영속 레코드와 분리된 도메인 입력).</summary>
public sealed record ReleaseInfo(string Version, bool IsMinimum, bool IsLatest, bool IsWithdrawn, int RolloutPercent, string DownloadUrl, string? Sha256, string ReleaseNotes)
{
    public TerminalVersion Parsed => TerminalVersion.Parse(Version);
}

public enum UpdateDecision
{
    UpToDate = 1,
    Optional = 2,
    Required = 3,
}

public sealed record UpdateCheckResult(UpdateDecision Decision, string Current, ReleaseInfo Latest, ReleaseInfo Minimum, string Reason);

/// <summary>
/// 단말 업데이트 판정(31단계, AS-08). 규칙:
/// 1) 버전을 읽을 수 없거나 최소 버전 미만 → 필수(실행 차단).
/// 2) 회수(withdrawn)된 버전 → 필수: 결함 배포 롤백 시 이미 깔린 단말도 되돌린다.
/// 3) 최신 미만 → 단계 배포(링) 안이면 선택 업데이트, 밖이면 현행 유지.
/// 단계 배포 링은 단말 ID 해시로 정해 매번 같은 단말이 같은 링에 든다(재시작해도 바뀌지 않음).
/// </summary>
public static class TerminalUpdatePolicy
{
    public static UpdateCheckResult Decide(string? current, string terminalId, IReadOnlyCollection<ReleaseInfo> releases)
    {
        ArgumentNullException.ThrowIfNull(releases);
        var latest = Single(releases, r => r.IsLatest, "최신");
        var minimum = Single(releases, r => r.IsMinimum, "최소");
        var cur = current ?? "";
        if (!TerminalVersion.TryParse(cur, out var v))
            return new(UpdateDecision.Required, cur, latest, minimum, "버전을 확인할 수 없습니다");
        if (v < minimum.Parsed)
            return new(UpdateDecision.Required, cur, latest, minimum, $"최소 버전 {minimum.Version} 미만");
        if (releases.Any(r => r.IsWithdrawn && TerminalVersion.TryParse(r.Version, out var w) && w == v))
            return new(UpdateDecision.Required, cur, latest, minimum, $"{v} 는 회수된 버전");
        if (v >= latest.Parsed)
            return new(UpdateDecision.UpToDate, cur, latest, minimum, "최신");
        return RolloutRing.Contains(terminalId, latest.RolloutPercent)
            ? new(UpdateDecision.Optional, cur, latest, minimum, $"{latest.Version} 배포 중({latest.RolloutPercent}%)")
            : new(UpdateDecision.UpToDate, cur, latest, minimum, $"{latest.Version} 단계 배포 대상 아님({latest.RolloutPercent}%)");
    }

    private static ReleaseInfo Single(IReadOnlyCollection<ReleaseInfo> rs, Func<ReleaseInfo, bool> f, string what)
    {
        var m = rs.Where(f).ToList();
        return m.Count == 1 ? m[0] : throw new DomainException("terminal_release_config", $"{what} 버전은 정확히 1개여야 합니다(현재 {m.Count}개).");
    }
}

/// <summary>단계 배포 링: FNV-1a(단말 ID 대문자) % 100 &lt; 비율. 무작위가 아니라 결정적이다.</summary>
public static class RolloutRing
{
    public static int Bucket(string terminalId)
    {
        uint h = 2166136261;
        foreach (var b in Encoding.UTF8.GetBytes((terminalId ?? "").Trim().ToUpperInvariant()))
        {
            h ^= b;
            h *= 16777619;
        }
        return (int)(h % 100);
    }

    public static bool Contains(string terminalId, int percent) => percent >= 100 || (percent > 0 && Bucket(terminalId) < percent);
}

/// <summary>배포 관리 규칙(관리자 조작). 위반은 DomainException.</summary>
public static class ReleaseRules
{
    public static void EnsureCanPublish(TerminalVersion v, IEnumerable<ReleaseInfo> existing)
    {
        var max = existing.Select(r => r.Parsed).DefaultIfEmpty(new TerminalVersion(0, 0, 0)).Max();
        if (v <= max) throw new DomainException("terminal_release_order", $"새 버전 {v} 는 기존 최고 버전 {max} 보다 커야 합니다.");
    }

    public static void EnsureCanPromote(ReleaseInfo target, ReleaseInfo minimum, int percent)
    {
        if (percent is < 1 or > 100) throw new DomainException("terminal_rollout_percent", "배포 비율은 1~100% 입니다.");
        if (target.IsWithdrawn) throw new DomainException("terminal_release_withdrawn", $"{target.Version} 은 회수된 버전입니다.");
        if (target.Parsed < minimum.Parsed) throw new DomainException("terminal_release_below_minimum", $"최신 버전({target.Version})은 최소 버전({minimum.Version}) 이상이어야 합니다.");
    }

    public static void EnsureCanSetMinimum(ReleaseInfo target, ReleaseInfo latest)
    {
        if (target.IsWithdrawn) throw new DomainException("terminal_release_withdrawn", $"{target.Version} 은 회수된 버전입니다.");
        if (target.Parsed > latest.Parsed) throw new DomainException("terminal_minimum_above_latest", $"최소 버전({target.Version})은 최신 버전({latest.Version}) 이하여야 합니다.");
        if (!latest.IsWithdrawn && latest.RolloutPercent < 100 && target.Parsed == latest.Parsed)
            throw new DomainException("terminal_minimum_partial_rollout", $"{latest.Version} 은 아직 {latest.RolloutPercent}% 배포 중입니다. 100% 배포 후 최소 버전으로 올리세요.");
    }

    public static void EnsureCanWithdraw(ReleaseInfo target)
    {
        if (target.IsLatest) throw new DomainException("terminal_withdraw_latest", "최신 버전은 회수할 수 없습니다. 이전 버전을 최신으로 되돌린 뒤 회수하세요.");
        if (target.IsMinimum) throw new DomainException("terminal_withdraw_minimum", "최소 버전은 회수할 수 없습니다.");
    }
}
