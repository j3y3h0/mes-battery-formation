using Mes.Application.Persistence;
using Mes.Domain.MasterData;
using Mes.Domain.Tracking;

namespace Mes.Application.Tracking;

/// <summary>
/// 셀 → 추적 요약 1행(순수 함수). 규칙: 공정별 '마지막' 실행(리워크 후 최종 경로), 등급 시각 = 마지막 Graded 이벤트.
/// 백필 SQL(db/sql/cell_trace_summary_backfill.sql)도 같은 결과를 내야 한다(MsSql 테스트로 대조).
/// </summary>
public static class CellTraceProjection
{
    public static void Apply(Cell cell, IReadOnlyList<CellHistory> history, CellTraceSummary s)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(s);
        var steps = Traceability.Backward(history);
        TraceStep? Last(string op) => steps.LastOrDefault(x => x.OperationCode == op);
        var f = Last(OperationCodes.Formation);
        var a = Last(OperationCodes.Aging);
        var o = Last(OperationCodes.OcvIr);
        s.CellId = cell.Id;
        s.WorkOrderNo = cell.WorkOrderNo;
        s.Status = (int)cell.Status;
        s.Grade = (int?)cell.Grade;
        s.GradingCriteriaVersion = cell.GradingCriteriaVersion;
        s.ReworkCount = cell.ReworkCount;
        s.RegisteredAt = cell.CreatedAt;
        s.FormationEquipmentId = f?.EquipmentId;
        s.FormationTrayId = f?.TrayId;
        s.FormationSlot = f?.Slot;
        s.RecipeCode = f?.RecipeCode;
        s.RecipeVersion = f?.RecipeVersion;
        s.FormationStartedAt = f?.StartedAt;
        s.FormationCompletedAt = f?.CompletedAt;
        s.AgingEquipmentId = a?.EquipmentId;
        s.AgingStartedAt = a?.StartedAt;
        s.OcvEquipmentId = o?.EquipmentId;
        s.OcvCompletedAt = o?.CompletedAt;
        s.GradedAt = history.Where(h => h.Type == CellEventType.Graded).OrderBy(h => h.Seq).LastOrDefault()?.At;
        s.HistoryCount = history.Count;
    }
}
