using System.Security.Cryptography;
using Mes.Contracts;
using Mes.Terminal.Presentation.Scanning;
using Mes.Terminal.Presentation.Station;

namespace Mes.Terminal.Presentation.Startup;

public enum GateAction
{
    Pass = 1,
    Notify = 2,
    Block = 3,
}

public sealed record GateResult(GateAction Action, string Title, string Detail);

/// <summary>
/// 버전 판정 → 단말 행동(31단계).
/// - 시작 시 Required: 로그인 화면도 띄우지 않고 업데이트 안내(최소 버전 강제).
/// - 작업 중(주기 체크인) Required: 진행 중 작업을 끊지 않는다 — 안내만 띄우고 다음 시작 때 막는다.
///   (트레이를 들고 있는 작업자의 화면을 갑자기 닫으면 투입·배출 기록이 누락된다)
/// - 서버에 닿지 않으면 시작은 허용하지 않는다: 어차피 로그인할 수 없고, 버전을 모르는 채로 기록하면 안 되기 때문.
/// </summary>
public static class UpdateGate
{
    public static GateResult AtStartup(TerminalVersionCheckDto v)
    {
        ArgumentNullException.ThrowIfNull(v);
        return v.Decision switch
        {
            TerminalDecisions.Required => new(GateAction.Block, "업데이트가 필요합니다",
                $"현재 {Show(v.Current)} → {v.LatestVersion} 로 업데이트해야 사용할 수 있습니다({v.Reason}).\n설치 파일: {v.DownloadUrl}\n변경 내용: {v.ReleaseNotes}"),
            TerminalDecisions.Optional => new(GateAction.Notify, $"새 버전 {v.LatestVersion} 이 있습니다", $"작업 교대 때 업데이트하세요. 변경 내용: {v.ReleaseNotes}"),
            _ => new(GateAction.Pass, "", ""),
        };
    }

    public static GateResult WhileRunning(TerminalVersionCheckDto v)
    {
        ArgumentNullException.ThrowIfNull(v);
        return v.Decision == TerminalDecisions.Required
            ? new(GateAction.Notify, "업데이트 필요", $"{v.LatestVersion} 필수 업데이트({v.Reason}). 지금 작업을 마친 뒤 단말을 재시작하세요.")
            : AtStartup(v);
    }

    public static GateResult Unreachable(string message) =>
        new(GateAction.Block, "서버에 연결할 수 없습니다", $"네트워크 연결을 확인한 뒤 다시 실행하세요.\n{message}");

    private static string Show(string v) => string.IsNullOrWhiteSpace(v) ? "(알 수 없음)" : v;
}

/// <summary>원격 설정 → Presenter 옵션.</summary>
public static class TerminalConfigMapper
{
    public static StationOptions ToOptions(TerminalConfigDto cfg, string fallbackEquipment)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var d = StationOptions.For(cfg.EquipmentId ?? fallbackEquipment);
        return d with { Wedge = d.Wedge with { AllowManualEntry = cfg.AllowManualEntry, MaxInterKeyMs = Math.Clamp(cfg.MaxInterKeyMs, 10, 200) } };
    }

    public static int RefreshSeconds(TerminalConfigDto cfg) => Math.Clamp(cfg?.RefreshSeconds ?? 15, 5, 300);
}

/// <summary>내려받은 배포 패키지 무결성 확인(업데이트 도구용). 해시가 없으면 거부 — 검증 없는 설치를 허용하지 않는다.</summary>
public static class UpdatePackageVerifier
{
    public static bool Verify(Stream package, string? expectedSha256)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (string.IsNullOrWhiteSpace(expectedSha256) || expectedSha256.Length != 64) return false;
        var actual = Convert.ToHexString(SHA256.HashData(package));
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(actual.ToLowerInvariant()),
            System.Text.Encoding.ASCII.GetBytes(expectedSha256.Trim().ToLowerInvariant()));
    }
}
