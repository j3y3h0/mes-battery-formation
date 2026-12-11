using Mes.Application.Integration;
using Mes.Application.Tests;
using Mes.Application.WorkOrders;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Erp.Mock;
using Mes.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Mes.Erp.Tests;

/// <summary>26단계: 가상 ERP 업무 규칙(IF-01~04) + MES HttpErpClient 상태 코드 해석 + 작업지시 동기화.</summary>
public class ErpMockTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly ErpHarness _h = new(new ManualClock(T0));
    public void Dispose() => _h.Dispose();

    private static ErpProductionReportDto Report(string id, string order, int good, int ng, DateTimeOffset at) =>
        new(id, order, "WO-" + order, "CELL-P55", good, ng, new Dictionary<string, int>(), at);

    private static ErpInventoryMovementDto Move(string id, string type, int qty, string from, string to) =>
        new(id, type, "CELL-P55", qty, from, to, T0, "PO-1");

    [Fact]
    public async Task 실적은_MessageId로_멱등이고_오래된_스냅샷은_STALE로_무시한다()
    {
        _h.Erp.CreateOrder("PO-1", "CELL-P55", 3200, new DateOnly(2026, 12, 3));
        Assert.Equal("ACCEPTED", (await _h.Client.SendProductionReportAsync(Report("P1", "PO-1", 100, 2, T0.AddHours(2)))).Status);
        Assert.Equal("DUPLICATE", (await _h.Client.SendProductionReportAsync(Report("P1", "PO-1", 100, 2, T0.AddHours(2)))).Status);
        Assert.Equal("STALE", (await _h.Client.SendProductionReportAsync(Report("P0", "PO-1", 50, 1, T0.AddHours(1)))).Status); // 순서 뒤바뀜
        Assert.Equal(100, _h.Erp.GetProduction("PO-1")!.GoodQty);

        var rejected = await _h.Client.SendProductionReportAsync(Report("P9", "PO-404", 1, 0, T0));
        Assert.Equal(("REJECTED", "UNKNOWN_ORDER"), (rejected.Status, rejected.ErrorCode));
    }

    [Fact]
    public async Task 재고이동은_저장위치를_매핑하고_ERP재고가_음수가_되면_거절한다()
    {
        Assert.Equal("ACCEPTED", (await _h.Client.SendInventoryMovementAsync(Move("M1", "Receive", 32, "OUTSIDE", "F1-IN"))).Status);
        Assert.Equal("ACCEPTED", (await _h.Client.SendInventoryMovementAsync(Move("M2", "Issue", 32, "F1-IN", "F1-WIP"))).Status);
        var neg = await _h.Client.SendInventoryMovementAsync(Move("M3", "ProductionReceipt", 40, "F1-WIP", "FG-A"));
        Assert.Equal(("REJECTED", "NEGATIVE_STOCK"), (neg.Status, neg.ErrorCode));
        var loc = await _h.Client.SendInventoryMovementAsync(Move("M4", "ProductionReceipt", 1, "F1-WIP", "FG-Z"));
        Assert.Equal("UNKNOWN_LOCATION", loc.ErrorCode);
        Assert.Equal("DUPLICATE", (await _h.Client.SendInventoryMovementAsync(Move("M1", "Receive", 32, "OUTSIDE", "F1-IN"))).Status);
        var stock = await _h.Client.GetStockAsync("CELL-P55");
        Assert.Equal(new[] { new ErpStockDto("CELL-P55", "F1-WIP", 32) }, stock);
    }

    [Fact]
    public async Task 일시장애는_ErpUnavailableException으로_업무거절은_REJECTED_응답으로_구분된다()
    {
        _h.Erp.SetFaults(new ErpFaults { FailNext = 1 });
        await Assert.ThrowsAsync<ErpUnavailableException>(() => _h.Client.SendInventoryMovementAsync(Move("M1", "Receive", 1, "OUTSIDE", "F1-IN")));
        Assert.Equal("ACCEPTED", (await _h.Client.SendInventoryMovementAsync(Move("M1", "Receive", 1, "OUTSIDE", "F1-IN"))).Status); // 같은 메시지 재시도 성공
        _h.Erp.SetFaults(new ErpFaults { Down = true });
        await Assert.ThrowsAsync<ErpUnavailableException>(() => _h.Client.GetWorkOrdersAsync(0));
        _h.Erp.SetFaults(new ErpFaults { RejectNextMovements = 1 });
        Assert.Equal("MASTER_MISSING", (await _h.Client.SendInventoryMovementAsync(Move("M2", "Issue", 1, "F1-IN", "F1-WIP"))).ErrorCode);
    }

    [Fact]
    public async Task 실적이_있는_오더는_ERP에서도_취소할_수_없다()
    {
        _h.Erp.CreateOrder("PO-1", "CELL-P55", 10, new DateOnly(2026, 12, 3));
        await _h.Client.SendProductionReportAsync(Report("P1", "PO-1", 1, 0, T0));
        Assert.Throws<InvalidOperationException>(() => _h.Erp.CancelOrder("PO-1"));
        using var res = await _h.Raw.PostAsync("erp/v1/_admin/work-orders/PO-1/cancel", null);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task 작업지시_동기화는_커서로_신규와_취소만_가져오고_실패한_건은_기록후_진행한다()
    {
        using var f = new MesFixture();
        ErpWorkOrderSync Sync() => new(_h.Client, () => f.NewDb(), db => new WorkOrderService(db, f.Clock, new Mes.Application.Abstractions.FixedCurrentUser(Mes.Domain.Security.UserContext.System), f.Ids), f.Clock);

        _h.Erp.CreateOrder("PO-1", "CELL-P55", 3200, new DateOnly(2026, 12, 3));
        _h.Erp.CreateOrder("PO-2", "CELL-P55", 1600, new DateOnly(2026, 12, 4));
        _h.Erp.RegisterItem("CELL-P60"); // ERP 에만 있는 신규 품목
        _h.Erp.CreateOrder("PO-3", "CELL-P60", 100, new DateOnly(2026, 12, 4));
        var r1 = await Sync().SyncAsync();
        Assert.Equal((3, 2, 0), (r1.Received, r1.Created, r1.Cancelled));
        Assert.Single(r1.Failures);

        var r2 = await Sync().SyncAsync();
        Assert.Equal(0, r2.Received); // 커서: 바뀐 것 없음

        _h.Erp.CancelOrder("PO-2");
        var r3 = await Sync().SyncAsync();
        Assert.Equal((1, 0, 1), (r3.Received, r3.Created, r3.Cancelled));

        await using var db = f.NewDb();
        Assert.Equal("Cancelled", (await db.WorkOrders.SingleAsync(w => w.ErpOrderNo == "PO-2")).Status.ToString());
        Assert.Equal(2, await db.WorkOrders.CountAsync(w => w.ErpOrderNo != null));
        Assert.Equal(1, await db.AuditEntries.CountAsync(a => a.EntityType == "ErpWorkOrder" && a.EntityKey == "PO-3"));
        Assert.Equal(r3.Cursor.ToString(System.Globalization.CultureInfo.InvariantCulture), (await db.IntegrationStates.SingleAsync()).Value);
    }
}
