using Mes.Domain.Common;

namespace Mes.Domain.WorkOrders;

public enum WorkOrderStatus
{
    Planned = 1,     // 계획
    Released = 2,    // 확정
    InProgress = 3,  // 진행
    Completed = 4,   // 완료
    Closed = 5,      // 마감 (ERP 실적 보고 완료)
    Cancelled = 6,   // 취소
}

public enum WorkOrderAction
{
    Release,
    Start,
    Complete,
    Reopen,
    Close,
    Cancel,
}

/// <summary>ERP 에서 받은 지시 / MES 내부 생성 / 분할로 생긴 지시.</summary>
public enum WorkOrderSource
{
    Erp = 1,
    Internal = 2,
    Split = 3,
}

/// <summary>
/// 작업지시 상태 전이 표. 표에 없는 (상태, 동작) 조합은 모두 거부한다.
/// 표를 데이터로 두어 테스트(전 조합 Theory)와 문서(docs/DOMAIN.md)에서 같은 정의를 쓴다.
/// </summary>
public static class WorkOrderTransitions
{
    public static readonly IReadOnlyDictionary<(WorkOrderStatus From, WorkOrderAction Action), WorkOrderStatus> Table =
        new Dictionary<(WorkOrderStatus, WorkOrderAction), WorkOrderStatus>
        {
            [(WorkOrderStatus.Planned, WorkOrderAction.Release)] = WorkOrderStatus.Released,
            [(WorkOrderStatus.Planned, WorkOrderAction.Cancel)] = WorkOrderStatus.Cancelled,
            [(WorkOrderStatus.Released, WorkOrderAction.Start)] = WorkOrderStatus.InProgress,
            [(WorkOrderStatus.Released, WorkOrderAction.Cancel)] = WorkOrderStatus.Cancelled,
            [(WorkOrderStatus.InProgress, WorkOrderAction.Complete)] = WorkOrderStatus.Completed,
            [(WorkOrderStatus.Completed, WorkOrderAction.Reopen)] = WorkOrderStatus.InProgress,
            [(WorkOrderStatus.Completed, WorkOrderAction.Close)] = WorkOrderStatus.Closed,
        };

    public static bool TryNext(WorkOrderStatus from, WorkOrderAction action, out WorkOrderStatus to) =>
        Table.TryGetValue((from, action), out to);
}

public sealed record WorkOrderStatusChanged(string WorkOrderNo, WorkOrderStatus From, WorkOrderStatus To, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record WorkOrderCompleted(string WorkOrderNo, string? ErpOrderNo, string ItemCode, int GoodQty, int DefectQty, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// 작업지시 애그리거트.
///  - 상태 전이는 <see cref="WorkOrderTransitions"/> 표로만.
///  - ERP 지시는 MES 단독 취소 불가(ERP 취소 메시지로만).
///  - 분할은 계획/확정 상태에서만, 남은 수량 범위 안에서. 분할 후 부모+자식 계획수량 합은 보존.
///  - 실적 등록은 진행 상태에서만.
/// </summary>
public sealed class WorkOrder : AggregateRoot
{
    private WorkOrder() { No = ItemCode = RoutingCode = LineCode = ""; }

    private WorkOrder(string no, WorkOrderSource source, string? erpOrderNo, string? parentNo, string itemCode,
        string routingCode, string lineCode, int plannedQty, DateOnly dueDate, DateTimeOffset createdAt)
    {
        No = Guard.NotBlank(no, "작업지시 번호");
        Source = source;
        ErpOrderNo = erpOrderNo;
        ParentNo = parentNo;
        ItemCode = Guard.NotBlank(itemCode, "품목");
        RoutingCode = Guard.NotBlank(routingCode, "라우팅");
        LineCode = Guard.NotBlank(lineCode, "라인");
        PlannedQty = Guard.Positive(plannedQty, "계획수량");
        DueDate = dueDate;
        CreatedAt = createdAt;
        Status = WorkOrderStatus.Planned;
    }

    public string No { get; private set; }
    public WorkOrderSource Source { get; private set; }
    public string? ErpOrderNo { get; private set; }
    public string? ParentNo { get; private set; }
    public string ItemCode { get; private set; }
    public string RoutingCode { get; private set; }
    public string LineCode { get; private set; }
    public int PlannedQty { get; private set; }
    public int GoodQty { get; private set; }
    public int DefectQty { get; private set; }
    public DateOnly DueDate { get; private set; }
    public WorkOrderStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public byte[]? RowVersion { get; private set; }

    public int RemainingQty => Math.Max(0, PlannedQty - GoodQty - DefectQty);

    public static WorkOrder FromErp(string no, string erpOrderNo, string itemCode, string routingCode, string lineCode, int qty, DateOnly due, DateTimeOffset at) =>
        new(no, WorkOrderSource.Erp, Guard.NotBlank(erpOrderNo, "ERP 오더 번호"), null, itemCode, routingCode, lineCode, qty, due, at);

    public static WorkOrder CreateInternal(string no, string itemCode, string routingCode, string lineCode, int qty, DateOnly due, DateTimeOffset at) =>
        new(no, WorkOrderSource.Internal, null, null, itemCode, routingCode, lineCode, qty, due, at);

    public bool Can(WorkOrderAction action) => WorkOrderTransitions.TryNext(Status, action, out _);

    public void Release(DateTimeOffset at) => Apply(WorkOrderAction.Release, at);

    public void Start(DateTimeOffset at)
    {
        Apply(WorkOrderAction.Start, at);
        StartedAt ??= at;
    }

    public void Complete(DateTimeOffset at)
    {
        Apply(WorkOrderAction.Complete, at);
        CompletedAt = at;
        Raise(new WorkOrderCompleted(No, ErpOrderNo, ItemCode, GoodQty, DefectQty, at));
    }

    public void Reopen(DateTimeOffset at)
    {
        Apply(WorkOrderAction.Reopen, at);
        CompletedAt = null;
    }

    public void Close(DateTimeOffset at) => Apply(WorkOrderAction.Close, at);

    public void Cancel(DateTimeOffset at, bool requestedByErp = false)
    {
        if (Source == WorkOrderSource.Erp && !requestedByErp)
            throw new DomainException("wo_erp_cancel", $"ERP 지시 {No} 는 ERP 취소 요청으로만 취소할 수 있습니다.");
        Apply(WorkOrderAction.Cancel, at);
    }

    /// <summary>지시 분할(예: 교대별). 새 지시는 Source=Split, ERP 오더 번호를 물려받는다.</summary>
    public WorkOrder Split(string childNo, int qty, DateTimeOffset at)
    {
        if (Status is not (WorkOrderStatus.Planned or WorkOrderStatus.Released))
            throw new DomainException("wo_split_state", $"{Status} 상태의 지시는 분할할 수 없습니다.");
        Guard.Positive(qty, "분할 수량");
        if (qty >= PlannedQty)
            throw new DomainException("wo_split_qty", $"분할 수량({qty})은 계획수량({PlannedQty})보다 작아야 합니다.");
        PlannedQty -= qty;
        var child = new WorkOrder(childNo, WorkOrderSource.Split, ErpOrderNo, No, ItemCode, RoutingCode, LineCode, qty, DueDate, at);
        if (Status == WorkOrderStatus.Released) child.Status = WorkOrderStatus.Released;
        return child;
    }

    public void RecordOutput(int good, int defect)
    {
        if (Status != WorkOrderStatus.InProgress)
            throw new DomainException("wo_not_in_progress", $"진행 중이 아닌 지시({Status})에는 실적을 등록할 수 없습니다.");
        Guard.NotNegative(good, "양품");
        Guard.NotNegative(defect, "불량");
        GoodQty += good;
        DefectQty += defect;
    }

    /// <summary>실적 수정(반장 권한, 감사 로그 필수). 마감 후에는 불가 — ERP 에 이미 보고됨.</summary>
    public (int Good, int Defect) CorrectOutput(int good, int defect)
    {
        if (Status is not (WorkOrderStatus.InProgress or WorkOrderStatus.Completed))
            throw new DomainException("wo_correct_state", $"{Status} 상태에서는 실적을 수정할 수 없습니다.");
        Guard.NotNegative(good, "양품");
        Guard.NotNegative(defect, "불량");
        var before = (GoodQty, DefectQty);
        GoodQty = good;
        DefectQty = defect;
        return before;
    }

    private void Apply(WorkOrderAction action, DateTimeOffset at)
    {
        if (!WorkOrderTransitions.TryNext(Status, action, out var to))
            throw new DomainException("wo_invalid_transition", $"작업지시 {No}: {Status} 상태에서 {action} 할 수 없습니다.");
        var from = Status;
        Status = to;
        Raise(new WorkOrderStatusChanged(No, from, to, at));
    }
}
