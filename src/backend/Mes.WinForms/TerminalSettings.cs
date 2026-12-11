using System.Text.Json;

namespace Mes.WinForms;

/// <summary>
/// 단말 설정. 우선순위: 명령줄 인자 > terminal.json(실행 폴더) > 기본값.
/// 체크인 응답의 원격 설정(TerminalConfigDto, 31단계)이 담당 설비·스캐너 기준·새로고침 주기를 덮어쓴다.
/// 비밀 값(토큰·비밀번호)은 저장하지 않는다 — 로그인은 사원증 스캔.
/// </summary>
internal sealed record TerminalSettings(string ApiBaseUrl, string EquipmentId, string TerminalId, bool Demo, string? User, string? CapturePath, int RefreshSeconds, string? AsVersion = null)
{
    public static TerminalSettings Load(string[] args)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "terminal.json");
        var s = new TerminalSettings("http://localhost:5000/", "CHG-03", Environment.MachineName, false, null, null, 15);
        if (File.Exists(file))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var r = doc.RootElement;
            s = s with
            {
                ApiBaseUrl = Str(r, "apiBaseUrl") ?? s.ApiBaseUrl,
                EquipmentId = Str(r, "equipmentId") ?? s.EquipmentId,
                TerminalId = Str(r, "terminalId") ?? s.TerminalId,
                RefreshSeconds = r.TryGetProperty("refreshSeconds", out var rs) && rs.TryGetInt32(out var v) ? v : s.RefreshSeconds,
            };
        }
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 뒤에 값이 필요합니다.");
            s = args[i] switch
            {
                "--demo" => s with { Demo = true },
                "--api" => s with { ApiBaseUrl = Next() },
                "--equipment" => s with { EquipmentId = Next() },
                "--user" => s with { User = Next() },
                "--capture" => s with { CapturePath = Next() },
                "--as-version" => s with { AsVersion = Next() }, // 시연·캡처용: 이 버전인 척 버전 확인(차단 화면 확인)
                "--terminal" => s with { TerminalId = Next() },
                _ => throw new ArgumentException($"알 수 없는 인자: {args[i]}"),
            };
        }
        if (!s.ApiBaseUrl.EndsWith('/')) s = s with { ApiBaseUrl = s.ApiBaseUrl + "/" };
        return s;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
