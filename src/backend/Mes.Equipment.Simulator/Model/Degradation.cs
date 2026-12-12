using Mes.Domain.Common;

namespace Mes.Equipment.Simulator.Model;

/// <summary>고장 전조 모양(TODO B-4). Sudden = 전조 없이 갑자기(탐지 불가 — 비교 표에 따로 센다).</summary>
public enum PrecursorPattern
{
    /// <summary>온도 상승 추세(냉각 팬·채널 열화).</summary>
    Temperature,
    /// <summary>접촉 저항 드리프트(프로브 핀 마모·오염).</summary>
    ContactResistance,
    /// <summary>순간정지 빈도 증가(센서·도어 인터록 열화).</summary>
    MicroStops,
    /// <summary>세 신호가 조금씩 함께 — 하나하나는 작아서 단변량으로는 잘 안 보임.</summary>
    Combined,
    Sudden,
}

/// <summary>
/// 충방전기 건강 신호 시나리오(가정값 — 실제 설비 데이터가 아님). <see cref="SampleHours"/> 마다 설비별 샘플 1개:
/// 온도 상승(그 구간 사이클 최고 − 주변의 평균, °C), 접촉 저항(평균, mΩ), 그 구간 순간정지 수(건).
/// </summary>
public sealed record DegradationScenario
{
    public int Seed { get; init; } = 1;
    public int Days { get; init; } = 180;
    public IReadOnlyList<string> Equipment { get; init; } = ["CHG-01", "CHG-02", "CHG-03", "CHG-04"];
    /// <summary>시작 후 이 기간은 고장 없음 — 탐지기 정상 기준(Phase I) 추정 구간.</summary>
    public int BaselineDays { get; init; } = 7;
    /// <summary>샘플 간격. 1 h 로 세면 순간정지 수가 0·1·2 로 튀어 단일 값 규칙이 하루 한 번꼴로 오권고(첫 실험) → 4 h 묶음.</summary>
    public int SampleHours { get; init; } = 4;
    /// <summary>설비당 평균 고장 간격(지수분포).</summary>
    public double MeanDaysBetweenFailures { get; init; } = 14;
    public double TempMean { get; init; } = 8.0;
    public double TempSd { get; init; } = 0.5;
    /// <summary>주변 온도 하루 주기 진폭(°C) — 정상인데 오르내리는 성분(오경보 원인).</summary>
    public double TempDailyAmplitude { get; init; } = 0.3;
    public double ResistanceMean { get; init; } = 2.0;
    public double ResistanceSd { get; init; } = 0.12;
    public double MicroStopsPerHour { get; init; } = 0.3;
    /// <summary>전조 길이(시간) 균등분포.</summary>
    public (double Min, double Max) PrecursorHours { get; init; } = (24, 96);
    /// <summary>고장 직전 이동 크기(정상 σ 배수). 전조 시작부터 선형으로 커진다.</summary>
    public double SingleShiftSigma { get; init; } = 4.0;
    public double CombinedShiftSigma { get; init; } = 1.5;
    /// <summary>고장 직전 순간정지 발생률 배수(단독 / 함께).</summary>
    public double MicroStopFactor { get; init; } = 4.0;
    public double CombinedMicroStopFactor { get; init; } = 2.0;
    public double RepairHours { get; init; } = 4;
    /// <summary>패턴 비율: 온도, 저항, 순간정지, 함께, 갑자기.</summary>
    public IReadOnlyList<double> PatternShares { get; init; } = [0.25, 0.25, 0.2, 0.15, 0.15];
}

public sealed record HealthSample(string EquipmentId, DateTimeOffset At, double TemperatureRiseC, double ContactResistanceMilliOhm, int MicroStops)
{
    public static readonly IReadOnlyList<string> SignalNames = ["온도 상승", "접촉 저항", "순간정지"];
    public IReadOnlyList<double> Values => [TemperatureRiseC, ContactResistanceMilliOhm, MicroStops];
}

public sealed record FailureRecord(string EquipmentId, DateTimeOffset At, PrecursorPattern Pattern, DateTimeOffset? PrecursorStart);

public sealed record DegradationRun(DegradationScenario Scenario, DateTimeOffset Start, IReadOnlyList<HealthSample> Samples, IReadOnlyList<FailureRecord> Failures);

/// <summary>
/// 시드 재현 시나리오 생성기. 설비마다 난수 흐름을 따로 파생해서(설비 ID 해시), 설비 수를 바꿔도 다른 설비의 고장 시각이 변하지 않는다.
/// 고장 시각에서 거꾸로 전조 구간을 정하고, 그 구간 동안 해당 신호에 선형 추세를 더한다. 고장 뒤 수리 시간 동안은 샘플 없음, 이후 정상으로 복귀.
/// </summary>
public static class DegradationSimulator
{
    public static DegradationRun Generate(DegradationScenario s, DateTimeOffset start)
    {
        ArgumentNullException.ThrowIfNull(s);
        var samples = new List<HealthSample>();
        var failures = new List<FailureRecord>();
        var end = start.AddDays(s.Days);
        foreach (var eq in s.Equipment)
        {
            var rnd = new SeededRandom(SeededRandom.Derive(s.Seed, "pdm:" + eq));
            var eqFailures = new List<FailureRecord>();
            var t = start.AddDays(s.BaselineDays);
            while (true)
            {
                var gap = -s.MeanDaysBetweenFailures * Math.Log(1 - rnd.NextDouble());
                if (gap >= (end - t).TotalDays) break; // 고장 없는 정상 운전(간격을 아주 길게)도 넘치지 않게
                t = t.AddDays(gap);
                var pattern = Pick(rnd, s.PatternShares);
                var len = s.PrecursorHours.Min + rnd.NextDouble() * (s.PrecursorHours.Max - s.PrecursorHours.Min);
                var at = Slot(t, start, s.SampleHours);
                var pre = pattern == PrecursorPattern.Sudden ? (DateTimeOffset?)null : Slot(at.AddHours(-len), start, s.SampleHours);
                if (eqFailures.Count > 0 && pre is { } p && p < eqFailures[^1].At.AddHours(s.RepairHours)) pre = eqFailures[^1].At.AddHours(s.RepairHours);
                if (eqFailures.Count > 0 && at <= eqFailures[^1].At.AddHours(s.RepairHours)) continue; // 수리 중 고장은 버림
                eqFailures.Add(new FailureRecord(eq, at, pattern, pre));
                t = at.AddHours(s.RepairHours);
            }
            failures.AddRange(eqFailures);

            var fi = 0;
            for (var h = start; h < end; h = h.AddHours(s.SampleHours))
            {
                while (fi < eqFailures.Count && h >= eqFailures[fi].At.AddHours(s.RepairHours)) fi++;
                var next = fi < eqFailures.Count ? eqFailures[fi] : null;
                if (next is not null && h >= next.At) continue; // 수리 중
                var progress = next?.PrecursorStart is { } ps && h >= ps ? (h - ps).TotalHours / Math.Max(1, (next.At - ps).TotalHours) : 0.0;
                var pat = next?.Pattern;
                double Shift(PrecursorPattern own) => pat == own ? s.SingleShiftSigma * progress : pat == PrecursorPattern.Combined ? s.CombinedShiftSigma * progress : 0;
                var daily = s.TempDailyAmplitude * Math.Sin(2 * Math.PI * (h - start).TotalHours / 24);
                var temp = s.TempMean + daily + s.TempSd * (rnd.NextGaussian() + Shift(PrecursorPattern.Temperature));
                var res = s.ResistanceMean + s.ResistanceSd * (rnd.NextGaussian() + Shift(PrecursorPattern.ContactResistance));
                var factor = pat == PrecursorPattern.MicroStops ? 1 + (s.MicroStopFactor - 1) * progress
                    : pat == PrecursorPattern.Combined ? 1 + (s.CombinedMicroStopFactor - 1) * progress : 1;
                samples.Add(new HealthSample(eq, h, Math.Round(temp, 3), Math.Round(res, 4), Poisson(rnd, s.MicroStopsPerHour * s.SampleHours * factor)));
            }
        }
        return new DegradationRun(s, start, samples.OrderBy(x => x.At).ThenBy(x => x.EquipmentId, StringComparer.Ordinal).ToList(),
            failures.OrderBy(f => f.At).ThenBy(f => f.EquipmentId, StringComparer.Ordinal).ToList());
    }

    /// <summary>고장 시각을 샘플 격자에 맞춘다(고장 = 그 구간 시작부터 멈춤).</summary>
    private static DateTimeOffset Slot(DateTimeOffset t, DateTimeOffset start, int hours) =>
        start.AddHours(Math.Floor((t - start).TotalHours / hours) * hours);

    private static PrecursorPattern Pick(IRandom rnd, IReadOnlyList<double> shares)
    {
        var u = rnd.NextDouble() * shares.Sum();
        for (var i = 0; i < shares.Count; i++)
        {
            u -= shares[i];
            if (u < 0) return (PrecursorPattern)i;
        }
        return PrecursorPattern.Sudden;
    }

    /// <summary>포아송 난수(Knuth, 작은 λ 용).</summary>
    private static int Poisson(IRandom rnd, double lambda)
    {
        var l = Math.Exp(-lambda);
        var k = 0;
        var p = 1.0;
        do
        {
            k++;
            p *= rnd.NextDouble();
        } while (p > l);
        return k - 1;
    }
}
