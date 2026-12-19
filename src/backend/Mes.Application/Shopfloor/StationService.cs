using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Shopfloor;

/// <summary>
/// 현장 단말(30단계) 유스케이스: 설비 앞에서 트레이 투입·배출 스캔.
/// 공정 진행 규칙은 설비 이벤트 경로(EquipmentEventService)를 그대로 쓰고, 단말은 "사람이 확인한 사실"만 더한다.
/// - 충방전기: 투입 = 도착 등록만. 시작은 설비의 StartPermit(레시피 인터록) 한 경로로만(우회 금지).
/// - 에이징 랙: PLC 가 없는 설비 → 투입 = 공정 시작, 배출 = 공정 완료(단말이 유일한 신호).
/// - OCV·그레이더: 투입 = 시작/도착, 완료는 설비 측정·판정 이벤트. 배출은 완료 뒤에만.
/// 멱등: 단말 스캔 키 TERM:{ScanId} 를 설비 이벤트 멱등 키로 쓴다 → 네트워크 재시도해도 한 번만.
/// </summary>
public sealed class StationService : AppServiceBase
{
    public const string BufferLocation = "BUFFER";
    private readonly EquipmentEventService _events;

    public StationService(IMesDbContext db, IClock clock, ICurrentUser user, EquipmentEventService events) : base(db, clock, user) => _events = events;

    public async Task<StationDto> GetAsync(string equipmentId, CancellationToken ct = default)
    {
        var eq = await Equipment(equipmentId, ct);
        var op = EquipmentEventService.OperationFor(eq.Type);
        var status = await Db.EquipmentStatuses.AsNoTracking().SingleOrDefaultAsync(s => s.EquipmentId == equipmentId, ct);

        var trays = await Db.Trays.AsNoTracking().Include(t => t.Loads).Where(t => t.Location == equipmentId).ToListAsync(ct);
        var cellIds = trays.SelectMany(t => t.Current.Select(l => l.CellId)).ToList();
        var cells = (await Db.Cells.AsNoTracking().Where(c => cellIds.Contains(c.Id)).ToListAsync(ct)).ToDictionary(c => c.Id);
        var trayDtos = trays.Where(t => !t.IsEmpty).Select(t =>
            {
                var cs = t.Current.Select(l => cells[l.CellId]).ToList();
                return new StationTrayDto(t.Id, cs.Count, op, TrayStatus(cs, op), cs.Count(c => c.IsOnHold));
            })
            .OrderBy(t => t.TrayId, StringComparer.Ordinal).ToList();

        var alarms = (await Db.Alarms.AsNoTracking()
                .Where(a => a.EquipmentId == equipmentId && a.ParentId == null &&
                            (a.State == AlarmState.Active || a.State == AlarmState.Acknowledged || (a.State == AlarmState.Cleared && a.AcknowledgedBy == null)))
                .ToListAsync(ct))
            .OrderBy(a => a.Severity).ThenByDescending(a => a.RaisedAt)
            .Select(a => new StationAlarmDto(a.Id, a.Code, a.Severity.ToString(), a.Description, a.State.ToString(), a.RaisedAt, a.Count, a.AcknowledgedBy is not null))
            .ToList();

        var downtime = (await Db.DowntimeEvents.AsNoTracking().Where(d => d.EquipmentId == equipmentId && d.ReasonCode == null && !d.IsMicroStop).ToListAsync(ct))
            .OrderBy(d => d.StartedAt)
            .Select(d => new StationDowntimeDto(d.Id, d.Cause.ToString(), d.StartedAt, d.EndedAt, Math.Round(d.Duration(Now).TotalMinutes, 1), d.DueAt, d.IsOverdue(Now)))
            .ToList();

        // 단말 버튼은 '현장에서 고를 수 있는' 사유만: 비계획·분류됨(미분류 코드는 자동 부여용)
        var reasons = (await Db.ReasonCodes.AsNoTracking().Where(r => r.IsActive && r.Category == ReasonCategory.Downtime && !r.IsPlanned && !r.IsUnclassified).ToListAsync(ct))
            .OrderBy(r => r.Code, StringComparer.Ordinal).Select(r => new StationReasonDto(r.Code, r.GroupCode, r.Name)).ToList();

        return new StationDto(eq.Id, eq.Name, eq.Type.ToString(), op, (status?.State ?? EquipmentState.Idle).ToString(), status?.Since,
            trayDtos, alarms, downtime, reasons, Now);
    }

    public async Task<StationTrackResult> TrackInAsync(string equipmentId, StationScanRequest req, CancellationToken ct = default)
    {
        User.Ensure(Permission.ScanTray);
        var (eq, op, tray, cells) = await Load(equipmentId, req, ct);
        var alive = cells.Where(c => c.Status != CellStatus.Scrapped && c.Status != CellStatus.Finished && c.Status != CellStatus.Shipped).ToList();
        if (alive.Count == 0)
            throw new DomainException("tray_finished", $"트레이 {tray.Id} 의 셀은 모두 공정을 마쳤습니다.");

        // 이미 이 설비에서 진행 중: 이중 스캔은 오류가 아니라 '이미 투입됨'
        if (tray.Location == eq.Id && alive.Any(c => c.Status == CellStatus.InProcess && c.NextOperation == op))
            return new(tray.Id, op, StationOutcomes.Already, alive.Count, $"이미 {eq.Name} 에 투입된 트레이입니다.");

        var waiting = alive.Where(c => c.Status == CellStatus.Waiting).ToList();
        var next = waiting.Select(c => c.NextOperation).Distinct().ToList();
        if (next.Count == 0)
            throw new DomainException("tray_in_process", $"트레이 {tray.Id} 는 {tray.Location} 에서 공정 진행 중입니다.");
        if (next.Count > 1 || next[0] != op)
            throw new DomainException("station_wrong_operation", $"트레이 {tray.Id} 의 다음 공정은 {string.Join(",", next)} 입니다. 이 설비({op})에 넣을 수 없습니다.");
        var held = waiting.Count(c => c.IsOnHold);
        if (held > 0)
            throw new DomainException("tray_on_hold", $"트레이 {tray.Id} 에 보류 셀 {held}개가 있습니다. 품질 확인 후 투입하세요.");

        switch (eq.Type)
        {
            case EquipmentType.AgingRack:
            case EquipmentType.OcvIr:
                await _events.HandleAsync(Event(req, eq.Id, EquipmentEventType.TrayLoaded, tray.Id), ct);
                return new(tray.Id, op, StationOutcomes.Started, waiting.Count, $"{eq.Name} 투입 완료 · {op} 시작");
            default: // 충방전기(인터록 경로로 시작), 그레이더(판정 시 일괄)
                tray.MoveTo(eq.Id);
                await Db.SaveChangesAsync(ct);
                var msg = eq.Type == EquipmentType.Charger ? "도착 등록 · 설비 시작 시 레시피 인터록을 확인합니다" : "도착 등록 · 판정을 기다립니다";
                return new(tray.Id, op, StationOutcomes.Arrived, waiting.Count, $"{eq.Name} {msg}");
        }
    }

    public async Task<StationTrackResult> TrackOutAsync(string equipmentId, StationScanRequest req, CancellationToken ct = default)
    {
        User.Ensure(Permission.ScanTray);
        var (eq, op, tray, cells) = await Load(equipmentId, req, ct);
        if (tray.Location != eq.Id)
            throw new DomainException("tray_not_here", $"트레이 {tray.Id} 는 {tray.Location ?? "미배치"} 에 있습니다. {eq.Name} 에서 배출할 수 없습니다.");

        var inProcess = cells.Where(c => c.Status == CellStatus.InProcess && c.NextOperation == op).ToList();
        var notGraded = eq.Type == EquipmentType.Grader && cells.Any(c => c.Status == CellStatus.Waiting && c.NextOperation == OperationCodes.Grading);
        if (inProcess.Count > 0 && eq.Type == EquipmentType.AgingRack)
        {
            // 에이징 랙은 PLC 가 없다: 배출 스캔 = 에이징 완료(같은 처리 경로, 단말 키로 멱등)
            await _events.HandleAsync(Event(req, eq.Id, EquipmentEventType.CycleCompleted, tray.Id), ct);
            await Release(tray.Id, ct);
            return new(tray.Id, op, StationOutcomes.Completed, inProcess.Count, $"{eq.Name} 배출 · {op} 완료");
        }
        if (inProcess.Count > 0 || notGraded)
            throw new DomainException("tray_in_process", $"트레이 {tray.Id} 는 아직 {op} 진행 중입니다. 설비 완료 후 배출하세요.");

        tray.MoveTo(BufferLocation);
        await Db.SaveChangesAsync(ct);
        return new(tray.Id, op, StationOutcomes.Released, cells.Count, $"{eq.Name} 배출 완료 → {BufferLocation}");
    }

    private async Task Release(string trayId, CancellationToken ct)
    {
        var t = await Db.Trays.SingleAsync(x => x.Id == trayId, ct);
        t.MoveTo(BufferLocation);
        await Db.SaveChangesAsync(ct);
    }

    private EquipmentEventDto Event(StationScanRequest req, string eq, EquipmentEventType type, string trayId) =>
        new($"TERM:{req.ScanId}", eq, type, Now, Now, 0, TrayId: trayId);

    private async Task<(Equipment Eq, string Op, Tray Tray, List<Cell> Cells)> Load(string equipmentId, StationScanRequest req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        Guard.NotBlank(req.ScanId, "ScanId");
        var eq = await Equipment(equipmentId, ct);
        if (eq.Type == EquipmentType.External)
            throw new DomainException("station_not_supported", $"{eq.Name} 은(는) 단말 대상 설비가 아닙니다.");
        var trayId = Guard.NotBlank(req.TrayId, "트레이").Trim().ToUpperInvariant();
        var tray = await Db.Trays.Include(t => t.Loads).SingleOrDefaultAsync(t => t.Id == trayId, ct) ?? throw new NotFoundException("트레이", trayId);
        var ids = tray.Current.Select(l => l.CellId).ToList();
        if (ids.Count == 0) throw new DomainException("tray_empty", $"트레이 {trayId} 는 비어 있습니다.");
        var cells = await Db.Cells.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        return (eq, EquipmentEventService.OperationFor(eq.Type), tray, cells);
    }

    private async Task<Equipment> Equipment(string id, CancellationToken ct) =>
        await Db.Equipment.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("설비", id);

    private static string TrayStatus(IReadOnlyList<Cell> cs, string op) =>
        cs.Any(c => c.Status == CellStatus.InProcess && c.NextOperation == op) ? "IN_PROCESS"
        : cs.Any(c => c.Status == CellStatus.Waiting && c.NextOperation == op) ? "WAITING"
        : "DONE";
}
