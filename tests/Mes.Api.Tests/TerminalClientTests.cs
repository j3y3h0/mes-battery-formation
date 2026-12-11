using System.Net.Http.Json;
using Mes.Application.Abstractions;
using Mes.Application.WorkOrders;
using Mes.Collector.MesApi;
using Mes.Contracts;
using Mes.Domain.Security;
using Mes.Infrastructure.Seed;
using Mes.Terminal.Presentation.Api;
using Mes.Terminal.Presentation.Station;
using Microsoft.Extensions.DependencyInjection;

namespace Mes.Api.Tests;

/// <summary>30단계: 단말의 실제 HTTP 클라이언트(HttpTerminalApi) + Presenter 가 API 와 그대로 맞물린다(계약 테스트).</summary>
public class TerminalClientTests : IDisposable
{
    private readonly ApiFactory _f = new();
    public void Dispose() => _f.Dispose();

    private sealed class View : IStationView
    {
        public List<Feedback> Feedbacks { get; } = new();
        public StationViewModel? Last { get; private set; }
        public void Render(StationViewModel model) => Last = model;
        public void ShowFeedback(Feedback feedback) => Feedbacks.Add(feedback);
        public void SetMode(ScanMode mode) { }
        public void SetBusy(bool busy) { }
        public void SetConnection(bool online) { }
        public void ShowNotice(string? text, Tone tone) { }
        public void SetRefreshSeconds(int seconds) { }
    }

    private async Task ReceiveTray(string tray)
    {
        string no;
        await using (var scope = _f.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            no = (await new WorkOrderService(sp.GetRequiredService<IMesDbContext>(), _f.Clock, new FixedCurrentUser(UserContext.System), sp.GetRequiredService<IIdGenerator>())
                .ReceiveFromErpAsync(new ErpWorkOrderDto($"PO-{tray}", FactorySeed.Item, 3200, new DateOnly(2026, 12, 1), "F1", "RELEASED"))).No;
        }
        var sv = await _f.ClientAs("sv.choi");
        (await sv.PostAsync($"/api/v1/work-orders/{no}/release", null)).EnsureSuccessStatusCode();
        var cells = Enumerable.Range(1, 32).Select(i => $"CT{tray[^3..]}{i:D6}").ToList();
        (await sv.PostAsJsonAsync("/api/v1/trays", new { trayId = tray, workOrderNo = no, cellIds = cells })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task 사원증_로그인부터_투입_거절_알람확인_사유입력까지_HTTP로()
    {
        await ReceiveTray("TT001");
        var collector = new HttpMesGateway(await _f.ClientAs("svc.collector"));
        await collector.SendEventAsync(new EquipmentEventDto("CHG-02:a:1", "CHG-02", EquipmentEventType.AlarmRaised, _f.Clock.UtcNow, AlarmCode: "CHG_OVERTEMP", Sequence: 1), default);
        await collector.SendEventAsync(new EquipmentEventDto("CHG-02:s:2", "CHG-02", EquipmentEventType.StateChanged, _f.Clock.UtcNow, State: 3, Sequence: 2), default);

        var api = new HttpTerminalApi(_f.CreateClient());
        // 31단계: 로그인 전 익명 버전 확인 → 로그인 → 체크인(원격 설정)
        Assert.Equal(TerminalDecisions.Required, (await api.CheckVersionAsync("TERM-F1-CHG02", "0.9.0")).Decision);
        Assert.Contains("ScanTray", (await api.LoginAsync("op.park")).Permissions);
        var checkIn = await api.CheckInAsync("TERM-F1-CHG02", new TerminalCheckInRequest("1.2.0", null));
        Assert.Equal((TerminalDecisions.UpToDate, "CHG-02"), (checkIn.Version.Decision, checkIn.Config.EquipmentId));
        Assert.Equal("not_found", (await Assert.ThrowsAsync<TerminalApiException>(() => api.CheckInAsync("ROGUE", new TerminalCheckInRequest("1.2.0", null)))).Code);

        var view = new View();
        var n = 0;
        var p = new StationPresenter(view, api, _f.Clock, () => $"API-{++n}", StationOptions.For("CHG-02"));
        await p.StartAsync();
        Assert.Equal("⛔ 알람 정지 · 0분", view.Last!.StateText);
        Assert.Single(view.Last.Alarms);
        Assert.Single(view.Last.Downtime);

        await p.HandleScanAsync("tt001");
        Assert.Equal("✔ TT001 도착 등록", view.Feedbacks[^1].Title);
        Assert.Contains(view.Last.Trays, t => t.TrayId == "TT001");

        await p.AcknowledgeAsync(view.Last.Alarms[0].Id);
        Assert.False(view.Last.Alarms[0].CanAcknowledge);
        await p.ChooseReasonAsync("DT-EQ-02");
        Assert.Empty(view.Last.Downtime);

        // 다른 공정 설비 단말에서 같은 트레이 → 422 station_wrong_operation → 작업자 문구
        var agr = new StationPresenter(view, api, _f.Clock, () => $"API-{++n}", StationOptions.For("AGR-01"));
        await agr.HandleScanAsync("TT001");
        Assert.Equal("공정이 맞지 않습니다", view.Feedbacks[^1].Title);

        // 품질 계정은 단말 로그인 권한(ScanTray)이 없고, 직접 호출해도 403
        var qa = new HttpTerminalApi(_f.CreateClient());
        Assert.DoesNotContain("ScanTray", (await qa.LoginAsync("qa.lee")).Permissions);
        var e = await Assert.ThrowsAsync<TerminalApiException>(() => qa.TrackInAsync("CHG-01", new StationScanRequest("TT001", "Q1")));
        Assert.Equal((403, "forbidden"), (e.Status, e.Code));

        // 배포 관리 API 는 관리자만
        var admin = await _f.ClientAs("admin.it");
        var stats = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/terminals/stats");
        Assert.Equal(1, stats.GetProperty("active").GetInt32());
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await (await _f.ClientAs("sv.choi")).GetAsync("/api/v1/terminals/stats")).StatusCode);
    }
}
