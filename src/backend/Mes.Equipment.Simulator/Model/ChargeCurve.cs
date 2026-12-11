using Mes.Domain.Common;

namespace Mes.Equipment.Simulator.Model;

/// <summary>충방전기 레시피 설정값(설비 쪽 실제 설정 — MES 기준과 다를 수 있음 = 인터록 대상).</summary>
public sealed record FormationSetpoints(
    double ChargeCurrentA = 11.0,
    double ChargeCutoffV = 4.20,
    double DischargeCurrentA = 11.0,
    double DischargeCutoffV = 2.80,
    double ChamberTempC = 25.0,
    double DurationMin = 360)
{
    public static FormationSetpoints Standard { get; } = new();

    public IReadOnlyDictionary<string, double> ToDictionary() => new Dictionary<string, double>
    {
        ["ChargeCurrentA"] = ChargeCurrentA,
        ["ChargeCutoffV"] = ChargeCutoffV,
        ["DischargeCurrentA"] = DischargeCurrentA,
        ["DischargeCutoffV"] = DischargeCutoffV,
        ["ChamberTempC"] = ChamberTempC,
        ["DurationMin"] = DurationMin,
    };
}

public readonly record struct CurvePoint(double VoltageV, double CurrentA, double TemperatureC, string Phase);

/// <summary>
/// 화성 충방전 곡선(대표 채널). 실제 전기화학 모델이 아니라 모양만 흉내 낸 구간별 근사:
///  CC 충전(0~45%) → CV(45~55%) → 휴지(55~60%) → CC 방전(60~92%) → 출하 SOC 충전(92~100%).
/// </summary>
public static class ChargeCurve
{
    public static CurvePoint Sample(double fraction, FormationSetpoints sp, IRandom noise)
    {
        var f = Math.Clamp(fraction, 0, 1);
        double v, i;
        string phase;
        if (f < 0.45)
        {
            var x = f / 0.45;
            v = 3.0 + ((sp.ChargeCutoffV - 3.0) * (1 - Math.Exp(-3.5 * x)) / (1 - Math.Exp(-3.5)));
            i = sp.ChargeCurrentA;
            phase = "CC_CHARGE";
        }
        else if (f < 0.55)
        {
            var x = (f - 0.45) / 0.10;
            v = sp.ChargeCutoffV;
            i = sp.ChargeCurrentA * Math.Exp(-3.0 * x);
            phase = "CV_CHARGE";
        }
        else if (f < 0.60)
        {
            var x = (f - 0.55) / 0.05;
            v = sp.ChargeCutoffV - (0.05 * x);
            i = 0;
            phase = "REST";
        }
        else if (f < 0.92)
        {
            var x = (f - 0.60) / 0.32;
            var top = sp.ChargeCutoffV - 0.05;
            v = top - ((top - sp.DischargeCutoffV) * Math.Pow(x, 3));
            i = -sp.DischargeCurrentA;
            phase = "CC_DISCHARGE";
        }
        else
        {
            var x = (f - 0.92) / 0.08;
            v = sp.DischargeCutoffV + ((3.69 - sp.DischargeCutoffV) * Math.Sqrt(x));
            i = sp.ChargeCurrentA;
            phase = "SOC_CHARGE";
        }
        var heat = 1.5 * Math.Abs(i) / Math.Max(1, sp.ChargeCurrentA);
        return new CurvePoint(
            v + (noise.NextGaussian() * 0.002),
            i == 0 ? noise.NextGaussian() * 0.005 : i + (noise.NextGaussian() * 0.02),
            sp.ChamberTempC + heat + (noise.NextGaussian() * 0.1),
            phase);
    }
}
