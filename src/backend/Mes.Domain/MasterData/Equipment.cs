using Mes.Domain.Common;

namespace Mes.Domain.MasterData;

/// <summary>설비 기준정보. 실시간 상태는 설비 상태(EquipmentState)로 따로 관리한다.</summary>
public sealed class Equipment
{
    private Equipment() { Id = Name = LineCode = ""; }

    public Equipment(string id, string name, EquipmentType type, string lineCode, int capacity, TimeSpan idealCycleTime)
    {
        Id = Item.ValidateCode(id);
        Name = Guard.NotBlank(name, "설비명");
        Type = type;
        LineCode = Guard.NotBlank(lineCode, "라인");
        Capacity = Guard.Positive(capacity, "용량");
        if (idealCycleTime <= TimeSpan.Zero)
            throw new DomainException("validation", "이상 사이클타임은 0보다 커야 합니다.");
        IdealCycleTime = idealCycleTime;
        IsActive = true;
    }

    public string Id { get; private set; }
    public string Name { get; private set; }
    public EquipmentType Type { get; private set; }
    public string LineCode { get; private set; }

    /// <summary>동시 처리 단위(트레이 수). 충방전기 8, 측정기 1 등.</summary>
    public int Capacity { get; private set; }

    /// <summary>트레이 1개 기준 이상 사이클타임(OEE 성능 계산용).</summary>
    public TimeSpan IdealCycleTime { get; private set; }

    public bool IsActive { get; private set; }

    public void ChangeIdealCycleTime(TimeSpan ct)
    {
        if (ct <= TimeSpan.Zero) throw new DomainException("validation", "이상 사이클타임은 0보다 커야 합니다.");
        IdealCycleTime = ct;
    }

    public void Deactivate() => IsActive = false;

    public bool CanPerform(RoutingStep step) => step.EquipmentType == Type;
}
