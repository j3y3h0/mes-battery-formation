using System.Globalization;
using System.Text;
using Mes.Domain.Common;
using Mes.Domain.Planning;

namespace Mes.Aps;

/// <summary>
/// 시뮬레이션 시나리오(가정, docs/APS.md §2). 가상 공장(FACTORY.md) 화성 라인 + 신모델 가정:
/// - 충방전기 4대 × 8베이. P55(기존, 6.5 h = 화성 6 h + 로딩 0.5 h)는 4대 모두, P60(신모델 가정, 8 h)은 CHG-01·02 만.
/// - 하루 도착 약 100 트레이(일 목표 100). P55 는 하루 안에서 균등 무작위, P60 은 <b>로트</b>로 몰려 온다
///   (조립동이 모델을 바꿔 가며 생산: 하루 로트 1~2개, 로트 안 트레이는 6분 간격). P60 비율 약 20 %.
/// - 납기 = 도착 + 12 h(가정: 화성 대기 + 공정이 반나절 안에 끝나야 에이징 투입 계획이 지켜짐).
///   긴급 트레이(고객 샘플·리워크 가정) 약 5 %: 납기 = 도착 + 8 h, 가중치 3.
/// - 레시피 전환 30 min(가정), 점심 12:00~13:00 로딩 금지, 일요일 08:00~12:00 예방보전(FACTORY.md).
/// 도착은 조립동 계획으로 하루 전에 안다고 가정(롤링 계획의 lookahead).
/// </summary>
public sealed record ApsScenario(int Seed, int Days, int TraysPerDay = 100, double P60Share = 0.2, int DueMinutes = 12 * 60, int ChangeoverMinutes = 30,
    double UrgentShare = 0.05, int UrgentDueMinutes = 8 * 60, int UrgentWeight = 3)
{
    public const int Day = 1440;
    public const int LotGapMinutes = 6;

    public static readonly ApsRecipe P55 = new("RCP-FORM-P55", 390, ["CHG-01", "CHG-02", "CHG-03", "CHG-04"]);
    public static readonly ApsRecipe P60 = new("RCP-FORM-P60", 480, ["CHG-01", "CHG-02"]);

    /// <summary>원점 = 월요일 00:00(KST). 일요일 = 6일째.</summary>
    public ApsProblem Build()
    {
        var rnd = new SeededRandom(Seed);
        var arrivals = new List<(int At, string Recipe)>();
        for (var d = 0; d < Days; d++)
        {
            var n = TraysPerDay + (int)Math.Round(rnd.NextGaussian() * 5);
            var p60 = (int)Math.Round(n * P60Share);
            var lots = p60 >= 12 && rnd.NextDouble() < 0.5 ? 2 : 1;
            for (var l = 0; l < lots; l++)
            {
                var size = l == lots - 1 ? p60 - ((p60 / lots) * (lots - 1)) : p60 / lots;
                var start = (d * Day) + rnd.Next(0, Day - (size * LotGapMinutes));
                arrivals.AddRange(Enumerable.Range(0, size).Select(i => (start + (i * LotGapMinutes), P60.Code)));
            }
            arrivals.AddRange(Enumerable.Range(0, n - p60).Select(_ => ((d * Day) + rnd.Next(0, Day), P55.Code)));
        }
        var jobs = new List<ApsJob>();
        foreach (var (at, recipe) in arrivals.OrderBy(a => a.At).ThenBy(a => a.Recipe, StringComparer.Ordinal))
        {
            var urgent = rnd.NextDouble() < UrgentShare;
            jobs.Add(new ApsJob(string.Create(CultureInfo.InvariantCulture, $"T{jobs.Count + 1:D5}"), recipe, at,
                at + (urgent ? UrgentDueMinutes : DueMinutes), urgent ? UrgentWeight : 1));
        }
        var pm = Enumerable.Range(0, Days).Where(d => d % 7 == 6).Select(d => new TimeWindow((d * Day) + 480, (d * Day) + 720)).ToList();
        var chargers = Enumerable.Range(1, 4).Select(i => new ApsCharger($"CHG-0{i}", 8, pm, [], null)).ToList();
        var lunch = Enumerable.Range(0, Days + 3).Select(d => new TimeWindow((d * Day) + 720, (d * Day) + 780)).ToList();
        return new ApsProblem(chargers, [P55, P60], jobs, ChangeoverMinutes, lunch);
    }
}

public sealed record RollingStep(int At, ApsSolveInfo Info);

public sealed record RollingResult(string Method, IReadOnlyList<ApsAssignment> Assignments, IReadOnlyList<RollingStep> Steps);

/// <summary>
/// 롤링 계획: period 마다(교대 시작) 그때까지 시작 안 한 트레이 + lookahead 안에 도착 예정인 트레이(조립동 계획으로 미리 앎)를 다시 계획하고,
/// 다음 계획 시각 전에 시작하는 배정만 확정한다. 확정된 배정이 다음 계획의 "돌고 있는 트레이"·"직전 레시피"가 된다.
/// </summary>
public static class RollingPlanner
{
    public static RollingResult Run(ApsProblem full, Func<ApsProblem, ApsSolveResult> planner, string method, int origin = 0,
        int period = 720, int lookahead = 1440, int? until = null)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(planner);
        var committed = new List<ApsAssignment>();
        var recipeOf = full.Jobs.ToDictionary(j => j.TrayId, j => j.Recipe);
        var pending = full.Jobs.ToList();
        var steps = new List<RollingStep>();
        var end = until ?? (full.Jobs.Count == 0 ? origin : full.Jobs.Max(j => j.Release) + 1);
        for (var t = origin; pending.Count > 0; t += period)
        {
            var last = t + period >= end && pending.All(j => j.Release < t + lookahead);
            var known = pending.Where(j => j.Release < t + lookahead).Select(j => j with { Release = Math.Max(j.Release, t) }).ToList();
            if (known.Count == 0) continue;
            var chargers = full.Chargers.Select(c =>
            {
                var mine = committed.Where(a => a.ChargerId == c.Id).ToList();
                var running = mine.Where(a => a.End > t).Select(a => new RunningTray(a.TrayId, recipeOf[a.TrayId], a.End)).ToList();
                var lastDone = mine.Where(a => a.End <= t).OrderBy(a => a.End).LastOrDefault();
                return c with { Running = running, Last = lastDone is null ? c.Last : new LastRecipe(recipeOf[lastDone.TrayId], lastDone.End) };
            }).ToList();
            var sub = new ApsProblem(chargers, full.Recipes, known, full.ChangeoverMinutes, full.NoLoad);
            var res = planner(sub);
            steps.Add(new RollingStep(t, res.Info));
            var take = last ? res.Plan.Assignments : res.Plan.Assignments.Where(a => a.Start < t + period).ToList();
            committed.AddRange(take);
            var done = take.Select(a => a.TrayId).ToHashSet();
            pending.RemoveAll(j => done.Contains(j.TrayId));
        }
        return new RollingResult(method, committed.OrderBy(a => a.Start).ThenBy(a => a.TrayId, StringComparer.Ordinal).ToList(), steps);
    }
}

/// <summary>기준선 vs 최적화 비교 표(docs/APS.md 에 붙이는 원본).</summary>
public static class ApsReport
{
    public sealed record Row(string Method, ApsMetrics Metrics, int CompletedInHorizon, int Violations);

    public static Row Evaluate(ApsProblem full, string method, IReadOnlyList<ApsAssignment> plan, int horizon)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(plan);
        return new Row(method, ApsMetrics.Of(full, plan, horizon), plan.Count(a => a.End <= horizon), ApsValidator.Violations(full, plan).Count);
    }

    public static string ToMarkdown(ApsScenario scenario, IReadOnlyList<Row> rows, IReadOnlyList<RollingStep> steps)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(steps);
        static string F(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"> **시뮬레이션 결과(가상 공장, {scenario.Days}일).** 시드 {scenario.Seed}, 하루 약 {scenario.TraysPerDay} 트레이, P60(로트) 비율 {F(scenario.P60Share * 100, "0")} %, 납기 = 도착 + {scenario.DueMinutes / 60} h(긴급 {F(scenario.UrgentShare * 100, "0")} % = + {scenario.UrgentDueMinutes / 60} h·가중 {scenario.UrgentWeight}), 전환 {scenario.ChangeoverMinutes} min. 실제 공장 측정값이 아님.\n\n");
        sb.Append("| 방법 | 트레이 | 기간 안 완료 | 지연 트레이 | 총 지연(h) | 평균 대기(min) | 최대 대기(h) | 레시피 전환 | 베이 가동률 | 제약 위반 |\n");
        sb.Append("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|\n");
        foreach (var r in rows)
        {
            var m = r.Metrics;
            sb.Append(CultureInfo.InvariantCulture,
                $"| {r.Method} | {m.Trays:#,0} | {r.CompletedInHorizon:#,0} | {m.LateTrays:#,0} | {F(m.TotalTardinessMinutes / 60.0, "#,0.0")} | {F(m.AvgWaitMinutes, "0.0")} | {F(m.MaxWaitMinutes / 60.0, "0.0")} | {m.Changeovers} | {F(m.BayUtilization * 100, "0.0")} % | {r.Violations} |\n");
        }
        if (steps.Count > 0)
        {
            var solved = steps.Where(s => s.Info.Jobs > 0).ToList();
            sb.Append(CultureInfo.InvariantCulture,
                $"\nCP-SAT 롤링 {solved.Count}회(교대마다): 트레이 {solved.Min(s => s.Info.Jobs)}~{solved.Max(s => s.Info.Jobs)}개/회, 변수 최대 {solved.Max(s => s.Info.Variables):#,0}, " +
                $"최적 증명 {solved.Count(s => s.Info.Status == "Optimal")}회, 기준선으로 대체 {solved.Count(s => s.Info.FellBack)}회, " +
                $"최적성 간격 중앙값 {F(Median(solved.Select(s => s.Info.Gap * 100)), "0.0")} %·최대 {F(solved.Max(s => s.Info.Gap * 100), "0.0")} %, " +
                $"1회 풀이 시간 중앙값 {F(Median(solved.Select(s => s.Info.WallSeconds)), "0.00")} s·최대 {F(solved.Max(s => s.Info.WallSeconds), "0.00")} s(실측).\n");
        }
        return sb.ToString();
    }

    private static double Median(IEnumerable<double> xs)
    {
        var a = xs.Order().ToArray();
        return a.Length == 0 ? 0 : a.Length % 2 == 1 ? a[a.Length / 2] : (a[(a.Length / 2) - 1] + a[a.Length / 2]) / 2;
    }
}
