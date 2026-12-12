using Mes.Application.Insights;
using Mes.Application.Maintenance;
using Mes.Application.Persistence;
using Mes.Domain.Common;
using Mes.Domain.Downtime;
using Mes.Domain.Monitoring;

namespace Mes.Application.Tests;

/// <summary>TODO B-4: MES 데이터(화성 최고 온도·순간정지)로 낸 정비 권고 — 알람을 만들지 않고, 문장 숫자는 근거에 있다.</summary>
public class PredictiveMaintenanceTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private static readonly string[] Chargers = ["CHG-01", "CHG-02", "CHG-03", "CHG-04"];

    /// <summary>14일 × 4 h 묶음마다 설비별 셀 2개. CHG-03 은 마지막 48 h 동안 온도가 3 °C 까지 오르고, CHG-02 는 마지막 하루 순간정지가 잦다.</summary>
    private async Task SeedAsync()
    {
        await using var db = _f.NewDb();
        var rnd = new SeededRandom(5);
        var start = MesFixture.Start;
        var end = start.AddDays(14);
        var n = 0;
        for (var t = start.AddHours(1); t < end; t = t.AddHours(4))
            foreach (var eq in Chargers)
                for (var k = 0; k < 2; k++)
                {
                    var hoursLeft = (end - t).TotalHours;
                    var drift = eq == "CHG-03" && hoursLeft < 48 ? 3.0 * (48 - hoursLeft) / 48 : 0;
                    var id = $"CP{n++:D6}";
                    db.CellTraceSummaries.Add(new CellTraceSummary { CellId = id, WorkOrderNo = "WO-1", Status = 1, RegisteredAt = t.AddHours(-8), FormationEquipmentId = eq });
                    db.CellMeasurements.Add(new CellMeasurementSummary { CellId = id, FormationEndAt = t.AddMinutes(k * 30), MaxTemperatureC = (float)(40 + 0.5 * rnd.NextGaussian() + drift) });
                }
        var p = DowntimePolicy.Default;
        for (var t = end.AddHours(-24); t < end; t = t.AddHours(2))
        {
            var e = new DowntimeEvent(_f.Ids.NewId(), "CHG-02", EquipmentState.Alarm, t, p);
            e.Close(t.AddSeconds(40), p);
            db.DowntimeEvents.Add(e);
        }
        await db.SaveChangesAsync();
        _f.Clock.Set(end);
    }

    [Fact]
    public async Task 온도가_오르는_설비와_순간정지가_잦은_설비에만_권고하고_알람은_만들지_않는다()
    {
        await SeedAsync();
        int alarms;
        await using (var db = _f.NewDb()) alarms = db.Alarms.Count();

        var r = await new PredictiveMaintenanceService(_f.NewDb(), _f.Clock).AdviseAsync();
        Assert.Equal(MesFixture.Start.AddDays(7), r.BaselineUntil);
        Assert.Equal("EWMA(λ 0.2, L 3.45)", r.Method);
        Assert.Equal(Chargers, r.Equipment.Select(e => e.EquipmentId));
        Assert.All(r.Equipment, e => Assert.Equal(84, e.Buckets));
        Assert.InRange(r.Equipment[0].Baseline[0].Mean, 39.7, 40.3);

        var by = r.Advices.GroupBy(a => a.EquipmentId).ToDictionary(g => g.Key, g => g.ToList());
        Assert.Equal(["CHG-02", "CHG-03"], by.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("화성 최고 온도", by["CHG-03"][0].Signals);
        Assert.Contains("순간정지", by["CHG-02"][0].Signals);
        Assert.True(by["CHG-03"][0].At > MesFixture.Start.AddDays(12)); // 오르기 시작한 뒤
        Assert.All(r.Advices, a =>
        {
            Assert.True(InsightGuard.IsGrounded(a.Sentence), string.Join(",", InsightGuard.UnsupportedNumbers(a.Sentence)));
            Assert.Contains("알람 아님", a.Sentence.Text, StringComparison.Ordinal);
        });
        Assert.Contains(r.Assumptions, x => x.Contains("접촉 저항", StringComparison.Ordinal));
        await using (var db = _f.NewDb()) Assert.Equal(alarms, db.Alarms.Count());
    }

    [Fact]
    public async Task 수리_뒤에는_탐지기를_처음부터_쌓고_구간이_틀리면_거부한다()
    {
        await SeedAsync();
        await using (var db = _f.NewDb())
        {
            var e = new DowntimeEvent(_f.Ids.NewId(), "CHG-03", EquipmentState.Alarm, MesFixture.Start.AddDays(14).AddHours(-13), DowntimePolicy.Default);
            e.Close(MesFixture.Start.AddDays(14).AddHours(-12), DowntimePolicy.Default);
            db.DowntimeEvents.Add(e);
            await db.SaveChangesAsync();
        }
        var s = new PredictiveMaintenanceService(_f.NewDb(), _f.Clock);
        var r = await s.AdviseAsync();
        // 수리(1 h 비가동)가 열린 권고를 닫아서, 온도가 계속 높으면 24 h 묶음과 상관없이 수리 뒤 새 권고가 나온다
        var chg3 = r.Advices.Where(a => a.EquipmentId == "CHG-03").ToList();
        var dbg = string.Join(" / ", chg3.Select(a => a.At.ToString("O")));
        Assert.True(chg3.Count == 2, dbg);
        Assert.True(chg3[1].At >= MesFixture.Start.AddDays(14).AddHours(-12), dbg); // 수리 끝난 첫 묶음에서 바로(온도가 여전히 높음)
        Assert.True(chg3[1].At - chg3[0].At < TimeSpan.FromHours(24), dbg);

        var now = _f.Clock.UtcNow;
        Assert.Equal("pdm_range", (await Assert.ThrowsAsync<DomainException>(() => s.AdviseAsync(now, now.AddHours(-1)))).Code);
        Assert.Equal("pdm_range", (await Assert.ThrowsAsync<DomainException>(() => s.AdviseAsync(now.AddDays(-40), now))).Code);
        Assert.Equal("pdm_range", (await Assert.ThrowsAsync<DomainException>(() => s.AdviseAsync(now.AddDays(-7), now))).Code);
        var thin = await s.AdviseAsync(now.AddDays(-30), now.AddDays(-20)); // 데이터 없는 구간
        Assert.All(thin.Equipment, e => Assert.StartsWith("정상 기준 부족", e.Note, StringComparison.Ordinal));
        Assert.Empty(thin.Advices);
    }
}
