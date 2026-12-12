using System.Globalization;
using System.Text;
using Mes.Application.Monitoring;

namespace Mes.Api.Observability;

/// <summary>Prometheus 텍스트 노출 형식(0.0.4). 업무 지표(OpsMetricsDto) + HTTP 요청 지표.</summary>
public static class PrometheusText
{
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

    public static string Format(OpsMetricsDto m, IReadOnlyList<OpsFinding> findings, RequestMetrics? http)
    {
        ArgumentNullException.ThrowIfNull(m);
        var sb = new StringBuilder();
        Gauge(sb, "mes_collection_latency_seconds", "설비 발생→MES 수신 지연(최근 창, 백분위)", new[]
        {
            ("quantile=\"0.5\"", m.CollectionLatency.P50Seconds), ("quantile=\"0.95\"", m.CollectionLatency.P95Seconds), ("quantile=\"1\"", m.CollectionLatency.MaxSeconds),
        });
        Gauge(sb, "mes_collection_events_window", "최근 창에 수신한 설비 이벤트 수", m.EventsInWindow);
        Gauge(sb, "mes_collection_events_per_minute", "설비 이벤트 처리량(건/분)", m.EventsPerMinute);
        Gauge(sb, "mes_equipment_stale", "통신 확인 필요 설비 수(가동 중 사이클 시간+여유 동안 무이벤트)", m.StaleEquipment);
        Gauge(sb, "mes_equipment_offline", "통신 두절 설비 수", m.OfflineEquipment);
        Gauge(sb, "mes_outbox_messages", "ERP 아웃박스 메시지 수(상태별)", new[]
        {
            ("status=\"pending\"", (double?)m.OutboxPending), ("status=\"failed\"", m.OutboxFailed), ("status=\"dead_letter\"", m.OutboxDeadLetter),
        });
        Gauge(sb, "mes_outbox_oldest_unsent_seconds", "가장 오래된 미전송 메시지 나이(없으면 0)", m.OutboxOldestUnsentSeconds ?? 0);
        Gauge(sb, "mes_alarms_critical_active", "활성 치명 알람(근본 원인만)", m.ActiveCriticalAlarms);
        Gauge(sb, "mes_downtime_awaiting_reason", "사유 입력 대기 비가동", new[] { ("overdue=\"false\"", (double?)(m.DowntimeAwaitingReason - m.DowntimeOverdue)), ("overdue=\"true\"", m.DowntimeOverdue) });
        Gauge(sb, "mes_terminals_active", "활성 단말 수(7일 내 체크인)", m.ActiveTerminals);
        Gauge(sb, "mes_terminals_outdated_ratio", "구버전 단말 비율(AS-08)", m.TerminalOutdatedRatio);
        Gauge(sb, "mes_terminals_required_update", "필수 업데이트 대상 단말 수", m.TerminalRequiredUpdate);
        Gauge(sb, "mes_collectors", "하트비트를 보낸 수집기 수(report §5-4)", m.Collectors);
        Gauge(sb, "mes_collectors_stale", "하트비트가 90 s 넘게 끊긴 수집기 수", m.CollectorsStale);
        Gauge(sb, "mes_collector_buffer_pending", "수집기 디스크 버퍼 미전송 이벤트 합", m.CollectorBufferPending);
        Gauge(sb, "mes_collector_dead_letters", "수집기 실패 큐 합", m.CollectorDeadLetters);
        Gauge(sb, "mes_collector_oldest_pending_seconds", "수집기 버퍼의 가장 오래된 미전송 나이(초)", m.CollectorOldestPendingSeconds);
        Gauge(sb, "mes_health_status", "구성요소 상태(0 정상, 1 저하, 2 이상)",
            findings.Select(f => ($"component=\"{Escape(f.Component)}\"", (double?)(int)f.Status)).ToArray());

        if (http is not null)
        {
            var snap = http.Snapshot();
            sb.Append("# HELP mes_http_request_duration_ms HTTP 요청 처리 시간(ms)\n# TYPE mes_http_request_duration_ms histogram\n");
            foreach (var ((method, route, status), s) in snap)
            {
                var l = $"method=\"{method}\",route=\"{Escape(route)}\",status=\"{status}\"";
                for (var i = 0; i < RequestMetrics.BucketsMs.Length; i++)
                    sb.Append(CultureInfo.InvariantCulture, $"mes_http_request_duration_ms_bucket{{{l},le=\"{RequestMetrics.BucketsMs[i]}\"}} {s.Bucket(i)}\n");
                sb.Append(CultureInfo.InvariantCulture, $"mes_http_request_duration_ms_bucket{{{l},le=\"+Inf\"}} {s.CountValue}\n");
                sb.Append(CultureInfo.InvariantCulture, $"mes_http_request_duration_ms_sum{{{l}}} {s.SumMs:0.###}\n");
                sb.Append(CultureInfo.InvariantCulture, $"mes_http_request_duration_ms_count{{{l}}} {s.CountValue}\n");
            }
        }
        return sb.ToString();
    }

    private static void Gauge(StringBuilder sb, string name, string help, double? value) => Gauge(sb, name, help, new[] { ("", value) });

    private static void Gauge(StringBuilder sb, string name, string help, (string Labels, double? Value)[] values)
    {
        sb.Append(CultureInfo.InvariantCulture, $"# HELP {name} {help}\n# TYPE {name} gauge\n");
        foreach (var (labels, v) in values)
        {
            if (v is null) continue; // 값이 없으면(표본 없음) 시계열을 내지 않는다 — 0 으로 오해하지 않게
            sb.Append(name);
            if (labels.Length > 0) sb.Append('{').Append(labels).Append('}');
            sb.Append(' ').Append(v.Value.ToString("0.####", CultureInfo.InvariantCulture)).Append('\n');
        }
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
