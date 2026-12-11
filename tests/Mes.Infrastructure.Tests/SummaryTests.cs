using Mes.Application.Reporting;
using Mes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Mes.Infrastructure.Tests;

/// <summary>엔진 없이도 도는 23단계 테스트: LINQ 기준 구현의 경계 사례 + 'EF 모델 변경 후 마이그레이션 누락' 감지.</summary>
public class SummaryTests
{
    /// <summary>손으로 계산한 기대값(SP 테스트도 이 문자열과 비교).</summary>
    public const string Expected =
        "2026-12-02 AGR-01 c=0 g=0 dn=1 ds=0 nr=0\n" +
        "2026-12-02 CHG-01 c=3 g=2 dn=3 ds=1590 nr=690\n" +
        "2026-12-02 CHG-02 c=1 g=0 dn=2 ds=8251 nr=4651\n" +
        "2026-12-02 CHG-04 c=0 g=0 dn=1 ds=86400 nr=0\n" +
        "2026-12-02 OCV-01 c=1 g=1 dn=0 ds=0 nr=0";

    [Fact]
    public async Task LINQ_일별요약은_창경계_자르기_열린비가동_사유없음을_규칙대로_계산한다()
    {
        using var f = new MesFixture();
        await using (var db = f.NewDb()) await SummaryScenario.InsertAsync(db);
        await using (var db = f.NewDb())
            Assert.Equal(Expected, SummaryScenario.Format(await new LinqDailySummaryBuilder(db).BuildAsync(SummaryScenario.Day, SummaryScenario.AsOf)));
        await using (var db = f.NewDb())
        {
            await new LinqDailySummaryBuilder(db).BuildAsync(SummaryScenario.Day, SummaryScenario.AsOf);
            Assert.Equal(5, await db.DailyProductionSummaries.CountAsync());
        }
    }

    [Fact]
    public void 생산일은_KST_08시에_바뀐다()
    {
        Assert.Equal(new DateOnly(2026, 12, 1), ProductionDay.Of(new DateTimeOffset(2026, 12, 1, 22, 59, 59, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 2), ProductionDay.Of(new DateTimeOffset(2026, 12, 1, 23, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 1), ProductionDay.Of(new DateTimeOffset(2026, 12, 2, 7, 59, 0, TimeSpan.FromHours(9)))); // KST 07:59 = 아직 전날 생산일
    }

    [Fact]
    public void EF_모델과_마이그레이션_스냅샷이_같다_마이그레이션_누락_감지()
    {
        var o = new DbContextOptionsBuilder<MesDbContext>();
        DependencyInjection.ConfigureDb(o, DatabaseProvider.SqlServer, "Server=localhost;Database=model_only;Integrated Security=false;TrustServerCertificate=True");
        using var db = new MesDbContext(o.Options);
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        if (snapshot is IMutableModel m) snapshot = m.FinalizeModel();
        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot, designTime: true);
        var current = db.GetService<IDesignTimeModel>().Model;
        var diffs = db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel());
        Assert.True(diffs.Count == 0, "마이그레이션 누락: " + string.Join(", ", diffs.Select(d => d.GetType().Name)));
    }
}
