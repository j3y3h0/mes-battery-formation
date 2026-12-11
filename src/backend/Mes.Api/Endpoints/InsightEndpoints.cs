using Mes.Api.Security;
using Mes.Application.Insights;
using Mes.Domain.Common;
using Mes.Domain.Security;

namespace Mes.Api.Endpoints;

/// <summary>
/// 인사이트(36단계, 규칙·통계). 조회 전용 — 인사이트는 홀드·레시피 변경 같은 조치를 직접 하지 않는다(사람 승인, docs/AI.md).
/// 기간을 안 주면 최근 24시간.
/// </summary>
public static class InsightEndpoints
{
    public static void MapInsights(this WebApplication app)
    {
        var g = app.MapGroup("/api/v1/insights").WithTags("인사이트").RequirePermission(Permission.ViewDashboard);
        g.MapGet("/defects", (IInsightProvider p, IClock c, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
        {
            var (f, t) = Range(c, from, to);
            return p.AnalyzeDefectsAsync(f, t, ct);
        });
        g.MapGet("/downtime", (IInsightProvider p, IClock c, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
        {
            var (f, t) = Range(c, from, to);
            return p.SummarizeDowntimeAsync(f, t, ct);
        });
        g.MapGet("/daily", (IInsightProvider p, DateOnly day, CancellationToken ct) => p.DailyReportAsync(day, ct));
        g.MapGet("/daily.md", async (IInsightProvider p, DateOnly day, CancellationToken ct) =>
            Results.Text((await p.DailyReportAsync(day, ct)).ToMarkdown(), "text/markdown; charset=utf-8"));
    }

    private static (DateTimeOffset From, DateTimeOffset To) Range(IClock c, DateTimeOffset? from, DateTimeOffset? to)
    {
        var t = to ?? c.UtcNow;
        var f = from ?? t.AddHours(-24);
        if (t - f > TimeSpan.FromDays(31))
            throw new DomainException("insight_range_too_long", "인사이트 분석 구간은 31일 이하로 지정하세요.");
        return (f, t);
    }
}
