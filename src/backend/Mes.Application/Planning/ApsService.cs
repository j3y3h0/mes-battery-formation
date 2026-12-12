using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Application.Performance;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Performance;
using Mes.Domain.Planning;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Planning;

public sealed record ApsProposalLine(string TrayId, string Recipe, string ChargerId, DateTimeOffset Start, DateTimeOffset End, DateTimeOffset Due,
    int WaitMinutes, bool Late);

public sealed record ApsMetricsDto(string Method, int Trays, int LateTrays, double TotalTardinessHours, double AvgWaitMinutes, int Changeovers);

/// <summary>APS 제안(B-2). 적용은 사람이 기존 트랙인 화면에서 한다 — 이 응답으로 상태가 바뀌는 일은 없다.</summary>
public sealed record ApsProposalDto(DateTimeOffset At, string Method, string Note, IReadOnlyList<ApsProposalLine> Lines,
    IReadOnlyList<ApsMetricsDto> Compare, IReadOnlyList<string> Assumptions);

/// <summary>
/// 화성 대기 트레이 → 충방전기 배정 <b>제안</b>(B-2). 읽기 전용: 추적 없는 조회만 하고 저장을 부르지 않는다(아키텍처·서비스 테스트로 강제).
/// 입력: 화성 대기 셀이 적재된 트레이(도착 = 적재 시각), 충방전기에서 도는 트레이(끝 = 시작 + 설비 표준 사이클),
/// 일요일 계획정지(OeeService 와 같은 달력), 점심 로딩 금지.
/// </summary>
public sealed class ApsService : AppServiceBase
{
    public static readonly TimeSpan DueAfter = TimeSpan.FromHours(12);
    public const int ChangeoverMinutes = 30;
    private readonly IApsPlanner _planner;

    public ApsService(IMesDbContext db, IClock clock, ICurrentUser user, IApsPlanner? planner = null) : base(db, clock, user) =>
        _planner = planner ?? new RulePlanner();

    public async Task<ApsProposalDto> ProposeAsync(CancellationToken ct = default)
    {
        var now = Now;
        var origin = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Offset);
        int Min(DateTimeOffset t) => (int)Math.Floor((t - origin).TotalMinutes);
        DateTimeOffset At(int m) => origin.AddMinutes(m);

        var chargers = await Db.Equipment.AsNoTracking().Where(e => e.Type == EquipmentType.Charger).OrderBy(e => e.Id).ToListAsync(ct);
        var recipes = await Db.Recipes.AsNoTracking().Where(r => r.OperationCode == OperationCodes.Formation).ToListAsync(ct);
        var cells = await Db.Cells.AsNoTracking()
            .Where(c => !c.IsOnHold && ((c.Status == CellStatus.Waiting && c.NextOperation == OperationCodes.Formation) || c.Status == CellStatus.InProcess))
            .Select(c => new { c.Id, c.ItemCode, c.Status }).ToListAsync(ct);
        var ids = cells.Select(c => c.Id).ToList();
        // 대기 셀의 트레이 = 지금 적재(언로드 안 된 TrayLoad), 도착 = 적재 시각
        var loads = (await Db.TrayLoads.AsNoTracking().Where(l => l.UnloadedAt == null && ids.Contains(l.CellId)).ToListAsync(ct))
            .GroupBy(l => l.CellId).ToDictionary(g => g.Key, g => g.OrderBy(l => l.LoadedAt).Last());
        var started = (await Db.CellHistory.AsNoTracking()
                .Where(h => ids.Contains(h.CellId) && h.Type == CellEventType.Started && h.OperationCode == OperationCodes.Formation).ToListAsync(ct))
            .GroupBy(h => h.CellId).ToDictionary(g => g.Key, g => g.OrderBy(h => h.Seq).Last());

        // 설비-레시피 호환 기준정보가 아직 없어(레시피는 품목·공정 단위) 모든 충방전기를 호환으로 본다 — docs/APS.md §6
        var allChargers = chargers.Select(c => c.Id).ToList();
        string RecipeOf(string item) => recipes.Where(r => r.ItemCode == item).Select(r => r.Code).Order(StringComparer.Ordinal).FirstOrDefault()
            ?? throw new DomainException("aps_recipe", $"품목 {item} 의 화성 레시피가 없습니다.");
        var minutesOf = chargers.ToDictionary(c => c.Id, c => (int)c.IdealCycleTime.TotalMinutes);
        var standard = minutesOf.Count == 0 ? 390 : minutesOf.Values.Max();
        var apsRecipes = cells.Select(c => RecipeOf(c.ItemCode)).Distinct().Select(code => new ApsRecipe(code, standard, allChargers)).ToList();

        var running = cells.Where(c => c.Status == CellStatus.InProcess && started.ContainsKey(c.Id) && started[c.Id].EquipmentId is { } eq && minutesOf.ContainsKey(eq))
            .GroupBy(c => (Equipment: started[c.Id].EquipmentId!, Tray: started[c.Id].TrayId ?? c.Id))
            .Select(g => (g.Key.Equipment, Tray: new RunningTray(g.Key.Tray, RecipeOf(g.First().ItemCode),
                Math.Max(1, Min(g.Min(c => started[c.Id].At)) + minutesOf[g.Key.Equipment]))))
            .ToList();
        var waiting = cells.Where(c => c.Status == CellStatus.Waiting && loads.ContainsKey(c.Id)).GroupBy(c => loads[c.Id].TrayId)
            .Select(g =>
            {
                var release = g.Max(c => loads[c.Id].LoadedAt);
                return new ApsJob(g.Key, RecipeOf(g.First().ItemCode), Math.Max(0, Min(release)), Min(release + DueAfter));
            }).OrderBy(j => j.Release).ThenBy(j => j.TrayId, StringComparer.Ordinal).ToList();

        var horizon = new Interval(origin, origin.AddDays(3));
        var pm = new OeeService(Db, Clock).PlannedStops(horizon).Select(i => new TimeWindow(Min(i.Start), Min(i.End))).ToList();
        var local = origin.ToOffset(TimeSpan.FromHours(9));
        var lunch = Enumerable.Range(0, 4)
            .Select(d => new DateTimeOffset(local.Date.AddDays(d).AddHours(12), TimeSpan.FromHours(9)))
            .Select(s => new TimeWindow(Min(s), Min(s) + 60)).Where(w => w.To > 0).ToList();
        var apsChargers = chargers.Select(c => new ApsCharger(c.Id, c.Capacity, pm,
            running.Where(r => r.Equipment == c.Id).Select(r => r.Tray).ToList(), null)).ToList();
        if (apsRecipes.Count == 0) apsRecipes.Add(new ApsRecipe("-", standard, allChargers));
        var problem = new ApsProblem(apsChargers, apsRecipes, waiting, ChangeoverMinutes, lunch);

        var (plan, note) = _planner.Propose(problem);
        var jobs = waiting.ToDictionary(j => j.TrayId);
        var lines = plan.Assignments.Select(a => new ApsProposalLine(a.TrayId, jobs[a.TrayId].Recipe, a.ChargerId, At(a.Start), At(a.End),
            At(jobs[a.TrayId].Due), a.Start - jobs[a.TrayId].Release, a.End > jobs[a.TrayId].Due)).ToList();
        var compare = new[] { FifoDispatcher.Plan(problem), plan }
            .Select(p => (p.Method, M: ApsMetrics.Of(problem, p.Assignments)))
            .Select(x => new ApsMetricsDto(x.Method, x.M.Trays, x.M.LateTrays, x.M.TotalTardinessMinutes / 60.0, x.M.AvgWaitMinutes, x.M.Changeovers)).ToList();
        return new ApsProposalDto(now, plan.Method, note, lines, compare,
        [
            $"납기 = 화성 대기 시작 + {DueAfter.TotalHours:0} h(가정)",
            $"레시피 전환 {ChangeoverMinutes} min(가정), 점심 12:00~13:00 로딩 금지, 일요일 08:00~12:00 계획정지",
            "설비-레시피 호환 기준정보가 없어 모든 충방전기를 호환으로 봄",
            "제안만 한다: 적용은 반장이 단말 트랙인으로(상태 변경 없음)",
        ]);
    }
}
