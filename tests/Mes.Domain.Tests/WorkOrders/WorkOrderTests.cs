using Mes.Domain.Common;
using Mes.Domain.WorkOrders;

namespace Mes.Domain.Tests.WorkOrders;

public class WorkOrderTransitionTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>기대 전이 표(문서와 동일). 이 외 모든 조합은 거부되어야 한다.</summary>
    private static readonly Dictionary<(WorkOrderStatus, WorkOrderAction), WorkOrderStatus> Expected = new()
    {
        [(WorkOrderStatus.Planned, WorkOrderAction.Release)] = WorkOrderStatus.Released,
        [(WorkOrderStatus.Planned, WorkOrderAction.Cancel)] = WorkOrderStatus.Cancelled,
        [(WorkOrderStatus.Released, WorkOrderAction.Start)] = WorkOrderStatus.InProgress,
        [(WorkOrderStatus.Released, WorkOrderAction.Cancel)] = WorkOrderStatus.Cancelled,
        [(WorkOrderStatus.InProgress, WorkOrderAction.Complete)] = WorkOrderStatus.Completed,
        [(WorkOrderStatus.Completed, WorkOrderAction.Reopen)] = WorkOrderStatus.InProgress,
        [(WorkOrderStatus.Completed, WorkOrderAction.Close)] = WorkOrderStatus.Closed,
    };

    public static TheoryData<WorkOrderStatus, WorkOrderAction> AllCombinations()
    {
        var d = new TheoryData<WorkOrderStatus, WorkOrderAction>();
        foreach (var s in Enum.GetValues<WorkOrderStatus>())
        foreach (var a in Enum.GetValues<WorkOrderAction>())
            d.Add(s, a);
        return d;
    }

    [Theory]
    [MemberData(nameof(AllCombinations))]
    public void 전이표_전체_조합(WorkOrderStatus from, WorkOrderAction action)
    {
        var wo = BuildIn(from);
        var act = () => Do(wo, action);
        if (Expected.TryGetValue((from, action), out var to))
        {
            act();
            Assert.Equal(to, wo.Status);
            Assert.IsType<WorkOrderStatusChanged>(wo.DomainEvents.OfType<WorkOrderStatusChanged>().Last());
        }
        else
        {
            var ex = Assert.Throws<DomainException>(act);
            Assert.Equal("wo_invalid_transition", ex.Code);
            Assert.Equal(from, wo.Status);
        }
    }

    [Fact]
    public void 코드의_전이표와_기대_전이표가_같다() =>
        Assert.Equal(Expected.OrderBy(k => k.Key.ToString()), WorkOrderTransitions.Table.OrderBy(k => k.Key.ToString()));

    [Fact]
    public void ERP_지시는_MES_단독_취소_불가_ERP_요청이면_가능()
    {
        var wo = WorkOrder.FromErp("WO-1", "PO-1", "CELL-P55", "RT-FORM-STD", "F1", 3200, new DateOnly(2026, 12, 1), T);
        Assert.Equal("wo_erp_cancel", Assert.Throws<DomainException>(() => wo.Cancel(T)).Code);
        wo.Cancel(T, requestedByErp: true);
        Assert.Equal(WorkOrderStatus.Cancelled, wo.Status);
    }

    [Fact]
    public void 분할은_계획수량을_보존하고_ERP번호를_물려준다()
    {
        var wo = WorkOrder.FromErp("WO-1", "PO-1", "CELL-P55", "RT-FORM-STD", "F1", 3200, new DateOnly(2026, 12, 1), T);
        wo.Release(T);
        var child = wo.Split("WO-1-N", 1600, T);
        Assert.Equal(1600, wo.PlannedQty);
        Assert.Equal(1600, child.PlannedQty);
        Assert.Equal(WorkOrderSource.Split, child.Source);
        Assert.Equal("PO-1", child.ErpOrderNo);
        Assert.Equal("WO-1", child.ParentNo);
        Assert.Equal(WorkOrderStatus.Released, child.Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3200)]
    [InlineData(5000)]
    public void 분할_수량은_1이상_계획수량_미만(int qty)
    {
        var wo = WorkOrder.CreateInternal("WO-2", "CELL-P55", "RT-FORM-STD", "F1", 3200, new DateOnly(2026, 12, 1), T);
        Assert.Throws<DomainException>(() => wo.Split("WO-2-A", qty, T));
    }

    [Fact]
    public void 진행_이후에는_분할_불가()
    {
        var wo = BuildIn(WorkOrderStatus.InProgress);
        Assert.Equal("wo_split_state", Assert.Throws<DomainException>(() => wo.Split("X", 10, T)).Code);
    }

    [Fact]
    public void 실적은_진행중에만_그리고_완료시_이벤트에_수량이_실린다()
    {
        var wo = BuildIn(WorkOrderStatus.Released);
        Assert.Equal("wo_not_in_progress", Assert.Throws<DomainException>(() => wo.RecordOutput(1, 0)).Code);
        wo.Start(T);
        wo.RecordOutput(90, 2);
        Assert.Equal(8, wo.RemainingQty);
        Assert.Throws<DomainException>(() => wo.RecordOutput(-1, 0));
        wo.Complete(T.AddHours(24));
        var e = wo.DomainEvents.OfType<WorkOrderCompleted>().Single();
        Assert.Equal((90, 2), (e.GoodQty, e.DefectQty));
        Assert.Equal(T, wo.StartedAt);
        wo.Reopen(T);
        Assert.Null(wo.CompletedAt);
    }

    private static WorkOrder BuildIn(WorkOrderStatus s)
    {
        var wo = WorkOrder.CreateInternal("WO-T", "CELL-P55", "RT-FORM-STD", "F1", 100, new DateOnly(2026, 12, 1), T);
        switch (s)
        {
            case WorkOrderStatus.Planned: break;
            case WorkOrderStatus.Released: wo.Release(T); break;
            case WorkOrderStatus.InProgress: wo.Release(T); wo.Start(T); break;
            case WorkOrderStatus.Completed: wo.Release(T); wo.Start(T); wo.Complete(T); break;
            case WorkOrderStatus.Closed: wo.Release(T); wo.Start(T); wo.Complete(T); wo.Close(T); break;
            case WorkOrderStatus.Cancelled: wo.Cancel(T); break;
        }
        return wo;
    }

    private static void Do(WorkOrder wo, WorkOrderAction a)
    {
        switch (a)
        {
            case WorkOrderAction.Release: wo.Release(T); break;
            case WorkOrderAction.Start: wo.Start(T); break;
            case WorkOrderAction.Complete: wo.Complete(T); break;
            case WorkOrderAction.Reopen: wo.Reopen(T); break;
            case WorkOrderAction.Close: wo.Close(T); break;
            case WorkOrderAction.Cancel: wo.Cancel(T); break;
        }
    }
}
