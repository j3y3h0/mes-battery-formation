using Mes.Domain.Common;

namespace Mes.Domain.MasterData;

/// <summary>
/// 불량·비가동 사유 코드. 2단계 체계(그룹 → 상세). 예: DT-EQ(설비) → DT-EQ-01(충방전 채널 고장).
/// 비가동 코드의 <see cref="IsPlanned"/> 는 OEE 계획정지 여부를 결정한다.
/// "기타"성 코드(DT-ETC)는 미분류로 취급하여 OEE 신뢰도 지표에서 감점한다.
/// </summary>
public sealed class ReasonCode
{
    private ReasonCode() { Code = GroupCode = Name = ""; }

    public ReasonCode(string code, string groupCode, string name, ReasonCategory category, bool isPlanned = false, bool isUnclassified = false)
    {
        Code = Item.ValidateCode(code);
        GroupCode = Item.ValidateCode(groupCode);
        if (!Code.StartsWith(GroupCode, StringComparison.Ordinal))
            throw new DomainException("reason_hierarchy", $"사유 코드 {Code} 는 그룹 {GroupCode} 로 시작해야 합니다.");
        var prefix = category == ReasonCategory.Defect ? "DF-" : "DT-";
        if (!Code.StartsWith(prefix, StringComparison.Ordinal))
            throw new DomainException("reason_prefix", $"{category} 사유 코드는 {prefix} 로 시작해야 합니다.");
        if (category == ReasonCategory.Defect && isPlanned)
            throw new DomainException("reason_planned", "불량 사유는 계획정지일 수 없습니다.");
        Name = Guard.NotBlank(name, "사유명");
        Category = category;
        IsPlanned = isPlanned;
        IsUnclassified = isUnclassified;
        IsActive = true;
    }

    public string Code { get; private set; }
    public string GroupCode { get; private set; }
    public string Name { get; private set; }
    public ReasonCategory Category { get; private set; }
    public bool IsPlanned { get; private set; }
    public bool IsUnclassified { get; private set; }
    public bool IsActive { get; private set; }

    public void Deactivate() => IsActive = false;
}
