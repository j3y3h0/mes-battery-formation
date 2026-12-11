using Mes.Domain.Performance;

namespace Mes.Domain.Tests.Performance;

public class IntervalTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static Interval I(int a, int b) => new(T.AddMinutes(a), T.AddMinutes(b));

    [Fact]
    public void 합집합은_겹침과_맞닿음을_합친다() =>
        Assert.Equal(new[] { I(0, 30), I(40, 50) }, Interval.Union(new[] { I(10, 30), I(0, 10), I(5, 20), I(40, 50), I(45, 45) }));

    [Fact]
    public void 차집합() =>
        Assert.Equal(new[] { I(0, 10), I(20, 25), I(40, 60) }, Interval.Subtract(new[] { I(0, 60) }, new[] { I(10, 20), I(25, 40), I(15, 18) }));

    [Fact]
    public void 자르기() => Assert.Equal(I(10, 20), I(0, 30).Clip(I(10, 20)));
}

public class ShiftCalendarTests
{
    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);
    private readonly ShiftCalendar _cal = ShiftCalendar.Default;

    [Theory]
    [InlineData(2026, 12, 1, 8, 0, "2026-12-01/D")]
    [InlineData(2026, 12, 1, 19, 59, "2026-12-01/D")]
    [InlineData(2026, 12, 1, 20, 0, "2026-12-01/N")]
    [InlineData(2026, 12, 2, 0, 0, "2026-12-01/N")]   // 자정 넘김 → 시작일 귀속
    [InlineData(2026, 12, 2, 7, 59, "2026-12-01/N")]
    [InlineData(2026, 12, 2, 8, 0, "2026-12-02/D")]
    [InlineData(2027, 1, 1, 3, 0, "2026-12-31/N")]    // 연도 경계
    public void 시각의_교대_귀속(int y, int mo, int d, int h, int mi, string key) =>
        Assert.Equal(key, _cal.ShiftOf(new DateTimeOffset(y, mo, d, h, mi, 0, Kst)).Key);

    [Fact]
    public void UTC_로_들어와도_현지_교대로_귀속된다() =>
        Assert.Equal("2026-12-01/N", _cal.ShiftOf(new DateTimeOffset(2026, 12, 1, 15, 30, 0, TimeSpan.Zero)).Key); // KST 00:30

    [Fact]
    public void 기간의_교대_목록()
    {
        var ws = _cal.WindowsBetween(new DateTimeOffset(2026, 12, 1, 8, 0, 0, Kst), new DateTimeOffset(2026, 12, 3, 8, 0, 0, Kst)).ToList();
        Assert.Equal(new[] { "2026-12-01/D", "2026-12-01/N", "2026-12-02/D", "2026-12-02/N" }, ws.Select(w => w.Key));
    }

    [Fact]
    public void 교대합이_24시간이_아니면_거부() =>
        Assert.Throws<Mes.Domain.Common.DomainException>(() => new ShiftCalendar(Kst, new[] { new ShiftDefinition("D", new TimeOnly(8, 0), TimeSpan.FromHours(8)) }));
}

public class OeeCalculatorTests
{
    private static readonly TimeSpan Kst = TimeSpan.FromHours(9);
    private static readonly DateTimeOffset S = new(2026, 12, 1, 8, 0, 0, Kst);
    private static DateTimeOffset M(double min) => S.AddMinutes(min);

    /// <summary>
    /// 알려진 데이터셋: OEE 교육 자료에 널리 쓰이는 공개 예제(8h 교대, 휴식 60분, 정지 47분, 이상 CT 1초, 총 19,271 / 양품 18,848).
    /// 기대값: A=0.8881, P=0.8611, Q=0.9780, OEE=0.7479.
    /// </summary>
    [Fact]
    public void 공개_예제_데이터셋과_일치한다()
    {
        var input = new OeeInput(
            new Interval(M(0), M(480)),
            TimeSpan.FromSeconds(1),
            new[] { new Interval(M(120), M(135)), new Interval(M(240), M(270)), new Interval(M(360), M(375)) },
            new[] { new DowntimeSpan(M(60), M(107), false) },
            new[] { new ProductionCount("all", M(400), 19_271, 18_848) });
        var r = OeeCalculator.Calculate(input);
        Assert.Equal(TimeSpan.FromMinutes(420), r.PlannedProductionTime);
        Assert.Equal(TimeSpan.FromMinutes(373), r.RunTime);
        Assert.Equal(0.8881, r.Availability, 4);
        Assert.Equal(0.8611, r.Performance, 4);
        Assert.Equal(0.9780, r.Quality, 4);
        Assert.Equal(0.7479, r.Oee, 4);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void 교대_경계를_걸친_정지는_각_교대로_나뉜다()
    {
        var down = new DowntimeSpan(M(11 * 60 + 30), M(12 * 60 + 30), false); // 19:30 ~ 20:30
        var day = OeeCalculator.Calculate(new OeeInput(new Interval(M(0), M(720)), TimeSpan.FromMinutes(1), Array.Empty<Interval>(), new[] { down }, Array.Empty<ProductionCount>()));
        var night = OeeCalculator.Calculate(new OeeInput(new Interval(M(720), M(1440)), TimeSpan.FromMinutes(1), Array.Empty<Interval>(), new[] { down }, Array.Empty<ProductionCount>()));
        Assert.Equal(TimeSpan.FromMinutes(30), day.UnplannedDowntime);
        Assert.Equal(TimeSpan.FromMinutes(30), night.UnplannedDowntime);
    }

    [Fact]
    public void 자정을_넘는_야간_교대()
    {
        var night = ShiftCalendar.Default.Window(new DateOnly(2026, 12, 1), "N");
        var down = new DowntimeSpan(new DateTimeOffset(2026, 12, 1, 23, 30, 0, Kst), new DateTimeOffset(2026, 12, 2, 0, 30, 0, Kst), false);
        var r = OeeCalculator.Calculate(new OeeInput(night.Range, TimeSpan.FromMinutes(1), Array.Empty<Interval>(), new[] { down }, Array.Empty<ProductionCount>()));
        Assert.Equal(TimeSpan.FromHours(12), r.PlannedProductionTime);
        Assert.Equal(TimeSpan.FromMinutes(60), r.UnplannedDowntime);
        Assert.Equal(11.0 / 12.0, r.Availability, 9);
    }

    [Fact]
    public void 중복_비가동과_중복_카운트는_한번만_센다()
    {
        var d = new DowntimeSpan(M(10), M(40), false);
        var r = OeeCalculator.Calculate(new OeeInput(new Interval(M(0), M(100)), TimeSpan.FromMinutes(1),
            Array.Empty<Interval>(),
            new[] { d, d, new DowntimeSpan(M(30), M(50), false) },
            new[] { new ProductionCount("e1", M(60), 10, 9), new ProductionCount("e1", M(60), 10, 9), new ProductionCount("e2", M(70), 10, 10) }));
        Assert.Equal(TimeSpan.FromMinutes(40), r.UnplannedDowntime);
        Assert.Equal(20, r.TotalCount);
        Assert.Equal(19, r.GoodCount);
        Assert.Contains(r.Warnings, w => w.Contains("중복 카운트"));
        Assert.Contains(r.Warnings, w => w.Contains("합집합"));
    }

    [Fact]
    public void 종료가_누락된_정지는_평가시점까지로_계산한다()
    {
        var r = OeeCalculator.Calculate(new OeeInput(new Interval(M(0), M(720)), TimeSpan.FromMinutes(1),
            Array.Empty<Interval>(), new[] { new DowntimeSpan(M(100), null, false) }, Array.Empty<ProductionCount>(), Now: M(160)));
        Assert.Equal(TimeSpan.FromMinutes(160), r.PlannedProductionTime);
        Assert.Equal(TimeSpan.FromMinutes(60), r.UnplannedDowntime);
        Assert.Contains(r.Warnings, w => w.Contains("종료 없는"));
    }

    [Fact]
    public void 계획정지는_계획시간에서_빠지고_겹친_비계획정지는_이중차감하지_않는다()
    {
        var r = OeeCalculator.Calculate(new OeeInput(new Interval(M(0), M(600)), TimeSpan.FromMinutes(1),
            new[] { new Interval(M(240), M(300)) },                     // 식사 60
            new[]
            {
                new DowntimeSpan(M(280), M(320), false),               // 계획정지와 20분 겹침 → 비계획 20분
                new DowntimeSpan(M(400), M(430), true, "DT-PM-01"),   // 계획 사유 → 계획정지 30
            },
            Array.Empty<ProductionCount>()));
        Assert.Equal(TimeSpan.FromMinutes(510), r.PlannedProductionTime);
        Assert.Equal(TimeSpan.FromMinutes(20), r.UnplannedDowntime);
        Assert.Equal(TimeSpan.FromMinutes(490), r.RunTime);
    }

    [Fact]
    public void 성능이_100퍼센트를_넘으면_자르고_경고한다()
    {
        var r = OeeCalculator.Calculate(new OeeInput(new Interval(M(0), M(60)), TimeSpan.FromMinutes(1),
            Array.Empty<Interval>(), Array.Empty<DowntimeSpan>(), new[] { new ProductionCount("x", M(10), 120, 120) }));
        Assert.Equal(1.0, r.Performance);
        Assert.Contains(r.Warnings, w => w.Contains("100%"));
    }

    [Fact]
    public void 창_밖_카운트와_역전된_정지는_무시()
    {
        var r = OeeCalculator.Calculate(new OeeInput(new Interval(M(0), M(60)), TimeSpan.FromMinutes(1),
            Array.Empty<Interval>(), new[] { new DowntimeSpan(M(30), M(20), false) },
            new[] { new ProductionCount("a", M(-1), 5, 5), new ProductionCount("b", M(60), 5, 5), new ProductionCount("c", M(30), 30, 27) }));
        Assert.Equal(30, r.TotalCount);
        Assert.Equal(1.0, r.Availability);
        Assert.Equal(0.5, r.Performance, 9);
        Assert.Equal(0.9, r.Quality, 9);
        Assert.Contains(r.Warnings, w => w.Contains("이른"));
    }

    [Fact]
    public void 전부_계획정지면_0으로_나누지_않는다()
    {
        var r = OeeCalculator.Calculate(new OeeInput(new Interval(M(0), M(60)), TimeSpan.FromMinutes(1),
            new[] { new Interval(M(0), M(60)) }, Array.Empty<DowntimeSpan>(), Array.Empty<ProductionCount>()));
        Assert.Equal(0, r.Oee);
    }
}
