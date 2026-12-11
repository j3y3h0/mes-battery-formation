using Mes.Domain.Common;
using Mes.Domain.Tracking;

namespace Mes.Domain.Inventory;

/// <summary>
/// 교대별 생산 실적 집계(작업지시 × 교대). 셀 이벤트(완료·폐기)에서 자동 누적되며 사람이 숫자를 옮겨 적지 않는다(AS-01).
/// </summary>
public sealed class ProductionResult
{
    private readonly Dictionary<Grade, int> _good = new();
    private readonly Dictionary<string, int> _defects = new(StringComparer.Ordinal);

    public ProductionResult(string workOrderNo, string shiftKey)
    {
        WorkOrderNo = Guard.NotBlank(workOrderNo, "작업지시");
        ShiftKey = Guard.NotBlank(shiftKey, "교대");
    }

    public string WorkOrderNo { get; }
    public string ShiftKey { get; }
    public IReadOnlyDictionary<Grade, int> GoodByGrade => _good;
    public IReadOnlyDictionary<string, int> DefectsByReason => _defects;
    public int Good => _good.Values.Sum();
    public int Defect => _defects.Values.Sum();
    public int Total => Good + Defect;

    /// <summary>수율(양품 ÷ 전체). 생산이 없으면 null.</summary>
    public double? Yield => Total == 0 ? null : (double)Good / Total;

    public void AddGood(Grade grade, int qty = 1)
    {
        if (grade == Grade.NG) throw new DomainException("result_ng_good", "NG 는 양품으로 집계할 수 없습니다.");
        Guard.Positive(qty, "수량");
        _good[grade] = _good.GetValueOrDefault(grade) + qty;
    }

    public void AddDefect(string reasonCode, int qty = 1)
    {
        Guard.NotBlank(reasonCode, "불량 사유");
        Guard.Positive(qty, "수량");
        _defects[reasonCode] = _defects.GetValueOrDefault(reasonCode) + qty;
    }
}
