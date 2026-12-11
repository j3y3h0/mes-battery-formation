using Mes.Contracts;

namespace Mes.Erp.Mock;

/// <summary>ERP 생산오더(가상). ERP 가 기준 원본이고 MES 는 받아서 실행만 한다.</summary>
public sealed record ErpOrder(string ErpOrderNo, string ItemCode, int Quantity, DateOnly DueDate, string LineCode, string Status, DateTimeOffset UpdatedAt, long Version)
{
    public ErpWorkOrderDto ToDto() => new(ErpOrderNo, ItemCode, Quantity, DueDate, LineCode, Status);
}

/// <summary>ERP 가 받은 메시지 기록(ERP 모니터 화면·대사용).</summary>
public sealed record ErpReceivedMessage(string MessageId, string Interface, string Status, string? ErrorCode, DateTimeOffset At, string Summary);

/// <summary>장애 주입(27단계 재시도·실패 큐 테스트와 데모용).</summary>
public sealed record ErpFaults
{
    /// <summary>다음 N건을 503 으로 실패(일시 장애).</summary>
    public int FailNext { get; init; }
    /// <summary>true 면 모든 요청 503(ERP 점검 시간).</summary>
    public bool Down { get; init; }
    /// <summary>응답 지연(ms).</summary>
    public int LatencyMs { get; init; }
    /// <summary>다음 N건 재고 이동을 업무 오류로 거절(ERP 쪽 마스터 누락 재현).</summary>
    public int RejectNextMovements { get; init; }
}

public sealed class ErpFaultException : Exception
{
    public ErpFaultException() : base("ERP 일시 장애(주입)") { }
}

/// <summary>
/// 가상 ERP 의 업무 규칙(26단계). HTTP 는 Program.cs 에서 얇게 감싼다.
///  - IF-01 생산오더 발행: ERP 가 만들고, MES 는 updatedSince 커서로 가져간다(pull). 취소도 같은 경로.
///  - IF-02 생산 실적: 누적값(스냅샷). MessageId 멱등. 오래된 스냅샷(ReportedAt 역전)은 무시(STALE).
///  - IF-03 재고 이동: MessageId 멱등. ERP 저장위치 매핑이 없거나 ERP 재고가 음수가 되면 거절.
///  - IF-04 재고 조회: 대사(27단계)용.
/// 시간은 주입한 시계(테스트 결정성), 상태는 메모리(데모용, 재시작하면 초기화).
/// </summary>
public sealed class ErpSimulator
{
    /// <summary>MES 저장위치 → ERP 저장위치(가상). 인터페이스 매핑 표는 docs/ERP_INTERFACE.md.</summary>
    public static readonly IReadOnlyDictionary<string, string> LocationMap = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OUTSIDE"] = "EXT",
        ["F1-IN"] = "1100",
        ["F1-WIP"] = "1200",
        ["FG-A"] = "3100",
        ["FG-B"] = "3200",
        ["FG-C"] = "3300",
        ["SCRAP"] = "9000",
    };


    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, ErpOrder> _orders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ErpAck> _acks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ErpProductionReportDto> _production = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Item, string Loc), int> _stock = new();
    private readonly List<ErpReceivedMessage> _log = new();
    private readonly HashSet<string> _items = new(StringComparer.Ordinal) { "CELL-P55" };
    private long _version;

    /// <summary>ERP 자재 마스터 등록(MES 에는 아직 없는 신규 품목 재현용).</summary>
    public void RegisterItem(string itemCode)
    {
        lock (_gate) _items.Add(itemCode);
    }

    public ErpSimulator(Func<DateTimeOffset> now) => _now = now;

    public ErpFaults Faults { get; private set; } = new();

    public void SetFaults(ErpFaults f)
    {
        lock (_gate) Faults = f;
    }

    /// <summary>요청마다 호출. 주입된 장애면 예외.</summary>
    public void Gate()
    {
        lock (_gate)
        {
            if (Faults.Down) throw new ErpFaultException();
            if (Faults.FailNext > 0)
            {
                Faults = Faults with { FailNext = Faults.FailNext - 1 };
                throw new ErpFaultException();
            }
        }
    }

    // ---- IF-01 ----
    public ErpOrder CreateOrder(string erpOrderNo, string itemCode, int qty, DateOnly due, string line = "F1")
    {
        lock (_gate)
        {
            if (_orders.ContainsKey(erpOrderNo)) throw new InvalidOperationException($"이미 있는 오더 {erpOrderNo}");
            if (!_items.Contains(itemCode)) throw new InvalidOperationException($"모르는 품목 {itemCode}");
            if (qty <= 0) throw new InvalidOperationException("수량은 양수");
            var o = new ErpOrder(erpOrderNo, itemCode, qty, due, line, "RELEASED", _now(), ++_version);
            _orders[erpOrderNo] = o;
            return o;
        }
    }

    public ErpOrder CancelOrder(string erpOrderNo)
    {
        lock (_gate)
        {
            var o = _orders.GetValueOrDefault(erpOrderNo) ?? throw new KeyNotFoundException(erpOrderNo);
            if (_production.ContainsKey(erpOrderNo)) throw new InvalidOperationException("실적이 보고된 오더는 취소할 수 없다(ERP 규칙)");
            o = o with { Status = "CANCELLED", UpdatedAt = _now(), Version = ++_version };
            _orders[erpOrderNo] = o;
            return o;
        }
    }

    /// <summary>커서(Version) 이후 바뀐 오더. MES 는 마지막으로 받은 Version 을 저장해 두고 다음에 넘긴다.</summary>
    public IReadOnlyList<ErpOrder> OrdersChangedAfter(long cursor)
    {
        lock (_gate) return _orders.Values.Where(o => o.Version > cursor).OrderBy(o => o.Version).ToList();
    }

    public ErpOrder? GetOrder(string no)
    {
        lock (_gate) return _orders.GetValueOrDefault(no);
    }

    // ---- IF-02 ----
    public ErpAck ReceiveProduction(ErpProductionReportDto r)
    {
        ArgumentNullException.ThrowIfNull(r);
        lock (_gate)
        {
            if (_acks.TryGetValue(r.MessageId, out var prev)) return Log(prev with { Status = "DUPLICATE" }, "IF-02", $"{r.ErpOrderNo} (중복)");
            var o = _orders.GetValueOrDefault(r.ErpOrderNo);
            ErpAck ack;
            if (o is null) ack = new(r.MessageId, "REJECTED", "UNKNOWN_ORDER", $"오더 {r.ErpOrderNo} 없음");
            else if (o.Status == "CANCELLED") ack = new(r.MessageId, "REJECTED", "ORDER_CANCELLED", $"오더 {r.ErpOrderNo} 취소됨");
            else if (r.GoodQty < 0 || r.DefectQty < 0) ack = new(r.MessageId, "REJECTED", "INVALID_QTY", "수량 음수");
            else if (r.GoodQty + r.DefectQty > o.Quantity * 2) ack = new(r.MessageId, "REJECTED", "QTY_EXCEEDS", $"실적 {r.GoodQty + r.DefectQty} > 오더 수량의 2배");
            else if (_production.TryGetValue(r.ErpOrderNo, out var last) && last.ReportedAt > r.ReportedAt)
                ack = new(r.MessageId, "STALE", null, "더 최신 실적이 이미 있음(무시)");
            else
            {
                _production[r.ErpOrderNo] = r;
                ack = new(r.MessageId, "ACCEPTED");
            }
            if (ack.Status != "REJECTED") _acks[r.MessageId] = ack; // 거절은 기억하지 않는다 → 원인 해결 후 같은 MessageId 재전송이 다시 평가됨(27단계)
            return Log(ack, "IF-02", $"{r.ErpOrderNo} 양품 {r.GoodQty} 불량 {r.DefectQty}");
        }
    }

    public ErpProductionReportDto? GetProduction(string erpOrderNo)
    {
        lock (_gate) return _production.GetValueOrDefault(erpOrderNo);
    }

    // ---- IF-03 ----
    public ErpAck ReceiveMovement(ErpInventoryMovementDto m)
    {
        ArgumentNullException.ThrowIfNull(m);
        lock (_gate)
        {
            if (_acks.TryGetValue(m.MessageId, out var prev)) return Log(prev with { Status = "DUPLICATE" }, "IF-03", $"{m.MovementType} (중복)");
            ErpAck ack;
            if (Faults.RejectNextMovements > 0)
            {
                Faults = Faults with { RejectNextMovements = Faults.RejectNextMovements - 1 };
                ack = new(m.MessageId, "REJECTED", "MASTER_MISSING", "ERP 자재 마스터 저장위치 미등록(주입)");
            }
            else if (!_items.Contains(m.ItemCode)) ack = new(m.MessageId, "REJECTED", "UNKNOWN_ITEM", m.ItemCode);
            else if (!LocationMap.TryGetValue(m.FromLocation, out var from) || !LocationMap.TryGetValue(m.ToLocation, out var to))
                ack = new(m.MessageId, "REJECTED", "UNKNOWN_LOCATION", $"{m.FromLocation}→{m.ToLocation}");
            else if (m.Quantity <= 0) ack = new(m.MessageId, "REJECTED", "INVALID_QTY", "수량은 양수");
            else if (from != "EXT" && _stock.GetValueOrDefault((m.ItemCode, from)) < m.Quantity)
                ack = new(m.MessageId, "REJECTED", "NEGATIVE_STOCK", $"ERP {from} 재고 {_stock.GetValueOrDefault((m.ItemCode, from))} < {m.Quantity}");
            else
            {
                if (from != "EXT") _stock[(m.ItemCode, from)] = _stock.GetValueOrDefault((m.ItemCode, from)) - m.Quantity;
                if (to != "EXT") _stock[(m.ItemCode, to)] = _stock.GetValueOrDefault((m.ItemCode, to)) + m.Quantity;
                ack = new(m.MessageId, "ACCEPTED");
            }
            if (ack.Status != "REJECTED") _acks[m.MessageId] = ack;
            return Log(ack, "IF-03", $"{m.MovementType} {m.Quantity} {m.FromLocation}→{m.ToLocation}");
        }
    }

    // ---- IF-04 ----
    /// <summary>ERP 재고를 MES 저장위치 코드로 돌려준다(대사 편의). 0 인 위치는 생략.</summary>
    public IReadOnlyList<ErpStockDto> Stock(string? itemCode = null)
    {
        lock (_gate)
        {
            var reverse = LocationMap.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);
            return _stock.Where(kv => kv.Value != 0 && (itemCode is null || kv.Key.Item == itemCode))
                .Select(kv => new ErpStockDto(kv.Key.Item, reverse[kv.Key.Loc], kv.Value))
                .OrderBy(s => s.ItemCode, StringComparer.Ordinal).ThenBy(s => s.Location, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>ERP 담당자가 ERP 에서 직접 재고를 조정(대사 차이 재현용 — MES 는 모르는 변경).</summary>
    public void ManualAdjust(string item, string mesLocation, int delta)
    {
        lock (_gate)
        {
            var loc = LocationMap[mesLocation];
            _stock[(item, loc)] = _stock.GetValueOrDefault((item, loc)) + delta;
            _log.Add(new ErpReceivedMessage($"MANUAL:{_log.Count + 1}", "ERP-MANUAL", "APPLIED", null, _now(), $"{item} {mesLocation} {delta:+#;-#;0}"));
        }
    }

    public IReadOnlyList<ErpReceivedMessage> Messages(int take = 200)
    {
        lock (_gate) return _log.AsEnumerable().Reverse().Take(take).ToList();
    }

    private ErpAck Log(ErpAck ack, string iface, string summary)
    {
        _log.Add(new ErpReceivedMessage(ack.MessageId, iface, ack.Status, ack.ErrorCode, _now(), summary));
        return ack;
    }
}
