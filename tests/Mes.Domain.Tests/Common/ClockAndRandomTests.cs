using Mes.Domain.Common;

namespace Mes.Domain.Tests.Common;

public class ClockAndRandomTests
{
    [Fact]
    public void 같은_시드는_같은_난수열을_만든다()
    {
        var a = new SeededRandom(42);
        var b = new SeededRandom(42);
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(a.NextDouble(), b.NextDouble());
            Assert.Equal(a.NextGaussian(), b.NextGaussian());
        }
    }

    [Fact]
    public void 가우시안_평균과_분산이_대략_0과_1이다()
    {
        var r = new SeededRandom(7);
        var xs = Enumerable.Range(0, 20000).Select(_ => r.NextGaussian()).ToArray();
        var mean = xs.Average();
        var var_ = xs.Select(x => (x - mean) * (x - mean)).Average();
        Assert.InRange(mean, -0.03, 0.03);
        Assert.InRange(var_, 0.95, 1.05);
    }

    [Fact]
    public void 파생_시드는_프로세스와_무관하게_안정적이다()
    {
        Assert.Equal(SeededRandom.Derive(1, "CHG-01"), SeededRandom.Derive(1, "CHG-01"));
        Assert.NotEqual(SeededRandom.Derive(1, "CHG-01"), SeededRandom.Derive(1, "CHG-02"));
    }

    [Fact]
    public void 수동_시계는_Advance_로만_흐른다()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var c = new ManualClock(t0);
        Assert.Equal(t0, c.UtcNow);
        c.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(t0.AddMinutes(5), c.UtcNow);
    }
}
