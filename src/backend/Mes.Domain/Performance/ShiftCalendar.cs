namespace Mes.Domain.Performance;

public sealed record ShiftDefinition(string Code, TimeOnly Start, TimeSpan Length);

public sealed record ShiftWindow(string Key, DateOnly BusinessDate, string ShiftCode, Interval Range);

/// <summary>
/// 교대 달력. 공장 현지 시간대(오프셋)로 교대를 정의한다.
/// 자정을 넘는 교대(야간 20:00~08:00)의 일자 귀속은 **교대 시작일**(FACTORY.md).
/// </summary>
public sealed class ShiftCalendar
{
    public ShiftCalendar(TimeSpan utcOffset, IReadOnlyList<ShiftDefinition> shifts)
    {
        UtcOffset = utcOffset;
        Shifts = shifts;
        var total = shifts.Aggregate(TimeSpan.Zero, (a, s) => a + s.Length);
        if (total != TimeSpan.FromDays(1))
            throw new Common.DomainException("shift_cover", "교대 길이의 합은 24시간이어야 합니다.");
    }

    public TimeSpan UtcOffset { get; }
    public IReadOnlyList<ShiftDefinition> Shifts { get; }

    /// <summary>가상 공장 기본: KST, 주간 08~20, 야간 20~익일 08.</summary>
    public static ShiftCalendar Default { get; } = new(TimeSpan.FromHours(9), new[]
    {
        new ShiftDefinition("D", new TimeOnly(8, 0), TimeSpan.FromHours(12)),
        new ShiftDefinition("N", new TimeOnly(20, 0), TimeSpan.FromHours(12)),
    });

    public ShiftWindow Window(DateOnly businessDate, string shiftCode)
    {
        var def = Shifts.Single(s => s.Code == shiftCode);
        var start = new DateTimeOffset(businessDate.ToDateTime(def.Start), UtcOffset);
        return new ShiftWindow($"{businessDate:yyyy-MM-dd}/{shiftCode}", businessDate, shiftCode, new Interval(start, start + def.Length));
    }

    public ShiftWindow ShiftOf(DateTimeOffset at)
    {
        var local = at.ToOffset(UtcOffset);
        var date = DateOnly.FromDateTime(local.DateTime);
        // 전날 시작한 교대에 속할 수도 있으므로 전날·당일 후보를 모두 본다.
        foreach (var d in new[] { date.AddDays(-1), date })
        foreach (var s in Shifts)
        {
            var w = Window(d, s.Code);
            if (at >= w.Range.Start && at < w.Range.End) return w;
        }
        throw new InvalidOperationException("교대 정의가 하루를 덮지 않습니다.");
    }

    public IEnumerable<ShiftWindow> WindowsBetween(DateTimeOffset from, DateTimeOffset to)
    {
        var w = ShiftOf(from);
        while (w.Range.Start < to)
        {
            yield return w;
            w = ShiftOf(w.Range.End);
        }
    }
}
