using Mes.Domain.Common;

namespace Mes.Equipment.Simulator.Model;

/// <summary>OCV/IR 측정기가 보고하는 그레이딩 입력 1건(설비 분해능으로 반올림된 값).</summary>
public sealed record OcvSample(
    string CellId, string TrayId, int Slot, double CapacityAh, double Ocv0V, double Ocv1V, double IrMilliOhm,
    DateTimeOffset Ocv0At, DateTimeOffset Ocv1At, string DefectMode);

/// <summary>
/// 그레이딩 입력 표본 생성(25단계 Parallel Run 입력). 셀 참값(TrayCatalog) + 측정 노이즈·분해능 + 공정 시각 흔들림.
///  - 화성 종료 시각: 하루 중 아무 때나(교대 2개, 자정 넘김 포함)
///  - 에이징: 72h + 랙 배출 대기 0~8h → 경과 일수 3.0~3.33, 날짜 경계는 3~4번
///  - 분해능: 용량 0.01Ah, OCV 0.1mV, IR 0.001mΩ (경계값과 정확히 같은 측정값이 자연스럽게 생긴다)
///  - 프로브 접촉 불량(가정 0.3%): OCV1 이 0V 근처 또는 4.1~4.2V 로 튐(DT-EQ-03 사유와 같은 현상)
/// 분포·비율은 가정값(FACTORY.md)이며 실측이 아니다.
/// </summary>
public sealed class OcvMeasurementSampler
{
    private readonly int _seed;
    private readonly TrayCatalog _catalog;

    public OcvMeasurementSampler(int seed, CellDistribution? dist = null)
    {
        _seed = seed;
        _catalog = new TrayCatalog(seed, dist);
    }

    public double ProbeFaultRate { get; init; } = 0.003;

    public IEnumerable<OcvSample> Sample(int trays, DateTimeOffset start)
    {
        for (var t = 1; t <= trays; t++)
        {
            var trayId = $"T{t:D4}";
            var rnd = new SeededRandom(SeededRandom.Derive(_seed, "ocv:" + trayId));
            var tray = _catalog.Get(trayId);
            var formationEnd = start.AddMinutes((t * 14.4) + rnd.Next(0, 60));
            var ocv1At = formationEnd.AddHours(72).AddMinutes(rnd.Next(0, 8 * 60));
            foreach (var c in tray.Cells)
            {
                var days = (ocv1At - formationEnd).TotalDays;
                var ocv0 = Math.Round(c.Ocv0V + (rnd.NextGaussian() * 0.0002), 4);
                var ocv1 = Math.Round(c.Ocv0V - (c.SelfDischargeMvPerDay * days / 1000.0) + (rnd.NextGaussian() * 0.0002), 4);
                var ir = Math.Round(c.IrMilliOhm + (rnd.NextGaussian() * 0.005), 3);
                var cap = Math.Round(c.CapacityAh + (rnd.NextGaussian() * 0.05), 2);
                var mode = c.DefectMode;
                if (rnd.NextDouble() < ProbeFaultRate)
                {
                    ocv1 = rnd.NextDouble() < 0.5 ? Math.Round(rnd.NextDouble() * 0.05, 4) : Math.Round(4.1 + (rnd.NextDouble() * 0.1), 4);
                    mode = "PROBE_FAULT";
                }
                yield return new OcvSample($"CF{t:D5}{c.Slot:D2}", trayId, c.Slot, cap, ocv0, ocv1, ir, formationEnd, ocv1At, mode);
            }
        }
    }
}
