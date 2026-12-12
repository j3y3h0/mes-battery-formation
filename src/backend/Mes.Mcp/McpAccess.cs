using System.Text;
using System.Text.Json;
using Mes.Domain.Security;

namespace Mes.Mcp;

/// <summary>토큰 검사 결과. Ok 가 아니면 Code(mcp_token_*)와 사람이 읽는 사유.</summary>
public sealed record McpAccessResult(bool Ok, string Code, string Message, string? UserId, IReadOnlyList<Role> Roles, DateTimeOffset? ExpiresAt);

/// <summary>
/// MCP 서버가 받는 토큰의 조건(TODO B-3). 서명은 API 가 매 요청 검증하므로 여기서는 다시 하지 않는다(서명 키를 MCP 프로세스에 두지 않으려고).
/// 여기서 거르는 것은 "쓰기 권한이 섞인 토큰을 도구에 넘기는 실수"다:
/// 1) 읽기 전용 scope(mes.read) 필수 — API 가 그 토큰의 GET 외 요청을 403 으로 막는다.
/// 2) 역할이 ViewDashboard 권한을 가져야 한다(역할-권한 표 <see cref="RolePermissions"/>).
/// 3) 만료 전.
/// </summary>
public static class McpAccess
{
    public const string ReadScope = "mes.read";
    private const string RoleUri = "http://schemas.microsoft.com/ws/2008/06/identity/claims/role";

    public static McpAccessResult Check(string? token, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(token))
            return Fail("mcp_token_missing", "MES_MCP_TOKEN 이 없습니다. 데모 로그인에서 readOnly=true 로 받은 토큰을 넣으세요.");
        var parts = token.Split('.');
        JsonElement payload;
        try
        {
            if (parts.Length != 3) throw new FormatException();
            payload = JsonDocument.Parse(Base64Url(parts[1])).RootElement;
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException)
        {
            return Fail("mcp_token_format", "JWT 형식이 아닙니다.");
        }

        var userId = Str(payload, "sub");
        var scopes = Values(payload, "scope").SelectMany(s => s.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var roles = Values(payload, "role").Concat(Values(payload, RoleUri))
            .Select(r => Enum.TryParse<Role>(r, out var x) ? x : (Role?)null).Where(r => r is not null).Select(r => r!.Value).Distinct().ToList();
        DateTimeOffset? exp = payload.TryGetProperty("exp", out var e2) && e2.TryGetInt64(out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : null;

        if (exp is null || exp <= now) return Fail("mcp_token_expired", "토큰이 만료됐거나 만료 시각이 없습니다.", userId, roles, exp);
        if (!scopes.Contains(ReadScope, StringComparer.Ordinal))
            return Fail("mcp_token_scope", "읽기 전용 토큰(scope=mes.read)만 받습니다. 쓰기 권한이 있는 일반 토큰은 도구에 넘기지 마세요.", userId, roles, exp);
        if (!RolePermissions.Has(roles, Permission.ViewDashboard))
            return Fail("mcp_token_permission", "역할에 ViewDashboard 권한이 없습니다.", userId, roles, exp);
        return new McpAccessResult(true, "ok", "ok", userId, roles, exp);
    }

    private static McpAccessResult Fail(string code, string msg, string? user = null, IReadOnlyList<Role>? roles = null, DateTimeOffset? exp = null) =>
        new(false, code, msg, user, roles ?? [], exp);

    private static string Base64Url(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/');
        b = b.PadRight(b.Length + ((4 - b.Length % 4) % 4), '=');
        return Encoding.UTF8.GetString(Convert.FromBase64String(b));
    }

    private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IEnumerable<string> Values(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var v)) yield break;
        if (v.ValueKind == JsonValueKind.String) yield return v.GetString()!;
        else if (v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String) yield return x.GetString()!;
    }
}
