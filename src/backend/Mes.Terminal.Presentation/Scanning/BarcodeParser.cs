using System.Text.RegularExpressions;

namespace Mes.Terminal.Presentation.Scanning;

public enum BarcodeKind
{
    Unknown = 0,
    Tray = 1,
    Cell = 2,
    Command = 3,
    Badge = 4,
}

public sealed record Barcode(BarcodeKind Kind, string Value);

/// <summary>
/// 바코드 분류. 현장에서는 모드 전환도 바코드로 한다(장갑 낀 손 → 화면 터치보다 스캔이 빠름).
/// - 트레이: T + (영문 1자) + 숫자 3~6 (예 TD001, T0001)
/// - 셀: C + 영문 1자 + 숫자 6자리 이상 (예 CD01000001)
/// - 명령: CMD:IN / CMD:OUT / CMD:REFRESH
/// - 사원증: U:{사용자ID}
/// </summary>
public static partial class BarcodeParser
{
    public const string CmdIn = "IN";
    public const string CmdOut = "OUT";
    public const string CmdRefresh = "REFRESH";

    [GeneratedRegex("^T[A-Z]?[0-9]{3,6}$")]
    private static partial Regex TrayRx();

    [GeneratedRegex("^C[A-Z][0-9]{6,}$")]
    private static partial Regex CellRx();

    [GeneratedRegex("^[a-z][a-z0-9._-]{1,31}$")]
    private static partial Regex UserRx();

    public static Barcode Parse(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return new(BarcodeKind.Unknown, s);
        if (s.StartsWith("U:", StringComparison.OrdinalIgnoreCase))
        {
            var user = s[2..].Trim().ToLowerInvariant();
            return UserRx().IsMatch(user) ? new(BarcodeKind.Badge, user) : new(BarcodeKind.Unknown, s);
        }
        var up = s.ToUpperInvariant();
        if (up.StartsWith("CMD:", StringComparison.Ordinal))
        {
            var cmd = up[4..];
            return cmd is CmdIn or CmdOut or CmdRefresh ? new(BarcodeKind.Command, cmd) : new(BarcodeKind.Unknown, s);
        }
        if (TrayRx().IsMatch(up)) return new(BarcodeKind.Tray, up);
        if (CellRx().IsMatch(up)) return new(BarcodeKind.Cell, up);
        return new(BarcodeKind.Unknown, s);
    }
}
