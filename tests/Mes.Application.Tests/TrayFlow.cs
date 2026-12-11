using Mes.Application.Inventory;
using Mes.Application.Quality;
using Mes.Application.Tracking;
using Mes.Domain.MasterData;
using Mes.Infrastructure.Seed;

namespace Mes.Application.Tests;

/// <summary>트레이 1개를 서비스 호출로 화성→에이징→디개싱→OCV 까지 진행(요청 단위 DbContext). SQLite·MSSQL 테스트 공용.</summary>
public static class TrayFlow
{
    public static async Task Step(MesFixture _f, Func<TrackingService, Task> act)
    {
        await using var db = _f.NewDb();
        _f.User.User = Users.Supervisor;
        var t = new TrackingService(db, _f.Clock, _f.User, new InventoryService(db, _f.Ids), new SpcService(db, _f.Clock, _f.User, _f.Ids));
        await act(t);
        await db.SaveChangesAsync();
    }

    public static async Task RunToOcvAsync(MesFixture _f, string tray, string chg, string agr, Func<int, double>? ocv1 = null)
    {
        await Step(_f, t => t.StartOperationAsync(tray, OperationCodes.Formation, chg, FactorySeed.FormationRecipe, 1));
        _f.Clock.Advance(TimeSpan.FromHours(6));
        await Step(_f, t => t.CompleteOperationAsync(tray, OperationCodes.Formation, Slots(_ => new() { ["CapacityAh"] = 55.6, ["Ocv0V"] = 3.700 })));
        await Step(_f, t => t.StartOperationAsync(tray, OperationCodes.Aging, agr, null, null));
        _f.Clock.Advance(TimeSpan.FromHours(72));
        await Step(_f, t => t.CompleteOperationAsync(tray, OperationCodes.Aging, null));
        await Step(_f, t => t.StartOperationAsync(tray, OperationCodes.Degas, "DEG-EXT", null, null));
        await Step(_f, t => t.CompleteOperationAsync(tray, OperationCodes.Degas, null));
        await Step(_f, t => t.StartOperationAsync(tray, OperationCodes.OcvIr, "OCV-01", null, null));
        _f.Clock.Advance(TimeSpan.FromMinutes(3));
        await Step(_f, t => t.CompleteOperationAsync(tray, OperationCodes.OcvIr, Slots(s => new() { ["Ocv1V"] = ocv1?.Invoke(s) ?? 3.698, ["IrMilliOhm"] = 0.9 })));
    }

    public static IReadOnlyDictionary<int, IReadOnlyDictionary<string, double>> Slots(Func<int, Dictionary<string, double>> make) =>
        Enumerable.Range(1, 32).ToDictionary(s => s, s => (IReadOnlyDictionary<string, double>)make(s));

}
