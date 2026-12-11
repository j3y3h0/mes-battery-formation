using Mes.Application.Inventory;
using Mes.Application.Persistence;
using Mes.Application.Quality;
using Mes.Application.Tracking;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Inventory;
using Mes.Domain.MasterData;
using Mes.Domain.Tracking;
using Mes.Infrastructure.Persistence;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tests;

/// <summary>
/// 24단계: 셀 추적 요약 테이블(쓰기 시점 물질화)과 정방향 추적 SQL 의 정확성.
///  - 요약 = 원본 이력에서 다시 계산한 값(어떤 경로로 바뀌어도)
///  - 정방향 추적 SQL = 도메인 Traceability.Forward (시드 무작위 데이터 + 무작위 조건)
/// </summary>
public class TraceSummaryTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private Task Step(Func<TrackingService, Task> act) => TrayFlow.Step(_f, act);
    private Task RunTrayAsync(string tray, string chg, string agr) => TrayFlow.RunToOcvAsync(_f, tray, chg, agr);

    private async Task AssertSummariesMatchHistoryAsync()
    {
        await using var db = _f.NewDb();
        var cells = await db.Cells.Include(c => c.History).AsNoTracking().ToListAsync();
        var stored = await db.CellTraceSummaries.AsNoTracking().ToDictionaryAsync(s => s.CellId);
        Assert.Equal(cells.Count, stored.Count);
        foreach (var c in cells)
        {
            var expected = new CellTraceSummary();
            CellTraceProjection.Apply(c, c.History.OrderBy(h => h.Seq).ToList(), expected);
            Assert.Equivalent(expected, stored[c.Id], strict: true);
        }
    }

    [Fact]
    public async Task 요약은_입고부터_그레이딩까지_원본이력에서_다시_계산한_값과_같다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        var cells = MesFixture.CellIds("CF1261201");
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0001", wo, cells));
        await AssertSummariesMatchHistoryAsync();

        await RunTrayAsync("T0001", "CHG-03", "AGR-02");
        _f.Clock.Advance(TimeSpan.FromMinutes(1));
        await Step(t => t.GradeTrayAsync("T0001", "GRD-01"));
        await AssertSummariesMatchHistoryAsync();

        await using var db = _f.NewDb();
        var s = await db.CellTraceSummaries.SingleAsync(x => x.CellId == cells[4]);
        Assert.Equal(("CHG-03", "T0001", 5, FactorySeed.FormationRecipe, 1), (s.FormationEquipmentId, s.FormationTrayId, s.FormationSlot, s.RecipeCode, s.RecipeVersion));
        Assert.Equal(("AGR-02", "OCV-01", (int)Grade.A, (int)CellStatus.Finished), (s.AgingEquipmentId, s.OcvEquipmentId, s.Grade, s.Status));
        Assert.Equal(MesFixture.Start, s.FormationStartedAt);
        Assert.NotNull(s.GradedAt);
    }

    [Fact]
    public async Task 리워크하면_요약은_마지막_경로를_가리키고_이전_경로는_원본_이력_정방향추적으로_찾는다()
    {
        var wo = await _f.ReleasedErpOrderAsync();
        var cells = MesFixture.CellIds("CF1261202");
        await _f.Tracking(Users.Operator).ReceiveTrayAsync(new("T0002", wo, cells));
        await RunTrayAsync("T0002", "CHG-01", "AGR-01");
        await Step(t => t.ReworkAsync(cells[0], OperationCodes.Formation));
        await Step(t => t.StartOperationAsync("T0002", OperationCodes.Formation, "CHG-04", FactorySeed.FormationRecipe, 1));
        await AssertSummariesMatchHistoryAsync();

        await using var db = _f.NewDb();
        var s = await db.CellTraceSummaries.SingleAsync(x => x.CellId == cells[0]);
        Assert.Equal(("CHG-04", 1, (DateTimeOffset?)null), (s.FormationEquipmentId, s.ReworkCount, s.FormationCompletedAt));
        var byOldEquipment = await _f.Tracking().TraceForwardAsync(new ForwardTraceQuery(EquipmentId: "CHG-01", OperationCode: OperationCodes.Formation));
        Assert.Contains(cells[0], byOldEquipment); // 요약에는 없지만 원본 이력에는 남아 있다
        Assert.Equal(0, await db.CellTraceSummaries.CountAsync(x => x.FormationEquipmentId == "CHG-01" && x.CellId == cells[0]));

        // 이 테스트로 발견한 결함: 리워크 재화성이 재고를 '다시 투입'(입고→WIP)하려다 재고 부족으로 실패 → 첫 투입 셀만 이동
        var stock = await _f.Inventory().GetStockAsync();
        Assert.Equal(32, stock.Single(x => x.Location == Locations.Wip).Quantity);
        Assert.Empty(await _f.Inventory().VerifyAsync());
    }

    [Fact]
    public async Task 정방향추적_SQL은_도메인_규칙과_같은_결과를_낸다_시드_무작위()
    {
        var rnd = new SeededRandom(2401);
        var wo = await _f.ReleasedErpOrderAsync(qty: 20_000);
        string[] chg = { "CHG-01", "CHG-02", "CHG-03", "CHG-04" }, agr = { "AGR-01", "AGR-02" };
        for (var i = 1; i <= 8; i++)
        {
            var tray = $"T{i:D4}";
            await _f.Tracking(Users.Operator).ReceiveTrayAsync(new(tray, wo, MesFixture.CellIds($"CF12612{i:D2}", 8)));
            _f.Clock.Advance(TimeSpan.FromMinutes(rnd.Next(1, 600)));
            if (i % 3 == 0) continue; // 입고만 한 트레이
            await Step(t => t.StartOperationAsync(tray, OperationCodes.Formation, chg[rnd.Next(0, 4)], FactorySeed.FormationRecipe, 1));
            _f.Clock.Advance(TimeSpan.FromHours(rnd.Next(5, 8)));
            await Step(t => t.CompleteOperationAsync(tray, OperationCodes.Formation, null));
            if (i % 2 == 0) continue;
            await Step(t => t.StartOperationAsync(tray, OperationCodes.Aging, agr[rnd.Next(0, 2)], null, null));
        }

        await using var db = _f.NewDb();
        var all = await db.CellHistory.AsNoTracking().ToListAsync();
        var span = (_f.Clock.UtcNow - MesFixture.Start).TotalMinutes;
        for (var k = 0; k < 200; k++)
        {
            DateTimeOffset? from = rnd.NextDouble() < 0.5 ? MesFixture.Start.AddMinutes(rnd.NextDouble() * span) : null;
            DateTimeOffset? to = rnd.NextDouble() < 0.5 ? MesFixture.Start.AddMinutes(rnd.NextDouble() * span) : null;
            var q = new ForwardTraceQuery(
                EquipmentId: rnd.NextDouble() < 0.5 ? chg.Concat(agr).ElementAt(rnd.Next(0, 6)) : null,
                RecipeCode: rnd.NextDouble() < 0.2 ? FactorySeed.FormationRecipe : null,
                RecipeVersion: rnd.NextDouble() < 0.2 ? rnd.Next(1, 3) : null,
                TrayId: rnd.NextDouble() < 0.3 ? $"T{rnd.Next(1, 9):D4}" : null,
                OperationCode: rnd.NextDouble() < 0.3 ? (rnd.NextDouble() < 0.5 ? OperationCodes.Formation : OperationCodes.Aging) : null,
                From: from, To: to);
            Assert.Equal(Traceability.Forward(all, q), await _f.Tracking().TraceForwardAsync(q));
        }
    }
}
