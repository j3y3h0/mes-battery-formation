using System.Diagnostics;
using Google.OrTools.Sat;
using Mes.Domain.Planning;

namespace Mes.Aps;

/// <summary>솔버 실행 기록: 상태, 목적값·하한(최적성 간격), 걸린 시간. FellBack = 솔버 해가 기준선보다 못하거나 없어 기준선을 돌려줌.</summary>
public sealed record ApsSolveInfo(string Status, long Objective, long Bound, long BaselineObjective, double WallSeconds, double DeterministicTime,
    int Jobs, int Variables, bool FellBack)
{
    /// <summary>(목적값 − 하한) ÷ 목적값. 0 이면 최적 증명.</summary>
    public double Gap => Objective == 0 ? 0 : (double)(Objective - Bound) / Objective;
}

public sealed record ApsSolveResult(ApsPlan Plan, ApsSolveInfo Info);

/// <summary>
/// 충방전기 배정 CP-SAT 모델(Google OR-Tools).
/// - 트레이마다 시작 변수 1개 + 호환 설비마다 선택(불리언)·선택적 구간. 정확히 한 설비.
/// - 설비마다 누적 제약(베이 수): 계획 전부터 돌던 트레이와 정비 창(베이 전부)도 고정 구간으로 넣는다.
/// - 로딩 금지 시간은 시작 변수의 정의역에서 뺀다(추가 변수 없음).
/// - 한 설비에서 다른 레시피 쌍은 "앞뒤 + 전환 시간" 선언(쌍마다 불리언 1개).
/// - 목적: 100 × Σ 가중 지연 + Σ 대기(분). 지연을 먼저 줄이고, 같으면 대기.
/// 결정성: 작업자 1개 + 고정 시드 + 결정적 시간 한도(벽시계 한도는 기계마다 결과가 달라져 쓰지 않음).
/// 기준선 해를 힌트로 넣고, 결과가 기준선보다 나쁘면 기준선을 그대로 돌려준다(제안이 현재보다 나빠지지 않게).
/// </summary>
public static class CpSatScheduler
{
    public const string Name = "CP-SAT";
    public const long TardinessWeight = 100;
    public const int ReserveAfterMinutes = 120;

    public static long Objective(ApsProblem problem, IReadOnlyList<ApsAssignment> plan)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(plan);
        var jobs = problem.Jobs.ToDictionary(j => j.TrayId);
        return plan.Sum(a =>
        {
            var j = jobs[a.TrayId];
            return (TardinessWeight * j.Weight * Math.Max(0L, a.End - j.Due)) + (a.Start - j.Release);
        });
    }

    public static ApsSolveResult Solve(ApsProblem problem, double maxDeterministicTime = 5.0, int seed = 1)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var sw = Stopwatch.StartNew();
        // 기준선 중 나은 것 = 힌트이자 "이보다 나빠지지 않는" 선
        var baselines = new[] { FifoDispatcher.Plan(problem), GreedyDispatcher.Plan(problem), GreedyDispatcher.Plan(problem, ReserveAfterMinutes) };
        var baseline = baselines.OrderBy(b => Objective(problem, b.Assignments)).First();
        var baselineObj = Objective(problem, baseline.Assignments);
        if (problem.Jobs.Count == 0)
            return new(new ApsPlan(Name, []), new ApsSolveInfo("EMPTY", 0, 0, 0, sw.Elapsed.TotalSeconds, 0, 0, 0, false));

        var horizon = baseline.Assignments.Max(a => a.End);
        var model = new CpModel();
        var hint = baseline.Assignments.ToDictionary(a => a.TrayId);
        var starts = new Dictionary<string, IntVar>();
        var choose = new Dictionary<(string Tray, string Charger), BoolVar>();
        var objective = new List<LinearExpr>();
        var C = problem.ChangeoverMinutes;
        var lowest = problem.Jobs.Min(j => j.Release);

        foreach (var j in problem.Jobs)
        {
            var p = problem.Recipe(j.Recipe).Minutes;
            var s = model.NewIntVarFromDomain(StartDomain(problem, j.Release, horizon - p), $"s_{j.TrayId}");
            starts[j.TrayId] = s;
            model.AddHint(s, hint[j.TrayId].Start);
            var lits = new List<ILiteral>();
            foreach (var c in problem.Chargers.Where(c => problem.Compatible(j, c)))
            {
                var x = model.NewBoolVar($"x_{j.TrayId}_{c.Id}");
                choose[(j.TrayId, c.Id)] = x;
                lits.Add(x);
                model.AddHint(x, hint[j.TrayId].ChargerId == c.Id ? 1 : 0);
            }
            model.AddExactlyOne(lits);
            var tardy = model.NewIntVar(0, Math.Max(0, horizon - j.Due), $"t_{j.TrayId}");
            model.Add(tardy >= s + p - j.Due);
            objective.Add((TardinessWeight * j.Weight * tardy) + s - j.Release);
        }

        foreach (var c in problem.Chargers)
        {
            var cumul = model.AddCumulative(c.Bays);
            foreach (var r in c.Running.Where(r => r.End > lowest))
                cumul.AddDemand(model.NewFixedSizeIntervalVar(lowest, r.End - lowest, $"run_{c.Id}_{r.TrayId}"), 1);
            foreach (var d in c.Downtime.Where(d => d.To > lowest && d.From < horizon))
            {
                var from = Math.Max(d.From, lowest);
                cumul.AddDemand(model.NewFixedSizeIntervalVar(from, d.To - from, $"pm_{c.Id}_{from}"), c.Bays);
            }
            var here = problem.Jobs.Where(j => choose.ContainsKey((j.TrayId, c.Id))).ToList();
            foreach (var j in here)
            {
                var x = choose[(j.TrayId, c.Id)];
                cumul.AddDemand(model.NewOptionalFixedSizeIntervalVar(starts[j.TrayId], problem.Recipe(j.Recipe).Minutes, x, $"i_{j.TrayId}_{c.Id}"), 1);
                // 계획 전부터 돌던 다른 레시피(또는 직전 레시피) 뒤에는 전환 시간
                var before = c.Running.Select(r => (r.Recipe, r.End)).Concat(c.Last is { } l ? [(l.Recipe, l.End)] : []);
                foreach (var (recipe, end) in before.Where(b => b.Recipe != j.Recipe))
                    model.Add(starts[j.TrayId] >= end + C).OnlyEnforceIf(x);
            }
            for (var a = 0; a < here.Count; a++)
            {
                for (var b = a + 1; b < here.Count; b++)
                {
                    var (ja, jb) = (here[a], here[b]);
                    if (ja.Recipe == jb.Recipe) continue;
                    var (pa, pb) = (problem.Recipe(ja.Recipe).Minutes, problem.Recipe(jb.Recipe).Minutes);
                    var (xa, xb) = (choose[(ja.TrayId, c.Id)], choose[(jb.TrayId, c.Id)]);
                    var aFirst = model.NewBoolVar($"o_{ja.TrayId}_{jb.TrayId}_{c.Id}");
                    model.Add(starts[jb.TrayId] >= starts[ja.TrayId] + pa + C).OnlyEnforceIf([xa, xb, aFirst]);
                    model.Add(starts[ja.TrayId] >= starts[jb.TrayId] + pb + C).OnlyEnforceIf([xa, xb, aFirst.Not()]);
                    model.AddHint(aFirst, hint[ja.TrayId].Start <= hint[jb.TrayId].Start ? 1 : 0);
                }
            }
        }
        model.Minimize(LinearExpr.Sum(objective));

        var solver = new CpSolver
        {
            StringParameters = FormattableString.Invariant($"num_workers:1 random_seed:{seed} max_deterministic_time:{maxDeterministicTime}"),
        };
        var status = solver.Solve(model);
        var vars = model.Model.Variables.Count;
        if (status is not (CpSolverStatus.Optimal or CpSolverStatus.Feasible))
            return new(baseline, new ApsSolveInfo(status.ToString(), baselineObj, 0, baselineObj, sw.Elapsed.TotalSeconds, (solver.Response?.DeterministicTime ?? 0), problem.Jobs.Count, vars, true));

        var plan = new List<ApsAssignment>();
        foreach (var j in problem.Jobs)
        {
            var s = (int)solver.Value(starts[j.TrayId]);
            var c = problem.Chargers.First(c => choose.TryGetValue((j.TrayId, c.Id), out var x) && solver.BooleanValue(x));
            plan.Add(new ApsAssignment(j.TrayId, c.Id, s, s + problem.Recipe(j.Recipe).Minutes));
        }
        var obj = Objective(problem, plan);
        var bound = (long)Math.Ceiling(solver.BestObjectiveBound);
        if (obj > baselineObj)
            return new(baseline, new ApsSolveInfo(status.ToString(), baselineObj, bound, baselineObj, sw.Elapsed.TotalSeconds, (solver.Response?.DeterministicTime ?? 0), problem.Jobs.Count, vars, true));
        return new(new ApsPlan(Name, plan.OrderBy(a => a.Start).ThenBy(a => a.TrayId, StringComparer.Ordinal).ToList()),
            new ApsSolveInfo(status.ToString(), obj, bound, baselineObj, sw.Elapsed.TotalSeconds, (solver.Response?.DeterministicTime ?? 0), problem.Jobs.Count, vars, false));
    }

    /// <summary>[release, latest] 에서 로딩 금지 구간을 뺀 정의역.</summary>
    private static Google.OrTools.Util.Domain StartDomain(ApsProblem problem, int release, int latest)
    {
        var allowed = new List<long[]>();
        long from = release;
        foreach (var w in problem.NoLoad.Where(w => w.To > release && w.From <= latest).OrderBy(w => w.From))
        {
            if (w.From > from) allowed.Add([from, Math.Min(w.From - 1, latest)]);
            from = Math.Max(from, w.To);
        }
        if (from <= latest) allowed.Add([from, latest]);
        if (allowed.Count == 0) allowed.Add([release, Math.Max(release, latest)]);
        return Google.OrTools.Util.Domain.FromIntervals(allowed.ToArray());
    }
}

/// <summary>API 용 계획기: CP-SAT(결정적 시간 한도) — 기준선보다 나쁘면 기준선을 그대로 제안.</summary>
public sealed class CpSatPlanner(double maxDeterministicTime = 1.0) : IApsPlanner
{
    public (ApsPlan Plan, string Note) Propose(ApsProblem problem)
    {
        var r = CpSatScheduler.Solve(problem, maxDeterministicTime);
        var i = r.Info;
        return (r.Plan, i.FellBack
            ? $"CP-SAT {i.Status}: 기준선보다 낫지 않아 기준선 제안({i.WallSeconds:0.0} s)"
            : $"CP-SAT {i.Status}: 목적값 {i.Objective:#,0}(기준선 {i.BaselineObjective:#,0}), 최적성 간격 {i.Gap * 100:0.0} %, {i.WallSeconds:0.0} s");
    }
}
