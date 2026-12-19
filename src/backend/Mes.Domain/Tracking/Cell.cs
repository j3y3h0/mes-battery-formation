using Mes.Domain.Common;
using Mes.Domain.MasterData;

namespace Mes.Domain.Tracking;

public enum CellStatus
{
    Waiting = 1,     // 다음 공정 대기
    InProcess = 2,   // 공정 진행 중
    Finished = 3,    // 라우팅 완료(등급 부여)
    Scrapped = 4,    // 폐기
    Shipped = 5,
}

public enum CellEventType
{
    Registered = 1,
    Started = 2,
    Completed = 3,
    Held = 4,
    Released = 5,
    Reworked = 6,
    Scrapped = 7,
    Graded = 8,
    Shipped = 9,
}

public enum Grade
{
    A = 1,
    B = 2,
    C = 3,
    NG = 9,
}

/// <summary>
/// 셀 공정 이력 1건. **추가만 한다(append-only)** — 과거 매핑을 덮어쓰지 않는 것이 AS-04 해결의 핵심.
/// </summary>
public sealed record CellHistory
{
    private CellHistory() { CellId = OperationCode = ""; }

    public CellHistory(string cellId, int seq, CellEventType type, string operationCode, DateTimeOffset at,
        string? equipmentId = null, string? trayId = null, int? slot = null, string? recipeCode = null,
        int? recipeVersion = null, string? actor = null, string? detail = null)
    {
        CellId = cellId;
        Seq = seq;
        Type = type;
        OperationCode = operationCode;
        At = at;
        EquipmentId = equipmentId;
        TrayId = trayId;
        Slot = slot;
        RecipeCode = recipeCode;
        RecipeVersion = recipeVersion;
        Actor = actor;
        Detail = detail;
    }

    public long Id { get; private set; }
    public string CellId { get; private set; }
    public int Seq { get; private set; }
    public CellEventType Type { get; private set; }
    public string OperationCode { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string? EquipmentId { get; private set; }
    public string? TrayId { get; private set; }
    public int? Slot { get; private set; }
    public string? RecipeCode { get; private set; }
    public int? RecipeVersion { get; private set; }
    public string? Actor { get; private set; }
    public string? Detail { get; private set; }
}

/// <summary>공정 시작 시 전달되는 정황(어느 설비·트레이·레시피로).</summary>
public sealed record ProcessContext(string EquipmentId, string? TrayId, int? Slot, string? RecipeCode, int? RecipeVersion);

public sealed record CellHeld(string CellId, string Reason, string By, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record CellScrapped(string CellId, string ReasonCode, string WorkOrderNo, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record CellFinished(string CellId, string WorkOrderNo, Grade Grade, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// 셀 애그리거트.
///  - 라우팅 순서대로만 진행(건너뛰기 금지, 이미 끝난 공정 재시작 금지).
///  - 홀드 중에는 새 공정 시작 불가(진행 중인 공정의 완료 기록은 허용 — 물리적으로 이미 진행됨).
///  - 리워크는 라우팅에 정의된 경로만, 최대 <see cref="MaxRework"/> 회.
///  - 폐기·완료는 종결 상태.
/// </summary>
public sealed class Cell : AggregateRoot
{
    public const int MaxRework = 1;
    private readonly List<CellHistory> _history = new();

    private Cell() { Id = ItemCode = WorkOrderNo = RoutingCode = ""; }

    public Cell(string id, string itemCode, string workOrderNo, Routing routing, DateTimeOffset at, string? lotNo = null)
    {
        Id = ValidateId(id);
        ItemCode = Guard.NotBlank(itemCode, "품목");
        WorkOrderNo = Guard.NotBlank(workOrderNo, "작업지시");
        RoutingCode = routing.Code;
        LotNo = lotNo;
        Status = CellStatus.Waiting;
        NextOperation = routing.First.OperationCode;
        CreatedAt = at;
        Append(CellEventType.Registered, routing.First.OperationCode, at);
    }

    public string Id { get; private set; }
    public string ItemCode { get; private set; }
    public string WorkOrderNo { get; private set; }
    public string RoutingCode { get; private set; }
    public string? LotNo { get; private set; }
    public CellStatus Status { get; private set; }
    public bool IsOnHold { get; private set; }
    public string? HoldReason { get; private set; }

    /// <summary>다음에 시작할 공정(대기 상태) 또는 진행 중인 공정.</summary>
    public string? NextOperation { get; private set; }

    public string? LastCompletedOperation { get; private set; }
    public int ReworkCount { get; private set; }
    public Grade? Grade { get; private set; }
    public string? GradingCriteriaVersion { get; private set; }
    public string? CurrentTrayId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyList<CellHistory> History => _history;

    public static string ValidateId(string id)
    {
        id = Guard.NotBlank(id, "셀 ID");
        if (id.Length is < 6 or > 32 || !id.All(char.IsAsciiLetterOrDigit))
            throw new DomainException("invalid_cell_id", $"셀 ID '{id}' 형식이 올바르지 않습니다.");
        return id;
    }

    public void Start(string operationCode, ProcessContext ctx, DateTimeOffset at)
    {
        EnsureNotTerminal();
        if (IsOnHold)
            throw new DomainException("cell_on_hold", $"셀 {Id} 은(는) 홀드 상태입니다({HoldReason}).");
        if (Status == CellStatus.InProcess)
            throw new DomainException("cell_in_process", $"셀 {Id} 은(는) 이미 {NextOperation} 진행 중입니다.");
        if (operationCode != NextOperation)
            throw new DomainException("cell_sequence", $"셀 {Id}: 다음 공정은 {NextOperation} 입니다({operationCode} 시작 불가, 공정 건너뛰기 금지).");
        Status = CellStatus.InProcess;
        CurrentTrayId = ctx.TrayId;
        Append(CellEventType.Started, operationCode, at, ctx);
    }

    public void Complete(string operationCode, Routing routing, DateTimeOffset at, string? detail = null)
    {
        EnsureNotTerminal();
        if (Status != CellStatus.InProcess || operationCode != NextOperation)
            throw new DomainException("cell_not_in_operation", $"셀 {Id} 은(는) {operationCode} 진행 중이 아닙니다.");
        var last = _history.Last(h => h.Type == CellEventType.Started);
        Append(CellEventType.Completed, operationCode, at, new ProcessContext(last.EquipmentId!, last.TrayId, last.Slot, last.RecipeCode, last.RecipeVersion), detail);
        LastCompletedOperation = operationCode;
        var next = routing.Next(operationCode);
        NextOperation = next?.OperationCode;
        Status = next is null ? CellStatus.Finished : CellStatus.Waiting;
    }

    public void AssignGrade(Grade grade, string criteriaVersion, DateTimeOffset at)
    {
        if (NextOperation != OperationCodes.Grading || Status != CellStatus.InProcess)
            throw new DomainException("cell_not_grading", $"셀 {Id} 은(는) 그레이딩 공정 중이 아닙니다.");
        Grade = grade;
        GradingCriteriaVersion = Guard.NotBlank(criteriaVersion, "판정 기준 버전");
        Append(CellEventType.Graded, OperationCodes.Grading, at, detail: $"{grade}@{criteriaVersion}");
    }

    /// <summary>그레이딩 완료(라우팅 마지막). NG 는 폐기로 이어진다.</summary>
    public void CompleteGrading(Routing routing, DateTimeOffset at)
    {
        if (Grade is null)
            throw new DomainException("cell_no_grade", "등급 없이 그레이딩을 완료할 수 없습니다.");
        Complete(OperationCodes.Grading, routing, at, Grade.ToString());
        if (Grade == Tracking.Grade.NG)
            MarkScrapped("DF-GRD-NG", "system", at);
        else
            Raise(new CellFinished(Id, WorkOrderNo, Grade.Value, at));
    }

    public void Ship(string shipmentNo, string actor, DateTimeOffset at)
    {
        if (Status != CellStatus.Finished || IsOnHold || Grade is null or Tracking.Grade.NG)
            throw new DomainException("cell_not_shippable", "출하 가능한 완제품이 아닙니다.");
        Status = CellStatus.Shipped;
        Append(CellEventType.Shipped, "SHIP", at, actor: actor, detail: shipmentNo);
    }

    public void Hold(string reason, string by, DateTimeOffset at)
    {
        EnsureNotTerminal();
        if (IsOnHold) return; // 멱등
        IsOnHold = true;
        HoldReason = Guard.NotBlank(reason, "홀드 사유");
        Append(CellEventType.Held, NextOperation ?? "", at, actor: by, detail: reason);
        Raise(new CellHeld(Id, reason, by, at));
    }

    public void Release(string by, DateTimeOffset at, string note)
    {
        if (!IsOnHold)
            throw new DomainException("cell_not_on_hold", $"셀 {Id} 은(는) 홀드 상태가 아닙니다.");
        IsOnHold = false;
        HoldReason = null;
        Append(CellEventType.Released, NextOperation ?? "", at, actor: by, detail: note);
    }

    public void Rework(string toOperation, Routing routing, string by, DateTimeOffset at)
    {
        EnsureNotTerminal();
        if (Status != CellStatus.Waiting || LastCompletedOperation is null)
            throw new DomainException("cell_rework_state", "리워크는 공정 완료 후 대기 상태에서만 가능합니다.");
        if (!routing.CanRework(LastCompletedOperation, toOperation))
            throw new DomainException("cell_rework_path", $"{LastCompletedOperation} → {toOperation} 리워크 경로가 없습니다.");
        if (ReworkCount >= MaxRework)
            throw new DomainException("cell_rework_limit", $"리워크는 최대 {MaxRework}회입니다.");
        ReworkCount++;
        NextOperation = toOperation;
        Append(CellEventType.Reworked, toOperation, at, actor: by, detail: $"from {LastCompletedOperation}");
    }

    public void Scrap(string reasonCode, string by, DateTimeOffset at)
    {
        EnsureNotTerminal();
        MarkScrapped(reasonCode, by, at);
    }

    private void MarkScrapped(string reasonCode, string by, DateTimeOffset at)
    {
        Status = CellStatus.Scrapped;
        Append(CellEventType.Scrapped, NextOperation ?? LastCompletedOperation ?? "", at, actor: by, detail: reasonCode);
        Raise(new CellScrapped(Id, reasonCode, WorkOrderNo, at));
    }

    private void EnsureNotTerminal()
    {
        if (Status is CellStatus.Scrapped or CellStatus.Finished or CellStatus.Shipped)
            throw new DomainException("cell_terminal", $"셀 {Id} 은(는) {Status} 상태입니다.");
    }

    private void Append(CellEventType type, string op, DateTimeOffset at, ProcessContext? ctx = null, string? detail = null, string? actor = null) =>
        _history.Add(new CellHistory(Id, _history.Count + 1, type, op, at, ctx?.EquipmentId, ctx?.TrayId, ctx?.Slot,
            ctx?.RecipeCode, ctx?.RecipeVersion, actor, detail));
}
