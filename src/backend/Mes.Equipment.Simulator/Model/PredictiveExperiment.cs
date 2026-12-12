using System.Globalization;
using System.Text;
using Mes.Domain.Maintenance;

namespace Mes.Equipment.Simulator.Model;

/// <summary>방법 하나의 결과(여러 시드 합계). 리드 타임 = 고장 시각 − 그 고장 전 첫 권고 시각.</summary>
public sealed record PdmMethodResult(
    string Method, int Failures, int WithPrecursor, int Sudden, int Detected,
    IReadOnlyDictionary<PrecursorPattern, (int Detected, int Total)> ByPattern,
    double? MedianLeadHours, double? P10LeadHours, int Advices, int FalseAdvices, double FalsePerEquipmentMonth,
    double AdvicesPerDay, int MaxAdvicesIn10Min, double ChanceDetectionRate)
{
    public double DetectionRate => WithPrecursor == 0 ? 0 : (double)Detected / WithPrecursor;
}

/// <summary>
/// 같은 시나리오(시드)에서 탐지 방법들을 비교한다(TODO B-4). 설비마다 정상 구간(앞 BaselineDays)으로 기준을 잡고,
/// 시간 순서대로 샘플을 넣어 권고를 받는다. 고장이 나면 그 설비는 정비 완료로 처리(탐지기·열린 권고 초기화).
/// 적중 = 실제 전조 구간 [전조 시작, 고장) 안에 권고가 있음(그 전 권고는 우연으로 봄). 오권고 = 권고 뒤 <see cref="Window"/> 안에 고장이 없음.
/// 오권고가 잦으면 전조 구간에 우연히 걸리는 권고도 늘어나므로, 오권고율로 계산한 우연 적중 기대값을 함께 낸다.
/// </summary>
public static class PredictiveExperiment
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(96);
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);

    public static IReadOnlyList<DetectorSettings> DefaultMethods =>
    [
        new(DetectorKind.Shewhart),
        new(DetectorKind.Ewma),
        new(DetectorKind.Cusum),
        new(DetectorKind.Mewma),
    ];

    public static IReadOnlyList<MaintenanceAdvice> Advise(DegradationRun run, DetectorSettings method)
    {
        ArgumentNullException.ThrowIfNull(run);
        var baselineEnd = run.Start.AddDays(run.Scenario.BaselineDays);
        var advisors = run.Scenario.Equipment.ToDictionary(eq => eq, eq =>
        {
            var normal = run.Samples.Where(x => x.EquipmentId == eq && x.At < baselineEnd).ToList();
            var baselines = HealthSample.SignalNames.Select((n, i) => SignalBaseline.Estimate(n, normal.Select(x => x.Values[i]).ToList())).ToList();
            return new MaintenanceAdvisor(method, baselines, Cooldown);
        }, StringComparer.Ordinal);

        var failures = run.Failures.ToLookup(f => f.EquipmentId, StringComparer.Ordinal);
        var nextFailure = run.Scenario.Equipment.ToDictionary(eq => eq, _ => 0, StringComparer.Ordinal);
        var advices = new List<MaintenanceAdvice>();
        foreach (var s in run.Samples.Where(x => x.At >= baselineEnd))
        {
            var list = failures[s.EquipmentId].ToList();
            while (nextFailure[s.EquipmentId] < list.Count && list[nextFailure[s.EquipmentId]].At <= s.At)
            {
                advisors[s.EquipmentId].MaintenanceDone(s.EquipmentId);
                nextFailure[s.EquipmentId]++;
            }
            if (advisors[s.EquipmentId].Feed(s.EquipmentId, s.At, s.Values) is { } a) advices.Add(a);
        }
        return advices;
    }

    public static IReadOnlyList<PdmMethodResult> Compare(IReadOnlyList<DegradationRun> runs, IReadOnlyList<DetectorSettings>? methods = null)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var result = new List<PdmMethodResult>();
        foreach (var m in methods ?? DefaultMethods)
        {
            int failures = 0, withPre = 0, sudden = 0, detected = 0, advicesN = 0, falseN = 0, max10 = 0;
            double equipmentMonths = 0, days = 0;
            var leads = new List<double>();
            var precursorHours = new List<double>();
            var byPattern = Enum.GetValues<PrecursorPattern>().Where(p => p != PrecursorPattern.Sudden).ToDictionary(p => p, _ => (0, 0));
            foreach (var run in runs)
            {
                var advices = Advise(run, m);
                var watched = run.Scenario.Days - run.Scenario.BaselineDays;
                days += watched;
                equipmentMonths += watched * run.Scenario.Equipment.Count / 30.0;
                advicesN += advices.Count;
                var fl = run.Failures.Where(f => f.At >= run.Start.AddDays(run.Scenario.BaselineDays)).ToList();
                failures += fl.Count;
                foreach (var f in fl)
                {
                    if (f.Pattern == PrecursorPattern.Sudden) { sudden++; continue; }
                    withPre++;
                    var ps = f.PrecursorStart!.Value;
                    precursorHours.Add((f.At - ps).TotalHours);
                    var first = advices.Where(a => a.EquipmentId == f.EquipmentId && a.At < f.At && a.At >= ps)
                        .Select(a => (DateTimeOffset?)a.At).FirstOrDefault();
                    var (d, t) = byPattern[f.Pattern];
                    if (first is { } fa)
                    {
                        detected++;
                        leads.Add((f.At - fa).TotalHours);
                        byPattern[f.Pattern] = (d + 1, t + 1);
                    }
                    else byPattern[f.Pattern] = (d, t + 1);
                }
                falseN += advices.Count(a => !run.Failures.Any(f => f.EquipmentId == a.EquipmentId && f.At > a.At && f.At <= a.At + Window));
                for (var i = 0; i < advices.Count; i++)
                    max10 = Math.Max(max10, advices.Skip(i).TakeWhile(x => x.At - advices[i].At < TimeSpan.FromMinutes(10)).Count());
            }
            leads.Sort();
            // 우연 적중: 오권고가 포아송으로 난다고 보고, 전조 길이 동안 하나라도 걸릴 확률의 평균
            var falsePerHour = equipmentMonths == 0 ? 0 : falseN / (equipmentMonths * 30 * 24);
            var chance = precursorHours.Count == 0 ? 0 : precursorHours.Average(h => 1 - Math.Exp(-falsePerHour * h));
            result.Add(new PdmMethodResult(m.Label, failures, withPre, sudden, detected, byPattern,
                leads.Count == 0 ? null : Quantile(leads, 0.5), leads.Count == 0 ? null : Quantile(leads, 0.1),
                advicesN, falseN, equipmentMonths == 0 ? 0 : falseN / equipmentMonths, days == 0 ? 0 : advicesN / days, max10, chance));
        }
        return result;
    }

    /// <summary>
    /// 고장 없는 정상 운전(같은 시나리오, 고장 간격만 아주 길게)에서 권고가 설비·월 <paramref name="targetPerEquipmentMonth"/> 건이 되도록
    /// 방법의 한계(단일 값·EWMA = L, CUSUM = h, MEWMA = h)를 이분 탐색으로 맞춘다. 같은 오경보율에서 적중·리드 타임을 비교하려고.
    /// 보정용 시드는 평가 시드와 따로 둔다(같은 데이터로 맞추고 평가하면 낙관적).
    /// </summary>
    public static DetectorSettings Calibrate(DetectorSettings method, IReadOnlyList<DegradationScenario> healthy, DateTimeOffset start, double targetPerEquipmentMonth)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(healthy);
        var runs = healthy.Select(h => DegradationSimulator.Generate(h with { MeanDaysBetweenFailures = 1e9 }, start)).ToList();
        var months = runs.Sum(r => (r.Scenario.Days - r.Scenario.BaselineDays) * r.Scenario.Equipment.Count / 30.0);
        DetectorSettings With(double x) => method.Kind switch
        {
            DetectorKind.Cusum => method with { H = x },
            DetectorKind.Mewma => method with { MewmaLimit = x },
            _ => method with { L = x },
        };
        double Rate(double x) => runs.Sum(r => Advise(r, With(x)).Count) / months;
        double lo = method.Kind == DetectorKind.Mewma ? 1 : 0.5, hi = method.Kind == DetectorKind.Mewma ? 200 : 30;
        for (var i = 0; i < 40; i++)
        {
            var mid = (lo + hi) / 2;
            if (Rate(mid) > targetPerEquipmentMonth) lo = mid; else hi = mid;
        }
        return With(Math.Round(hi, 2));
    }

    private static double Quantile(List<double> sorted, double q)
    {
        var pos = (sorted.Count - 1) * q;
        var lo = (int)Math.Floor(pos);
        var hi = Math.Min(lo + 1, sorted.Count - 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    public static string ToMarkdown(IReadOnlyList<PdmMethodResult> rows, DegradationScenario s, IReadOnlyList<int> seeds)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(seeds);
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(c, $"> **시뮬레이션 결과(가상 설비, 가정한 고장·전조).** 시드 {seeds.Min()}~{seeds.Max()}({seeds.Count}개) × 충방전기 {s.Equipment.Count}대 × {s.Days}일(앞 {s.BaselineDays}일 = 정상 기준), 샘플 {s.SampleHours} h, ");
        sb.Append(c, $"평균 고장 간격 {s.MeanDaysBetweenFailures:0}일, 전조 {s.PrecursorHours.Min:0}~{s.PrecursorHours.Max:0} h, 적중 = 전조 구간 안 권고, 오권고 = 뒤 {Window.TotalHours:0} h 안에 고장 없음, 권고 묶음 {Cooldown.TotalHours:0} h. 실제 설비 데이터가 아님.\n\n");
        sb.Append("| 방법 | 적중(전조 있는 고장) | 우연 적중 기대 | 온도 | 저항 | 순간정지 | 함께(작게) | 리드 타임 중앙값(h) | 리드 타임 하위 10 %(h) | 권고 | 오권고 | 오권고 / 설비·월 | 권고 / 일(라인) | 10분 최대 |\n");
        sb.Append("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|\n");
        foreach (var r in rows)
        {
            string P(PrecursorPattern p) => $"{r.ByPattern[p].Detected}/{r.ByPattern[p].Total}";
            sb.Append(c, $"| {r.Method} | {r.Detected}/{r.WithPrecursor} ({r.DetectionRate * 100:0.0} %) | {r.ChanceDetectionRate * 100:0.0} % | {P(PrecursorPattern.Temperature)} | {P(PrecursorPattern.ContactResistance)} | {P(PrecursorPattern.MicroStops)} | {P(PrecursorPattern.Combined)} | ");
            sb.Append(c, $"{(r.MedianLeadHours is { } m ? m.ToString("0.0", c) : "—")} | {(r.P10LeadHours is { } p ? p.ToString("0.0", c) : "—")} | {r.Advices} | {r.FalseAdvices} | {r.FalsePerEquipmentMonth:0.00} | {r.AdvicesPerDay:0.00} | {r.MaxAdvicesIn10Min} |\n");
        }
        var first = rows.FirstOrDefault();
        if (first is not null)
            sb.Append(c, $"\n고장 {first.Failures}건 중 전조 없는 고장 {first.Sudden}건은 어떤 방법으로도 미리 알 수 없어 적중 분모에서 뺐다.\n");
        return sb.ToString();
    }
}
