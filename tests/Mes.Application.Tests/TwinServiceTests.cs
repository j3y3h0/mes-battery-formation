using Mes.Application.Shopfloor;
using Mes.Contracts;
using Mes.Domain.MasterData;
using Mes.Infrastructure.Seed;

namespace Mes.Application.Tests;

/// <summary>B-5: 디지털 트윈 조회 — 설비 상태는 현황판과 같고, 셀이 실린 트레이의 현재 위치를 더한다.</summary>
public class TwinServiceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private async Task<TwinDto> Twin()
    {
        await using var db = _f.NewDb();
        return await new TwinService(db, _f.Clock).GetAsync();
    }

    [Fact]
    public async Task 트레이는_공정을_따라_위치가_바뀌고_설비_상태는_현황판과_같다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, MesFixture.CellIds("CF1261201", 4)));
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0002", wo, MesFixture.CellIds("CF1261202", 2)));

        var t0 = await Twin();
        Assert.Equal(new[] { ("T0001", (string?)null, 4, 0), ("T0002", null, 2, 0) }, t0.Trays.Select(t => (t.TrayId, t.Location, t.Cells, t.InProcess)));
        Assert.All(t0.Trays, t => Assert.Equal((OperationCodes.Formation, wo), (t.NextOperation, t.WorkOrderNo)));

        var permit = await _f.Events().StartPermitAsync(new StartPermitRequest("CHG-01", "T0001", FactorySeed.FormationRecipe, 1, MesFixture.GoodSetpoints()));
        Assert.True(permit.Allowed);
        await _f.Events().HandleAsync(_f.Evt("CHG-01", EquipmentEventType.StateChanged, state: 1));
        var t1 = await Twin();
        var tray = t1.Trays.Single(t => t.TrayId == "T0001");
        Assert.Equal(("CHG-01", 4), (tray.Location, tray.InProcess));
        Assert.Equal("Running", t1.Equipment.Single(e => e.Id == "CHG-01").State);

        await using var db = _f.NewDb();
        var board = await new DashboardService(db, _f.Clock).GetAsync();
        Assert.Equal(board.Equipment, t1.Equipment);
    }
}
