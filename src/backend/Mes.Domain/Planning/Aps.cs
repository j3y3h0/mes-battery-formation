using Mes.Domain.Common;

namespace Mes.Domain.Planning;

// B-2 APS 미니: 충방전기 배정. 시간 단위 = 분(계획 원점 기준, 정수). 문제 정의는 docs/APS.md.

/// <summary>[From, To) 구간.</summary>
public sealed record TimeWindow(int From, int To)
{
    public bool Overlaps(int start, int end) => start < To && From < end;

    public bool Contains(int t) => t >= From && t < To;
}

/// <summary>레시피: 공정 시간(로딩·언로딩 포함)과 돌릴 수 있는 충방전기.</summary>
public sealed record ApsRecipe(string Code, int Minutes, IReadOnlyList<string> Chargers);

/// <summary>계획 시작 때 이미 돌고 있는 트레이(베이 하나를 End 까지 차지).</summary>
public sealed record RunningTray(string TrayId, string Recipe, int End);

/// <summary>비어 있는 충방전기가 마지막으로 돌린 레시피와 끝난 시각(전환 시간 계산용).</summary>
public sealed record LastRecipe(string Recipe, int End);

public sealed record ApsCharger(string Id, int Bays, IReadOnlyList<TimeWindow> Downtime, IReadOnlyList<RunningTray> Running, LastRecipe? Last);

public sealed record ApsJob(string TrayId, string Recipe, int Release, int Due, int Weight = 1);

public sealed record ApsAssignment(string TrayId, string ChargerId, int Start, int End);

/// <summary>배정 결과. 계획은 <b>제안</b>이다 — 작업지시·트레이 상태를 바꾸는 코드는 이 네임스페이스에 없다.</summary>
public sealed record ApsPlan(string Method, IReadOnlyList<ApsAssignment> Assignments);

/// <summary>
/// 충방전기 배정 문제. 제약: 도착 이후 시작, 레시피-설비 호환, 베이 수, 한 설비 한 레시피(다른 레시피 사이 전환 시간),
/// 정비 창과 겹치지 않음, 로딩 금지 시간(식사)에 시작 안 함.
/// </summary>
public sealed class ApsProblem
{
    private readonly Dictionary<string, ApsRecipe> _recipes;
    private readonly Dictionary<string, ApsCharger> _chargers;

    public ApsProblem(IReadOnlyList<ApsCharger> chargers, IReadOnlyList<ApsRecipe> recipes, IReadOnlyList<ApsJob> jobs,
        int changeoverMinutes, IReadOnlyList<TimeWindow> noLoad)
    {
        ArgumentNullException.ThrowIfNull(chargers);
        ArgumentNullException.ThrowIfNull(recipes);
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(noLoad);
        if (chargers.Any(c => c.Bays < 1) || chargers.Select(c => c.Id).Distinct().Count() != chargers.Count)
            throw new DomainException("aps_charger", "충방전기 ID 는 겹치지 않고 베이는 1개 이상이어야 합니다.");
        if (recipes.Any(r => r.Minutes < 1) || recipes.Select(r => r.Code).Distinct().Count() != recipes.Count)
            throw new DomainException("aps_recipe", "레시피 코드는 겹치지 않고 공정 시간은 1분 이상이어야 합니다.");
        _recipes = recipes.ToDictionary(r => r.Code);
        _chargers = chargers.ToDictionary(c => c.Id);
        if (jobs.FirstOrDefault(j => !_recipes.ContainsKey(j.Recipe)) is { } bad)
            throw new DomainException("aps_recipe", $"알 수 없는 레시피 {bad.Recipe}({bad.TrayId}).");
        if (jobs.Select(j => j.TrayId).Distinct().Count() != jobs.Count)
            throw new DomainException("aps_tray", "트레이 ID 가 겹칩니다.");
        if (changeoverMinutes < 0) throw new DomainException("aps_changeover", "전환 시간은 0 이상이어야 합니다.");
        Chargers = chargers.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        Recipes = recipes;
        Jobs = jobs;
        ChangeoverMinutes = changeoverMinutes;
        NoLoad = noLoad;
    }

    public IReadOnlyList<ApsCharger> Chargers { get; }
    public IReadOnlyList<ApsRecipe> Recipes { get; }
    public IReadOnlyList<ApsJob> Jobs { get; }
    public int ChangeoverMinutes { get; }
    public IReadOnlyList<TimeWindow> NoLoad { get; }

    public ApsRecipe Recipe(string code) => _recipes[code];

    public ApsCharger? Charger(string id) => _chargers.GetValueOrDefault(id);

    public bool Compatible(ApsJob job, ApsCharger charger) => Recipe(job.Recipe).Chargers.Contains(charger.Id);

    /// <summary>설비 위의 구간(계획 전부터 돌던 트레이는 시작 = −∞). Occupies = 베이를 차지하는지(직전 레시피 기록은 차지 안 함).</summary>
    internal readonly record struct Slot(string Recipe, int Start, int End, bool Occupies);

    internal const int Past = int.MinValue / 4;

    internal IEnumerable<Slot> Initial(ApsCharger c)
    {
        foreach (var r in c.Running) yield return new Slot(r.Recipe, Past, r.End, true);
        if (c.Last is { } l) yield return new Slot(l.Recipe, Past, l.End, false);
    }

    /// <summary>설비 c 의 [start, end) 에 recipe 를 넣을 때 깨지는 제약(없으면 null). others = 같은 설비의 다른 구간.</summary>
    internal string? Conflict(ApsCharger c, string recipe, int start, int end, IEnumerable<Slot> others)
    {
        if (c.Downtime.FirstOrDefault(d => d.Overlaps(start, end)) is { } dt)
            return $"정비 창 {dt.From}~{dt.To} 과 겹침";
        if (NoLoad.FirstOrDefault(w => w.Contains(start)) is { } nl)
            return $"로딩 금지 시간 {nl.From}~{nl.To} 에 시작";
        var overlapping = new List<Slot>();
        foreach (var o in others)
        {
            if (o.Recipe != recipe)
            {
                if (o.Start < end && start < o.End) return $"레시피 혼재({o.Recipe} 와 겹침)";
                if (start < o.End + ChangeoverMinutes && o.Start < end + ChangeoverMinutes)
                    return $"레시피 전환 시간 {ChangeoverMinutes}분 부족({o.Recipe})";
            }
            if (o.Occupies && o.Start < end && start < o.End) overlapping.Add(o);
        }
        if (overlapping.Count >= c.Bays)
        {
            // 겹치는 구간들 중 동시에 차지하는 최대 수(구간 시작 시점들에서만 바뀜)
            var points = overlapping.Select(o => Math.Max(o.Start, start)).Append(start).Distinct();
            var peak = points.Max(t => overlapping.Count(o => o.Start <= t && t < o.End));
            if (peak + 1 > c.Bays) return $"베이 초과({c.Bays}개)";
        }
        return null;
    }
}

public static class ApsValidator
{
    /// <summary>계획이 깨는 제약 목록(비면 실행 가능). 사람이 읽는 문장으로.</summary>
    public static IReadOnlyList<string> Violations(ApsProblem problem, IReadOnlyList<ApsAssignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(assignments);
        var v = new List<string>();
        var jobs = problem.Jobs.ToDictionary(j => j.TrayId);
        foreach (var dup in assignments.GroupBy(a => a.TrayId).Where(g => g.Count() > 1))
            v.Add($"{dup.Key}: 두 번 이상 배정");
        foreach (var j in problem.Jobs.Where(j => assignments.All(a => a.TrayId != j.TrayId)))
            v.Add($"{j.TrayId}: 배정 안 됨");

        var byCharger = assignments.GroupBy(a => a.ChargerId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var a in assignments)
        {
            if (!jobs.TryGetValue(a.TrayId, out var job)) { v.Add($"{a.TrayId}: 문제에 없는 트레이"); continue; }
            var c = problem.Charger(a.ChargerId);
            if (c is null || !problem.Compatible(job, c)) { v.Add($"{a.TrayId}: {a.ChargerId} 는 레시피 {job.Recipe} 와 호환 안 됨"); continue; }
            if (a.Start < job.Release) v.Add($"{a.TrayId}: 도착 전({job.Release}) 시작 {a.Start}");
            if (a.End - a.Start != problem.Recipe(job.Recipe).Minutes) v.Add($"{a.TrayId}: 공정 시간 {a.End - a.Start}분 ≠ {problem.Recipe(job.Recipe).Minutes}분");
            var others = byCharger[a.ChargerId].Where(o => !ReferenceEquals(o, a) && jobs.ContainsKey(o.TrayId))
                .Select(o => new ApsProblem.Slot(jobs[o.TrayId].Recipe, o.Start, o.End, true))
                .Concat(problem.Initial(c));
            if (problem.Conflict(c, job.Recipe, a.Start, a.End, others) is { } why) v.Add($"{a.TrayId}@{a.ChargerId}: {why}");
        }
        return v;
    }
}

/// <summary>계획 품질 지표. 지연 = max(0, 끝 − 납기), 대기 = 시작 − 도착, 가동률 = 사용 베이·분 ÷ (베이 × 기간 − 정비).</summary>
public sealed record ApsMetrics(int Trays, int Makespan, long TotalTardinessMinutes, int LateTrays, double AvgWaitMinutes, int MaxWaitMinutes,
    int Changeovers, double BayUtilization)
{
    public static ApsMetrics Of(ApsProblem problem, IReadOnlyList<ApsAssignment> assignments, int? horizonEnd = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(assignments);
        if (assignments.Count == 0) return new ApsMetrics(0, 0, 0, 0, 0, 0, 0, 0);
        var jobs = problem.Jobs.ToDictionary(j => j.TrayId);
        var makespan = assignments.Max(a => a.End);
        var end = horizonEnd ?? makespan;
        var tardy = assignments.Select(a => (long)Math.Max(0, a.End - jobs[a.TrayId].Due) * jobs[a.TrayId].Weight).ToList();
        var waits = assignments.Select(a => a.Start - jobs[a.TrayId].Release).ToList();
        var changeovers = 0;
        foreach (var c in problem.Chargers)
        {
            var prev = c.Running.Select(r => r.Recipe).FirstOrDefault() ?? c.Last?.Recipe;
            foreach (var a in assignments.Where(a => a.ChargerId == c.Id).OrderBy(a => a.Start).ThenBy(a => a.TrayId, StringComparer.Ordinal))
            {
                var r = jobs[a.TrayId].Recipe;
                if (prev is not null && prev != r) changeovers++;
                prev = r;
            }
        }
        double used = assignments.Sum(a => (double)Math.Max(0, Math.Min(a.End, end) - Math.Max(a.Start, 0)));
        double capacity = problem.Chargers.Sum(c => (double)c.Bays * (end - c.Downtime.Sum(d => Math.Max(0, Math.Min(d.To, end) - Math.Max(d.From, 0)))));
        return new ApsMetrics(assignments.Count, makespan, tardy.Sum(), tardy.Count(t => t > 0), waits.Average(), waits.Max(), changeovers,
            capacity > 0 ? used / capacity : 0);
    }
}

internal static class DispatchCommon
{
    public static void EnsureFeasible(ApsProblem p)
    {
        if (p.Jobs.FirstOrDefault(j => !p.Chargers.Any(c => p.Compatible(j, c))) is { } orphan)
            throw new DomainException("aps_infeasible", $"{orphan.TrayId}: 레시피 {orphan.Recipe} 를 돌릴 충방전기가 없습니다.");
    }

    public static IEnumerable<ApsProblem.Slot> Active(ApsProblem p, ApsCharger c, List<ApsProblem.Slot> assigned, int from) =>
        p.Initial(c).Concat(assigned).Where(s => s.End + p.ChangeoverMinutes > from);

    /// <summary>lb 이후 가장 이른 실행 가능 시작. 실행 가능성은 사건 시점(구간 끝·끝+전환·정비 끝·로딩 금지 끝)에서만 바뀐다.</summary>
    public static int EarliestStart(ApsProblem p, ApsCharger c, string recipe, int lb, List<ApsProblem.Slot> assigned)
    {
        var minutes = p.Recipe(recipe).Minutes;
        var active = Active(p, c, assigned, lb).ToList();
        var candidates = active.SelectMany(s => new[] { s.End, s.End + p.ChangeoverMinutes })
            .Concat(c.Downtime.Select(d => d.To)).Concat(p.NoLoad.Select(w => w.To))
            .Where(t => t > lb).Append(lb).Distinct().Order();
        foreach (var t in candidates)
            if (p.Conflict(c, recipe, t, t + minutes, active) is null) return t;
        throw new DomainException("aps_infeasible", $"{c.Id} 에 {recipe} 를 넣을 시점을 찾지 못했습니다.");
    }

    public static ApsPlan Finish(string method, ApsProblem p, List<ApsAssignment> result) =>
        new(method, result.OrderBy(a => a.Start).ThenBy(a => a.TrayId, StringComparer.Ordinal).ToList());
}

/// <summary>
/// 기준선 1 — 선착순(추월 없음): 도착 순서대로 한 트레이씩, 앞 트레이보다 먼저 시작하지 않으면서 가장 빨리 시작할 수 있는 호환 설비에.
/// 같은 시각이면 설비 ID 순. 레거시 화면의 "대기 목록 맨 위부터 빈 설비에" 규칙.
/// </summary>
public static class FifoDispatcher
{
    public const string Name = "선착순(추월 없음)";

    public static ApsPlan Plan(ApsProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        DispatchCommon.EnsureFeasible(problem);
        var assigned = problem.Chargers.ToDictionary(c => c.Id, _ => new List<ApsProblem.Slot>());
        var result = new List<ApsAssignment>();
        var prevStart = int.MinValue;
        foreach (var j in problem.Jobs.OrderBy(j => j.Release).ThenBy(j => j.TrayId, StringComparer.Ordinal))
        {
            var lb = Math.Max(j.Release, prevStart);
            var best = problem.Chargers.Where(c => problem.Compatible(j, c))
                .Select(c => (Charger: c, Start: DispatchCommon.EarliestStart(problem, c, j.Recipe, lb, assigned[c.Id])))
                .OrderBy(x => x.Start).ThenBy(x => x.Charger.Id, StringComparer.Ordinal).First();
            var end = best.Start + problem.Recipe(j.Recipe).Minutes;
            assigned[best.Charger.Id].Add(new ApsProblem.Slot(j.Recipe, best.Start, end, true));
            result.Add(new ApsAssignment(j.TrayId, best.Charger.Id, best.Start, end));
            prevStart = best.Start;
        }
        return DispatchCommon.Finish(Name, problem, result);
    }
}

/// <summary>
/// 기준선 2 — 빈 설비 우선(추월 허용): 사건 시각마다 설비 ID 순으로, 지금 넣을 수 있는 대기 트레이를 도착 순으로 채운다.
/// 현장 반장이 실제로 하는 방식(빈 베이를 놀리지 않음). 대신 호환 설비가 적은 레시피는 계속 밀릴 수 있다(기아).
/// reserveAfterMinutes 를 주면 기준선 3 — "장기 대기 예약": 어떤 트레이가 그 시간 이상 기다리면, 그 트레이를 돌릴 수 있는 설비에는
/// 그 트레이의 레시피만 넣는다(다른 레시피가 빠지고 전환되도록 설비를 비움). 반장이 밀린 로트를 보고 설비를 비워 주는 규칙.
/// </summary>
public static class GreedyDispatcher
{
    public const string Name = "빈 설비 우선(추월 허용)";

    public static string ReservedName(int minutes) => $"빈 설비 우선 + 장기 대기 예약({minutes / 60.0:0.#} h)";

    public static ApsPlan Plan(ApsProblem problem, int? reserveAfterMinutes = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        DispatchCommon.EnsureFeasible(problem);
        var assigned = problem.Chargers.ToDictionary(c => c.Id, _ => new List<ApsProblem.Slot>());
        var queue = problem.Jobs.OrderBy(j => j.Release).ThenBy(j => j.TrayId, StringComparer.Ordinal).ToList();
        var result = new List<ApsAssignment>();
        var co = problem.ChangeoverMinutes;
        // 실행 가능성이 바뀔 수 있는 사건 시각들(도착, 구간 끝·끝+전환, 정비 끝, 로딩 금지 끝)
        var events = new SortedSet<int>(queue.Select(j => j.Release)
            .Concat(problem.Chargers.SelectMany(c => problem.Initial(c).SelectMany(s => new[] { s.End, s.End + co })))
            .Concat(problem.Chargers.SelectMany(c => c.Downtime.Select(d => d.To)))
            .Concat(problem.NoLoad.Select(w => w.To))
            .Concat(reserveAfterMinutes is { } r0 ? queue.Select(j => j.Release + r0) : []));
        var t = queue.Count == 0 ? 0 : queue.Min(j => j.Release);
        while (queue.Count > 0)
        {
            foreach (var c in problem.Chargers)
            {
                // 장기 대기 예약: 이 설비에서 돌 수 있는 가장 오래 기다린 트레이가 한도를 넘었으면 그 레시피만 받는다
                var reserved = reserveAfterMinutes is { } r
                    ? queue.FirstOrDefault(j => j.Release <= t - r && problem.Compatible(j, c))?.Recipe
                    : null;
                for (var i = 0; i < queue.Count; i++)
                {
                    var j = queue[i];
                    if (j.Release > t) break; // 도착 순 정렬
                    if (!problem.Compatible(j, c)) continue;
                    if (reserved is not null && j.Recipe != reserved) continue;
                    var end = t + problem.Recipe(j.Recipe).Minutes;
                    if (problem.Conflict(c, j.Recipe, t, end, DispatchCommon.Active(problem, c, assigned[c.Id], t)) is not null) continue;
                    assigned[c.Id].Add(new ApsProblem.Slot(j.Recipe, t, end, true));
                    result.Add(new ApsAssignment(j.TrayId, c.Id, t, end));
                    events.Add(end);
                    events.Add(end + co);
                    queue.RemoveAt(i);
                    i--;
                }
            }
            if (queue.Count == 0) break;
            var later = events.GetViewBetween(t + 1, int.MaxValue);
            if (later.Count == 0)
                throw new DomainException("aps_infeasible", $"{queue[0].TrayId}: 넣을 수 있는 시점이 없습니다.");
            t = later.Min;
        }
        return DispatchCommon.Finish(reserveAfterMinutes is { } rr ? ReservedName(rr) : Name, problem, result);
    }
}

/// <summary>배정 계획기(제안 전용). 기본 = 장기 대기 예약 규칙, API 는 CP-SAT(Mes.Aps)을 꽂는다. Note = 화면에 보일 풀이 요약.</summary>
public interface IApsPlanner
{
    (ApsPlan Plan, string Note) Propose(ApsProblem problem);
}

public sealed class RulePlanner : IApsPlanner
{
    public const int ReserveAfterMinutes = 120;

    public (ApsPlan Plan, string Note) Propose(ApsProblem problem) =>
        (GreedyDispatcher.Plan(problem, ReserveAfterMinutes), "규칙 기반(솔버 미사용)");
}
