using Mes.Application.Shopfloor;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

/// <summary>30단계: 현장 단말 투입·배출. 충방전기 시작은 인터록 경로만, 에이징 랙은 단말이 시작·완료 신호.</summary>
public class StationServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();
    private int _scan;

    private StationScanRequest Scan(string tray) => new(tray, $"T-TEST-{++_scan}");

    private async Task<IReadOnlyList<string>> NewTray(string tray, string prefix)
    {
        var wo = await _f.ReleasedErpOrderAsync($"PO-{tray}");
        var cells = MesFixture.CellIds(prefix);
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new(tray, wo, cells));
        return cells;
    }

    private async Task FormationDone(string tray, string chg)
    {
        Assert.True((await _f.Events().StartPermitAsync(new StartPermitRequest(chg, tray, FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()))).Allowed);
        _f.Clock.Advance(TimeSpan.FromHours(6));
        await _f.Events().HandleAsync(_f.Evt(chg, EquipmentEventType.CycleCompleted, tray: tray, cycle: 1,
            cells: Enumerable.Range(1, 32).Select(i => new CellValues(i, new Dictionary<string, double> { ["CapacityAh"] = 55.6, ["Ocv0V"] = 3.7 })).ToList()));
    }

    private static async Task<string> Code(Func<Task> act) => (await Assert.ThrowsAnyAsync<DomainException>(act)).Code;

    [Fact]
    public async Task 충방전기_투입은_도착등록만_하고_시작은_인터록_경로()
    {
        var cells = await NewTray("TS001", "CS0100");
        var r = await _f.Station().TrackInAsync("CHG-01", Scan("ts001"));
        Assert.Equal((StationOutcomes.Arrived, 32, "FORMATION"), (r.Outcome, r.Cells, r.Operation));

        var st = await _f.Station().GetAsync("CHG-01");
        Assert.Equal(("TS001", "WAITING"), (st.Trays.Single().TrayId, st.Trays.Single().Status));
        await using (var db = _f.NewDb())
            Assert.All(await db.Cells.AsNoTracking().Where(c => cells.Contains(c.Id)).ToListAsync(), c => Assert.Equal(CellStatus.Waiting, c.Status));

        Assert.True((await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-01", "TS001", FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()))).Allowed);
        Assert.Equal("IN_PROCESS", (await _f.Station().GetAsync("CHG-01")).Trays.Single().Status);
        Assert.Equal(StationOutcomes.Already, (await _f.Station().TrackInAsync("CHG-01", Scan("TS001"))).Outcome); // 이중 스캔
    }

    [Fact]
    public async Task 공정이_다른_설비나_보류셀이_있으면_투입을_거부()
    {
        var cells = await NewTray("TS002", "CS0200");
        Assert.Equal("station_wrong_operation", await Code(() => _f.Station().TrackInAsync("AGR-01", Scan("TS002"))));

        await _f.Tracking(Users.Quality).HoldAsync(new[] { cells[3] }, "외관 확인");
        Assert.Equal("tray_on_hold", await Code(() => _f.Station().TrackInAsync("CHG-02", Scan("TS002"))));
        Assert.IsType<NotFoundException>(await Assert.ThrowsAnyAsync<DomainException>(() => _f.Station().TrackInAsync("CHG-02", Scan("TX999"))));
    }

    [Fact]
    public async Task 화성중_배출은_거부되고_에이징랙은_단말_배출이_공정완료()
    {
        await NewTray("TS003", "CS0300");
        Assert.True((await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-03", "TS003", FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()))).Allowed);
        Assert.Equal("tray_in_process", await Code(() => _f.Station().TrackOutAsync("CHG-03", Scan("TS003"))));
        Assert.Equal("tray_not_here", await Code(() => _f.Station().TrackOutAsync("CHG-04", Scan("TS003"))));

        _f.Clock.Advance(TimeSpan.FromHours(6));
        await _f.Events().HandleAsync(_f.Evt("CHG-03", EquipmentEventType.CycleCompleted, tray: "TS003", cycle: 1,
            cells: Enumerable.Range(1, 32).Select(i => new CellValues(i, new Dictionary<string, double> { ["CapacityAh"] = 55.6, ["Ocv0V"] = 3.7 })).ToList()));
        Assert.Equal(StationOutcomes.Released, (await _f.Station().TrackOutAsync("CHG-03", Scan("TS003"))).Outcome);
        Assert.Empty((await _f.Station().GetAsync("CHG-03")).Trays);

        var scanIn = Scan("TS003");
        Assert.Equal(StationOutcomes.Started, (await _f.Station().TrackInAsync("AGR-01", scanIn)).Outcome);
        Assert.Equal(StationOutcomes.Already, (await _f.Station().TrackInAsync("AGR-01", scanIn)).Outcome); // 같은 스캔 재시도
        _f.Clock.Advance(TimeSpan.FromHours(72));
        var outR = await _f.Station().TrackOutAsync("AGR-01", Scan("TS003"));
        Assert.Equal((StationOutcomes.Completed, 32), (outR.Outcome, outR.Cells));

        await using var db = _f.NewDb();
        Assert.All(await db.Cells.AsNoTracking().Where(c => c.Id.StartsWith("CS0300")).ToListAsync(), c => Assert.Equal("OCV_IR", c.NextOperation));
        Assert.Equal(StationService.BufferLocation, (await db.Trays.SingleAsync(t => t.Id == "TS003")).Location);
    }

    [Fact]
    public async Task OCV는_측정완료_전_배출_거부_후_완료되면_배출()
    {
        await NewTray("TS004", "CS0400");
        await FormationDone("TS004", "CHG-04");
        await _f.Station().TrackOutAsync("CHG-04", Scan("TS004"));
        await _f.Station().TrackInAsync("AGR-01", Scan("TS004"));
        _f.Clock.Advance(TimeSpan.FromHours(72));
        await _f.Station().TrackOutAsync("AGR-01", Scan("TS004"));

        Assert.Equal(StationOutcomes.Started, (await _f.Station().TrackInAsync("OCV-01", Scan("TS004"))).Outcome);
        Assert.Equal("tray_in_process", await Code(() => _f.Station().TrackOutAsync("OCV-01", Scan("TS004"))));
        await _f.Events().HandleAsync(_f.Evt("OCV-01", EquipmentEventType.CycleCompleted, tray: "TS004",
            cells: Enumerable.Range(1, 32).Select(i => new CellValues(i, new Dictionary<string, double> { ["Ocv1V"] = 3.698, ["IrMilliOhm"] = 0.9 })).ToList()));
        Assert.Equal(StationOutcomes.Released, (await _f.Station().TrackOutAsync("OCV-01", Scan("TS004"))).Outcome);

        Assert.Equal(StationOutcomes.Arrived, (await _f.Station().TrackInAsync("GRD-01", Scan("TS004"))).Outcome);
        Assert.Equal("tray_in_process", await Code(() => _f.Station().TrackOutAsync("GRD-01", Scan("TS004")))); // 판정 전
        await _f.Events().HandleAsync(_f.Evt("GRD-01", EquipmentEventType.CycleCompleted, tray: "TS004"));
        Assert.Equal(StationOutcomes.Released, (await _f.Station().TrackOutAsync("GRD-01", Scan("TS004"))).Outcome);
        Assert.Equal("tray_finished", await Code(() => _f.Station().TrackInAsync("GRD-01", Scan("TS004"))));
    }

    [Fact]
    public async Task 스냅샷에_설비_알람_사유미입력_현장사유가_담긴다()
    {
        await _f.Events().HandleAsync(_f.Evt("CHG-02", EquipmentEventType.AlarmRaised, alarm: "CHG_OVERTEMP"));
        await _f.Events().HandleAsync(_f.Evt("CHG-02", EquipmentEventType.StateChanged, state: 3));
        _f.Clock.Advance(TimeSpan.FromMinutes(20));
        var st = await _f.Station().GetAsync("CHG-02");
        Assert.Equal(("Alarm", "FORMATION", "Charger"), (st.State, st.OperationCode, st.Type));
        Assert.Equal("CHG_OVERTEMP", st.Alarms.Single().Code);
        Assert.False(st.Alarms.Single().Acknowledged);
        Assert.Equal(20, st.PendingDowntime.Single().DurationMinutes);
        Assert.NotEmpty(st.Reasons);
        Assert.All(st.Reasons, r => Assert.StartsWith("DT-", r.Code));
        Assert.DoesNotContain(st.Reasons, r => r.Name.Contains("미분류", StringComparison.Ordinal));

        await _f.Alarms().AcknowledgeAsync(st.Alarms.Single().Id);
        Assert.True((await _f.Station().GetAsync("CHG-02")).Alarms.Single().Acknowledged);
    }

    [Fact]
    public async Task 투입권한이_없으면_거부()
    {
        await NewTray("TS005", "CS0500");
        await Assert.ThrowsAsync<ForbiddenException>(() => _f.Station(Users.Quality).TrackInAsync("CHG-01", Scan("TS005")));
    }
}
