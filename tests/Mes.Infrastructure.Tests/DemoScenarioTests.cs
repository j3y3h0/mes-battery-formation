using Mes.Application.Persistence;
using Mes.Domain.Tracking;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Mes.Infrastructure.Tests;

/// <summary>데모 시나리오(29·34단계): 실제 유스케이스로 만든 이력이 화면에 필요한 모든 상태를 덮고, 결정적이며, 한 번만 실행된다.</summary>
public class DemoScenarioTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();
    private static readonly DateTimeOffset End = new(2026, 12, 10, 5, 0, 0, TimeSpan.Zero); // KST 14:00(주간 교대 중)

    [Fact]
    public async Task 데모_이력은_화면에_필요한_상태를_모두_만든다()
    {
        var r = await DemoScenario.RunIfEmptyAsync(_f.NewDb, End);
        Assert.NotNull(r);
        await using var db = _f.NewDb();
        Assert.Equal(256, r.Cells);
        Assert.Equal(128, await db.Cells.CountAsync(c => c.Grade != null));                 // 그레이딩 완료 4트레이
        Assert.True(await db.Cells.AnyAsync(c => c.Status == CellStatus.InProcess));           // 화성 진행 중
        Assert.True(await db.Alarms.AnyAsync(a => a.Code == "CHG_OVERTEMP"));
        Assert.True(await db.DowntimeEvents.AnyAsync(d => d.ReasonCode == null && !d.IsMicroStop)); // 사유 미입력
        Assert.True(await db.DowntimeEvents.AnyAsync(d => d.ReasonCode == "DT-EQ-03"));
        Assert.True(await db.SpcSamples.CountAsync() >= 4);
        Assert.True(await db.HoldRecommendations.AnyAsync());                                   // IR 상승 → 홀드 권고
        Assert.True(await db.OutboxMessages.AnyAsync(m => m.Status == OutboxStatus.Pending));
        var recipe = await db.Recipes.Include(x => x.Versions).SingleAsync(x => x.Code == FactorySeed.FormationRecipe);
        Assert.Contains(recipe.Versions, v => v.Status == Mes.Domain.MasterData.RecipeStatus.PendingApproval);
        Assert.True(await db.ProcessedEquipmentEvents.MaxAsync(e => e.OccurredAt) <= End);
        Assert.Equal(7, await db.TerminalCheckIns.CountAsync());                                // 31단계: 단말 체크인
        Assert.Equal(2, await db.TerminalCheckIns.CountAsync(t => t.Version != "1.2.0"));      // 구버전 2대

        Assert.Null(await DemoScenario.RunIfEmptyAsync(_f.NewDb, End)); // 이미 데이터가 있으면 아무것도 안 함
    }

    [Fact]
    public async Task 같은_시드와_끝시각이면_같은_데이터()
    {
        using var other = new MesFixture();
        await DemoScenario.RunIfEmptyAsync(_f.NewDb, End);
        await DemoScenario.RunIfEmptyAsync(other.NewDb, End);
        await using var a = _f.NewDb();
        await using var b = other.NewDb();
        static Task<List<string>> Sig(Mes.Infrastructure.Persistence.MesDbContext db) =>
            db.CellMeasurements.AsNoTracking().OrderBy(m => m.CellId).Select(m => m.CellId + ":" + m.IrMilliOhm + ":" + m.CapacityAh).ToListAsync();
        Assert.Equal(await Sig(a), await Sig(b));
    }
}
