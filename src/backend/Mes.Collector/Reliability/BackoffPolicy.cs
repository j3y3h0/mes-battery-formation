using Mes.Domain.Common;

namespace Mes.Collector.Reliability;

/// <summary>
/// 지수 백오프 + 지터. attempt 1 → initial, 2 → 2×, ... 상한 max. 지터(±비율)는 여러 수집기가 동시에 재연결 폭주하는 것을 막는다.
/// 난수는 주입(IRandom) — 테스트에서 재현 가능.
/// </summary>
public sealed class BackoffPolicy
{
    private readonly TimeSpan _initial;
    private readonly TimeSpan _max;
    private readonly double _jitter;
    private readonly IRandom _random;

    public BackoffPolicy(TimeSpan initial, TimeSpan max, double jitter, IRandom random)
    {
        if (initial <= TimeSpan.Zero || max < initial) throw new ArgumentOutOfRangeException(nameof(initial));
        if (jitter is < 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(jitter));
        _initial = initial;
        _max = max;
        _jitter = jitter;
        _random = random;
    }

    public static BackoffPolicy Default(IRandom random) => new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), 0.2, random);

    public TimeSpan Delay(int attempt)
    {
        if (attempt < 1) attempt = 1;
        var baseMs = Math.Min(_max.TotalMilliseconds, _initial.TotalMilliseconds * Math.Pow(2, Math.Min(attempt - 1, 30)));
        var factor = 1 + (_jitter * ((_random.NextDouble() * 2) - 1));
        return TimeSpan.FromMilliseconds(Math.Round(baseMs * factor));
    }
}
