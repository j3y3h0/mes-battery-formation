using System.Globalization;
using Mes.Domain.Common;

namespace Mes.Domain.Terminals;

/// <summary>단말 버전(Major.Minor.Patch). 문자열 비교("1.10.0" &lt; "1.9.0")가 아닌 숫자 비교를 강제한다.</summary>
public readonly record struct TerminalVersion(int Major, int Minor, int Patch) : IComparable<TerminalVersion>
{
    public static bool TryParse(string? s, out TerminalVersion v)
    {
        v = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var core = s.Trim();
        var plus = core.IndexOfAny(new[] { '+', '-' }); // 빌드 메타데이터·프리릴리스 꼬리는 비교에서 제외
        if (plus >= 0) core = core[..plus];
        var parts = core.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        var n = new int[3];
        for (var i = 0; i < Math.Min(parts.Length, 3); i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return false;
        v = new TerminalVersion(n[0], n[1], n[2]);
        return true;
    }

    public static TerminalVersion Parse(string s) =>
        TryParse(s, out var v) ? v : throw new DomainException("terminal_version", $"버전 형식이 아닙니다: '{s}' (예: 1.2.0)");

    public int CompareTo(TerminalVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major) : Minor != other.Minor ? Minor.CompareTo(other.Minor) : Patch.CompareTo(other.Patch);

    public static bool operator <(TerminalVersion a, TerminalVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(TerminalVersion a, TerminalVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(TerminalVersion a, TerminalVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(TerminalVersion a, TerminalVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}
