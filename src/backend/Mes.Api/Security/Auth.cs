using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Mes.Application.Abstractions;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace Mes.Api.Security;

public sealed class MesAuthOptions
{
    /// <summary>HMAC 서명 키(32바이트 이상). 비우면 프로세스마다 임의 키 — 재시작하면 토큰이 무효(데모 전용). 운영은 환경변수/비밀 저장소.</summary>
    public string? SigningKey { get; set; }
    public string Issuer { get; set; } = "mes-formation";
    public string Audience { get; set; } = "mes-formation";
    public int TokenMinutes { get; set; } = 12 * 60; // 한 교대 + 여유
    /// <summary>데모 로그인(비밀번호 없이 데모 계정 선택). 운영에서는 끄고 사내 IdP(OIDC)를 쓴다 — ADR-013.</summary>
    public bool DemoLogin { get; set; } = true;
}

/// <summary>데모 계정. 공용 계정이 없다는 원칙(AS-11)을 데모에서도 지킨다: 역할마다 개인 계정.</summary>
public static class DemoUsers
{
    public const string CollectorScope = "equipment";

    public static readonly IReadOnlyDictionary<string, (string Name, Role[] Roles, string? Scope)> All =
        new Dictionary<string, (string, Role[], string?)>(StringComparer.Ordinal)
        {
            ["op.park"] = ("박작업(작업자)", [Role.Operator], null),
            ["sv.choi"] = ("최반장(반장)", [Role.Supervisor], null),
            ["qa.lee"] = ("이품질(품질)", [Role.Quality], null),
            ["qa.jung"] = ("정품질(품질)", [Role.Quality], null),
            ["maint.kim"] = ("김설비(설비)", [Role.Maintenance], null),
            ["admin.it"] = ("관리자(IT)", [Role.Admin], null),
            ["svc.collector"] = ("수집기 서비스 계정", [], CollectorScope),
        };
}

public sealed class TokenIssuer
{
    private readonly MesAuthOptions _o;
    private readonly SymmetricSecurityKey _key;
    private readonly IClock _clock;

    public TokenIssuer(MesAuthOptions o, SymmetricSecurityKey key, IClock clock)
    {
        _o = o;
        _key = key;
        _clock = clock;
    }

    public (string Token, DateTimeOffset ExpiresAt) Issue(string userId, IEnumerable<Role> roles, string? scope)
    {
        var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, userId), new(ClaimTypes.Name, userId) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r.ToString())));
        if (scope is not null) claims.Add(new Claim("scope", scope));
        var now = _clock.UtcNow;
        var exp = now.AddMinutes(_o.TokenMinutes);
        var jwt = new JwtSecurityToken(_o.Issuer, _o.Audience, claims, now.UtcDateTime, exp.UtcDateTime,
            new SigningCredentials(_key, SecurityAlgorithms.HmacSha256));
        return (new JwtSecurityTokenHandler().WriteToken(jwt), exp);
    }
}

/// <summary>HTTP 요청의 사용자 → 도메인 UserContext. 요청 밖(백그라운드 작업)은 System.</summary>
public sealed class HttpCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _http;
    public HttpCurrentUser(IHttpContextAccessor http) => _http = http;

    public UserContext User
    {
        get
        {
            var p = _http.HttpContext?.User;
            if (p is null) return UserContext.System;
            if (p.Identity?.IsAuthenticated != true) return new UserContext("anonymous", new HashSet<Role>());
            var roles = p.FindAll(ClaimTypes.Role).Select(c => Enum.TryParse<Role>(c.Value, out var r) ? r : (Role?)null)
                .Where(r => r is not null).Select(r => r!.Value).ToHashSet();
            return new UserContext(p.Identity.Name ?? "unknown", roles);
        }
    }
}

public static class AuthSetup
{
    public const string EquipmentPolicy = "equipment";
    public static string PolicyFor(Permission p) => "perm:" + p;

    public static void AddMesAuth(this WebApplicationBuilder b)
    {
        var o = b.Configuration.GetSection("Mes:Auth").Get<MesAuthOptions>() ?? new MesAuthOptions();
        byte[] keyBytes;
        if (string.IsNullOrWhiteSpace(o.SigningKey))
        {
            keyBytes = RandomNumberGenerator.GetBytes(32);
            Console.WriteLine("[auth] Mes:Auth:SigningKey 미설정 → 임시 키(재시작 시 토큰 무효, 데모 전용)");
        }
        else
        {
            keyBytes = Encoding.UTF8.GetBytes(o.SigningKey);
            if (keyBytes.Length < 32) throw new InvalidOperationException("Mes:Auth:SigningKey 는 32바이트 이상이어야 합니다.");
        }
        var key = new SymmetricSecurityKey(keyBytes);
        b.Services.AddSingleton(o);
        b.Services.AddSingleton(key);
        b.Services.AddSingleton<TokenIssuer>();
        b.Services.AddHttpContextAccessor();
        b.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

        JwtSecurityTokenHandler.DefaultMapInboundClaims = false;
        b.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(j =>
        {
            j.MapInboundClaims = false;
            j.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = o.Issuer,
                ValidAudience = o.Audience,
                IssuerSigningKey = key,
                NameClaimType = ClaimTypes.Name,
                RoleClaimType = ClaimTypes.Role,
                ClockSkew = TimeSpan.FromMinutes(1),
            };
            // SignalR: 브라우저 WebSocket 은 헤더를 못 붙이므로 쿼리 access_token 허용(허브 경로만)
            j.Events = new JwtBearerEvents
            {
                OnMessageReceived = ctx =>
                {
                    if (ctx.Request.Path.StartsWithSegments("/hubs", StringComparison.Ordinal) && ctx.Request.Query.TryGetValue("access_token", out var t))
                        ctx.Token = t;
                    return Task.CompletedTask;
                },
            };
        });
        // 만료 검사도 IClock 기준(테스트 고정 시계·시뮬레이션 배속과 일관). 운영은 SystemClock 이라 동일
        b.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<IClock>((j, clock) =>
            j.TokenValidationParameters.LifetimeValidator = (notBefore, expires, _, p) =>
            {
                var now = clock.UtcNow.UtcDateTime;
                return (notBefore is null || notBefore.Value - p.ClockSkew <= now) && (expires is null || now <= expires.Value + p.ClockSkew);
            });
        b.Services.AddAuthorization(a =>
        {
            // 기본: 인증 필수(명시적으로 AllowAnonymous 인 곳만 예외)
            a.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            a.AddPolicy(EquipmentPolicy, p => p.RequireClaim("scope", DemoUsers.CollectorScope));
            // 권한 정책은 역할-권한 표(RolePermissions)에서 생성 → API·웹 메뉴·도메인이 같은 정의
            foreach (var perm in Enum.GetValues<Permission>())
            {
                var roles = RolePermissions.Matrix.Where(kv => kv.Value.Contains(perm)).Select(kv => kv.Key.ToString()).ToArray();
                a.AddPolicy(PolicyFor(perm), p => p.RequireRole(roles));
            }
        });
    }

    public static TBuilder RequirePermission<TBuilder>(this TBuilder b, Permission p) where TBuilder : IEndpointConventionBuilder =>
        b.RequireAuthorization(PolicyFor(p));
}
