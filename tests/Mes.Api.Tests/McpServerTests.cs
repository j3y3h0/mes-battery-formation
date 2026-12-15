using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Mes.Api.Endpoints;
using Mes.Application.Abstractions;
using Mes.Application.Insights;
using Mes.Application.WorkOrders;
using Mes.Collector.MesApi;
using Mes.Contracts;
using Mes.Domain.Security;
using Mes.Infrastructure.Seed;
using Mes.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Mes.Api.Tests;

/// <summary>
/// TODO B-3: MES 조회용 MCP 서버. 실제 API(TestServer) 위에 실제 MCP 프로토콜(메모리 파이프)로 붙여서 확인한다:
/// 읽기 전용 토큰만 받고, 도구는 전부 조회 전용이며, 모든 문장의 숫자가 근거에 있다.
/// </summary>
public class McpServerTests : IDisposable
{
    private static readonly string[] Expected = ["daily_report", "defect_spike", "downtime_pareto", "equipment_status", "oee", "spc_alarms", "trace_cell"];
    private readonly ApiFactory _f = new();
    public void Dispose() => _f.Dispose();

    private async Task<string> Token(string userId, bool readOnly)
    {
        using var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/v1/auth/token", new LoginRequest(userId, ReadOnly: readOnly));
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
    }

    private async Task<HttpClient> Bearer(string token)
    {
        await Task.CompletedTask;
        var c = _f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    /// <summary>서버와 클라이언트를 파이프 두 개로 잇는다(stdio 와 같은 스트림 전송).</summary>
    private static async Task<(McpClient Client, IAsyncDisposable Server)> ConnectAsync(IMesReadApi api)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        var options = MesMcpServer.Options(api);
        var server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream(), "mes-mcp-test"), options);
        _ = server.RunAsync();
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));
        return (client, server);
    }

    private static JsonElement Answer(CallToolResult r)
    {
        Assert.NotEqual(true, r.IsError);
        return JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(r.Content)).Text).RootElement;
    }

    private static void AssertGrounded(JsonElement answer)
    {
        var sentences = answer.GetProperty("sentences").EnumerateArray().ToList();
        Assert.NotEmpty(sentences);
        foreach (var s in sentences)
        {
            var sentence = new InsightSentence(s.GetProperty("kind").GetString()!, s.GetProperty("text").GetString()!,
                s.GetProperty("evidence").EnumerateArray().Select(e => new Evidence(e.GetProperty("key").GetString()!, e.GetProperty("value").GetString()!)).ToList());
            Assert.True(InsightGuard.IsGrounded(sentence), $"{sentence.Text} → 근거 없는 숫자 {string.Join(",", InsightGuard.UnsupportedNumbers(sentence))}");
        }
        Assert.StartsWith("GET /api/v1/", answer.GetProperty("source").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 읽기_전용_토큰은_ViewDashboard_만_보이고_쓰기_요청은_역할과_상관없이_403()
    {
        using var c = _f.CreateClient();
        var res = await (await c.PostAsJsonAsync("/api/v1/auth/token", new LoginRequest("qa.lee", ReadOnly: true))).Content.ReadFromJsonAsync<TokenResponse>();
        Assert.Equal(["ViewDashboard"], res!.Permissions);

        var ro = await Bearer(res.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await ro.GetAsync("/api/v1/dashboard")).StatusCode);
        var write = await ro.PostAsJsonAsync("/api/v1/cells/hold", new { cellIds = new[] { "X" }, reason = "test" }); // 품질은 원래 홀드 권한이 있다
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal("read_only_token", (await write.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        var normal = await _f.ClientAs("qa.lee"); // 같은 사람의 일반 토큰은 그대로(422 = 권한 통과 뒤 셀 없음)
        Assert.NotEqual(HttpStatusCode.Forbidden, (await normal.PostAsJsonAsync("/api/v1/cells/hold", new { cellIds = new[] { "X" }, reason = "test" })).StatusCode);
    }

    [Fact]
    public async Task MCP_는_읽기_전용이고_ViewDashboard_가_있는_만료_전_토큰만_받는다()
    {
        var now = ApiFactory.Start;
        Assert.Equal("mcp_token_missing", McpAccess.Check(null, now).Code);
        Assert.Equal("mcp_token_format", McpAccess.Check("not-a-jwt", now).Code);
        Assert.Equal("mcp_token_scope", McpAccess.Check(await Token("sv.choi", readOnly: false), now).Code);   // 쓰기 권한이 섞인 일반 토큰
        Assert.Equal("mcp_token_permission", McpAccess.Check(await Token("svc.collector", readOnly: true), now).Code); // 역할 없음
        var ro = await Token("sv.choi", readOnly: true);
        Assert.Equal("mcp_token_expired", McpAccess.Check(ro, now.AddHours(13)).Code);
        var ok = McpAccess.Check(ro, now);
        Assert.True(ok.Ok);
        Assert.Equal("sv.choi", ok.UserId);
        Assert.Equal([Mes.Domain.Security.Role.Supervisor], ok.Roles);
    }

    [Fact]
    public async Task 도구는_일곱_개_모두_조회_전용이고_쓰기_도구가_없다()
    {
        var (client, server) = await ConnectAsync(new HttpMesReadApi(await Bearer(await Token("op.park", true))));
        await using (server)
        await using (client)
        {
            var tools = await client.ListToolsAsync();
            Assert.Equal(Expected, tools.Select(t => t.Name).Order(StringComparer.Ordinal));
            Assert.All(tools, t =>
            {
                Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint);
                Assert.False(t.ProtocolTool.Annotations?.DestructiveHint);
                Assert.False(string.IsNullOrWhiteSpace(t.Description));
                Assert.DoesNotMatch("hold|release|recipe|approve|accept|dismiss|scrap|rework|ack|update|create|delete", t.Name);
            });
            Assert.Contains("조회 전용", client.ServerInstructions, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 도구_응답의_모든_문장은_숫자가_근거에_있고_원인_후보에는_상관_문구가_붙는다()
    {
        // 셀 하나가 화성에 들어간 상태까지(일반 토큰으로 사람이 한 일) → MCP 는 읽기 전용 토큰으로 조회만
        await using (var scope = _f.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var s = new WorkOrderService(sp.GetRequiredService<IMesDbContext>(), _f.Clock, new FixedCurrentUser(UserContext.System), sp.GetRequiredService<IIdGenerator>());
            var wo = (await s.ReceiveFromErpAsync(new ErpWorkOrderDto("PO-3001", FactorySeed.Item, 3200, new DateOnly(2026, 12, 1), "F1", "RELEASED"))).No;
            await (await _f.ClientAs("sv.choi")).PostAsync($"/api/v1/work-orders/{wo}/release", null);
            var cells = Enumerable.Range(1, 32).Select(i => $"CF1261201{i:D6}").ToList();
            (await (await _f.ClientAs("op.park")).PostAsJsonAsync("/api/v1/trays", new { trayId = "T0001", workOrderNo = wo, cellIds = cells })).EnsureSuccessStatusCode();
            var gw = new HttpMesGateway(await _f.ClientAs("svc.collector"));
            Assert.True((await gw.RequestStartPermitAsync(new StartPermitRequest("CHG-01", "T0001", FactorySeed.FormationRecipe, 1,
                Mes.Domain.MasterData.FormationRecipeParameters.StandardP55().ToDictionary(p => p.Name, p => p.Target)), default)).Allowed);
        }
        _f.Clock.Advance(TimeSpan.FromHours(1));

        var (client, server) = await ConnectAsync(new HttpMesReadApi(await Bearer(await Token("qa.lee", true))));
        await using (server)
        await using (client)
        {
            var status = Answer(await client.CallToolAsync("equipment_status", new Dictionary<string, object?> { ["equipmentId"] = "chg-01" }));
            AssertGrounded(status);
            Assert.Equal(_f.Clock.UtcNow, status.GetProperty("asOf").GetDateTimeOffset());
            Assert.Equal("GET /api/v1/dashboard", status.GetProperty("source").GetString());
            Assert.Equal("CHG-01", status.GetProperty("data").GetProperty("id").GetString());
            Assert.True((await client.CallToolAsync("equipment_status", new Dictionary<string, object?> { ["equipmentId"] = "CHG-999" })).IsError);

            var trace = Answer(await client.CallToolAsync("trace_cell", new Dictionary<string, object?> { ["cellId"] = "CF1261201000001" }));
            AssertGrounded(trace);
            Assert.Contains(trace.GetProperty("sentences").EnumerateArray(), s => s.GetProperty("text").GetString()!.Contains("설비 CHG-01", StringComparison.Ordinal));
            Assert.Equal("GET /api/v1/cells/CF1261201000001/trace", trace.GetProperty("source").GetString());

            var range = new Dictionary<string, object?> { ["from"] = "2026-12-01T00:00:00Z", ["to"] = "2026-12-01T01:00:00Z" };
            var defects = Answer(await client.CallToolAsync("defect_spike", range));
            AssertGrounded(defects);
            Assert.Equal(defects.GetProperty("data").GetProperty("to").GetDateTimeOffset(), defects.GetProperty("asOf").GetDateTimeOffset());
            Assert.Equal(McpAnswer.CorrelationCaution, defects.GetProperty("caution").GetString());
            AssertGrounded(Answer(await client.CallToolAsync("downtime_pareto", range)));
            var oee = Answer(await client.CallToolAsync("oee", new Dictionary<string, object?>()));
            AssertGrounded(oee);
            Assert.Contains("OEE", oee.GetProperty("sentences")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
            AssertGrounded(Answer(await client.CallToolAsync("spc_alarms", new Dictionary<string, object?>())));
            var daily = Answer(await client.CallToolAsync("daily_report", new Dictionary<string, object?> { ["day"] = "2026-12-01" }));
            AssertGrounded(daily);
            Assert.Equal("rules-v1", daily.GetProperty("data").GetProperty("generatedBy").GetString());

            // 잘못된 입력·없는 셀은 도구 오류(서버는 계속 돈다)
            var missing = await client.CallToolAsync("trace_cell", new Dictionary<string, object?> { ["cellId"] = "NOPE" });
            Assert.True(missing.IsError);
            Assert.Contains("MES API 404", Assert.IsType<TextContentBlock>(Assert.Single(missing.Content)).Text, StringComparison.Ordinal);
            Assert.True((await client.CallToolAsync("daily_report", new Dictionary<string, object?> { ["day"] = "어제" })).IsError);
            Assert.True((await client.CallToolAsync("oee", new Dictionary<string, object?> { ["from"] = "2026-12-01T00:00:00Z" })).IsError);
        }
    }

    private sealed class DelayedDashboard : IMesReadApi
    {
        public Task<JsonElement> GetAsync(string pathAndQuery, CancellationToken ct = default) =>
            Task.FromResult(JsonSerializer.SerializeToElement(new
            {
                at = "2026-12-01T03:00:00Z",
                equipment = new[] { new { id = "CHG-03", state = "Running", activeAlarms = 0, communicationStale = true } }
            }));
    }

    [Fact]
    public async Task 통신_지연이면_현황판_조회_시각과_마지막_기록을_구분한다()
    {
        var json = await new MesQueryTools(new DelayedDashboard()).EquipmentStatus("CHG-03");
        using var doc = JsonDocument.Parse(json);
        var status = doc.RootElement;
        AssertGrounded(status);
        var text = status.GetProperty("sentences")[0].GetProperty("text").GetString();
        Assert.Contains("현재 상태 미확인, 마지막 기록 Running", text, StringComparison.Ordinal);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero), status.GetProperty("asOf").GetDateTimeOffset());
    }

    /// <summary>docs/MCP.md 의 예시 질의 표가 실제 도구 이름만 쓰는지(이름이 바뀌면 문서가 낡았다는 신호로 실패).</summary>
    [Fact]
    public void 문서의_예시_질의는_실제_도구만_부른다()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Mes.sln"))) dir = dir.Parent;
        var doc = File.ReadAllText(Path.Combine(dir!.FullName, "docs", "MCP.md"));
        var section = doc[doc.IndexOf("## 5.", StringComparison.Ordinal)..doc.IndexOf("## 6.", StringComparison.Ordinal)];
        var rows = section.Split('\n').Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\| \d+ \|")).ToList();
        Assert.Equal(11, rows.Count);
        var called = System.Text.RegularExpressions.Regex.Matches(section, @"`([a-z_]+)\(").Select(m => m.Groups[1].Value).Distinct().ToList();
        var tools = MesMcpServer.Tools(new HttpMesReadApi(new HttpClient())).Select(t => t.ProtocolTool.Name).ToHashSet();
        Assert.Equal(tools.Order(StringComparer.Ordinal), called.Order(StringComparer.Ordinal)); // 일곱 도구가 모두 예시에 나오고, 없는 도구는 없다
        Assert.Contains(rows, r => r.Contains("호출 없음", StringComparison.Ordinal));          // 쓰기 요청은 거절 예시
    }

    [Fact]
    public void 근거에_없는_숫자가_있으면_응답을_내보내지_않는다()
    {
        var data = JsonDocument.Parse("{}").RootElement;
        var ok = new McpAnswer("t", "GET /x", [new("k", "NG 율 6.0%", [new("NG 율", "6.0%")])], McpAnswer.CorrelationCaution, data);
        Assert.Contains("6.0%", ok.ToJson(), StringComparison.Ordinal);
        var bad = ok with { Sentences = [new("k", "NG 율 7.5%", [new("NG 율", "6.0%")])] };
        Assert.Contains("7.5", Assert.Throws<McpException>(() => bad.ToJson()).Message, StringComparison.Ordinal);
        var none = ok with { Sentences = [new("k", "근거 없음", [])] };
        Assert.Throws<McpException>(() => none.ToJson());
    }
}
