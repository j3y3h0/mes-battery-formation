using System.Net;
using System.Text;
using Mes.Contracts;
using Mes.Terminal.Presentation.Api;

namespace Mes.Terminal.Tests;

/// <summary>HTTP 응답 → 단말 예외 해석(서버와의 실제 왕복은 Mes.Api.Tests 의 TerminalClientTests).</summary>
public class HttpTerminalApiTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string?> Bodies { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(ct));
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode s, string body) =>
        new(s) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (HttpTerminalApi Api, Stub Stub) Make(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var stub = new Stub(respond);
        return (new HttpTerminalApi(new HttpClient(stub) { BaseAddress = new Uri("http://mes.test/") }), stub);
    }

    [Fact]
    public async Task ProblemDetails의_code와_detail을_꺼낸다()
    {
        var (api, stub) = Make(_ => Json((HttpStatusCode)422, """{"type":"x","title":"업무 규칙 위반","status":422,"detail":"보류 셀 2개","code":"tray_on_hold"}"""));
        var e = await Assert.ThrowsAsync<TerminalApiException>(() => api.TrackInAsync("CHG-01", new StationScanRequest("TD1", "S1")));
        Assert.Equal((422, "tray_on_hold", "보류 셀 2개"), (e.Status, e.Code, e.Message));
        Assert.Equal("http://mes.test/api/v1/stations/CHG-01/track-in", stub.Requests.Single().RequestUri!.ToString());
    }

    [Fact]
    public async Task 본문이_없으면_상태코드로_분류()
    {
        var (api, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        Assert.Equal("unauthorized", (await Assert.ThrowsAsync<TerminalApiException>(() => api.GetStationAsync("CHG-01"))).Code);
        var (api2, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>", Encoding.UTF8, "text/html") });
        var e = await Assert.ThrowsAsync<TerminalApiException>(() => api2.GetStationAsync("CHG-01"));
        Assert.Equal(("http_502", true), (e.Code, e.IsTransient));
    }

    [Fact]
    public async Task 연결_실패와_타임아웃은_network()
    {
        var (api, _) = Make(_ => throw new HttpRequestException("refused"));
        Assert.Equal(TerminalApiException.NetworkCode, (await Assert.ThrowsAsync<TerminalApiException>(() => api.AcknowledgeAlarmAsync(Guid.Empty))).Code);
        var (api2, _) = Make(_ => throw new TaskCanceledException("timeout"));
        Assert.Equal(TerminalApiException.NetworkCode, (await Assert.ThrowsAsync<TerminalApiException>(() => api2.GetStationAsync("X"))).Code);
    }

    [Fact]
    public async Task 로그인하면_이후_요청에_Bearer_토큰()
    {
        var (api, stub) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal)
            ? Json(HttpStatusCode.OK, """{"accessToken":"abc","expiresAt":"2026-12-11T12:00:00Z","userId":"op.park","roles":["Operator"],"permissions":["ScanTray"]}""")
            : Json(HttpStatusCode.OK, "{}"));
        var s = await api.LoginAsync("op.park");
        Assert.Equal(("op.park", "abc"), (s.UserId, s.AccessToken));
        await api.RecordDowntimeReasonAsync(Guid.Empty, "DT-EQ-02");
        Assert.Equal("Bearer abc", stub.Requests[^1].Headers.Authorization!.ToString());
        Assert.Contains("\"reasonCode\":\"DT-EQ-02\"", stub.Bodies[^1], StringComparison.Ordinal);
    }
}
