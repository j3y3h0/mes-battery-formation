using Mes.Domain.Common;

namespace Mes.Domain.Maintenance;

/// <summary>
/// 설비 건강 신호 하나의 정상 기준(Phase I: 정비 직후 정상 구간에서 추정). 탐지기는 (x − Mean) / Sigma 로 표준화해서 본다.
/// </summary>
public sealed record SignalBaseline(string Signal, double Mean, double Sigma)
{
    /// <summary>정상 구간 값으로 평균·표본표준편차(n − 1). 값이 10개 미만이거나 σ = 0 이면 거부.</summary>
    public static SignalBaseline Estimate(string signal, IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 10) throw new DomainException("pdm_baseline", $"{signal}: 기준 추정에 값이 10개 이상 필요합니다({values.Count}).");
        var mean = values.Average();
        var sd = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1));
        if (!(sd > 0)) throw new DomainException("pdm_baseline", $"{signal}: 정상 구간 산포가 0 입니다.");
        return new SignalBaseline(signal, mean, sd);
    }

    public double Z(double x) => (x - Mean) / Sigma;
}

public enum DetectorKind
{
    /// <summary>단일 값 3σ(Shewhart). 지금 설비 알람이 하는 방식(한 번 넘으면) — 비교 기준.</summary>
    Shewhart,
    /// <summary>EWMA(λ, L) 위쪽 한쪽. 작은 지속 이동에 민감.</summary>
    Ewma,
    /// <summary>표준화 CUSUM(k, h) 위쪽 한쪽.</summary>
    Cusum,
    /// <summary>다변량 EWMA(신호 독립 가정, 대각 공분산). 신호 여러 개가 조금씩 함께 오를 때.</summary>
    Mewma,
}

/// <summary>탐지기 설정. 기본값: EWMA λ 0.2·L 3, CUSUM k 0.5·h 5, MEWMA λ 0.2·h 16.27(χ²₃ 99.9 % 분위수).</summary>
public sealed record DetectorSettings(
    DetectorKind Kind, double Lambda = 0.2, double L = 3.0, double K = 0.5, double H = 5.0, double MewmaLimit = 16.27)
{
    public string Label => Kind switch
    {
        DetectorKind.Shewhart => $"단일 값 {L:0.#}σ",
        DetectorKind.Ewma => $"EWMA(λ {Lambda:0.##}, L {L:0.##})",
        DetectorKind.Cusum => $"CUSUM(k {K:0.##}, h {H:0.##})",
        _ => $"MEWMA(λ {Lambda:0.##}, h {MewmaLimit:0.##})",
    };
}

/// <summary>
/// 한 설비의 건강 신호 묶음을 보는 탐지기. 표준화 값 배열을 한 번씩 넣고(<see cref="Update"/>), 신호가 나면 어느 신호가 넘었는지 돌려준다.
/// 단변량(Shewhart·EWMA·CUSUM)은 신호마다 따로, MEWMA 는 묶어서 본다. 모두 위쪽(나빠지는 쪽)만 — 온도·저항·순간정지는 내려가면 좋은 신호라서.
/// MEWMA 만은 정의상 양쪽(T²)이지만, 원인 신호를 고를 때 위로 간 성분만 적는다.
/// </summary>
public sealed class ShiftDetector
{
    private readonly DetectorSettings _s;
    private readonly double[] _z;
    private readonly double[] _c;
    private int _t;

    public ShiftDetector(DetectorSettings settings, int signals)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (signals < 1) throw new DomainException("pdm_signals", "신호가 하나 이상 필요합니다.");
        if (settings.Lambda is <= 0 or > 1) throw new DomainException("pdm_lambda", "λ 는 (0, 1] 이어야 합니다.");
        _s = settings;
        _z = new double[signals];
        _c = new double[signals];
    }

    public DetectorSettings Settings => _s;

    /// <summary>마지막 Update 의 통계량과 한계(신호별 최댓값 기준, MEWMA 는 T²).</summary>
    public double Statistic { get; private set; }
    public double Limit { get; private set; }

    /// <summary>표준화 값(z)을 넣는다. 넘은 신호의 번호 목록(비어 있으면 신호 없음).</summary>
    public IReadOnlyList<int> Update(IReadOnlyList<double> z)
    {
        ArgumentNullException.ThrowIfNull(z);
        if (z.Count != _z.Length) throw new DomainException("pdm_signals", $"신호 수가 다릅니다({z.Count} ≠ {_z.Length}).");
        _t++;
        var hit = new List<int>();
        switch (_s.Kind)
        {
            case DetectorKind.Shewhart:
                Limit = _s.L;
                Statistic = z.Max();
                for (var i = 0; i < z.Count; i++) if (z[i] > _s.L) hit.Add(i);
                break;
            case DetectorKind.Ewma:
            {
                var sz = Math.Sqrt(_s.Lambda / (2 - _s.Lambda) * (1 - Math.Pow(1 - _s.Lambda, 2 * _t)));
                Limit = _s.L * sz;
                for (var i = 0; i < z.Count; i++)
                {
                    _z[i] = _s.Lambda * z[i] + (1 - _s.Lambda) * _z[i];
                    if (_z[i] > Limit) hit.Add(i);
                }
                Statistic = _z.Max();
                break;
            }
            case DetectorKind.Cusum:
                Limit = _s.H;
                for (var i = 0; i < z.Count; i++)
                {
                    _c[i] = Math.Max(0, _c[i] + z[i] - _s.K);
                    if (_c[i] > _s.H) hit.Add(i);
                }
                Statistic = _c.Max();
                break;
            default:
            {
                var var = _s.Lambda / (2 - _s.Lambda) * (1 - Math.Pow(1 - _s.Lambda, 2 * _t));
                double t2 = 0;
                for (var i = 0; i < z.Count; i++)
                {
                    _z[i] = _s.Lambda * z[i] + (1 - _s.Lambda) * _z[i];
                    t2 += _z[i] * _z[i] / var;
                }
                Statistic = t2;
                Limit = _s.MewmaLimit;
                if (t2 > Limit)
                    for (var i = 0; i < z.Count; i++) if (_z[i] > 0) hit.Add(i);
                if (t2 > Limit && hit.Count == 0) hit.Add(Array.IndexOf(_z, _z.Max())); // 전부 아래로 간 경우(드묾)도 신호는 신호
                break;
            }
        }
        return hit;
    }

    /// <summary>정비 뒤(또는 권고를 낸 뒤) 처음부터.</summary>
    public void Reset()
    {
        Array.Clear(_z);
        Array.Clear(_c);
        _t = 0;
        Statistic = 0;
    }
}

/// <summary>
/// 정비 권고 1건. **알람이 아니다** — 설비 알람 표(<c>AlarmDefinition</c>)·등급·중복 억제를 거치지 않고, 현장 화면에 경보음도 없다.
/// 보전 담당이 다음 계획정지·교대 사이에 점검할지 판단하는 입력.
/// </summary>
public sealed record MaintenanceAdvice(
    string EquipmentId, DateTimeOffset At, string Method, IReadOnlyList<string> Signals, double Statistic, double Limit);

/// <summary>
/// 설비별 탐지기 + 권고 중복 억제. 같은 설비에는 열린 권고가 있으면(<paramref name="cooldown"/> 안) 새 권고를 내지 않는다 —
/// 권고가 알람처럼 쏟아지지 않게(ISA-18.2 의 "같은 원인 한 번"). 권고를 낸 뒤 탐지기는 처음부터 다시 쌓는다.
/// </summary>
public sealed class MaintenanceAdvisor(DetectorSettings settings, IReadOnlyList<SignalBaseline> baselines, TimeSpan cooldown)
{
    private readonly Dictionary<string, ShiftDetector> _detectors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastAdvice = new(StringComparer.Ordinal);

    public IReadOnlyList<SignalBaseline> Baselines { get; } = baselines;

    /// <summary>원래 단위의 값(기준과 같은 순서)을 넣는다. 새 권고가 생기면 그 권고.</summary>
    public MaintenanceAdvice? Feed(string equipmentId, DateTimeOffset at, IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != Baselines.Count) throw new DomainException("pdm_signals", $"값 {values.Count}개 ≠ 기준 {Baselines.Count}개");
        if (!_detectors.TryGetValue(equipmentId, out var d)) _detectors[equipmentId] = d = new ShiftDetector(settings, Baselines.Count);
        var hit = d.Update(values.Select((v, i) => Baselines[i].Z(v)).ToList());
        if (hit.Count == 0) return null;
        var stat = d.Statistic;
        var limit = d.Limit;
        d.Reset();
        if (_lastAdvice.TryGetValue(equipmentId, out var last) && at - last < cooldown) return null; // 열린 권고에 합침
        _lastAdvice[equipmentId] = at;
        return new MaintenanceAdvice(equipmentId, at, settings.Label, hit.Select(i => Baselines[i].Signal).ToList(), stat, limit);
    }

    /// <summary>정비(고장 수리·점검) 완료: 탐지기와 열린 권고를 지운다.</summary>
    public void MaintenanceDone(string equipmentId)
    {
        if (_detectors.TryGetValue(equipmentId, out var d)) d.Reset();
        _lastAdvice.Remove(equipmentId);
    }
}
