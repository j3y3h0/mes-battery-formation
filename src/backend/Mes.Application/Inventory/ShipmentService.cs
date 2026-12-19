using Mes.Application.Abstractions;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Inventory;
using Mes.Domain.Security;
using Mes.Domain.Tracking;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Inventory;

/// <summary>완제품 셀 스캔. ERP가 직전 출하를 확인한 뒤 다음 순번을 허용한다.</summary>
public sealed class ShipmentService(IMesDbContext db, InventoryService inventory, ICurrentUser current, IClock clock)
{
    public async Task<bool> ScanAsync(ErpShipmentOrderDto order, string cellId, CancellationToken ct = default)
    {
        current.User.Ensure(Permission.ManageIntegration);
        var cell = await db.Cells.Include(c => c.History).SingleOrDefaultAsync(c => c.Id == cellId, ct)
            ?? throw new DomainException("unknown_cell", "셀을 찾을 수 없습니다.");
        if (cell.History.Any(h => h.Type == CellEventType.Shipped && h.Detail == order.ShipmentNo)) return false;
        if (order.Status != "RELEASED" || order.ShippedQuantity < 0 || order.ShippedQuantity >= order.Quantity)
            throw new DomainException("shipment_closed", "출하지시가 마감되었거나 잔량이 없습니다.");
        if (cell.ItemCode != order.ItemCode || cell.Grade?.ToString() != order.Grade)
            throw new DomainException("shipment_mismatch", "품목 또는 등급이 다릅니다.");

        var key = $"SHIP:{order.ShipmentNo}:{order.ShippedQuantity + 1}";
        var at = clock.UtcNow;
        var actor = current.User.UserId;
        var movement = new InventoryMovement(key, MovementType.Ship, cell.ItemCode, 1, $"FG-{order.Grade}",
            Locations.Outside, at, actor, ReasonCode: cell.Id);
        if (await inventory.PostAsync([movement], order.ShipmentNo, ct) != 1)
            throw new DomainException("shipment_pending", "이전 출하의 ERP 반영을 확인하세요.");
        cell.Ship(order.ShipmentNo, actor, at);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
