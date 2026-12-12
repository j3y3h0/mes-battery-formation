using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mes.Api.Endpoints;
using Mes.Api.Realtime;
using Mes.Application.Abstractions;
using Mes.Application.WorkOrders;
using Mes.Collector.MesApi;
using Mes.Contracts;
using Mes.Domain.Security;
using Mes.Infrastructure.Seed;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Mes.Api.Tests;

/// <summary>28단계: 인증·권한, ProblemDetails, OpenAPI, 수집기 호환(실제 HttpMesGateway), SignalR, 작업 흐름(HTTP 만으로).</summary>
public class ApiTests : IDisposable
{
    private readonly ApiFactory _f = new();
    public void Dispose() => _f.Dispose();

    private static async Task<JsonElement> Problem(HttpResponseMessage r)
    {
        Assert.Equal("application/problem+json", r.Content.Headers.ContentType?.MediaType);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<string> NewErpWorkOrderAsync(string erpNo = "PO-2001")
    {
        await using var scope = _f.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var s = new WorkOrderService(sp.GetRequiredService<IMesDbContext>(), _f.Clock, new FixedCurrentUser(UserContext.System), sp.GetRequiredService<IIdGenerator>());
        return (await s.ReceiveFromErpAsync(new ErpWorkOrderDto(erpNo, FactorySeed.Item, 3200, new DateOnly(2026, 12, 1), "F1", "RELEASED"))).No;
    }

    [Fact]
    public async Task 인증없이는_401이고_헬스와_OpenAPI는_열려있다()
    {
        var c = _f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/" + EquipmentRoutes.Events, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health/ready")).StatusCode);

        var doc = await c.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var paths = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/" + EquipmentRoutes.Events, paths);
        Assert.Contains("/api/v1/work-orders/{no}/complete", paths);
        Assert.Contains("/api/v1/erp/outbox/{id}/requeue", paths);
        Assert.True(doc.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _));
    }

    [Fact]
    public async Task 데모로그인_토큰에는_역할과_권한이_들어가고_모르는_계정은_401()
    {
        var c = _f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/v1/auth/token", new LoginRequest("nobody"))).StatusCode);
        var users = await c.GetFromJsonAsync<List<DemoUserDto>>("/api/v1/auth/demo-users");
        Assert.Contains(users!, u => u.UserId == "qa.lee" && u.Roles.SequenceEqual(new[] { "Quality" }));

        var qa = await _f.ClientAs("qa.lee");
        var me = await qa.GetFromJsonAsync<MeResponse>("/api/v1/auth/me");
        Assert.Equal("qa.lee", me!.UserId);
        Assert.Contains("ApproveRecipe", me.Permissions);
        Assert.DoesNotContain("AuthorRecipe", me.Permissions); // 작성/승인 분리
    }

    [Fact]
    public async Task 만료된_토큰은_401()
    {
        var op = await _f.ClientAs("op.park");
        Assert.Equal(HttpStatusCode.OK, (await op.GetAsync("/api/v1/auth/me")).StatusCode);
        _f.Clock.Advance(TimeSpan.FromHours(12) + TimeSpan.FromMinutes(2)); // 한 교대 + 여유(12h) + 허용 오차(1분) 초과
        Assert.Equal(HttpStatusCode.Unauthorized, (await op.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task 데모로그인을_끄면_토큰_발급_경로가_없다()
    {
        using var f = new ApiFactory(settings: new() { ["Mes:Auth:DemoLogin"] = "false" });
        var r = await f.CreateClient().PostAsJsonAsync("/api/v1/auth/token", new LoginRequest("op.park"));
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task 권한없음은_403_없는대상은_404_업무규칙은_422_ProblemDetails()
    {
        var op = await _f.ClientAs("op.park");
        var r403 = await op.PostAsync("/api/v1/recipes/FORM-P55/versions/1/approve", null); // 작업자는 승인 정책 없음
        Assert.Equal(HttpStatusCode.Forbidden, r403.StatusCode);

        var r404 = await op.GetAsync("/api/v1/work-orders/WO-NOPE");
        Assert.Equal(HttpStatusCode.NotFound, r404.StatusCode);
        var p404 = await Problem(r404);
        Assert.Equal("not_found", p404.GetProperty("code").GetString());
        Assert.StartsWith("00-", p404.GetProperty("traceId").GetString(), StringComparison.Ordinal); // W3C 추적 ID = 요청 로그 TraceId

        var wo = await NewErpWorkOrderAsync();
        var sv = await _f.ClientAs("sv.choi");
        var r422 = await sv.PostAsync($"/api/v1/work-orders/{wo}/complete", null); // 계획 상태에서 완료 불가
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r422.StatusCode);
        Assert.StartsWith("https://mes-formation.local/errors/", (await Problem(r422)).GetProperty("type").GetString(), StringComparison.Ordinal);

        // 서비스 안의 권한 검사(두 번째 겹)도 403 ProblemDetails 로
        var maint = await _f.ClientAs("maint.kim");
        var r = await maint.PostAsync($"/api/v1/work-orders/{wo}/release", null); // ViewDashboard 는 있지만 ManageWorkOrder 없음
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("forbidden", (await Problem(r)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task 수집기_HttpMesGateway가_API와_그대로_호환된다()
    {
        var http = await _f.ClientAs("svc.collector");
        var gw = new HttpMesGateway(http);

        // 등록 안 된 트레이: MES 404 → 수집기는 '시작 거부'로 바꿔 설비에 전달(fail-safe)
        var denied = await gw.RequestStartPermitAsync(new StartPermitRequest("CHG-01", "T-UNKNOWN", FactorySeed.FormationRecipe, 1, new Dictionary<string, double>()), default);
        Assert.False(denied.Allowed);
        Assert.Contains(denied.Violations, v => v.StartsWith("MES 404", StringComparison.Ordinal));

        var e = new EquipmentEventDto("CHG-01:state:1", "CHG-01", EquipmentEventType.StateChanged, _f.Clock.UtcNow, State: 1, Sequence: 1);
        Assert.Equal(EventHandleOutcome.Processed, (await gw.SendEventAsync(e, default)).Outcome);
        Assert.Equal(EventHandleOutcome.Duplicate, (await gw.SendEventAsync(e, default)).Outcome); // 재전송 멱등

        // 사람 계정으로 설비 경로 호출 불가 / 서비스 계정으로 화면 API 불가
        var op = await _f.ClientAs("op.park");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/" + EquipmentRoutes.Events, e)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/v1/dashboard")).StatusCode);
    }

    [Fact]
    public async Task 설비_이벤트가_SignalR로_현황판에_밀려온다()
    {
        var token = await _f.TokenFor("op.park");
        var server = _f.Server;
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, ShopfloorHub.Path), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            }).Build();
        var got = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<JsonElement>(SignalRNotifier.EquipmentStatusChangedEvent, x => got.TrySetResult(x));
        await hub.StartAsync();

        var gw = new HttpMesGateway(await _f.ClientAs("svc.collector"));
        await gw.SendEventAsync(new EquipmentEventDto("CHG-02:state:1", "CHG-02", EquipmentEventType.StateChanged, _f.Clock.UtcNow, State: 1, Sequence: 1), default);

        var msg = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(("CHG-02", "Running"), (msg.GetProperty("equipmentId").GetString(), msg.GetProperty("state").GetString()));

        var op = await _f.ClientAs("op.park");
        var board = await op.GetFromJsonAsync<JsonElement>("/api/v1/dashboard");
        var chg2 = board.GetProperty("equipment").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "CHG-02");
        Assert.Equal("Running", chg2.GetProperty("state").GetString());
    }

    [Fact]
    public async Task 허브도_토큰이_없으면_연결할_수_없다()
    {
        var server = _f.Server;
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, ShopfloorHub.Path), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
            }).Build();
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => hub.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task 수집기_하트비트는_서비스_계정만_보내고_운영_지표와_Prometheus_에_보인다()
    {
        var hb = new CollectorHeartbeatDto("COL-F1", _f.Clock.UtcNow, 5, 1, 42.5, 8, 0, "1.0");
        var op = await _f.ClientAs("op.park");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.PostAsJsonAsync("/" + EquipmentRoutes.Heartbeat, hb)).StatusCode);
        var col = await _f.ClientAs("svc.collector");
        Assert.Equal(HttpStatusCode.NoContent, (await col.PostAsJsonAsync("/" + EquipmentRoutes.Heartbeat, hb)).StatusCode);

        var list = await op.GetFromJsonAsync<JsonElement>("/api/v1/ops/collectors");
        Assert.Equal(5, list[0].GetProperty("bufferPending").GetInt32());
        var health = await op.GetFromJsonAsync<JsonElement>("/api/v1/ops/health");
        Assert.Contains(health.GetProperty("findings").EnumerateArray(), x => x.GetProperty("component").GetString() == "collector" && x.GetProperty("status").GetString() == "Degraded");
        var prom = await (await op.GetAsync("/metrics")).Content.ReadAsStringAsync();
        Assert.Contains("mes_collector_buffer_pending 5", prom, StringComparison.Ordinal);
        Assert.Contains("mes_collector_dead_letters 1", prom, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 정비_권고는_조회_권한으로_받고_구간이_틀리면_422()
    {
        var op = await _f.ClientAs("op.park");
        var r = await op.GetFromJsonAsync<JsonElement>("/api/v1/maintenance/advice");
        Assert.Equal("EWMA(λ 0.2, L 3.45)", r.GetProperty("method").GetString());
        Assert.Equal(4, r.GetProperty("equipment").GetArrayLength()); // 충방전기 4대(데이터가 없어 기준 부족 표시)
        Assert.Empty(r.GetProperty("advices").EnumerateArray());
        var bad = await op.GetAsync("/api/v1/maintenance/advice?from=2026-10-01T00:00:00Z&to=2026-12-01T00:00:00Z");
        Assert.Equal((HttpStatusCode)422, bad.StatusCode);
        Assert.Equal("pdm_range", (await Problem(bad)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.CreateClient().GetAsync("/api/v1/maintenance/advice")).StatusCode);
    }

    [Fact]
    public async Task 디지털_트윈은_현황판_설비_상태와_트레이_위치를_한_번에_준다()
    {
        var op = await _f.ClientAs("op.park");
        var twin = await op.GetFromJsonAsync<JsonElement>("/api/v1/twin");
        var board = await op.GetFromJsonAsync<JsonElement>("/api/v1/dashboard");
        Assert.Equal(board.GetProperty("equipment").GetArrayLength(), twin.GetProperty("equipment").GetArrayLength());
        Assert.Equal(JsonValueKind.Array, twin.GetProperty("trays").ValueKind);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.CreateClient().GetAsync("/api/v1/twin")).StatusCode);
    }

    [Fact]
    public async Task APS_제안은_조회_권한으로_받고_CP_SAT_가_대기_트레이를_배정한다()
    {
        var wo = await NewErpWorkOrderAsync("PO-APS1");
        var sv = await _f.ClientAs("sv.choi");
        await sv.PostAsync($"/api/v1/work-orders/{wo}/release", null);
        var op = await _f.ClientAs("op.park");
        foreach (var t in new[] { "T0701", "T0702" })
            Assert.Equal(HttpStatusCode.OK, (await op.PostAsJsonAsync("/api/v1/trays",
                new { trayId = t, workOrderNo = wo, cellIds = Enumerable.Range(1, 4).Select(i => $"CF12612{t[3..]}{i:D6}").ToList() })).StatusCode);

        var r = await sv.GetAsync("/api/v1/aps/proposal");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["T0701", "T0702"], body.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("trayId").GetString()).Order());
        Assert.StartsWith("CP-SAT", body.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _f.CreateClient().GetAsync("/api/v1/aps/proposal")).StatusCode);
    }

    [Fact]
    public async Task 작업지시부터_화성시작까지_HTTP만으로_흐르고_감사에_개인계정이_남는다()
    {
        var wo = await NewErpWorkOrderAsync();
        var sv = await _f.ClientAs("sv.choi");
        Assert.Equal("Released", (await (await sv.PostAsync($"/api/v1/work-orders/{wo}/release", null)).Content.ReadFromJsonAsync<WorkOrderDto>())!.Status);

        var op = await _f.ClientAs("op.park");
        var cells = Enumerable.Range(1, 32).Select(i => $"CF1261201{i:D6}").ToList();
        var recv = await op.PostAsJsonAsync("/api/v1/trays", new { trayId = "T0001", workOrderNo = wo, cellIds = cells });
        Assert.Equal(HttpStatusCode.OK, recv.StatusCode);

        var gw = new HttpMesGateway(await _f.ClientAs("svc.collector"));
        var permit = await gw.RequestStartPermitAsync(new StartPermitRequest("CHG-01", "T0001", FactorySeed.FormationRecipe, 1,
            Mes.Domain.MasterData.FormationRecipeParameters.StandardP55().ToDictionary(p => p.Name, p => p.Target)), default);
        Assert.True(permit.Allowed, string.Join(", ", permit.Violations));

        var cell = await op.GetFromJsonAsync<JsonElement>($"/api/v1/cells/{cells[0]}");
        Assert.Equal("InProcess", cell.GetProperty("status").GetString());
        var trace = await op.GetFromJsonAsync<JsonElement>($"/api/v1/cells/{cells[0]}/trace");
        Assert.Equal("CHG-01", trace.GetProperty("steps")[0].GetProperty("equipmentId").GetString());

        var admin = await _f.ClientAs("admin.it");
        var audit = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/audit?entityKey={wo}");
        Assert.Contains(audit.GetProperty("items").EnumerateArray(), a => a.GetProperty("actor").GetString() == "sv.choi");
        Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync("/api/v1/audit")).StatusCode);
    }

    [Fact]
    public async Task ERP_연동_운영_API는_관리자만이고_ERP_미설정이면_대사는_503()
    {
        var admin = await _f.ClientAs("admin.it");
        var stats = await admin.GetFromJsonAsync<JsonElement>("/api/v1/erp/outbox/stats");
        Assert.Equal(0, stats.GetProperty("deadLetter").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await (await _f.ClientAs("sv.choi")).GetAsync("/api/v1/erp/outbox")).StatusCode);

        var r = await admin.PostAsync("/api/v1/erp/reconciliation", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("erp_unavailable", (await Problem(r)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.GetAsync("/api/v1/erp/reconciliation/latest")).StatusCode);
    }

    [Fact]
    public void ERP_주소가_있으면_HTTP_클라이언트와_주기작업이_등록된다()
    {
        using var f = new ApiFactory(settings: new() { ["Mes:Erp:BaseUrl"] = "http://erp.invalid/", ["Mes:Workers:Enabled"] = "false" });
        using var scope = f.Services.CreateScope();
        Assert.IsType<Mes.Infrastructure.Integration.HttpErpClient>(scope.ServiceProvider.GetRequiredService<Mes.Application.Integration.IErpClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Mes.Application.Integration.OutboxDispatcher>());

        using var f2 = new ApiFactory(settings: new() { ["Mes:Erp:BaseUrl"] = "http://erp.invalid/" });
        var hosted = f2.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().Select(h => h.GetType().Name).ToList();
        Assert.Contains("OutboxDispatchWorker", hosted);
        Assert.Contains("ErpWorkOrderSyncWorker", hosted);
        Assert.Contains("StockReconciliationWorker", hosted);
    }
}
