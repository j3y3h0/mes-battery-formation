using Mes.Api.Security;
using Mes.Application.Monitoring;
using Mes.Domain.Security;

namespace Mes.Api.Observability;

/// <summary>
/// 운영 관측 엔드포인트(32단계).
/// - /health/live : 프로세스 살아 있음(의존성 확인 없음)
/// - /health/ready: DB 연결만 — 오케스트레이터가 트래픽·재시작을 판단. ERP 장애로 MES 를 재시작하면 안 되므로 ERP 는 넣지 않는다.
/// - /api/v1/ops/health : 구성요소별 상태(수집·설비 통신·ERP 아웃박스·사유 입력·단말) — 운영자용, 인증 필요
/// - /api/v1/ops/metrics: 같은 지표 JSON(대시보드)
/// - /metrics           : Prometheus 텍스트. 기본 인증 필요, 내부망 스크레이퍼용으로 Mes:Metrics:AllowAnonymous=true 가능
/// </summary>
public static class OpsEndpoints
{
    public static void MapOps(this WebApplication app)
    {
        var ops = app.MapGroup("/api/v1/ops").WithTags("운영").RequirePermission(Permission.ViewDashboard);
        ops.MapGet("/metrics", (OpsMetricsService s, int? windowMinutes, CancellationToken ct) => s.GetAsync(Window(windowMinutes), ct));
        ops.MapGet("/collectors", (CollectorHeartbeatService s, CancellationToken ct) => s.ListAsync(ct)); // report §5-4
        ops.MapGet("/health", async (OpsMetricsService s, OpsThresholds t, CancellationToken ct) =>
        {
            var m = await s.GetAsync(null, ct);
            var f = OpsHealth.Evaluate(m, t);
            return Results.Ok(new { status = OpsHealth.Overall(f).ToString(), at = m.At, findings = f.Select(x => new { x.Component, Status = x.Status.ToString(), x.Message }) });
        });

        var prom = app.MapGet("/metrics", async (OpsMetricsService s, OpsThresholds t, RequestMetrics http, CancellationToken ct) =>
        {
            var m = await s.GetAsync(null, ct);
            return Results.Text(PrometheusText.Format(m, OpsHealth.Evaluate(m, t), http), PrometheusText.ContentType);
        }).WithTags("운영").ExcludeFromDescription();
        if (app.Configuration.GetValue("Mes:Metrics:AllowAnonymous", false)) prom.AllowAnonymous();
        else prom.RequirePermission(Permission.ViewDashboard);
    }

    private static TimeSpan? Window(int? minutes) => minutes is { } m ? TimeSpan.FromMinutes(Math.Clamp(m, 1, 24 * 60)) : null;
}
