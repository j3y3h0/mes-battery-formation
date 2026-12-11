namespace Mes.Domain.Common;

/// <summary>
/// 시간 추상화. 도메인/애플리케이션/수집기/시뮬레이터는 DateTime.Now 를 직접 쓰지 않고 이것을 주입받는다.
/// 테스트에서는 <see cref="ManualClock"/> 으로 시간을 결정적으로 제어한다.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>테스트·시뮬레이션용 수동 시계. Advance 로만 시간이 흐른다.</summary>
public sealed class ManualClock : IClock
{
    private DateTimeOffset _now;
    private readonly object _gate = new();

    public ManualClock(DateTimeOffset start) => _now = start;

    public DateTimeOffset UtcNow { get { lock (_gate) { return _now; } } }

    public void Advance(TimeSpan by) { lock (_gate) { _now = _now.Add(by); } }

    public void Set(DateTimeOffset to) { lock (_gate) { _now = to; } }
}
