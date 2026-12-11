namespace Mes.Domain.Common;

/// <summary>
/// 난수 추상화. 시뮬레이터·시뮬레이션은 시드 기반 구현을 써서 같은 시드면 같은 결과가 나온다.
/// </summary>
public interface IRandom
{
    /// <summary>[0, 1) 균등분포</summary>
    double NextDouble();

    /// <summary>[minInclusive, maxExclusive)</summary>
    int Next(int minInclusive, int maxExclusive);

    /// <summary>표준정규분포 N(0,1) (Box–Muller)</summary>
    double NextGaussian();
}

/// <summary>System.Random(seed) 기반 결정적 난수. 스레드 안전하지 않으므로 소유자 단위로 생성한다.</summary>
public sealed class SeededRandom : IRandom
{
    private readonly Random _random;
    private double? _spare;

    public SeededRandom(int seed) => _random = new Random(seed);

    public double NextDouble() => _random.NextDouble();

    public int Next(int minInclusive, int maxExclusive) => _random.Next(minInclusive, maxExclusive);

    public double NextGaussian()
    {
        if (_spare is { } s)
        {
            _spare = null;
            return s;
        }
        double u1, u2, r;
        do
        {
            u1 = (2.0 * _random.NextDouble()) - 1.0;
            u2 = (2.0 * _random.NextDouble()) - 1.0;
            r = (u1 * u1) + (u2 * u2);
        } while (r >= 1.0 || r == 0.0);
        var factor = Math.Sqrt(-2.0 * Math.Log(r) / r);
        _spare = u2 * factor;
        return u1 * factor;
    }

    /// <summary>부모 시드에서 설비별 하위 시드를 안정적으로 파생한다(문자열 해시는 프로세스마다 달라서 쓰지 않음).</summary>
    public static int Derive(int seed, string key)
    {
        unchecked
        {
            var h = (uint)seed ^ 2166136261u;
            foreach (var ch in key)
            {
                h ^= ch;
                h *= 16777619u;
            }
            return (int)(h & 0x7FFFFFFF);
        }
    }
}
