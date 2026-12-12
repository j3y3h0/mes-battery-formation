using Mes.Api.Realtime;

namespace Mes.Api.Security;

/// <summary>공개 데모 설정(TODO A-2). 기본은 꺼짐 — 로컬 데모·테스트는 그대로 쓰기 가능.</summary>
public sealed class DemoModeOptions
{
    /// <summary>true 면 사람의 쓰기 요청(POST·PUT·PATCH·DELETE)을 모두 403 으로 거절. 로그인·SignalR·수집기 서비스 계정만 통과.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>로그인 화면의 '게스트로 둘러보기' 계정. 메뉴가 가장 많은 현장 역할(반장).</summary>
    public string GuestUserId { get; set; } = "sv.choi";
}

/// <summary>
/// 읽기 전용 데모 미들웨어. 인증 뒤·권한 검사 앞에 둔다: 사용자를 알아야 수집기를 통과시키고,
/// 권한 검사보다 먼저 거절해야 "권한 없음"과 "데모라서 막힘"이 섞이지 않는다.
/// 엔드포인트마다 표시하지 않고 HTTP 메서드로 막는 이유: 새 쓰기 엔드포인트를 추가해도 빠뜨릴 수 없게(테스트가 전수 확인).
/// </summary>
public sealed class DemoReadOnlyMiddleware
{
    private static readonly HashSet<string> ReadMethods = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS" };
    private readonly RequestDelegate _next;
    private readonly DemoModeOptions _o;

    public DemoReadOnlyMiddleware(RequestDelegate next, DemoModeOptions o)
    {
        _next = next;
        _o = o;
    }

    public Task InvokeAsync(HttpContext ctx)
    {
        if (!_o.ReadOnly || ReadMethods.Contains(ctx.Request.Method) || Allowed(ctx)) return _next(ctx);
        return Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "읽기 전용 데모입니다",
            detail: "공개 데모에서는 조회만 할 수 있습니다. 쓰기 흐름은 로컬 데모(scripts/demo.sh)에서 확인하세요.",
            type: "https://mes-formation.local/errors/demo_read_only",
            extensions: new Dictionary<string, object?> { ["code"] = "demo_read_only" }).ExecuteAsync(ctx);
    }

    private static bool Allowed(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        return path.Equals("/api/v1/auth/token", StringComparison.OrdinalIgnoreCase)          // 로그인
            || path.StartsWithSegments(ShopfloorHub.Path, StringComparison.OrdinalIgnoreCase) // SignalR 협상·전송(서버 → 화면 알림만)
            || ctx.User.HasClaim("scope", DemoUsers.CollectorScope);                         // 가상 라인(수집기)은 계속 돈다
    }
}
