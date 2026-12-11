using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Application.Inventory;
using Mes.Application.Persistence;
using Mes.Application.Quality;
using Mes.Domain.Common;
using Mes.Domain.Inventory;
using Mes.Domain.MasterData;
using Mes.Domain.Quality;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Mes.Domain.WorkOrders;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Tracking;

public sealed record TrayReceiveRequest(string TrayId, string WorkOrderNo, IReadOnlyList<string> CellIds);

public sealed record CellSummaryDto(string CellId, string WorkOrderNo, string Status, string? NextOperation, bool IsOnHold,
    string? HoldReason, string? Grade, string? GradingCriteriaVersion, int ReworkCount, string? CurrentTrayId);

public sealed record MeasurementDto(double? CapacityAh, double? Ocv0V, double? Ocv1V, double? IrMilliOhm, int PointCount, float? MaxTemperatureC);

public sealed record CellTraceDto(CellSummaryDto Cell, IReadOnlyList<TraceStep> Steps, MeasurementDto? Measurement,
    IReadOnlyList<CellHistory> Events, IReadOnlyList<string> FormationTrayMates);

public sealed record GradeResultDto(string CellId, int Slot, string Grade, string CriteriaVersion, IReadOnlyList<string> Reasons);

/// <summary>
/// 셀·트레이 추적 유스케이스(9·11·12단계). 트레이 단위 조작이 셀 32개에 일괄 적용된다.
/// 공정 진행에 따라 재고 이동·작업지시 실적이 자동 반영된다(사람이 숫자를 옮기지 않음, AS-01).
/// </summary>
public sealed class TrackingService : AppServiceBase
{
    private readonly InventoryService _inventory;
    private readonly SpcService _spc;

    public TrackingService(IMesDbContext db, IClock clock, ICurrentUser user, InventoryService inventory, SpcService spc) : base(db, clock, user)
    {
        _inventory = inventory;
        _spc = spc;
    }

    /// <summary>조립동에서 트레이 입고: 셀 등록 + 트레이 적재 + 재고 입고(외부→투입대기).</summary>
    public async Task<IReadOnlyList<CellSummaryDto>> ReceiveTrayAsync(TrayReceiveRequest req, CancellationToken ct = default)
    {
        User.Ensure(Permission.ScanTray);
        var wo = await Db.WorkOrders.SingleOrDefaultAsync(w => w.No == req.WorkOrderNo, ct) ?? throw new NotFoundException("작업지시", req.WorkOrderNo);
        if (wo.Status is not (WorkOrderStatus.Released or WorkOrderStatus.InProgress))
            throw new DomainException("wo_not_released", $"작업지시 {wo.No} 가 확정/진행 상태가 아닙니다({wo.Status}).");
        var routing = await LoadRouting(wo.RoutingCode, ct);
        var existing = await Db.Cells.Where(c => req.CellIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        if (existing.Count > 0)
            throw new DomainException("cell_exists", $"이미 등록된 셀: {string.Join(",", existing.Take(5))}");
        var tray = await LoadOrCreateTray(req.TrayId, ct);
        var cells = req.CellIds.Select(id => new Cell(id, wo.ItemCode, wo.No, routing, Now)).ToList();
        tray.Load(cells.Select((c, i) => (c.Id, i + 1)).ToList(), Now);
        Db.Cells.AddRange(cells);
        await _inventory.PostAsync(new[]
        {
            new InventoryMovement($"RCV:{req.TrayId}:{cells[0].Id}", MovementType.Receive, wo.ItemCode, cells.Count, Locations.Outside, Locations.Incoming, Now, User.UserId, wo.No),
        }, wo.ErpOrderNo, ct);
        await Db.SaveChangesAsync(ct);
        return cells.Select(ToDto).ToList();
    }

    /// <summary>트레이의 셀들이 공정을 시작. FORMATION 은 인터록 통과 후에만 호출된다(EquipmentEventService.StartPermit).</summary>
    public async Task<int> StartOperationAsync(string trayId, string operationCode, string equipmentId, string? recipeCode, int? recipeVersion, CancellationToken ct = default)
    {
        var (tray, cells) = await LoadTrayCells(trayId, ct);
        var wo = await Db.WorkOrders.SingleAsync(w => w.No == cells[0].WorkOrderNo, ct);
        if (wo.Status == WorkOrderStatus.Released) wo.Start(Now); // 첫 공정 시작 시 자동 진행
        var slots = tray.Current.ToDictionary(l => l.CellId, l => l.Slot);
        var started = 0;
        var firstIssue = new List<Cell>(); // 처음 투입되는 셀만 재고 투입(리워크 재화성은 이미 WIP)
        foreach (var c in cells.Where(c => c.Status == CellStatus.Waiting && c.NextOperation == operationCode && !c.IsOnHold))
        {
            if (operationCode == OperationCodes.Formation && c.LastCompletedOperation is null) firstIssue.Add(c);
            c.Start(operationCode, new ProcessContext(equipmentId, trayId, slots[c.Id], recipeCode, recipeVersion), Now);
            started++;
        }
        if (started == 0)
            throw new DomainException("tray_nothing_to_start", $"트레이 {trayId} 에 {operationCode} 를 시작할 셀이 없습니다.");
        tray.MoveTo(equipmentId);
        if (firstIssue.Count > 0)
        {
            await _inventory.PostAsync(new[]
            {
                new InventoryMovement($"ISS:{trayId}:{firstIssue[0].Id}", MovementType.Issue, wo.ItemCode, firstIssue.Count, Locations.Incoming, Locations.Wip, Now, User.UserId, wo.No),
            }, wo.ErpOrderNo, ct);
        }
        return started;
    }

    /// <summary>공정 완료. 셀별 측정값(슬롯 기준)이 있으면 측정 요약에 반영한다.</summary>
    public async Task<int> CompleteOperationAsync(string trayId, string operationCode, IReadOnlyDictionary<int, IReadOnlyDictionary<string, double>>? valuesBySlot, CancellationToken ct = default)
    {
        var (tray, cells) = await LoadTrayCells(trayId, ct);
        var routing = await LoadRouting(cells[0].RoutingCode, ct);
        var slots = tray.Current.ToDictionary(l => l.CellId, l => l.Slot);
        var completed = 0;
        var summaries = await LoadSummaries(cells.Select(c => c.Id).ToList(), ct);
        foreach (var c in cells.Where(c => c.Status == CellStatus.InProcess && c.NextOperation == operationCode))
        {
            if (valuesBySlot is not null && valuesBySlot.TryGetValue(slots[c.Id], out var vals))
                ApplyValues(summaries[c.Id], operationCode, vals);
            c.Complete(operationCode, routing, Now);
            completed++;
        }
        if (operationCode == OperationCodes.OcvIr)
            await _spc.SampleFromTrayAsync(tray.Location ?? "OCV-01", cells.Select(c => summaries[c.Id]).ToList(), ct);
        return completed;
    }

    /// <summary>
    /// 그레이딩: 셀마다 시점 유효 기준으로 판정 → 등급·기준 버전 기록 → 생산입고/폐기 재고 이동 → 작업지시 실적.
    /// </summary>
    public async Task<IReadOnlyList<GradeResultDto>> GradeTrayAsync(string trayId, string equipmentId, CancellationToken ct = default)
    {
        var (tray, cells) = await LoadTrayCells(trayId, ct);
        var routing = await LoadRouting(cells[0].RoutingCode, ct);
        var wo = await Db.WorkOrders.SingleAsync(w => w.No == cells[0].WorkOrderNo, ct);
        var book = new GradingCriteriaBook();
        foreach (var gc in (await Db.GradingCriteria.Where(g => g.ItemCode == wo.ItemCode).ToListAsync(ct)).OrderBy(g => g.EffectiveFrom))
            book.Add(gc);
        var criteria = book.EffectiveAt(wo.ItemCode, Now);
        var summaries = await LoadSummaries(cells.Select(c => c.Id).ToList(), ct);
        var slots = tray.Current.ToDictionary(l => l.CellId, l => l.Slot);
        var results = new List<GradeResultDto>();
        var movements = new List<InventoryMovement>();
        int good = 0, defect = 0;
        foreach (var c in cells.Where(c => c.NextOperation == OperationCodes.Grading && c.Status != CellStatus.Scrapped))
        {
            if (c.Status == CellStatus.Waiting)
                c.Start(OperationCodes.Grading, new ProcessContext(equipmentId, trayId, slots[c.Id], null, null), Now);
            var s = summaries[c.Id];
            GradingResult r;
            if (s.CapacityAh is null || s.Ocv0V is null || s.Ocv1V is null || s.IrMilliOhm is null)
                r = new GradingResult(Grade.NG, criteria.Version, new[] { "측정값 누락" });
            else
            {
                var days = Math.Max(0.01, ((s.OcvMeasuredAt ?? Now) - (s.FormationEndAt ?? Now)).TotalDays);
                r = criteria.Classify(new Mes.Domain.Quality.CellMeasurement(s.CapacityAh.Value, s.Ocv0V.Value, s.Ocv1V.Value, s.IrMilliOhm.Value, days));
            }
            c.AssignGrade(r.Grade, r.CriteriaVersion, Now);
            c.CompleteGrading(routing, Now);
            results.Add(new GradeResultDto(c.Id, slots[c.Id], r.Grade.ToString(), r.CriteriaVersion, r.Reasons));
            if (r.Grade == Grade.NG) defect++;
            else good++;
        }
        foreach (var g in results.GroupBy(r => r.Grade))
        {
            var isNg = g.Key == nameof(Grade.NG);
            movements.Add(new InventoryMovement($"GRD:{trayId}:{g.First().CellId}:{g.Key}",
                isNg ? MovementType.Scrap : MovementType.ProductionReceipt, wo.ItemCode, g.Count(), Locations.Wip,
                isNg ? Locations.Scrap : Locations.FinishedGoods(Enum.Parse<Grade>(g.Key)), Now, User.UserId, wo.No, isNg ? "DF-GRD-NG" : null));
        }
        await _inventory.PostAsync(movements, wo.ErpOrderNo, ct);
        if (wo.Status == WorkOrderStatus.InProgress) wo.RecordOutput(good, defect);
        return results.OrderBy(r => r.Slot).ToList();
    }

    public async Task UnloadTrayAsync(string trayId, CancellationToken ct = default)
    {
        User.Ensure(Permission.ScanTray);
        var tray = await Db.Trays.Include(t => t.Loads).SingleOrDefaultAsync(t => t.Id == trayId, ct) ?? throw new NotFoundException("트레이", trayId);
        tray.UnloadAll(Now);
        await Db.SaveChangesAsync(ct);
    }

    public async Task HoldAsync(IReadOnlyList<string> cellIds, string reason, CancellationToken ct = default)
    {
        User.Ensure(Permission.HoldRelease);
        foreach (var c in await LoadCells(cellIds, ct))
        {
            c.Hold(reason, User.UserId, Now);
            Audit("Cell", c.Id, AuditAction.StatusChange, new { IsOnHold = false }, new { IsOnHold = true }, reason);
        }
        await Db.SaveChangesAsync(ct);
    }

    public async Task ReleaseAsync(IReadOnlyList<string> cellIds, string note, CancellationToken ct = default)
    {
        User.Ensure(Permission.HoldRelease);
        foreach (var c in await LoadCells(cellIds, ct))
        {
            c.Release(User.UserId, Now, note);
            Audit("Cell", c.Id, AuditAction.StatusChange, new { IsOnHold = true }, new { IsOnHold = false }, note);
        }
        await Db.SaveChangesAsync(ct);
    }

    public async Task ReworkAsync(string cellId, string toOperation, CancellationToken ct = default)
    {
        User.Ensure(Permission.ReworkCell);
        var c = (await LoadCells(new[] { cellId }, ct)).Single();
        var routing = await LoadRouting(c.RoutingCode, ct);
        var before = c.NextOperation;
        c.Rework(toOperation, routing, User.UserId, Now);
        Audit("Cell", c.Id, AuditAction.Update, new { NextOperation = before }, new { NextOperation = toOperation, c.ReworkCount }, "rework");
        await Db.SaveChangesAsync(ct);
    }

    public async Task ScrapAsync(string cellId, string reasonCode, CancellationToken ct = default)
    {
        User.Ensure(Permission.ScrapCell);
        var c = (await LoadCells(new[] { cellId }, ct)).Single();
        var loc = c.LastCompletedOperation is null && c.Status == CellStatus.Waiting ? Locations.Incoming : Locations.Wip;
        var wo = await Db.WorkOrders.SingleAsync(w => w.No == c.WorkOrderNo, ct);
        c.Scrap(reasonCode, User.UserId, Now);
        if (loc == Locations.Wip)
            await _inventory.PostAsync(new[] { new InventoryMovement($"SCR:{c.Id}", MovementType.Scrap, c.ItemCode, 1, Locations.Wip, Locations.Scrap, Now, User.UserId, c.WorkOrderNo, reasonCode) }, wo.ErpOrderNo, ct);
        if (wo.Status == WorkOrderStatus.InProgress) wo.RecordOutput(0, 1);
        Audit("Cell", c.Id, AuditAction.StatusChange, null, new { Status = "Scrapped", reasonCode });
        await Db.SaveChangesAsync(ct);
    }

    public async Task<CellTraceDto> TraceBackwardAsync(string cellId, CancellationToken ct = default)
    {
        var cell = await Db.Cells.AsNoTracking().SingleOrDefaultAsync(c => c.Id == cellId, ct) ?? throw new NotFoundException("셀", cellId);
        var history = await Db.CellHistory.AsNoTracking().Where(h => h.CellId == cellId).OrderBy(h => h.Seq).ToListAsync(ct);
        var steps = Traceability.Backward(history);
        var m = await Db.CellMeasurements.AsNoTracking().SingleOrDefaultAsync(x => x.CellId == cellId, ct);
        var formation = steps.FirstOrDefault(s => s.OperationCode == OperationCodes.Formation);
        IReadOnlyList<string> mates = Array.Empty<string>();
        if (formation?.TrayId is { } tray)
        {
            var at = formation.StartedAt;
            mates = await Db.CellHistory.AsNoTracking()
                .Where(h => h.TrayId == tray && h.Type == CellEventType.Started && h.OperationCode == OperationCodes.Formation && h.At == at && h.CellId != cellId)
                .Select(h => h.CellId).OrderBy(x => x).ToListAsync(ct);
        }
        return new CellTraceDto(ToDto(cell), steps,
            m is null ? null : new MeasurementDto(m.CapacityAh, m.Ocv0V, m.Ocv1V, m.IrMilliOhm, m.PointCount, m.MaxTemperatureC),
            history, mates);
    }

    /// <summary>정방향 추적: 도메인 Traceability.Forward 와 같은 의미의 SQL(인덱스 활용).</summary>
    public async Task<IReadOnlyList<string>> TraceForwardAsync(ForwardTraceQuery q, int limit = 10_000, CancellationToken ct = default)
    {
        var h = Db.CellHistory.AsNoTracking().Where(x => x.Type == CellEventType.Started);
        if (q.EquipmentId is not null) h = h.Where(x => x.EquipmentId == q.EquipmentId);
        if (q.RecipeCode is not null) h = h.Where(x => x.RecipeCode == q.RecipeCode);
        if (q.RecipeVersion is not null) h = h.Where(x => x.RecipeVersion == q.RecipeVersion);
        if (q.TrayId is not null) h = h.Where(x => x.TrayId == q.TrayId);
        if (q.OperationCode is not null) h = h.Where(x => x.OperationCode == q.OperationCode);
        if (q.From is not null) h = h.Where(x => x.At >= q.From);
        if (q.To is not null) h = h.Where(x => x.At < q.To);
        return await h.Select(x => x.CellId).Distinct().OrderBy(x => x).Take(limit).ToListAsync(ct);
    }

    public async Task<CellSummaryDto> GetCellAsync(string cellId, CancellationToken ct = default) =>
        ToDto(await Db.Cells.AsNoTracking().SingleOrDefaultAsync(c => c.Id == cellId, ct) ?? throw new NotFoundException("셀", cellId));

    public async Task<IReadOnlyList<CellSummaryDto>> GetTrayCellsAsync(string trayId, CancellationToken ct = default)
    {
        var (_, cells) = await LoadTrayCells(trayId, ct);
        return cells.Select(ToDto).ToList();
    }

    internal async Task<(Tray Tray, List<Cell> Cells)> LoadTrayCells(string trayId, CancellationToken ct)
    {
        var tray = await Db.Trays.Include(t => t.Loads).SingleOrDefaultAsync(t => t.Id == trayId, ct) ?? throw new NotFoundException("트레이", trayId);
        var ids = tray.Current.Select(l => l.CellId).ToList();
        if (ids.Count == 0) throw new DomainException("tray_empty", $"트레이 {trayId} 는 비어 있습니다.");
        var cells = await LoadCells(ids, ct);
        return (tray, cells.OrderBy(c => ids.IndexOf(c.Id)).ToList());
    }

    private async Task<List<Cell>> LoadCells(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var cells = await Db.Cells.Include(c => c.History).Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        var missing = ids.Except(cells.Select(c => c.Id)).ToList();
        if (missing.Count > 0) throw new NotFoundException("셀", missing[0]);
        return cells;
    }

    private async Task<Dictionary<string, CellMeasurementSummary>> LoadSummaries(List<string> ids, CancellationToken ct)
    {
        var dict = await Db.CellMeasurements.Where(m => ids.Contains(m.CellId)).ToDictionaryAsync(m => m.CellId, ct);
        foreach (var id in ids.Where(id => !dict.ContainsKey(id)))
        {
            var local = Db.CellMeasurements.Local.FirstOrDefault(m => m.CellId == id);
            if (local is null)
            {
                local = new CellMeasurementSummary { CellId = id };
                Db.CellMeasurements.Add(local);
            }
            dict[id] = local;
        }
        return dict;
    }

    private void ApplyValues(CellMeasurementSummary s, string op, IReadOnlyDictionary<string, double> v)
    {
        if (v.TryGetValue("CapacityAh", out var cap)) s.CapacityAh = cap;
        if (v.TryGetValue("Ocv0V", out var o0)) { s.Ocv0V = o0; s.FormationEndAt = Now; }
        if (v.TryGetValue("Ocv1V", out var o1)) { s.Ocv1V = o1; s.OcvMeasuredAt = Now; }
        if (v.TryGetValue("IrMilliOhm", out var ir)) s.IrMilliOhm = ir;
        if (op == OperationCodes.Formation && s.FormationEndAt is null) s.FormationEndAt = Now;
    }

    private async Task<Tray> LoadOrCreateTray(string id, CancellationToken ct)
    {
        var tray = await Db.Trays.Include(t => t.Loads).SingleOrDefaultAsync(t => t.Id == id, ct);
        if (tray is null)
        {
            tray = new Tray(id);
            Db.Trays.Add(tray);
        }
        return tray;
    }

    private readonly Dictionary<string, Routing> _routingCache = new();

    private async Task<Routing> LoadRouting(string code, CancellationToken ct)
    {
        if (_routingCache.TryGetValue(code, out var r)) return r;
        r = await Db.Routings.AsNoTracking().SingleOrDefaultAsync(x => x.Code == code, ct) ?? throw new NotFoundException("라우팅", code);
        _routingCache[code] = r;
        return r;
    }

    public static CellSummaryDto ToDto(Cell c) => new(c.Id, c.WorkOrderNo, c.Status.ToString(), c.NextOperation, c.IsOnHold, c.HoldReason,
        c.Grade?.ToString(), c.GradingCriteriaVersion, c.ReworkCount, c.CurrentTrayId);
}
