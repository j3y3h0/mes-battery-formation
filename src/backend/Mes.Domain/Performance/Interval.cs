namespace Mes.Domain.Performance;

/// <summary>반열린 구간 [Start, End).</summary>
public readonly record struct Interval(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Length => End > Start ? End - Start : TimeSpan.Zero;

    public bool IsEmpty => End <= Start;

    public Interval Clip(Interval window) =>
        new(Start < window.Start ? window.Start : Start, End > window.End ? window.End : End);

    public static TimeSpan TotalLength(IEnumerable<Interval> xs) =>
        xs.Aggregate(TimeSpan.Zero, (acc, i) => acc + i.Length);

    /// <summary>겹치거나 맞닿은 구간을 합친다(중복 이벤트 제거 효과).</summary>
    public static List<Interval> Union(IEnumerable<Interval> xs)
    {
        var sorted = xs.Where(i => !i.IsEmpty).OrderBy(i => i.Start).ToList();
        var result = new List<Interval>();
        foreach (var i in sorted)
        {
            if (result.Count > 0 && i.Start <= result[^1].End)
            {
                var last = result[^1];
                result[^1] = last with { End = i.End > last.End ? i.End : last.End };
            }
            else
            {
                result.Add(i);
            }
        }
        return result;
    }

    /// <summary>a − b (b 와 겹치는 부분을 뺀다). 입력은 Union 된 것으로 가정하지 않는다.</summary>
    public static List<Interval> Subtract(IEnumerable<Interval> a, IEnumerable<Interval> b)
    {
        var cut = Union(b);
        var result = new List<Interval>();
        foreach (var x in Union(a))
        {
            var cur = x.Start;
            foreach (var c in cut)
            {
                if (c.End <= cur || c.Start >= x.End) continue;
                if (c.Start > cur) result.Add(new Interval(cur, c.Start));
                if (c.End > cur) cur = c.End;
                if (cur >= x.End) break;
            }
            if (cur < x.End) result.Add(new Interval(cur, x.End));
        }
        return result;
    }
}
