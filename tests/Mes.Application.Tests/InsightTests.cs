using Mes.Application.Insights;
using Mes.Application.Persistence;
using Mes.Domain.Downtime;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;

namespace Mes.Application.Tests;

/// <summary>36단계: 규칙·통계 인사이트(불량 원인 후보, 비가동 패턴, 일일 리포트)와 근거 검증.</summary>
public class InsightAnalyticsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero); // KST 09:00
    private static readonly InsightOptions O = new();

    [Theory]
    [InlineData(23, 0, "08-12")]  // KST 08:00
    [InlineData(14, 0, "20-24")]  // KST 23:00
    [InlineData(18, 0, "00-04")]  // KST 03:00
    [InlineData(22, 59, "04-08")] // KST 07:59
    public void 시간대는_KST_생산일_08시_기준_4시간_구간이다(int utcHour, int minute, string band)
        => Assert.Equal(band, InsightAnalytics.TimeBand(new DateTimeOffset(2026, 12, 1, utcHour, minute, 0, TimeSpan.Zero)));

    [Fact]
    public void 두_비율_z는_합동분산으로_계산하고_분산0이면_0이다()
    {
        Assert.Equal(3.423, InsightAnalytics.TwoProportionZ(10, 100, 10, 400), 3);
        Assert.Equal(0, InsightAnalytics.TwoProportionZ(0, 100, 0, 100));
        Assert.Equal(0, InsightAnalytics.TwoProportionZ(1, 0, 1, 10));
    }

    /// <summary>4대 × 레시피 2종 × 2일, CHG-03 만 NG 10 %, 나머지 1 %.</summary>
    private static List<CellOutcome> Cells(bool recipeOnlyOnChg03 = false, double hotRate = 0.10)
    {
        var list = new List<CellOutcome>();
        var n = 0;
        foreach (var eq in new[] { "CHG-01", "CHG-02", "CHG-03", "CHG-04" })
        {
            for (var i = 0; i < 200; i++, n++)
            {
                var recipe = recipeOnlyOnChg03 ? (eq == "CHG-03" ? "R-B v1" : "R-A v1") : (i % 2 == 0 ? "R-A v1" : "R-B v1");
                var ng = eq == "CHG-03" ? i < 200 * hotRate : i % 100 == 0 && i > 0 || i == 1; // CHG-03: 20건 / 나머지: 2건
                list.Add(new CellOutcome($"C{n:D5}", eq, recipe, T0.AddHours(i % 6 * 4), T0.AddDays(1).AddMinutes(i), ng)); // 시간대는 고르게
            }
        }
        return list;
    }

    [Fact]
    public void NG가_몰린_설비가_첫_후보이고_고르게_퍼진_축은_후보가_아니다()
    {
        var f = InsightAnalytics.RankFactors(Cells(), O);
        var top = f[0];
        Assert.Equal(("설비", "CHG-03", 200, 20), (top.Dimension, top.Value, top.Cells, top.Ng));
        Assert.True(top.Z > 5 && top.Lift > 5);
        Assert.Null(top.ConfoundedWith);
        Assert.DoesNotContain(f, x => x.Dimension == "레시피");
    }

    [Fact]
    public void 레시피가_한_설비에서만_쓰이면_둘_다_후보이고_교락으로_표시한다()
    {
        var f = InsightAnalytics.RankFactors(Cells(recipeOnlyOnChg03: true), O);
        var eq = Assert.Single(f, x => x.Dimension == "설비");
        var rc = Assert.Single(f, x => x.Dimension == "레시피");
        Assert.Equal(("CHG-03", "R-B v1"), (eq.Value, rc.Value));
        Assert.Equal("레시피 R-B v1", eq.ConfoundedWith);
        Assert.Equal("설비 CHG-03", rc.ConfoundedWith);
    }

    [Fact]
    public void 표본이_작거나_차이가_작으면_후보가_없다()
    {
        Assert.Empty(InsightAnalytics.RankFactors(Cells().Take(30).ToList(), O)); // CHG-01 30셀뿐
        Assert.Empty(InsightAnalytics.RankFactors(Cells(hotRate: 0.012).ToList(), O)); // CHG-03 NG 3건 ≈ 나머지와 비슷
        Assert.Empty(InsightAnalytics.RankFactors(Array.Empty<CellOutcome>(), O));
    }

    [Fact]
    public void 급증은_기준기간_대비_단측_z로_판정한다()
    {
        static List<CellOutcome> Batch(int n, int ng) => Enumerable.Range(0, n).Select(i => new CellOutcome($"X{i}", "CHG-01", null, null, T0, i < ng)).ToList();
        var baseline = Batch(2000, 20); // 1 %
        Assert.True(InsightAnalytics.Spike(Batch(400, 20), baseline, O).Spike);  // 5 %
        Assert.False(InsightAnalytics.Spike(Batch(400, 6), baseline, O).Spike);  // 1.5 %: z≈1.0
        var none = InsightAnalytics.Spike(Batch(400, 20), Array.Empty<CellOutcome>(), O);
        Assert.Equal((null, null, false), (none.BaselineRate, none.Z, none.Spike));
        var zero = InsightAnalytics.Spike(Batch(400, 1), Batch(100, 0), O); // 기준 0 % → z = 건수
        Assert.Equal((1d, false), (zero.Z!.Value, zero.Spike));
    }

    private static DowntimeInput Dt(string eq, int startMin, int? lenMin, string? reason = "DT-EQ-01", bool micro = false, bool planned = false, bool unclassified = false)
    {
        var s = T0.AddMinutes(startMin);
        return new DowntimeInput(eq, s, lenMin is { } l ? s.AddMinutes(l) : null, reason, micro, planned, unclassified, s.AddMinutes(30), reason is null ? null : s.AddMinutes(5));
    }

    [Fact]
    public void 비가동은_창으로_자르고_순간정지_계획정지_미입력을_구분한다()
    {
        var input = new[]
        {
            Dt("CHG-01", -30, 60),                         // 창 앞에서 시작 → 30분만
            Dt("CHG-01", 120, 20, reason: null),           // 미입력, 기한 지남
            Dt("CHG-02", 200, 1, reason: null, micro: true),
            Dt("CHG-02", 300, 40, reason: "DT-PM-01", planned: true),
            Dt("CHG-03", 400, 10, reason: "DT-ETC", unclassified: true),
            Dt("CHG-04", 1400, null, reason: null),        // 열림, asOf(1440분)까지 40분이지만 창 끝 1420분까지 20분
        };
        var d = InsightAnalytics.Downtime(input, T0, T0.AddMinutes(1420), T0.AddMinutes(1440), ["CHG-01", "CHG-02", "CHG-03", "CHG-04"], O);
        Assert.Equal((5, 1, 120d), (d.Stops, d.Micro, d.Minutes));
        Assert.Equal(50d / 80, d.NoReasonShare!.Value, 6); // 비계획 80분 중 미입력 20+20, 미분류 10
        Assert.Equal(2, d.Overdue);
        Assert.Equal(("CHG-01", 50d), (d.ByEquipment[0].Key, d.ByEquipment[0].Minutes));
        Assert.Equal("(미입력)", d.ByReason[0].Key); // 40분(계획정지 DT-PM-01 40분과 동률 → 이름순)
        var r1 = d.Reliability.Single(r => r.EquipmentId == "CHG-01");
        Assert.Equal((2, 50d, 25d), (r1.Stops, r1.DowntimeMinutes, r1.MttrMinutes!.Value));
    }

    [Fact]
    public void 같은_설비_사유가_24시간_안에_3번이면_반복정지다()
    {
        var input = new[]
        {
            Dt("CHG-02", 0, 10, "DT-EQ-03"), Dt("CHG-02", 600, 10, "DT-EQ-03"), Dt("CHG-02", 1300, 10, "DT-EQ-03"), // 3번/24h 이내
            Dt("CHG-02", 3000, 10, "DT-EQ-03"),                                                                   // 하루 넘어서
            Dt("CHG-01", 0, 10, "DT-EQ-03"), Dt("CHG-01", 2000, 10, "DT-EQ-03"), Dt("CHG-01", 4000, 10, "DT-EQ-03"), // 3번이지만 넓게
            Dt("CHG-03", 0, 10, "DT-ETC", unclassified: true), Dt("CHG-03", 10, 10, "DT-ETC", unclassified: true), Dt("CHG-03", 20, 10, "DT-ETC", unclassified: true),
        };
        var d = InsightAnalytics.Downtime(input, T0, T0.AddDays(4), T0.AddDays(4), [], O);
        var r = Assert.Single(d.Repeats);
        Assert.Equal(("CHG-02", "DT-EQ-03", 3, T0, T0.AddMinutes(1300)), (r.EquipmentId, r.ReasonCode, r.Count, r.First, r.Last));
    }

    [Fact]
    public void 문장의_숫자가_근거에_없으면_검증에_걸린다()
    {
        var ok = new InsightSentence("x", "NG 율 5.0%(20/400), CHG-03.", [new("NG 율", "5.0%"), new("NG", "20"), new("셀", "400"), new("설비", "CHG-03")]);
        Assert.True(InsightGuard.IsGrounded(ok));
        var bad = ok with { Text = "NG 율 5.0%(20/400), CHG-03 이 평소보다 3배 높다." };
        Assert.Equal(new[] { "3" }, InsightGuard.UnsupportedNumbers(bad));
        Assert.False(InsightGuard.IsGrounded(bad));
        Assert.False(InsightGuard.IsGrounded(ok with { Evidence = [] }));
        Assert.True(InsightGuard.IsGrounded(new InsightSentence("x", "1,234건", [new("건", "1234")])));
    }
}

public class InsightProviderTests : IDisposable
{
    private readonly MesFixture _f = new();
    public void Dispose() => _f.Dispose();

    private static readonly DateOnly Day = new(2026, 12, 8);

    /// <summary>12-01~12-07 기준(1 %), 12-08 CHG-03·야간(20~24시)에 NG 몰림.</summary>
    private async Task SeedCellsAsync()
    {
        await using var db = _f.NewDb();
        var n = 0;
        void Add(DateTimeOffset graded, string eq, bool ng, int hourKst)
        {
            var start = new DateTimeOffset(graded.Year, graded.Month, graded.Day, 0, 0, 0, TimeSpan.FromHours(9)).AddDays(-4).AddHours(hourKst);
            db.CellTraceSummaries.Add(new CellTraceSummary
            {
                CellId = $"CI{n++:D6}", WorkOrderNo = "WO-1", Status = 1, Grade = ng ? 9 : 1, RegisteredAt = start.AddHours(-1),
                FormationEquipmentId = eq, RecipeCode = "R-FORM", RecipeVersion = 1, FormationStartedAt = start, GradedAt = graded,
            });
        }
        var dayStart = Mes.Application.Reporting.ProductionDay.StartUtc(Day);
        string[] eqs = ["CHG-01", "CHG-02", "CHG-03", "CHG-04"];
        for (var d = 7; d >= 1; d--)
            for (var i = 0; i < 400; i++)
                Add(dayStart.AddDays(-d).AddMinutes(i), eqs[i % 4], i % 100 == 0, 9 + (i % 6) * 2);
        for (var i = 0; i < 400; i++)
        {
            var eq = eqs[i % 4];
            Add(dayStart.AddMinutes(i * 3), eq, eq == "CHG-03" ? i % 10 == 2 : i % 100 == 0, eq == "CHG-03" ? 21 : 9 + (i % 6) * 2);
        }
        await db.SaveChangesAsync();
    }

    private async Task SeedDowntimeAsync()
    {
        await using var db = _f.NewDb();
        var p = DowntimePolicy.Default;
        var reason = db.ReasonCodes.Single(r => r.Code == "DT-EQ-03");
        var dayStart = Mes.Application.Reporting.ProductionDay.StartUtc(Day);
        foreach (var (eq, min, len, withReason) in new[] { ("CHG-02", 60, 15, true), ("CHG-02", 300, 25, true), ("CHG-02", 700, 12, true), ("CHG-01", 400, 30, false), ("CHG-04", 350, 5, true) })
        {
            var e = new DowntimeEvent(_f.Ids.NewId(), eq, EquipmentState.Alarm, dayStart.AddMinutes(min), p);
            e.Close(dayStart.AddMinutes(min + len), p);
            if (withReason) e.RecordReason(reason, "op1", dayStart.AddMinutes(min + len + 1));
            db.DowntimeEvents.Add(e);
        }
        await db.SaveChangesAsync();
    }

    private RuleBasedInsightProvider Provider() => new(_f.NewDb(), _f.Clock);

    [Fact]
    public async Task 일일_리포트는_급증과_원인후보_반복정지_기한초과를_근거와_함께_문장으로_만든다()
    {
        await SeedCellsAsync();
        await SeedDowntimeAsync();
        _f.Clock.Set(Mes.Application.Reporting.ProductionDay.StartUtc(Day).AddDays(1).AddHours(1));

        var r = await Provider().DailyReportAsync(Day);

        Assert.Equal("rules-v1", r.GeneratedBy);
        Assert.All(r.Sentences, s => Assert.True(InsightGuard.IsGrounded(s), $"근거 없는 숫자 {string.Join(",", InsightGuard.UnsupportedNumbers(s))}: {s.Text}"));
        var kinds = r.Sentences.Select(s => s.Kind).ToList();
        Assert.Equal(new[] { "production", "quality", "defect-candidate", "defect-candidate", "caution", "downtime", "downtime", "downtime", "downtime", "repeat", "overdue" }, kinds);
        Assert.Equal("NG 율 6.0%(24/400)로 직전 7일 1.0% 대비 급증(z 10.1).", r.Sentences[1].Text); // docs/AI.md 예시와 같음
        Assert.Contains("설비 CHG-03", r.Sentences[2].Text);
        Assert.Contains("시간대 20-24", r.Sentences[3].Text);
        Assert.Contains("가를 수 없다", r.Sentences[2].Text); // CHG-03 = 야간 → 교락
        Assert.Contains("CHG-02 에서 'DT-EQ-03' 정지가 24시간 안에 3번", r.Sentences.Single(s => s.Kind == "repeat").Text);
        Assert.Contains(r.Sentences, s => s.Text.Contains("12-16시(KST)에 몰렸다", StringComparison.Ordinal)); // 3건 69 %
        Assert.Contains("미입력 정지 1건", r.Sentences.Single(s => s.Kind == "overdue").Text);
        Assert.Contains("근거:", r.ToMarkdown());

        // 결정적: 같은 데이터면 같은 문장
        var again = await Provider().DailyReportAsync(Day);
        Assert.Equal(r.Sentences.Select(s => s.Text), again.Sentences.Select(s => s.Text));
    }

    [Fact]
    public async Task 급증이_아니면_일일_리포트에_원인후보를_넣지_않고_데이터가_없어도_문장은_근거를_가진다()
    {
        var empty = await Provider().DailyReportAsync(Day);
        Assert.Equal(new[] { "production", "quality", "downtime" }, empty.Sentences.Select(s => s.Kind));
        Assert.All(empty.Sentences, s => Assert.True(InsightGuard.IsGrounded(s), s.Text));
        Assert.Contains("진행 중", empty.Sentences[0].Text); // 시계(12-01)가 생산일보다 앞
    }

    [Fact]
    public async Task 분석_구간이_거꾸로면_거부한다()
    {
        var p = Provider();
        await Assert.ThrowsAsync<Mes.Domain.Common.DomainException>(() => p.AnalyzeDefectsAsync(MesFixture.Start, MesFixture.Start));
        await Assert.ThrowsAsync<Mes.Domain.Common.DomainException>(() => p.SummarizeDowntimeAsync(MesFixture.Start, MesFixture.Start.AddHours(-1)));
    }
}
