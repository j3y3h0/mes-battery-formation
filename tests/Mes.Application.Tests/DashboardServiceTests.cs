using Mes.Application.Shopfloor;
using Mes.Contracts;

namespace Mes.Application.Tests;

/// <summary>29단계: 현황판 집계. '통신 확인' 은 설비 사이클 시간 기준(충방전기 6h 사이클 중 무이벤트는 정상).</summary>
public class DashboardServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private async Task<EquipmentBoardDto> Board(string eq)
    {
        await using var db = _f.NewDb();
        return (await new DashboardService(db, _f.Clock).GetAsync()).Equipment.Single(e => e.Id == eq);
    }

    [Fact]
    public async Task 가동중_무이벤트는_사이클시간_여유를_넘어야_통신확인()
    {
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: 1));
        _f.Clock.Advance(TimeSpan.FromHours(3));
        var b = await Board("CHG-01");
        Assert.Equal(("Running", false), (b.State, b.CommunicationStale));
        Assert.Equal(TimeSpan.FromHours(3), b.InState);

        _f.Clock.Advance(TimeSpan.FromHours(3.5) + DashboardService.StaleMargin + TimeSpan.FromMinutes(1)); // 이상 사이클 6.5h + 15분 초과
        Assert.True((await Board("CHG-01")).CommunicationStale);
    }

    [Fact]
    public async Task 알람과_사유미입력이_설비별로_집계된다()
    {
        await _f.Events().HandleAsync(_f.Evt("CHG-02", EquipmentEventType.AlarmRaised, alarm: "CHG_OVERTEMP"));
        await _f.Events().HandleAsync(_f.Evt("CHG-02", EquipmentEventType.StateChanged, state: 3));
        var b = await Board("CHG-02");
        Assert.Equal(("Alarm", 1, 1), (b.State, b.ActiveAlarms, b.DowntimeNeedingReason));
        Assert.Equal(0, (await Board("CHG-01")).ActiveAlarms);
    }
}
