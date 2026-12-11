using Mes.Domain.Common;

namespace Mes.Domain.MasterData;

public enum RecipeStatus
{
    Draft = 1,
    PendingApproval = 2,
    Approved = 3,
    Superseded = 4,
    Rejected = 5,
}

/// <summary>공정 조건 1개: 목표값과 허용 하·상한.</summary>
public sealed record RecipeParameter
{
    private RecipeParameter() { Name = Unit = ""; }

    public RecipeParameter(string name, string unit, double target, double lower, double upper)
    {
        Name = Guard.NotBlank(name, "파라미터명");
        Unit = unit ?? "";
        if (!(lower <= target && target <= upper))
            throw new DomainException("recipe_param_range", $"{name}: 하한 ≤ 목표 ≤ 상한 이어야 합니다({lower} ≤ {target} ≤ {upper}).");
        Target = target;
        Lower = lower;
        Upper = upper;
    }

    public string Name { get; private set; }
    public string Unit { get; private set; }
    public double Target { get; private set; }
    public double Lower { get; private set; }
    public double Upper { get; private set; }

    public bool Contains(double value) => value >= Lower && value <= Upper;
}

public sealed class RecipeVersion
{
    private readonly List<RecipeParameter> _parameters = new();

    private RecipeVersion() { RecipeCode = CreatedBy = ChangeNote = ""; }

    internal RecipeVersion(string recipeCode, int version, IEnumerable<RecipeParameter> parameters, string createdBy, string changeNote, DateTimeOffset at)
    {
        RecipeCode = recipeCode;
        Version = version;
        _parameters.AddRange(parameters);
        CreatedBy = Guard.NotBlank(createdBy, "작성자");
        ChangeNote = changeNote ?? "";
        CreatedAt = at;
        Status = RecipeStatus.Draft;
    }

    public long Id { get; private set; }
    public string RecipeCode { get; private set; }
    public int Version { get; private set; }
    public RecipeStatus Status { get; internal set; }
    public IReadOnlyList<RecipeParameter> Parameters => _parameters;
    public string CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string ChangeNote { get; private set; }
    public string? ApprovedBy { get; internal set; }
    public DateTimeOffset? ApprovedAt { get; internal set; }
    public string? RejectReason { get; internal set; }

    public RecipeParameter? Find(string name) => _parameters.FirstOrDefault(p => p.Name == name);

    internal void ReplaceParameters(IEnumerable<RecipeParameter> ps)
    {
        _parameters.Clear();
        _parameters.AddRange(ps);
    }
}

public sealed record RecipeApproved(string RecipeCode, int Version, string ApprovedBy, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// 레시피(충방전 조건) 애그리거트.
/// 규칙
///  - 버전은 1부터 증가. 동시에 진행 중(Draft/PendingApproval)인 버전은 1개.
///  - Draft 만 수정 가능. 제출 → 승인/반려.
///  - 승인자는 작성자와 달라야 한다(4-eyes).
///  - 승인되면 기존 Approved 버전은 Superseded. 적용 가능한 버전은 항상 최대 1개(Approved).
///  - Approved 가 아닌 버전은 설비에 적용할 수 없다(<see cref="EnsureApplicable"/>, 10단계 인터록에서 사용).
/// </summary>
public sealed class Recipe : AggregateRoot
{
    private readonly List<RecipeVersion> _versions = new();

    private Recipe() { Code = OperationCode = ItemCode = ""; }

    public Recipe(string code, string operationCode, string itemCode)
    {
        Code = Item.ValidateCode(code);
        OperationCode = Guard.NotBlank(operationCode, "공정");
        ItemCode = Guard.NotBlank(itemCode, "품목");
    }

    public string Code { get; private set; }
    public string OperationCode { get; private set; }
    public string ItemCode { get; private set; }
    public IReadOnlyList<RecipeVersion> Versions => _versions;

    public RecipeVersion? ActiveVersion => _versions.SingleOrDefault(v => v.Status == RecipeStatus.Approved);

    public RecipeVersion? InProgressVersion =>
        _versions.SingleOrDefault(v => v.Status is RecipeStatus.Draft or RecipeStatus.PendingApproval);

    public RecipeVersion GetVersion(int version) =>
        _versions.SingleOrDefault(v => v.Version == version)
        ?? throw new DomainException("recipe_version_not_found", $"레시피 {Code} v{version} 가 없습니다.");

    /// <summary>새 Draft 버전. 파라미터를 주지 않으면 현재 승인본을 복사한다.</summary>
    public RecipeVersion CreateDraft(string author, DateTimeOffset at, string changeNote, IEnumerable<RecipeParameter>? parameters = null)
    {
        if (InProgressVersion is not null)
            throw new DomainException("recipe_draft_exists", $"레시피 {Code} 에 진행 중인 버전(v{InProgressVersion.Version})이 있습니다.");
        // 값 복사(새 인스턴스): 소유 엔터티 인스턴스를 두 버전이 공유하면 ORM 이 소유자 변경으로 해석한다.
        var ps = (parameters ?? ActiveVersion?.Parameters ?? Array.Empty<RecipeParameter>()).Select(p => p with { }).ToList();
        EnsureUniqueNames(ps);
        var next = _versions.Count == 0 ? 1 : _versions.Max(v => v.Version) + 1;
        var v = new RecipeVersion(Code, next, ps, author, changeNote, at);
        _versions.Add(v);
        return v;
    }

    public void UpdateDraft(int version, IEnumerable<RecipeParameter> parameters, string editor)
    {
        var v = GetVersion(version);
        if (v.Status != RecipeStatus.Draft)
            throw new DomainException("recipe_not_draft", $"v{version} 는 {v.Status} 상태라 수정할 수 없습니다.");
        if (v.CreatedBy != editor)
            throw new DomainException("recipe_not_author", "Draft 는 작성자만 수정할 수 있습니다.");
        var ps = parameters.ToList();
        EnsureUniqueNames(ps);
        v.ReplaceParameters(ps);
    }

    public void Submit(int version)
    {
        var v = GetVersion(version);
        if (v.Status != RecipeStatus.Draft)
            throw new DomainException("recipe_not_draft", $"v{version} 는 {v.Status} 상태라 제출할 수 없습니다.");
        if (v.Parameters.Count == 0)
            throw new DomainException("recipe_no_params", "파라미터가 없는 레시피는 제출할 수 없습니다.");
        v.Status = RecipeStatus.PendingApproval;
    }

    public void Approve(int version, string approver, DateTimeOffset at)
    {
        var v = GetVersion(version);
        if (v.Status != RecipeStatus.PendingApproval)
            throw new DomainException("recipe_not_pending", $"v{version} 는 승인 대기 상태가 아닙니다({v.Status}).");
        Guard.NotBlank(approver, "승인자");
        if (string.Equals(v.CreatedBy, approver, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("recipe_four_eyes", "작성자는 자신의 레시피를 승인할 수 없습니다(4-eyes).");
        if (ActiveVersion is { } current)
            current.Status = RecipeStatus.Superseded;
        v.Status = RecipeStatus.Approved;
        v.ApprovedBy = approver;
        v.ApprovedAt = at;
        Raise(new RecipeApproved(Code, version, approver, at));
    }

    public void Reject(int version, string approver, string reason)
    {
        var v = GetVersion(version);
        if (v.Status != RecipeStatus.PendingApproval)
            throw new DomainException("recipe_not_pending", $"v{version} 는 승인 대기 상태가 아닙니다({v.Status}).");
        v.Status = RecipeStatus.Rejected;
        v.ApprovedBy = Guard.NotBlank(approver, "반려자");
        v.RejectReason = Guard.NotBlank(reason, "반려 사유");
    }

    /// <summary>설비 적용 가능 여부. 승인된 현재 버전만 허용.</summary>
    public RecipeVersion EnsureApplicable(int version)
    {
        var v = GetVersion(version);
        if (v.Status != RecipeStatus.Approved)
            throw new DomainException("recipe_not_approved", $"레시피 {Code} v{version} 는 {v.Status} 상태라 적용할 수 없습니다.");
        return v;
    }

    private static void EnsureUniqueNames(List<RecipeParameter> ps)
    {
        var dup = ps.GroupBy(p => p.Name).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null)
            throw new DomainException("recipe_param_duplicate", $"파라미터 {dup.Key} 가 중복됩니다.");
    }
}
