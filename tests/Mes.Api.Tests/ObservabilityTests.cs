using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mes.Collector.MesApi;
using Mes.Contracts;

namespace Mes.Api.Tests;

/// <summary>32단계: 헬스체크·운영 지표·Prometheus 노출. ready 는 DB 만, 업무 상태는 인증된 운영 엔드포인트.</summary>
public class ObservabilityTests
{
    [Fact]
    public async Task 라이브와_레디는_익명_업무상태와_메트릭은_인증필요()
    {
        using var f = new ApiFactory();
        var anon = f.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/ops/health")).StatusCode);

        var op = await f.ClientAs("op.park");
        var h = await op.GetFromJsonAsync<JsonElement>("/api/v1/ops/health");
        Assert.Equal("Healthy", h.GetProperty("status").GetString());
        Assert.Equal(6, h.GetProperty("findings").GetArrayLength()); // B-4 에서 collector 추가
    }

    [Fact]
    public async Task 수집기_이벤트가_지연지표와_프로메테우스_텍스트에_반영된다()
    {
        using var f = new ApiFactory();
        var collector = new HttpMesGateway(await f.ClientAs("svc.collector"));
        // 설비 발생 45초 뒤 도착(수집기 버퍼 재전송 상황) → p95 ≥ 30s 저하
        await collector.SendEventAsync(new EquipmentEventDto("AGR-01:s:1", "AGR-01", EquipmentEventType.StateChanged, f.Clock.UtcNow.AddSeconds(-45), State: 1, Sequence: 1), default);
        await collector.SendEventAsync(new EquipmentEventDto("AGR-01:s:2", "AGR-01", EquipmentEventType.StateChanged, f.Clock.UtcNow.AddSeconds(-2), State: 2, Sequence: 2), default);

        var sv = await f.ClientAs("sv.choi");
        var m = await sv.GetFromJsonAsync<JsonElement>("/api/v1/ops/metrics?windowMinutes=5");
        Assert.Equal(2, m.GetProperty("eventsInWindow").GetInt32());
        Assert.Equal(45, m.GetProperty("collectionLatency").GetProperty("p95Seconds").GetDouble());
        Assert.Equal(5, m.GetProperty("windowMinutes").GetInt32());

        var res = await sv.GetAsync("/metrics");
        Assert.Equal("text/plain", res.Content.Headers.ContentType!.MediaType);
        var text = await res.Content.ReadAsStringAsync();
        Assert.Contains("# TYPE mes_collection_latency_seconds gauge", text, StringComparison.Ordinal);
        Assert.Contains("mes_collection_latency_seconds{quantile=\"0.95\"} 45\n", text, StringComparison.Ordinal);
        Assert.Contains("mes_health_status{component=\"collection\"} 1\n", text, StringComparison.Ordinal);
        Assert.Contains("mes_outbox_messages{status=\"dead_letter\"} 0\n", text, StringComparison.Ordinal);
        // HTTP 요청 지표: 라벨은 경로 템플릿(트레이 ID 같은 값이 라벨로 새지 않는다)
        Assert.Contains("mes_http_request_duration_ms_count{method=\"POST\",route=\"/api/v1/equipment/events\",status=\"200\"}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AGR-01:s:1", text, StringComparison.Ordinal);
        Assert.All(text.Split('\n').Where(l => l.Length > 0 && l[0] != '#'), l => Assert.Matches(@"^[a-z_]+(\{.*\})? -?[0-9.]+$", l));
    }

    [Fact]
    public async Task 메트릭_익명허용_옵션()
    {
        using var f = new ApiFactory(settings: new() { ["Mes:Metrics:AllowAnonymous"] = "true" });
        var res = await f.CreateClient().GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("mes_terminals_active 0", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
