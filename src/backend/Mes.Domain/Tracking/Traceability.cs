namespace Mes.Domain.Tracking;

/// <summary>역방향 추적 결과의 공정 1단계.</summary>
public sealed record TraceStep(
    string OperationCode, string? EquipmentId, string? TrayId, int? Slot,
    string? RecipeCode, int? RecipeVersion, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, string? Result);

/// <summary>정방향 추적 조건. 지정한 조건을 모두 만족하는 공정 이력을 가진 셀을 찾는다.</summary>
public sealed record ForwardTraceQuery(
    string? EquipmentId = null, string? RecipeCode = null, int? RecipeVersion = null, string? TrayId = null,
    string? OperationCode = null, DateTimeOffset? From = null, DateTimeOffset? To = null);

/// <summary>
/// 추적 규칙(순수 함수). 저장소 구현(SQL)은 같은 결과를 내야 하며 테스트로 대조한다(24단계).
/// </summary>
public static class Traceability
{
    /// <summary>셀 ID → 거쳐 온 공정(시작·완료 쌍). 리워크로 같은 공정을 두 번 거치면 두 단계로 나온다.</summary>
    public static IReadOnlyList<TraceStep> Backward(IEnumerable<CellHistory> history)
    {
        var steps = new List<TraceStep>();
        CellHistory? open = null;
        foreach (var h in history.OrderBy(h => h.Seq))
        {
            if (h.Type == CellEventType.Started)
            {
                open = h;
            }
            else if (h.Type == CellEventType.Completed && open is not null && open.OperationCode == h.OperationCode)
            {
                steps.Add(new TraceStep(open.OperationCode, open.EquipmentId, open.TrayId, open.Slot, open.RecipeCode,
                    open.RecipeVersion, open.At, h.At, h.Detail));
                open = null;
            }
        }
        if (open is not null)
            steps.Add(new TraceStep(open.OperationCode, open.EquipmentId, open.TrayId, open.Slot, open.RecipeCode,
                open.RecipeVersion, open.At, null, null));
        return steps;
    }

    /// <summary>원인 조건 → 영향받은 셀 ID 목록(격리 대상).</summary>
    public static IReadOnlyList<string> Forward(IEnumerable<CellHistory> allHistory, ForwardTraceQuery q) =>
        allHistory
            .Where(h => h.Type == CellEventType.Started)
            .Where(h => q.EquipmentId is null || h.EquipmentId == q.EquipmentId)
            .Where(h => q.RecipeCode is null || h.RecipeCode == q.RecipeCode)
            .Where(h => q.RecipeVersion is null || h.RecipeVersion == q.RecipeVersion)
            .Where(h => q.TrayId is null || h.TrayId == q.TrayId)
            .Where(h => q.OperationCode is null || h.OperationCode == q.OperationCode)
            .Where(h => q.From is null || h.At >= q.From)
            .Where(h => q.To is null || h.At < q.To)
            .Select(h => h.CellId)
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
}
