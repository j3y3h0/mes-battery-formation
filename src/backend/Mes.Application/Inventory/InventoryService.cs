using Mes.Application.Abstractions;
using Mes.Application.Integration;
using Mes.Application.Persistence;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.Inventory;

public sealed record StockDto(string ItemCode, string Location, int Quantity);

/// <summary>
/// 재고 이동 반영(12단계): 도메인 원장 규칙으로 검증 → 원장 행 + 현재고 갱신 + ERP 아웃박스를 한 트랜잭션에.
/// SaveChanges 는 호출자가 한다(다른 업무 변경과 같은 트랜잭션에 묶기 위해).
/// </summary>
public sealed class InventoryService
{
    private readonly IMesDbContext _db;
    private readonly IIdGenerator _ids;

    public InventoryService(IMesDbContext db, IIdGenerator ids)
    {
        _db = db;
        _ids = ids;
    }

    /// <summary>이동들을 반영한다. 이미 처리된 키는 건너뛴다(멱등). 반영된 개수를 돌려준다.</summary>
    public async Task<int> PostAsync(IReadOnlyList<InventoryMovement> movements, string? erpOrderNo, CancellationToken ct = default)
    {
        if (movements.Count == 0) return 0;
        var keys = movements.Select(m => m.MovementKey).Distinct().ToList();
        var processed = await _db.InventoryTransactions.Where(t => keys.Contains(t.MovementKey)).Select(t => t.MovementKey).Distinct().ToListAsync(ct);
        processed.AddRange(_db.InventoryTransactions.Local.Where(t => keys.Contains(t.MovementKey)).Select(t => t.MovementKey));

        var items = movements.Select(m => m.ItemCode).Distinct().ToList();
        var locs = movements.SelectMany(m => new[] { m.From, m.To }).Distinct().ToList();
        var balances = await _db.StockBalances.Where(b => items.Contains(b.ItemCode) && locs.Contains(b.Location)).ToListAsync(ct);
        foreach (var local in _db.StockBalances.Local.Where(b => items.Contains(b.ItemCode) && locs.Contains(b.Location)))
            if (!balances.Contains(local)) balances.Add(local);

        var ledger = InventoryLedger.Restore(balances.Select(b => KeyValuePair.Create((b.ItemCode, b.Location), b.Quantity)), processed);
        var posted = 0;
        foreach (var m in movements)
        {
            if (!ledger.Post(m)) continue;
            posted++;
            OutboxWriter.Enqueue(_db, _ids, OutboxTypes.InventoryMovement, $"INV:{m.MovementKey}",
                new ErpInventoryMovementDto($"INV:{m.MovementKey}", m.Type.ToString(), m.ItemCode, m.Quantity, m.From, m.To, m.At, erpOrderNo), m.At,
                orderingKey: "INV:" + m.ItemCode); // ERP 재고는 차분 → 품목별 순서 보장
        }
        foreach (var tx in ledger.Transactions)
        {
            _db.InventoryTransactions.Add(tx);
            var bal = balances.SingleOrDefault(b => b.ItemCode == tx.ItemCode && b.Location == tx.Location);
            if (bal is null)
            {
                bal = new StockBalance { ItemCode = tx.ItemCode, Location = tx.Location };
                balances.Add(bal);
                _db.StockBalances.Add(bal);
            }
            bal.Quantity += tx.Quantity;
            bal.UpdatedAt = tx.At;
        }
        return posted;
    }

    public async Task<IReadOnlyList<StockDto>> GetStockAsync(CancellationToken ct = default) =>
        (await _db.StockBalances.AsNoTracking().ToListAsync(ct))
            .OrderBy(b => b.ItemCode).ThenBy(b => b.Location)
            .Select(b => new StockDto(b.ItemCode, b.Location, b.Quantity)).ToList();

    /// <summary>불변식 점검: 현재고 = 원장 합계. 어긋난 (품목, 위치) 목록.</summary>
    public async Task<IReadOnlyList<(string Item, string Location, int Balance, int Ledger)>> VerifyAsync(CancellationToken ct = default)
    {
        var ledger = await _db.InventoryTransactions.GroupBy(t => new { t.ItemCode, t.Location })
            .Select(g => new { g.Key.ItemCode, g.Key.Location, Qty = g.Sum(t => t.Quantity) }).ToListAsync(ct);
        var balances = await _db.StockBalances.AsNoTracking().ToListAsync(ct);
        var keys = ledger.Select(l => (l.ItemCode, l.Location)).Union(balances.Select(b => (b.ItemCode, b.Location)));
        return keys.Select(k => (k.ItemCode, k.Location,
                balances.SingleOrDefault(b => b.ItemCode == k.ItemCode && b.Location == k.Location)?.Quantity ?? 0,
                ledger.SingleOrDefault(l => l.ItemCode == k.ItemCode && l.Location == k.Location)?.Qty ?? 0))
            .Where(x => x.Item3 != x.Item4 || x.Item3 < 0)
            .ToList();
    }
}
