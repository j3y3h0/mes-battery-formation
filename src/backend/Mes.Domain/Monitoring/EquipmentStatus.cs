using Mes.Domain.Common;

namespace Mes.Domain.Monitoring;

/// <summary>설비 현재 상태 스냅샷(현황판용). 이력은 비가동·알람·이벤트 테이블에 남는다.</summary>
public sealed class EquipmentStatus
{
    private EquipmentStatus() { EquipmentId = ""; }

    public EquipmentStatus(string equipmentId, DateTimeOffset at)
    {
        EquipmentId = Guard.NotBlank(equipmentId, "설비");
        State = EquipmentState.Idle;
        Since = at;
        LastEventAt = at;
    }

    public string EquipmentId { get; private set; }
    public EquipmentState State { get; private set; }
    public DateTimeOffset Since { get; private set; }
    public DateTimeOffset LastEventAt { get; private set; }
    public string? LoadedRecipeCode { get; private set; }
    public int? LoadedRecipeVersion { get; private set; }
    public long CycleCount { get; private set; }
    public int ActiveAlarmCount { get; set; }
    public byte[]? RowVersion { get; private set; }

    /// <summary>상태 변경. 과거 시각의 이벤트(순서 뒤바뀜)는 무시하고 false.</summary>
    public bool ChangeState(EquipmentState s, DateTimeOffset at)
    {
        if (at < LastEventAt) return false;
        LastEventAt = at;
        if (s == State) return false;
        State = s;
        Since = at;
        return true;
    }

    public void RecordCycle(long cycleCounter, DateTimeOffset at)
    {
        if (cycleCounter > CycleCount) CycleCount = cycleCounter;
        if (at > LastEventAt) LastEventAt = at;
    }

    public void LoadRecipe(string? code, int? version)
    {
        LoadedRecipeCode = code;
        LoadedRecipeVersion = version;
    }
}
