using Mes.Application.Integration;

namespace Mes.Application.Tests;

/// <summary>28단계: 일일 작업(재고 대사) 실행 판단 — KST 기준, 하루 한 번, 놓친 날 보충.</summary>
public class DailyScheduleTests
{
    private static readonly TimeOnly At = new(7, 30);
    private static DateTimeOffset Kst(int d, int h, int m) => new(2026, 12, d, h, m, 0, TimeSpan.FromHours(9));

    [Fact]
    public void 현지시각_전에는_실행하지_않고_이후_첫_확인때_한번만_실행한다()
    {
        Assert.False(DailySchedule.IsDue(Kst(2, 7, 29), At, new DateOnly(2026, 12, 1)));
        Assert.True(DailySchedule.IsDue(Kst(2, 7, 30), At, new DateOnly(2026, 12, 1)));
        Assert.False(DailySchedule.IsDue(Kst(2, 23, 0), At, new DateOnly(2026, 12, 2)));
    }

    [Fact]
    public void 처음_실행이거나_서버가_꺼져있어_놓친날은_켜진뒤_바로_실행한다()
    {
        Assert.True(DailySchedule.IsDue(Kst(5, 10, 0), At, null));
        Assert.True(DailySchedule.IsDue(Kst(5, 10, 0), At, new DateOnly(2026, 12, 2)));
    }

    [Fact]
    public void 날짜는_UTC가_아니라_KST로_센다()
    {
        var utc = new DateTimeOffset(2026, 12, 1, 22, 40, 0, TimeSpan.Zero); // KST 12-02 07:40
        Assert.Equal(new DateOnly(2026, 12, 2), DailySchedule.LocalDay(utc));
        Assert.True(DailySchedule.IsDue(utc, At, new DateOnly(2026, 12, 1)));
    }
}
