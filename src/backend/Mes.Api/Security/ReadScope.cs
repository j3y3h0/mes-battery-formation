namespace Mes.Api.Security;

/// <summary>
/// 읽기 전용 토큰(TODO B-3). 데모 로그인에서 <c>readOnly: true</c> 로 받으면 scope=<see cref="Value"/> 가 붙고,
/// 그 토큰으로는 역할이 무엇이든 GET·HEAD·OPTIONS 만 통과한다. MCP 서버 같은 자동화 도구에 사람의 쓰기 권한을 넘기지 않으려고.
/// 엔드포인트마다 표시하지 않고 메서드로 막는 이유는 읽기 전용 데모(<see cref="DemoReadOnlyMiddleware"/>)와 같다 — 새 쓰기 API 를 빠뜨릴 수 없게.
/// </summary>
public static class ReadScope
{
    public const string Value = "mes.read";
}

public sealed class ReadScopeMiddleware
{
    private static readonly HashSet<string> ReadMethods = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS" };
    private readonly RequestDelegate _next;

    public ReadScopeMiddleware(RequestDelegate next) => _next = next;

    public Task InvokeAsync(HttpContext ctx)
    {
        if (ReadMethods.Contains(ctx.Request.Method) || !ctx.User.HasClaim("scope", ReadScope.Value)) return _next(ctx);
        return Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "읽기 전용 토큰입니다",
            detail: "이 토큰(scope=mes.read)으로는 조회만 할 수 있습니다. 변경은 개인 계정으로 화면·단말에서 하세요.",
            type: "https://mes-formation.local/errors/read_only_token",
            extensions: new Dictionary<string, object?> { ["code"] = "read_only_token" }).ExecuteAsync(ctx);
    }
}
