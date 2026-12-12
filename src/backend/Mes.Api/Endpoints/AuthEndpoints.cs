using Mes.Api.Security;
using Mes.Application.Abstractions;
using Mes.Domain.Security;

namespace Mes.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuth(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/auth").WithTags("인증");

        // 데모 로그인: 계정 선택만으로 토큰 발급. 운영에서는 Mes:Auth:DemoLogin=false + 사내 IdP(OIDC) — ADR-013
        g.MapPost("/token", (LoginRequest req, MesAuthOptions o, TokenIssuer issuer) =>
        {
            if (!o.DemoLogin) return Results.NotFound();
            if (!DemoUsers.All.TryGetValue(req.UserId, out var u))
                return Results.Problem(statusCode: 401, title: "알 수 없는 계정", detail: req.UserId);
            var (token, exp) = issuer.Issue(req.UserId, u.Roles, req.ReadOnly ? ReadScope.Value : u.Scope);
            var perms = Permissions(u.Roles);
            if (req.ReadOnly) perms = perms.Where(p => p == nameof(Permission.ViewDashboard)).ToList();
            return Results.Ok(new TokenResponse(token, exp, req.UserId, u.Roles.Select(r => r.ToString()).ToList(), perms));
        }).AllowAnonymous();

        g.MapGet("/demo-users", (MesAuthOptions o) => o.DemoLogin
                ? Results.Ok(DemoUsers.All.Select(kv => new DemoUserDto(kv.Key, kv.Value.Name, kv.Value.Roles.Select(r => r.ToString()).ToList())))
                : Results.NotFound())
            .AllowAnonymous();

        g.MapGet("/me", (ICurrentUser cu) => new MeResponse(cu.User.UserId, cu.User.Roles.Select(r => r.ToString()).ToList(), Permissions(cu.User.Roles)));
    }

    /// <summary>화면 메뉴·버튼 표시용(서버 판단이 최종 — 화면은 보조).</summary>
    public static List<string> Permissions(IEnumerable<Role> roles) =>
        Enum.GetValues<Permission>().Where(p => RolePermissions.Has(roles, p)).Select(p => p.ToString()).ToList();
}
