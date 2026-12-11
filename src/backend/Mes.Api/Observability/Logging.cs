using System.Security.Claims;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Mes.Api.Observability;

/// <summary>
/// 구조화 로그(Serilog, 32단계). 기본은 사람이 읽는 콘솔, Mes:Logging:Json=true 면 한 줄 JSON(CLEF) — 로그 수집기(Loki/ELK) 용.
/// 모든 요청 로그에 TraceId(ProblemDetails 의 traceId 와 같은 값)·사용자·경로 템플릿을 붙여, 작업자가 본 오류 화면에서 서버 로그로 바로 찾아간다.
/// 비밀(토큰·비밀번호·연결 문자열)은 로그에 남기지 않는다: 요청 본문·헤더는 기록하지 않는다.
/// </summary>
public static class Logging
{
    public static void AddMesLogging(this WebApplicationBuilder builder)
    {
        var json = builder.Configuration.GetValue("Mes:Logging:Json", false);
        builder.Host.UseSerilog((ctx, services, lc) =>
        {
            lc.ReadFrom.Configuration(ctx.Configuration)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
                // 예외 → ProblemDetails 변환은 ProblemMapping 이 기록한다(4xx = Information, 500 = Error + 예외).
                // 미들웨어가 404·422 같은 업무 거절까지 'unhandled exception' Error 로 중복 기록하던 것을 끔(34단계 데모 실행에서 발견)
                .MinimumLevel.Override("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogEventLevel.Fatal)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("App", "Mes.Api");
            if (json) lc.WriteTo.Console(new RenderedCompactJsonFormatter());
            else lc.WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj} {Properties:j}{NewLine}{Exception}");
        }, preserveStaticLogger: true);
    }

    public static void UseMesRequestLogging(this WebApplication app) =>
        app.UseSerilogRequestLogging(o =>
        {
            // 정적 Log.Logger 를 바꾸지 않으므로(테스트에서 호스트 여럿이 동시에 뜸) 요청 로그도 호스트의 로거로 보낸다
            o.Logger = app.Services.GetService<Serilog.ILogger>();
            o.MessageTemplate = "HTTP {RequestMethod} {Route} → {StatusCode} {Elapsed:0.0}ms";
            o.GetLevel = (ctx, _, ex) =>
                ex is not null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
                : ctx.Request.Path.StartsWithSegments("/health") || ctx.Request.Path.StartsWithSegments("/metrics") ? LogEventLevel.Verbose
                : LogEventLevel.Information;
            o.EnrichDiagnosticContext = (diag, ctx) =>
            {
                diag.Set("Route", (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? ctx.Request.Path.Value ?? "");
                diag.Set("TraceId", System.Diagnostics.Activity.Current?.Id ?? ctx.TraceIdentifier);
                diag.Set("UserId", ctx.User.FindFirstValue("sub") ?? ctx.User.Identity?.Name ?? "anonymous");
            };
        });
}
