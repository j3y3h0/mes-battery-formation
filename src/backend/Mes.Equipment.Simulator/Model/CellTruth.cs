using Mes.Domain.Common;

namespace Mes.Equipment.Simulator.Model;

/// <summary>
/// 셀의 '참값'(시뮬레이터만 안다). 설비는 이 값에 측정 노이즈를 더해 보고한다.
/// 분포는 FACTORY.md 의 가상 제품(CELL-P55) 기준 가정값이며 실측이 아니다.
/// </summary>
public sealed record CellTruth(
    int Slot,
    double CapacityAh,
    double Ocv0V,
    double SelfDischargeMvPerDay,
    double IrMilliOhm,
    string DefectMode);

/// <summary>트레이 단위 참값 + 공정 진행 시각(OCV 측정 시 경과 일수 계산용).</summary>
public sealed class TrayTruth
{
    public TrayTruth(string trayId, IReadOnlyList<CellTruth> cells)
    {
        TrayId = trayId;
        Cells = cells;
    }

    public string TrayId { get; }
    public IReadOnlyList<CellTruth> Cells { get; }
    public DateTimeOffset? FormationEndAt { get; set; }
}

/// <summary>셀 분포 가정값(시뮬레이션 시나리오에서 조절).</summary>
public sealed record CellDistribution
{
    public double CapacityMean { get; init; } = 55.6;
    public double CapacitySd { get; init; } = 0.4;
    public double Ocv0Mean { get; init; } = 3.690;
    public double Ocv0Sd { get; init; } = 0.006;
    public double KMean { get; init; } = 0.55;
    public double KSd { get; init; } = 0.15;
    public double IrMean { get; init; } = 0.92;
    public double IrSd { get; init; } = 0.05;
    /// <summary>미세단락(자가방전 K 급증) 비율</summary>
    public double MicroShortRate { get; init; } = 0.01;
    /// <summary>용량 미달 불량 비율</summary>
    public double LowCapacityRate { get; init; } = 0.008;

    public static CellDistribution Default { get; } = new();
}

/// <summary>트레이 참값 저장소. 같은 시드 + 같은 트레이 ID → 같은 셀(트레이마다 독립 난수열).</summary>
public sealed class TrayCatalog
{
    private readonly int _seed;
    private readonly CellDistribution _dist;
    private readonly int _slots;
    private readonly Dictionary<string, TrayTruth> _trays = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public TrayCatalog(int seed, CellDistribution? dist = null, int slots = 32)
    {
        _seed = seed;
        _dist = dist ?? CellDistribution.Default;
        _slots = slots;
    }

    public int Slots => _slots;

    public TrayTruth Get(string trayId)
    {
        lock (_gate)
        {
            if (!_trays.TryGetValue(trayId, out var t))
            {
                t = Create(trayId);
                _trays[trayId] = t;
            }
            return t;
        }
    }

    private TrayTruth Create(string trayId)
    {
        var rnd = new SeededRandom(SeededRandom.Derive(_seed, "tray:" + trayId));
        var cells = new List<CellTruth>(_slots);
        for (var s = 1; s <= _slots; s++)
        {
            var cap = _dist.CapacityMean + (rnd.NextGaussian() * _dist.CapacitySd);
            var k = Math.Max(0.05, _dist.KMean + (rnd.NextGaussian() * _dist.KSd));
            var ir = Math.Max(0.5, _dist.IrMean + (rnd.NextGaussian() * _dist.IrSd));
            var ocv0 = _dist.Ocv0Mean + (rnd.NextGaussian() * _dist.Ocv0Sd);
            var mode = "OK";
            var u = rnd.NextDouble();
            if (u < _dist.MicroShortRate)
            {
                k = 2.0 + (rnd.NextDouble() * 4.0);
                mode = "MICRO_SHORT";
            }
            else if (u < _dist.MicroShortRate + _dist.LowCapacityRate)
            {
                cap = 51.0 + rnd.NextGaussian();
                mode = "LOW_CAPACITY";
            }
            cells.Add(new CellTruth(s, cap, ocv0, k, ir, mode));
        }
        return new TrayTruth(trayId, cells);
    }
}
