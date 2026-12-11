namespace Mes.Collector.Agent;

/// <summary>
/// 설비 시계 오차 추정(20단계에서 보강). 스냅샷마다 (설비 시각 − 수집기 시각) 표본을 모아 중앙값을 오프셋으로 쓴다.
/// 중앙값: 통신 지연으로 한쪽으로 튄 표본에 덜 흔들린다. 설비 시계는 초 단위라 오차 ±1초는 허용.
/// </summary>
public sealed class ClockSync
{
    private readonly int _window;
    private readonly Queue<double> _samples = new();

    public ClockSync(int window = 15) => _window = window;

    public TimeSpan Offset { get; private set; }
    public int SampleCount => _samples.Count;

    public void AddSample(DateTimeOffset equipmentTime, DateTimeOffset localTime)
    {
        _samples.Enqueue((equipmentTime - localTime).TotalMilliseconds);
        while (_samples.Count > _window) _samples.Dequeue();
        var sorted = _samples.Order().ToArray();
        var mid = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        Offset = TimeSpan.FromMilliseconds(Math.Round(median / 1000) * 1000); // 초 단위로 반올림(설비 시계 분해능)
    }

    /// <summary>설비 시각 → 보정된(MES 기준) 시각.</summary>
    public DateTimeOffset Correct(DateTimeOffset equipmentTime) => equipmentTime - Offset;

    public void Reset() => _samples.Clear();
}
