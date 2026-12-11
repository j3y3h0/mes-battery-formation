using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mes.Contracts;
using Mes.Domain.Monitoring;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Mes.Api.Tests;

/// <summary>
/// TODO A-2: 공개 데모용 읽기 전용 모드(Mes:Demo:ReadOnly). 사람의 쓰기 요청은 모두 403(code=demo_read_only),
/// 로그인·SignalR·수집기 서비스 계정의 설비 이벤트만 통과(가상 라인은 계속 돈다).
/// </summary>
public class DemoReadOnlyTests : IDisposable
{
    private static readonly string[] WriteMethods = ["POST", "PUT", "PATCH", "DELETE"];
    private readonly ApiFactory _f = new(settings: new() { ["Mes:Demo:ReadOnly"] = "true" });
    public void Dispose() => _f.Dispose();

    /// <summary>라우트 템플릿의 매개변수를 제약에 맞는 고정 값으로 채운다.</summary>
    private static string Fill(string template) =>
        "/" + Regex.Replace(template.TrimStart('/'), @"\{(?<name>[^}:?]+)(?::(?<c>[^}?]+))?\??\}", m => m.Groups["c"].Value switch
        {
            "guid" => "00000000-0000-0000-0000-000000000001",
            "int" or "long" => "1",
            _ => "X",
        });

    private List<(string Method, string Path)> WriteEndpoints() =>
        _f.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(m => WriteMethods.Contains(m))
                .Select(m => (Method: m, Path: Fill(e.RoutePattern.RawText ?? ""))))
            .Distinct()
            .ToList();

    [Fact]
    public async Task 읽기_전용이면_사람의_모든_쓰기_요청은_403_demo_read_only()
    {
        using var admin = await _f.ClientAs("admin.it");
        using var sv = await _f.ClientAs("sv.choi");
        var endpoints = WriteEndpoints()
            .Where(e => e.Path != "/api/v1/auth/token" && !e.Path.StartsWith("/hubs/", StringComparison.Ordinal))
            .ToList();
        Assert.True(endpoints.Count >= 20, $"쓰기 엔드포인트를 찾지 못함: {endpoints.Count}");
        var leaks = new List<string>();
        foreach (var (method, path) in endpoints)
        {
            foreach (var c in new[] { admin, sv })
            {
                using var req = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                using var res = await c.SendAsync(req);
                var code = res.Content.Headers.ContentType?.MediaType == "application/problem+json"
                    ? (await res.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var p) ? p.GetString() : null
                    : null;
                if (res.StatusCode != HttpStatusCode.Forbidden || code != "demo_read_only") leaks.Add($"{method} {path} → {(int)res.StatusCode} {code}");
            }
        }
        Assert.True(leaks.Count == 0, "읽기 전용인데 막히지 않은 쓰기:\n" + string.Join("\n", leaks));
    }

    [Fact]
    public async Task 읽기_전용이어도_로그인_조회_수집기_설비_이벤트는_된다()
    {
        using var sv = await _f.ClientAs("sv.choi"); // 로그인(POST) 통과
        Assert.Equal(HttpStatusCode.OK, (await sv.GetAsync("/api/v1/dashboard")).StatusCode);
        using var collector = await _f.ClientAs("svc.collector");
        var e = new EquipmentEventDto("ro:OCV-01:1", "OCV-01", EquipmentEventType.StateChanged, ApiFactory.Start, null, 1, State: (int)EquipmentState.Maintenance);
        var r = await collector.PostAsJsonAsync("/" + EquipmentRoutes.Events, e);
        Assert.True(r.IsSuccessStatusCode, $"수집기 이벤트가 막힘: {(int)r.StatusCode}");
    }

    [Fact]
    public async Task 데모_모드_조회는_익명으로_읽기_전용과_게스트_계정을_알려준다()
    {
        using var c = _f.CreateClient();
        var mode = await c.GetFromJsonAsync<JsonElement>("/api/v1/demo/mode");
        Assert.True(mode.GetProperty("readOnly").GetBoolean());
        Assert.Equal("sv.choi", mode.GetProperty("guestUserId").GetString());

        using var normal = new ApiFactory();
        using var nc = normal.CreateClient();
        Assert.False((await nc.GetFromJsonAsync<JsonElement>("/api/v1/demo/mode")).GetProperty("readOnly").GetBoolean());
    }
}
