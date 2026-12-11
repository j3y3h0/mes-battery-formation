using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Application.Persistence;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Mes.Domain.Terminals;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Terminals;

public sealed record TerminalStatusDto(string TerminalId, string LineCode, string? EquipmentId, string Description, int ConfigVersion,
    string? Version, DateTimeOffset? LastSeenAt, string? UserId, string? Decision, bool IsOnLatest, bool IsActive, bool ConfigPending);

/// <summary>AS-08 지표: 활성 단말(최근 ActiveWindow 안에 체크인) 중 최신이 아닌 단말 비율.</summary>
public sealed record TerminalFleetStatsDto(int Registered, int Active, int OnLatest, int Outdated, int RequiredUpdate, double? OutdatedRatio,
    string LatestVersion, int LatestRolloutPercent, string MinimumVersion, int ConfigPending);

public sealed record TerminalReleaseDto(string Version, bool IsLatest, bool IsMinimum, bool IsWithdrawn, int RolloutPercent, string DownloadUrl, string? Sha256,
    string ReleaseNotes, DateTimeOffset ReleasedAt, int Installed);

public sealed record PublishReleaseRequest(string Version, string DownloadUrl, string? Sha256, string ReleaseNotes);
public sealed record PromoteReleaseRequest(int RolloutPercent, string Reason);
public sealed record UpdateTerminalConfigRequest(string? EquipmentId, int RefreshSeconds, bool AllowManualEntry, int MaxInterKeyMs, string Reason);

/// <summary>
/// 단말 배포·버전·원격 설정(31단계, AS-08).
/// - 버전 확인은 로그인 전(익명, 읽기만): 최소 버전 미만 단말은 로그인 화면도 띄우지 않는다.
/// - 체크인(로그인 후): 버전·사용자·설비를 기록하고 판정 + 설정을 돌려준다. 미등록 단말은 거절(무단 PC 차단).
/// - 배포 관리(관리자): 등록·단계 배포(비율)·최소 버전 상향·회수. 모두 사유 필수·감사 로그.
/// </summary>
public sealed class TerminalService : AppServiceBase
{
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromDays(7);
    private const string Entity = "TerminalRelease";

    public TerminalService(IMesDbContext db, IClock clock, ICurrentUser user) : base(db, clock, user) { }

    public async Task<TerminalVersionCheckDto> CheckVersionAsync(string terminalId, string? current, CancellationToken ct = default)
    {
        Guard.NotBlank(terminalId, "단말 ID");
        return ToDto(TerminalUpdatePolicy.Decide(current, terminalId, await Releases(ct)));
    }

    public async Task<TerminalCheckInResponse> CheckInAsync(string terminalId, TerminalCheckInRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var p = await Db.TerminalProfiles.SingleOrDefaultAsync(x => x.TerminalId == terminalId, ct) ?? throw new NotFoundException("단말", terminalId);
        if (!p.IsActive) throw new DomainException("terminal_disabled", $"단말 {terminalId} 은(는) 사용 중지 상태입니다.");
        var decision = TerminalUpdatePolicy.Decide(req.Version, terminalId, await Releases(ct));
        var c = await Db.TerminalCheckIns.SingleOrDefaultAsync(x => x.TerminalId == terminalId, ct);
        if (c is null)
        {
            c = new TerminalCheckIn { TerminalId = terminalId };
            Db.TerminalCheckIns.Add(c);
        }
        c.Version = Truncate(req.Version, 32);
        c.UserId = User.UserId;
        c.EquipmentId = req.EquipmentId ?? p.EquipmentId;
        c.LastSeenAt = Now;
        c.Decision = decision.Decision.ToString();
        c.ConfigVersion = p.ConfigVersion;
        await Db.SaveChangesAsync(ct);
        return new TerminalCheckInResponse(ToDto(decision), ToConfig(p));
    }

    public Task<IReadOnlyList<TerminalStatusDto>> ListAsync(CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        return BuildListAsync(ct);
    }

    private async Task<IReadOnlyList<TerminalStatusDto>> BuildListAsync(CancellationToken ct)
    {
        var releases = await Releases(ct);
        var latest = releases.Single(r => r.IsLatest).Parsed;
        var profiles = await Db.TerminalProfiles.AsNoTracking().ToListAsync(ct);
        var checks = await Db.TerminalCheckIns.AsNoTracking().ToDictionaryAsync(x => x.TerminalId, ct);
        return profiles.OrderBy(p => p.TerminalId, StringComparer.Ordinal).Select(p =>
        {
            checks.TryGetValue(p.TerminalId, out var c);
            var onLatest = c is not null && TerminalVersion.TryParse(c.Version, out var v) && v >= latest;
            var decision = c is null ? null : TerminalUpdatePolicy.Decide(c.Version, p.TerminalId, releases).Decision.ToString(); // 지금 기준으로 재판정
            return new TerminalStatusDto(p.TerminalId, p.LineCode, p.EquipmentId, p.Description, p.ConfigVersion, c?.Version, c?.LastSeenAt, c?.UserId,
                decision, onLatest, p.IsActive && c is not null && Now - c.LastSeenAt <= ActiveWindow, c is not null && c.ConfigVersion != p.ConfigVersion);
        }).ToList();
    }

    public Task<TerminalFleetStatsDto> StatsAsync(CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        return FleetStatsAsync(ct);
    }

    /// <summary>권한 검사 없는 집계(운영 지표·헬스체크용, 32단계). 개별 단말 정보는 내보내지 않는다.</summary>
    internal async Task<TerminalFleetStatsDto> FleetStatsAsync(CancellationToken ct = default)
    {
        var list = await BuildListAsync(ct);
        var releases = await Releases(ct);
        var latest = releases.Single(r => r.IsLatest);
        var active = list.Where(t => t.IsActive).ToList();
        var outdated = active.Count(t => !t.IsOnLatest);
        return new TerminalFleetStatsDto(list.Count, active.Count, active.Count(t => t.IsOnLatest), outdated,
            active.Count(t => t.Decision == nameof(UpdateDecision.Required)),
            active.Count == 0 ? null : Math.Round((double)outdated / active.Count, 4),
            latest.Version, latest.RolloutPercent, releases.Single(r => r.IsMinimum).Version, list.Count(t => t.ConfigPending));
    }

    public async Task<TerminalConfigDto> UpdateConfigAsync(string terminalId, UpdateTerminalConfigRequest req, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        ArgumentNullException.ThrowIfNull(req);
        Guard.NotBlank(req.Reason, "변경 사유");
        if (req.RefreshSeconds is < 5 or > 300) throw new DomainException("terminal_config", "새로고침 주기는 5~300초입니다.");
        if (req.MaxInterKeyMs is < 10 or > 200) throw new DomainException("terminal_config", "스캐너 키 간격 기준은 10~200ms 입니다.");
        var p = await Db.TerminalProfiles.SingleOrDefaultAsync(x => x.TerminalId == terminalId, ct) ?? throw new NotFoundException("단말", terminalId);
        if (req.EquipmentId is not null && !await Db.Equipment.AnyAsync(e => e.Id == req.EquipmentId, ct)) throw new NotFoundException("설비", req.EquipmentId);
        var before = ToConfig(p);
        p.EquipmentId = req.EquipmentId;
        p.RefreshSeconds = req.RefreshSeconds;
        p.AllowManualEntry = req.AllowManualEntry;
        p.MaxInterKeyMs = req.MaxInterKeyMs;
        p.ConfigVersion++;
        p.UpdatedAt = Now;
        p.UpdatedBy = User.UserId;
        var after = ToConfig(p);
        Audit("TerminalProfile", terminalId, AuditAction.Update, before, after, req.Reason);
        await Db.SaveChangesAsync(ct);
        return after;
    }

    public async Task<IReadOnlyList<TerminalReleaseDto>> ListReleasesAsync(CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        var rs = await Db.TerminalReleases.AsNoTracking().ToListAsync(ct);
        var installed = (await Db.TerminalCheckIns.AsNoTracking().Select(c => c.Version).ToListAsync(ct))
            .GroupBy(v => TerminalVersion.TryParse(v, out var p) ? p.ToString() : v).ToDictionary(g => g.Key, g => g.Count());
        return rs.OrderByDescending(r => r.ToInfo().Parsed).Select(r => new TerminalReleaseDto(r.Version, r.IsLatest, r.IsMinimum, r.IsWithdrawn, r.RolloutPercent,
            r.DownloadUrl, r.Sha256, r.ReleaseNotes, r.ReleasedAt, installed.GetValueOrDefault(r.Version))).ToList();
    }

    public async Task<TerminalReleaseDto> PublishAsync(PublishReleaseRequest req, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        ArgumentNullException.ThrowIfNull(req);
        var v = TerminalVersion.Parse(req.Version);
        Guard.NotBlank(req.DownloadUrl, "다운로드 경로");
        if (req.Sha256 is { } h && (h.Length != 64 || !h.All(Uri.IsHexDigit)))
            throw new DomainException("terminal_sha256", "SHA-256 은 16진수 64자입니다.");
        var all = await Db.TerminalReleases.ToListAsync(ct);
        ReleaseRules.EnsureCanPublish(v, all.Select(r => r.ToInfo()));
        var r = new TerminalRelease
        {
            Version = v.ToString(), DownloadUrl = req.DownloadUrl.Trim(), Sha256 = req.Sha256?.ToLowerInvariant(),
            ReleaseNotes = req.ReleaseNotes ?? "", ReleasedAt = Now, RolloutPercent = 0,
        };
        Db.TerminalReleases.Add(r);
        Audit(Entity, r.Version, AuditAction.Create, null, new { r.Version, r.DownloadUrl, r.Sha256 }, "배포 등록");
        await Db.SaveChangesAsync(ct);
        return Dto(r, 0);
    }

    /// <summary>최신으로 지정(단계 배포 비율 포함). 이전 버전으로 되돌리는 롤백도 같은 조작이다.</summary>
    public async Task<TerminalReleaseDto> PromoteAsync(string version, PromoteReleaseRequest req, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        ArgumentNullException.ThrowIfNull(req);
        Guard.NotBlank(req.Reason, "사유");
        var (all, target) = await Find(version, ct);
        var prev = all.Single(r => r.IsLatest);
        ReleaseRules.EnsureCanPromote(target.ToInfo(), all.Single(r => r.IsMinimum).ToInfo(), req.RolloutPercent);
        var before = new { Latest = prev.Version, prev.RolloutPercent };
        prev.IsLatest = false;
        target.IsLatest = true;
        target.RolloutPercent = req.RolloutPercent;
        Audit(Entity, target.Version, AuditAction.Update, before, new { Latest = target.Version, target.RolloutPercent }, req.Reason);
        await Db.SaveChangesAsync(ct);
        return Dto(target, 0);
    }

    public async Task<TerminalReleaseDto> SetMinimumAsync(string version, string reason, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        Guard.NotBlank(reason, "사유");
        var (all, target) = await Find(version, ct);
        var prev = all.Single(r => r.IsMinimum);
        ReleaseRules.EnsureCanSetMinimum(target.ToInfo(), all.Single(r => r.IsLatest).ToInfo());
        prev.IsMinimum = false;
        target.IsMinimum = true;
        Audit(Entity, target.Version, AuditAction.Update, new { Minimum = prev.Version }, new { Minimum = target.Version }, reason);
        await Db.SaveChangesAsync(ct);
        return Dto(target, 0);
    }

    public async Task<TerminalReleaseDto> WithdrawAsync(string version, string reason, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageTerminals);
        Guard.NotBlank(reason, "사유");
        var (_, target) = await Find(version, ct);
        ReleaseRules.EnsureCanWithdraw(target.ToInfo());
        target.IsWithdrawn = true;
        Audit(Entity, target.Version, AuditAction.Update, new { IsWithdrawn = false }, new { IsWithdrawn = true }, reason);
        await Db.SaveChangesAsync(ct);
        return Dto(target, 0);
    }

    private async Task<(List<TerminalRelease> All, TerminalRelease Target)> Find(string version, CancellationToken ct)
    {
        var v = TerminalVersion.Parse(version).ToString();
        var all = await Db.TerminalReleases.ToListAsync(ct);
        return (all, all.SingleOrDefault(r => r.Version == v) ?? throw new NotFoundException("단말 배포", v));
    }

    private async Task<List<ReleaseInfo>> Releases(CancellationToken ct) =>
        (await Db.TerminalReleases.AsNoTracking().ToListAsync(ct)).Select(r => r.ToInfo()).ToList();

    private static TerminalVersionCheckDto ToDto(UpdateCheckResult r) =>
        new(r.Decision.ToString(), r.Current, r.Latest.Version, r.Minimum.Version, r.Latest.DownloadUrl, r.Latest.Sha256, r.Latest.ReleaseNotes, r.Reason);

    private static TerminalConfigDto ToConfig(TerminalProfile p) =>
        new(p.TerminalId, p.LineCode, p.EquipmentId, p.RefreshSeconds, p.AllowManualEntry, p.MaxInterKeyMs, p.ConfigVersion);

    private static TerminalReleaseDto Dto(TerminalRelease r, int installed) =>
        new(r.Version, r.IsLatest, r.IsMinimum, r.IsWithdrawn, r.RolloutPercent, r.DownloadUrl, r.Sha256, r.ReleaseNotes, r.ReleasedAt, installed);

    private static string Truncate(string? s, int n) => (s ?? "").Length <= n ? s ?? "" : s![..n];
}
