using Mes.Domain.Common;

namespace Mes.Domain.Tracking;

/// <summary>트레이-셀 적재 기록. 언로드 시 UnloadedAt 만 채우고 삭제하지 않는다.</summary>
public sealed record TrayLoad
{
    private TrayLoad() { TrayId = CellId = ""; }

    public TrayLoad(string trayId, string cellId, int slot, DateTimeOffset loadedAt)
    {
        TrayId = trayId;
        CellId = cellId;
        Slot = slot;
        LoadedAt = loadedAt;
    }

    public long Id { get; private set; }
    public string TrayId { get; private set; }
    public string CellId { get; private set; }
    public int Slot { get; private set; }
    public DateTimeOffset LoadedAt { get; private set; }
    public DateTimeOffset? UnloadedAt { get; internal set; }
}

/// <summary>
/// 트레이(재사용 운반 단위). 현재 적재만 관리하고, 과거 적재는 <see cref="TrayLoad"/> 이력으로 남는다.
/// </summary>
public sealed class Tray
{
    public const int DefaultCapacity = 32;
    private readonly List<TrayLoad> _loads = new();

    private Tray() { Id = ""; }

    public Tray(string id, int capacity = DefaultCapacity)
    {
        Id = Guard.NotBlank(id, "트레이 ID");
        Capacity = Guard.Positive(capacity, "용량");
    }

    public string Id { get; private set; }
    public int Capacity { get; private set; }
    public string? Location { get; private set; }
    public IReadOnlyList<TrayLoad> Loads => _loads;

    public IReadOnlyList<TrayLoad> Current => _loads.Where(l => l.UnloadedAt is null).OrderBy(l => l.Slot).ToList();

    public bool IsEmpty => _loads.All(l => l.UnloadedAt is not null);

    public void Load(IReadOnlyList<(string CellId, int Slot)> cells, DateTimeOffset at)
    {
        if (!IsEmpty)
            throw new DomainException("tray_not_empty", $"트레이 {Id} 에 이미 셀이 적재되어 있습니다.");
        if (cells.Count == 0 || cells.Count > Capacity)
            throw new DomainException("tray_capacity", $"트레이 {Id} 적재 수는 1~{Capacity} 이어야 합니다.");
        if (cells.Any(c => c.Slot < 1 || c.Slot > Capacity))
            throw new DomainException("tray_slot", $"슬롯은 1~{Capacity} 입니다.");
        if (cells.Select(c => c.Slot).Distinct().Count() != cells.Count)
            throw new DomainException("tray_slot_dup", "같은 슬롯에 두 셀을 넣을 수 없습니다.");
        if (cells.Select(c => c.CellId).Distinct().Count() != cells.Count)
            throw new DomainException("tray_cell_dup", "같은 셀을 두 번 넣을 수 없습니다.");
        foreach (var (cellId, slot) in cells)
            _loads.Add(new TrayLoad(Id, cellId, slot, at));
    }

    public IReadOnlyList<TrayLoad> UnloadAll(DateTimeOffset at)
    {
        var cur = _loads.Where(l => l.UnloadedAt is null).ToList();
        if (cur.Count == 0)
            throw new DomainException("tray_empty", $"트레이 {Id} 는 비어 있습니다.");
        foreach (var l in cur) l.UnloadedAt = at;
        Location = null;
        return cur;
    }

    public void MoveTo(string location) => Location = Guard.NotBlank(location, "위치");

    /// <summary>특정 시점에 이 트레이에 있었던 셀(과거 매핑 조회).</summary>
    public IReadOnlyList<TrayLoad> At(DateTimeOffset t) =>
        _loads.Where(l => l.LoadedAt <= t && (l.UnloadedAt is null || l.UnloadedAt > t)).OrderBy(l => l.Slot).ToList();
}
