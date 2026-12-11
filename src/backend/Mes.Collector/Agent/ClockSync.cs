namespace Mes.Collector.Agent;

/// <summary>
/// 설비 시계 오차 추정(20단계에서 보강). 스냅샷마다 (설비 시각 − 수집기 시각) 표본을 모아 중앙값을 오프셋으로 쓴다.
/// 중앙값: 통신 지연으로 한쪽으로 튄 표본에 덜 흔들린다. 설비 시계는 초 단위라 오차 ±1초는 허용.
/// </summary>
public sealed class ClockSync
{
    private readonly int _window;
    private readonly Queue<double> _samples = new();

    private readonly TimeSpan _jumpThreshold;
    private readonly List<double> _outliers = new();

    public ClockSync(int window = 15, TimeSpan? jumpThreshold = null)
    {
        _window = window;
        _jumpThreshold = jumpThreshold ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>설비 시계가 갑자기 바뀐 것(정비원 수동 조정, 배터리 교체)으로 판단해 표본을 버린 횟수.</summary>
    public int JumpsDetected { get; private set; }

    public TimeSpan Offset { get; private set; }
    public int SampleCount => _samples.Count;

    public void AddSample(DateTimeOffset equipmentTime, DateTimeOffset localTime)
    {
        var sample = (equipmentTime - localTime).TotalMilliseconds;
        if (_samples.Count >= 3 && Math.Abs(sample - Offset.TotalMilliseconds) > _jumpThreshold.TotalMilliseconds)
        {
            // 연속 3번 같은 쪽으로 크게 벗어나면 '시계 점프' — 과거 표본을 버리고 새 값으로 갈아탄다.
            // 1~2번은 통신 지연 등 일시 튐으로 보고 무시(중앙값 창에도 넣지 않음).
            _outliers.Add(sample);
            if (_outliers.Count < 3) return;
            _samples.Clear();
            foreach (var o in _outliers) _samples.Enqueue(o);
            _outliers.Clear();
            JumpsDetected++;
            Recompute();
            return;
        }
        _outliers.Clear();
        _samples.Enqueue(sample);
        while (_samples.Count > _window) _samples.Dequeue();
        Recompute();
    }

    private void Recompute()
    {
        var sorted = _samples.Order().ToArray();
        var mid = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        Offset = TimeSpan.FromMilliseconds(Math.Round(median / 1000) * 1000); // 초 단위로 반올림(설비 시계 분해능)
    }

    /// <summary>설비 시각 → 보정된(MES 기준) 시각.</summary>
    public DateTimeOffset Correct(DateTimeOffset equipmentTime) => equipmentTime - Offset;

    public void Reset() => _samples.Clear();
}
