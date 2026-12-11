using Mes.Application.Abstractions;
using Mes.Application.Persistence;
using Mes.Application.Tracking;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Downtime;
using Mes.Domain.Interlock;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Shopfloor;

/// <summary>
/// 수집기(EAP) 이벤트 처리 진입점(19단계). 멱등 키로 중복을 막고, 설비 이벤트를 업무 이벤트로 번역한다.
///  StateChanged → 설비 상태 + 비가동(13) / AlarmRaised·Cleared → 알람(16)
///  TrayLoaded → 공정 시작(9, 충전기는 StartPermit 경로) / CycleCompleted → 공정 완료·그레이딩·생산 카운트(11·12·14)
///  Measurement → 셀 측정 요약
/// 저장이 끝난 뒤에만 실시간 알림을 보낸다(저장 실패 시 화면에 유령 데이터 방지).
/// </summary>
public sealed class EquipmentEventService
{
    private readonly IMesDbContext _db;
    private readonly IClock _clock;
    private readonly IIdGenerator _ids;
    private readonly TrackingService _tracking;
    private readonly IRealtimeNotifier _notifier;
    private readonly DowntimePolicy _downtimePolicy;

    public EquipmentEventService(IMesDbContext db, IClock clock, IIdGenerator ids, TrackingService tracking, IRealtimeNotifier notifier, DowntimePolicy? policy = null)
    {
        _db = db;
        _clock = clock;
        _ids = ids;
        _tracking = tracking;
        _notifier = notifier;
        _downtimePolicy = policy ?? DowntimePolicy.Default;
    }

    public async Task<EquipmentEventResult> HandleAsync(EquipmentEventDto e, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (await _db.ProcessedEquipmentEvents.AnyAsync(p => p.IdempotencyKey == e.IdempotencyKey, ct))
            return new(e.IdempotencyKey, EventHandleOutcome.Duplicate);
        var equipment = await _db.Equipment.AsNoTracking().SingleOrDefaultAsync(x => x.Id == e.EquipmentId, ct)
                        ?? throw new NotFoundException("설비", e.EquipmentId);
        var status = await _db.EquipmentStatuses.SingleOrDefaultAsync(s => s.EquipmentId == e.EquipmentId, ct);
        if (status is null)
        {
            status = new EquipmentStatus(e.EquipmentId, e.OccurredAt);
            _db.EquipmentStatuses.Add(status);
        }
        _db.ProcessedEquipmentEvents.Add(new ProcessedEquipmentEvent
        {
            IdempotencyKey = e.IdempotencyKey, EquipmentId = e.EquipmentId, OccurredAt = e.OccurredAt, ReceivedAt = _clock.UtcNow,
        });

        var after = new List<Func<Task>>();
        var outcome = EventHandleOutcome.Processed;
        string? message = null;
        switch (e.Type)
        {
            case EquipmentEventType.StateChanged:
                await OnStateChanged(e, status, after, ct);
                break;
            case EquipmentEventType.AlarmRaised:
                await OnAlarmRaised(e, status, after, ct);
                break;
            case EquipmentEventType.AlarmCleared:
                await OnAlarmCleared(e, status, ct);
                break;
            case EquipmentEventType.TrayLoaded:
                (outcome, message) = await OnTrayLoaded(e, equipment, ct);
                break;
            case EquipmentEventType.CycleCompleted:
                await OnCycleCompleted(e, equipment, status, after, ct);
                break;
            case EquipmentEventType.Measurement:
                await OnMeasurement(e, ct);
                break;
            default:
                outcome = EventHandleOutcome.Ignored;
                break;
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // 동시에 같은 이벤트가 두 번 들어온 경우(재전송 경합): PK 충돌 = 중복으로 본다.
            if (await IsDuplicateKey(e.IdempotencyKey)) return new(e.IdempotencyKey, EventHandleOutcome.Duplicate);
            throw;
        }
        foreach (var a in after) await a();
        return new(e.IdempotencyKey, outcome, message);
    }

    /// <summary>레시피 인터록(10단계). 허용되면 트레이 셀의 FORMATION 을 시작, 거부되면 치명 알람.</summary>
    public async Task<StartPermitResponse> StartPermitAsync(StartPermitRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var equipment = await _db.Equipment.AsNoTracking().SingleOrDefaultAsync(x => x.Id == req.EquipmentId, ct)
                        ?? throw new NotFoundException("설비", req.EquipmentId);
        var (_, cells) = await _tracking.LoadTrayCells(req.TrayId, ct);
        var routing = await _db.Routings.AsNoTracking().SingleAsync(r => r.Code == cells[0].RoutingCode, ct);
        var step = routing.Steps.FirstOrDefault(s => s.OperationCode == cells[0].NextOperation) ?? routing.First;
        var recipe = req.RecipeCode is null ? null : await _db.Recipes.Include(r => r.Versions).AsNoTracking().SingleOrDefaultAsync(r => r.Code == req.RecipeCode, ct);
        var decision = RecipeInterlock.Evaluate(new InterlockRequest(equipment, step, cells[0].ItemCode, req.RecipeCode, req.RecipeVersion, req.Setpoints), recipe);
        var status = await _db.EquipmentStatuses.SingleOrDefaultAsync(s => s.EquipmentId == req.EquipmentId, ct);
        var after = new List<Func<Task>>();
        if (decision.Allowed)
        {
            await _tracking.StartOperationAsync(req.TrayId, step.OperationCode, req.EquipmentId, req.RecipeCode, decision.AppliedRecipeVersion, ct);
            status?.LoadRecipe(req.RecipeCode, decision.AppliedRecipeVersion);
        }
        else
        {
            var at = _clock.UtcNow;
            var alarm = await RaiseAlarm(req.EquipmentId, "INTERLOCK_REJECT", at, ct);
            if (alarm.ShouldNotify)
                after.Add(() => _notifier.AlarmRaised(alarm.Alarm.Id, req.EquipmentId, alarm.Alarm.Code, alarm.Alarm.Severity.ToString(), $"{alarm.Alarm.Description}: {decision.Summary}", at, ct));
            _db.AuditEntries.Add(new Mes.Domain.Security.AuditEntry(at, "system", "Interlock", req.EquipmentId, Mes.Domain.Security.AuditAction.Reject,
                null, Mes.Domain.Security.AuditDiff.Serialize(new { req.TrayId, req.RecipeCode, req.RecipeVersion, Violations = decision.Violations.Select(v => v.Message) }), decision.Summary));
        }
        await _db.SaveChangesAsync(ct);
        foreach (var a in after) await a();
        return new StartPermitResponse(decision.Allowed, decision.Violations.Select(v => $"{v.Code}: {v.Message}").ToList(), decision.AppliedRecipeVersion);
    }

    private async Task OnStateChanged(EquipmentEventDto e, EquipmentStatus status, List<Func<Task>> after, CancellationToken ct)
    {
        var state = (EquipmentState)(e.State ?? throw new DomainException("validation", "State 가 필요합니다."));
        if (!status.ChangeState(state, e.OccurredAt)) return;
        var open = await _db.DowntimeEvents.Where(d => d.EquipmentId == e.EquipmentId && d.EndedAt == null).ToListAsync(ct);
        var tracker = new DowntimeTracker(_downtimePolicy, _ids.NewId, open);
        var created = tracker.OnStateChanged(e.EquipmentId, state, e.OccurredAt);
        if (created is not null)
        {
            _db.DowntimeEvents.Add(created);
            after.Add(() => _notifier.DowntimeReasonRequested(created.Id, created.EquipmentId, created.DueAt, ct));
        }
        var since = status.Since;
        after.Add(() => _notifier.EquipmentStatusChanged(e.EquipmentId, state.ToString(), since, ct));
    }

    private async Task OnAlarmRaised(EquipmentEventDto e, EquipmentStatus status, List<Func<Task>> after, CancellationToken ct)
    {
        var code = e.AlarmCode ?? throw new DomainException("validation", "AlarmCode 가 필요합니다.");
        var r = await RaiseAlarm(e.EquipmentId, code, e.OccurredAt, ct);
        status.ActiveAlarmCount = await _db.Alarms.CountAsync(a => a.EquipmentId == e.EquipmentId && (a.State == AlarmState.Active || a.State == AlarmState.Acknowledged), ct)
                                  + (r.Outcome is AlarmOutcome.New or AlarmOutcome.Grouped or AlarmOutcome.InfoOnly ? 1 : 0);
        if (r.ShouldNotify)
            after.Add(() => _notifier.AlarmRaised(r.Alarm.Id, e.EquipmentId, r.Alarm.Code, r.Alarm.Severity.ToString(), r.Alarm.Description, e.OccurredAt, ct));
    }

    private async Task<AlarmRaiseResult> RaiseAlarm(string equipmentId, string code, DateTimeOffset at, CancellationToken ct)
    {
        var defs = await _db.AlarmDefinitions.AsNoTracking().ToListAsync(ct);
        var recent = at.AddMinutes(-10);
        var existing = await _db.Alarms.Where(a => a.EquipmentId == equipmentId &&
            (a.State == AlarmState.Active || a.State == AlarmState.Acknowledged || (a.State == AlarmState.Cleared && a.ClearedAt >= recent))).ToListAsync(ct);
        var mgr = new AlarmManager(defs, AlarmPolicy.Default, _ids.NewId, existing);
        var r = mgr.Raise(equipmentId, code, at);
        if (r.Outcome is AlarmOutcome.New or AlarmOutcome.Grouped or AlarmOutcome.InfoOnly)
            _db.Alarms.Add(r.Alarm);
        return r;
    }

    private async Task OnAlarmCleared(EquipmentEventDto e, EquipmentStatus status, CancellationToken ct)
    {
        var code = e.AlarmCode ?? throw new DomainException("validation", "AlarmCode 가 필요합니다.");
        var list = await _db.Alarms.Where(a => a.EquipmentId == e.EquipmentId && a.Code == code && (a.State == AlarmState.Active || a.State == AlarmState.Acknowledged)).ToListAsync(ct);
        new AlarmManager(Array.Empty<AlarmDefinition>(), AlarmPolicy.Default, () => Guid.Empty, list).Clear(e.EquipmentId, code, e.OccurredAt);
        status.ActiveAlarmCount = Math.Max(0, status.ActiveAlarmCount - list.Count);
    }

    private async Task<(EventHandleOutcome, string?)> OnTrayLoaded(EquipmentEventDto e, Mes.Domain.MasterData.Equipment equipment, CancellationToken ct)
    {
        var trayId = e.TrayId ?? throw new DomainException("validation", "TrayId 가 필요합니다.");
        if (equipment.Type == EquipmentType.Charger)
            return (EventHandleOutcome.Ignored, "충방전기는 StartPermit(인터록) 경로로 시작합니다.");
        var op = OperationFor(equipment.Type);
        if (op == OperationCodes.Grading) return (EventHandleOutcome.Processed, null); // 그레이딩은 완료 시 일괄
        await _tracking.StartOperationAsync(trayId, op, equipment.Id, null, null, ct);
        // 에이징 랙에 들어가기 전에 디개싱(외부 설비) 이력은 별도 수신 — 데모에서는 에이징 완료 시 자동 처리
        return (EventHandleOutcome.Processed, null);
    }

    private async Task OnCycleCompleted(EquipmentEventDto e, Mes.Domain.MasterData.Equipment equipment, EquipmentStatus status, List<Func<Task>> after, CancellationToken ct)
    {
        var trayId = e.TrayId ?? throw new DomainException("validation", "TrayId 가 필요합니다.");
        if (e.CycleCounter is { } cc) status.RecordCycle(cc, e.OccurredAt);
        var values = e.Cells?.ToDictionary(c => c.Slot, c => c.Values);
        int total, good;
        if (equipment.Type == EquipmentType.Grader)
        {
            var graded = await _tracking.GradeTrayAsync(trayId, equipment.Id, ct);
            total = graded.Count;
            good = graded.Count(g => g.Grade != "NG");
        }
        else
        {
            var op = OperationFor(equipment.Type);
            total = await _tracking.CompleteOperationAsync(trayId, op, values, ct);
            good = total;
            if (op == OperationCodes.Aging)
            {
                // 디개싱(조립동 공용 설비, 범위 밖)은 이력만: 에이징 직후 자동 시작·완료로 기록
                await _tracking.StartOperationAsync(trayId, OperationCodes.Degas, "DEG-EXT", null, null, ct);
                await _tracking.CompleteOperationAsync(trayId, OperationCodes.Degas, null, ct);
            }
        }
        _db.ProductionCounts.Add(new ProductionCountRecord { EventId = e.IdempotencyKey, EquipmentId = equipment.Id, At = e.OccurredAt, Total = 1, Good = good == total ? 1 : 0, TrayId = trayId });
        after.Add(() => _notifier.ProductionUpdated(equipment.Id, total, good, e.OccurredAt, ct));
    }

    private async Task OnMeasurement(EquipmentEventDto e, CancellationToken ct)
    {
        if (e.TrayId is null || e.Cells is null) return;
        var tray = await _db.Trays.Include(t => t.Loads).AsNoTracking().SingleOrDefaultAsync(t => t.Id == e.TrayId, ct);
        if (tray is null) return;
        var bySlot = tray.Current.ToDictionary(l => l.Slot, l => l.CellId);
        var ids = bySlot.Values.ToList();
        var summaries = await _db.CellMeasurements.Where(m => ids.Contains(m.CellId)).ToDictionaryAsync(m => m.CellId, ct);
        foreach (var c in e.Cells)
        {
            if (!bySlot.TryGetValue(c.Slot, out var cellId)) continue;
            if (!summaries.TryGetValue(cellId, out var s))
            {
                s = new CellMeasurementSummary { CellId = cellId };
                _db.CellMeasurements.Add(s);
                summaries[cellId] = s;
            }
            if (c.Values.TryGetValue("CapacityAh", out var cap)) s.CapacityAh = cap;
            if (c.Values.TryGetValue("Ocv0V", out var o0)) { s.Ocv0V = o0; s.FormationEndAt = e.OccurredAt; }
            if (c.Values.TryGetValue("Ocv1V", out var o1)) { s.Ocv1V = o1; s.OcvMeasuredAt = e.OccurredAt; }
            if (c.Values.TryGetValue("IrMilliOhm", out var ir)) s.IrMilliOhm = ir;
        }
    }

    private async Task<bool> IsDuplicateKey(string key)
    {
        foreach (var entry in ((DbContext)_db).ChangeTracker.Entries().ToList()) entry.State = EntityState.Detached;
        return await _db.ProcessedEquipmentEvents.AnyAsync(p => p.IdempotencyKey == key);
    }

    public static string OperationFor(EquipmentType t) => t switch
    {
        EquipmentType.Charger => OperationCodes.Formation,
        EquipmentType.AgingRack => OperationCodes.Aging,
        EquipmentType.OcvIr => OperationCodes.OcvIr,
        EquipmentType.Grader => OperationCodes.Grading,
        _ => OperationCodes.Degas,
    };
}
