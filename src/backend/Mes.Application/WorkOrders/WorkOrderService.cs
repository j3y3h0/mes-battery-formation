using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Application.Integration;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Security;
using Mes.Domain.WorkOrders;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.WorkOrders;

public sealed record WorkOrderDto(string No, string Source, string? ErpOrderNo, string? ParentNo, string ItemCode, string LineCode,
    int PlannedQty, int GoodQty, int DefectQty, DateOnly DueDate, string Status, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, IReadOnlyList<string> AllowedActions);

/// <summary>작업지시 유스케이스(8단계).</summary>
public sealed class WorkOrderService : AppServiceBase
{
    private readonly IIdGenerator _ids;

    public WorkOrderService(IMesDbContext db, IClock clock, ICurrentUser user, IIdGenerator ids) : base(db, clock, user) => _ids = ids;

    /// <summary>ERP 지시 수신. 같은 ERP 오더 번호는 한 번만 생성(멱등). 취소 상태면 MES 지시를 취소.</summary>
    public async Task<WorkOrderDto> ReceiveFromErpAsync(ErpWorkOrderDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var no = $"WO-{dto.ErpOrderNo}";
        var existing = await Db.WorkOrders.SingleOrDefaultAsync(w => w.No == no, ct);
        if (existing is not null)
        {
            if (dto.Status == "CANCELLED" && existing.Can(WorkOrderAction.Cancel))
            {
                existing.Cancel(Now, requestedByErp: true);
                Audit("WorkOrder", no, AuditAction.StatusChange, null, new { Status = "Cancelled" }, "ERP 취소");
                await Db.SaveChangesAsync(ct);
            }
            return ToDto(existing);
        }
        var routing = (await Db.Items.SingleOrDefaultAsync(i => i.Code == dto.ItemCode, ct))?.RoutingCode
                      ?? throw new NotFoundException("품목", dto.ItemCode);
        var wo = WorkOrder.FromErp(no, dto.ErpOrderNo, dto.ItemCode, routing, dto.LineCode, dto.Quantity, dto.DueDate, Now);
        if (dto.Status == "CANCELLED") wo.Cancel(Now, requestedByErp: true);
        Db.WorkOrders.Add(wo);
        Audit("WorkOrder", no, AuditAction.Create, null, new { dto.ErpOrderNo, dto.ItemCode, dto.Quantity, Source = "Erp" });
        await Db.SaveChangesAsync(ct);
        return ToDto(wo);
    }

    public async Task<PagedResult<WorkOrderDto>> ListAsync(string? status, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        var q = Db.WorkOrders.AsNoTracking();
        if (Enum.TryParse<WorkOrderStatus>(status, true, out var s)) q = q.Where(w => w.Status == s);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(w => w.No).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new(items.Select(ToDto).ToList(), total, page, pageSize);
    }

    public async Task<WorkOrderDto> GetAsync(string no, CancellationToken ct = default) => ToDto(await Load(no, ct));

    public Task<WorkOrderDto> ReleaseAsync(string no, CancellationToken ct = default) => Transition(no, WorkOrderAction.Release, w => w.Release(Now), ct);
    public Task<WorkOrderDto> StartAsync(string no, CancellationToken ct = default) => Transition(no, WorkOrderAction.Start, w => w.Start(Now), ct);
    public Task<WorkOrderDto> ReopenAsync(string no, CancellationToken ct = default) => Transition(no, WorkOrderAction.Reopen, w => w.Reopen(Now), ct);

    /// <summary>완료 → ERP 실적 보고 아웃박스. 실제 보고 성공 후 마감(Close)은 아웃박스 디스패처가 한다.</summary>
    public Task<WorkOrderDto> CompleteAsync(string no, CancellationToken ct = default) => Transition(no, WorkOrderAction.Complete, w =>
    {
        w.Complete(Now);
        EnqueueProductionReport(w);
    }, ct);

    public Task<WorkOrderDto> CloseAsync(string no, CancellationToken ct = default) =>
        Transition(no, WorkOrderAction.Close, w => w.Close(Now), ct, Permission.CloseWorkOrder);

    public Task<WorkOrderDto> CancelAsync(string no, CancellationToken ct = default) => Transition(no, WorkOrderAction.Cancel, w => w.Cancel(Now), ct);

    public async Task<WorkOrderDto> SplitAsync(string no, int qty, CancellationToken ct = default)
    {
        User.Ensure(Permission.ManageWorkOrder);
        var w = await Load(no, ct);
        var n = await Db.WorkOrders.CountAsync(x => x.ParentNo == no, ct) + 1;
        var child = w.Split($"{no}-S{n}", qty, Now);
        Db.WorkOrders.Add(child);
        Audit("WorkOrder", no, AuditAction.Update, new { PlannedQty = w.PlannedQty + qty }, new { w.PlannedQty, Child = child.No, ChildQty = qty });
        await Db.SaveChangesAsync(ct);
        return ToDto(child);
    }

    /// <summary>실적 수정(AS-11: 전·후 값과 사유를 감사 로그로).</summary>
    public async Task<WorkOrderDto> CorrectOutputAsync(string no, int good, int defect, string reason, CancellationToken ct = default)
    {
        User.Ensure(Permission.CorrectProductionResult);
        Guard.NotBlank(reason, "수정 사유");
        var w = await Load(no, ct);
        var (g0, d0) = w.CorrectOutput(good, defect);
        Audit("WorkOrder", no, AuditAction.Correct, new { GoodQty = g0, DefectQty = d0 }, new { GoodQty = good, DefectQty = defect }, reason);
        await Db.SaveChangesAsync(ct);
        return ToDto(w);
    }

    internal void EnqueueProductionReport(WorkOrder w)
    {
        if (w.ErpOrderNo is null) return;
        // 완료 시각까지 키에 넣는다: 재개 → 같은 수량으로 재완료해도 새 보고가 나가야 디스패처가 마감할 수 있다(27단계에서 발견)
        var key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"PRD:{w.No}:{w.GoodQty}:{w.DefectQty}:{Now.UtcTicks}");
        OutboxWriter.Enqueue(Db, _ids, OutboxTypes.ProductionReport, key,
            new ErpProductionReportDto(key, w.ErpOrderNo, w.No, w.ItemCode, w.GoodQty, w.DefectQty, new Dictionary<string, int>(), Now), Now);
    }

    private async Task<WorkOrderDto> Transition(string no, WorkOrderAction action, Action<WorkOrder> apply, CancellationToken ct, Permission perm = Permission.ManageWorkOrder)
    {
        User.Ensure(perm);
        var w = await Load(no, ct);
        var from = w.Status;
        apply(w);
        Audit("WorkOrder", no, AuditAction.StatusChange, new { Status = from.ToString() }, new { Status = w.Status.ToString() }, action.ToString());
        await Db.SaveChangesAsync(ct);
        return ToDto(w);
    }

    private async Task<WorkOrder> Load(string no, CancellationToken ct) =>
        await Db.WorkOrders.SingleOrDefaultAsync(w => w.No == no, ct) ?? throw new NotFoundException("작업지시", no);

    public static WorkOrderDto ToDto(WorkOrder w) => new(w.No, w.Source.ToString(), w.ErpOrderNo, w.ParentNo, w.ItemCode, w.LineCode,
        w.PlannedQty, w.GoodQty, w.DefectQty, w.DueDate, w.Status.ToString(), w.CreatedAt, w.StartedAt, w.CompletedAt,
        Enum.GetValues<WorkOrderAction>().Where(w.Can).Select(a => a.ToString()).ToList());
}
