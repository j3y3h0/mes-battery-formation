using Mes.Domain.Common;

namespace Mes.Domain.Inventory;

/// <summary>재고 위치. 외부(Outside)는 재고를 들고 있지 않는 경계(입고 출처·불출 목적지).</summary>
public static class Locations
{
    public const string Outside = "OUTSIDE";
    public const string Incoming = "F1-IN";      // 조립동에서 들어온 투입 대기
    public const string Wip = "F1-WIP";          // 화성 재공
    public const string Scrap = "SCRAP";

    public static string FinishedGoods(Tracking.Grade grade) => $"FG-{grade}";
}

public enum MovementType
{
    Receive = 1,            // 입고(조립동 → 투입 대기)
    Issue = 2,              // 투입(투입 대기 → 재공)
    ProductionReceipt = 3,  // 생산입고(재공 → 제품 등급별)
    Scrap = 4,              // 폐기(재공 → 폐기)
    Ship = 5,               // 불출(제품 → 외부)
    Adjust = 6,             // 조정(+/−, 사유 필수)
}

/// <summary>재고 원장 한 줄(부호 있는 수량). 원장은 추가만 한다.</summary>
public sealed record InventoryTransaction
{
    private InventoryTransaction() { MovementKey = ItemCode = Location = ""; }

    public InventoryTransaction(string movementKey, MovementType type, string itemCode, string location, int quantity,
        DateTimeOffset at, string? workOrderNo, string? reasonCode, string actor)
    {
        MovementKey = movementKey;
        Type = type;
        ItemCode = itemCode;
        Location = location;
        Quantity = quantity;
        At = at;
        WorkOrderNo = workOrderNo;
        ReasonCode = reasonCode;
        Actor = actor;
    }

    public long Id { get; private set; }
    public string MovementKey { get; private set; }
    public MovementType Type { get; private set; }
    public string ItemCode { get; private set; }
    public string Location { get; private set; }
    public int Quantity { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string? WorkOrderNo { get; private set; }
    public string? ReasonCode { get; private set; }
    public string Actor { get; private set; } = "";
}

/// <summary>재고 이동 요청. MovementKey 는 멱등 키(같은 키 재요청은 무시).</summary>
public sealed record InventoryMovement(
    string MovementKey, MovementType Type, string ItemCode, int Quantity, string From, string To,
    DateTimeOffset At, string Actor, string? WorkOrderNo = null, string? ReasonCode = null);

public sealed record InventoryMoved(InventoryMovement Movement, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// 재고 원장(도메인 규칙).
/// 불변식: 모든 (품목, 위치)에 대해 현재고 = 원장 수량 합계, 현재고 ≥ 0 (외부 제외).
/// 같은 MovementKey 는 한 번만 반영(멱등) — ERP 재전송·단말 중복 스캔 대비.
/// </summary>
public sealed class InventoryLedger : AggregateRoot
{
    private static readonly Dictionary<MovementType, (string? From, string? To)> AllowedRoutes = new()
    {
        [MovementType.Receive] = (Locations.Outside, Locations.Incoming),
        [MovementType.Issue] = (Locations.Incoming, Locations.Wip),
        [MovementType.Scrap] = (Locations.Wip, Locations.Scrap),
        [MovementType.ProductionReceipt] = (Locations.Wip, null),   // To: FG-*
        [MovementType.Ship] = (null, Locations.Outside),           // From: FG-*
        [MovementType.Adjust] = (null, null),
    };

    private readonly Dictionary<(string Item, string Location), int> _onHand = new();
    private readonly List<InventoryTransaction> _transactions = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    public IReadOnlyList<InventoryTransaction> Transactions => _transactions;

    /// <summary>저장된 현재고와 이미 처리된 키로 원장을 복원(영속화 계층용). 이후 Post 된 것만 Transactions 에 쌓인다.</summary>
    public static InventoryLedger Restore(IEnumerable<KeyValuePair<(string Item, string Location), int>> balances, IEnumerable<string> processedKeys)
    {
        var l = new InventoryLedger();
        foreach (var kv in balances) l._onHand[kv.Key] = kv.Value;
        foreach (var k in processedKeys) l._keys.Add(k);
        return l;
    }

    public int OnHand(string item, string location) => _onHand.GetValueOrDefault((item, location));

    public IReadOnlyDictionary<(string Item, string Location), int> Snapshot => _onHand;

    /// <summary>반영되면 true, 이미 반영된 키면 false(멱등).</summary>
    public bool Post(InventoryMovement m)
    {
        ArgumentNullException.ThrowIfNull(m);
        Guard.NotBlank(m.MovementKey, "이동 키");
        if (_keys.Contains(m.MovementKey)) return false;
        Validate(m);

        if (m.From != Locations.Outside)
            Add(new InventoryTransaction(m.MovementKey, m.Type, m.ItemCode, m.From, -m.Quantity, m.At, m.WorkOrderNo, m.ReasonCode, m.Actor));
        if (m.To != Locations.Outside)
            Add(new InventoryTransaction(m.MovementKey, m.Type, m.ItemCode, m.To, m.Quantity, m.At, m.WorkOrderNo, m.ReasonCode, m.Actor));
        _keys.Add(m.MovementKey);
        Raise(new InventoryMoved(m, m.At));
        return true;
    }

    /// <summary>원장에서 재고를 다시 계산(불변식 검증·복구용).</summary>
    public static Dictionary<(string Item, string Location), int> Rebuild(IEnumerable<InventoryTransaction> txs) =>
        txs.GroupBy(t => (t.ItemCode, t.Location)).ToDictionary(g => g.Key, g => g.Sum(t => t.Quantity));

    public bool InvariantHolds()
    {
        var rebuilt = Rebuild(_transactions);
        return rebuilt.Count == _onHand.Count
               && rebuilt.All(kv => _onHand.TryGetValue(kv.Key, out var q) && q == kv.Value)
               && _onHand.Values.All(q => q >= 0);
    }

    private void Validate(InventoryMovement m)
    {
        Guard.Positive(m.Quantity, "수량");
        Guard.NotBlank(m.ItemCode, "품목");
        if (m.From == m.To)
            throw new DomainException("inv_same_location", "출발지와 도착지가 같습니다.");
        var (from, to) = AllowedRoutes[m.Type];
        if (from is not null && m.From != from || to is not null && m.To != to)
            throw new DomainException("inv_route", $"{m.Type} 은(는) {from ?? "*"} → {to ?? "*"} 이동만 허용됩니다({m.From} → {m.To}).");
        if (m.Type == MovementType.ProductionReceipt && !m.To.StartsWith("FG-", StringComparison.Ordinal))
            throw new DomainException("inv_route", "생산입고는 제품 위치(FG-*)로만 가능합니다.");
        if (m.Type == MovementType.Ship && !m.From.StartsWith("FG-", StringComparison.Ordinal))
            throw new DomainException("inv_route", "불출은 제품 위치(FG-*)에서만 가능합니다.");
        if (m.Type is MovementType.Scrap or MovementType.Adjust && string.IsNullOrWhiteSpace(m.ReasonCode))
            throw new DomainException("inv_reason_required", $"{m.Type} 은(는) 사유 코드가 필요합니다.");
        if (m.From != Locations.Outside && OnHand(m.ItemCode, m.From) < m.Quantity)
            throw new DomainException("inv_insufficient", $"{m.From} 의 {m.ItemCode} 재고({OnHand(m.ItemCode, m.From)})가 부족합니다(요청 {m.Quantity}).");
    }

    private void Add(InventoryTransaction t)
    {
        _transactions.Add(t);
        var key = (t.ItemCode, t.Location);
        _onHand[key] = _onHand.GetValueOrDefault(key) + t.Quantity;
    }
}
