using Mes.Domain.Common;
using Mes.Domain.MasterData;

namespace Mes.Domain.Interlock;

public enum InterlockViolationCode
{
    EquipmentInactive,
    EquipmentTypeMismatch,
    RecipeMissing,
    RecipeItemMismatch,
    RecipeOperationMismatch,
    RecipeNotApproved,
    RecipeVersionMismatch,
    ParameterMissing,
    ParameterOutOfRange,
}

public sealed record InterlockViolation(InterlockViolationCode Code, string Message, string? Parameter = null,
    double? Lower = null, double? Upper = null, double? Actual = null);

/// <summary>설비가 공정을 시작하기 전에 보내는 확인 요청(설비가 실제로 로드한 레시피·설정값).</summary>
public sealed record InterlockRequest(
    Equipment Equipment,
    RoutingStep Step,
    string ItemCode,
    string? RequestedRecipeCode,
    int? RequestedRecipeVersion,
    IReadOnlyDictionary<string, double> Setpoints);

public sealed record InterlockDecision(bool Allowed, IReadOnlyList<InterlockViolation> Violations, int? AppliedRecipeVersion)
{
    public string Summary => Allowed ? "OK" : string.Join("; ", Violations.Select(v => v.Message));
}

/// <summary>인터록 거부 → 치명 알람(16단계) + 시작 거부 응답(설비 레지스터 START_PERMIT=0).</summary>
public sealed record InterlockRejected(string EquipmentId, string OperationCode, string? RecipeCode, int? RecipeVersion,
    IReadOnlyList<InterlockViolation> Violations, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// 레시피 인터록(AS-05 해결). "사후 발견"을 "시작 전 차단"으로 바꾼다.
/// 판정 순서: 설비 → 레시피 존재/대상 → 승인·버전 → 파라미터 범위. 모든 위반을 모아서 돌려준다(첫 위반에서 멈추지 않음 — 현장이 한 번에 고칠 수 있게).
/// </summary>
public static class RecipeInterlock
{
    public static InterlockDecision Evaluate(InterlockRequest req, Recipe? recipe)
    {
        ArgumentNullException.ThrowIfNull(req);
        var v = new List<InterlockViolation>();

        if (!req.Equipment.IsActive)
            v.Add(new(InterlockViolationCode.EquipmentInactive, $"설비 {req.Equipment.Id} 는 비활성 상태입니다."));
        if (!req.Equipment.CanPerform(req.Step))
            v.Add(new(InterlockViolationCode.EquipmentTypeMismatch, $"설비 {req.Equipment.Id}({req.Equipment.Type}) 는 {req.Step.OperationCode} 공정을 할 수 없습니다."));

        if (!req.Step.RequiresRecipe)
            return new(v.Count == 0, v, null);

        if (recipe is null || req.RequestedRecipeCode is null || recipe.Code != req.RequestedRecipeCode)
        {
            v.Add(new(InterlockViolationCode.RecipeMissing, $"레시피 {req.RequestedRecipeCode ?? "(없음)"} 를 찾을 수 없습니다."));
            return new(false, v, null);
        }
        if (recipe.ItemCode != req.ItemCode)
            v.Add(new(InterlockViolationCode.RecipeItemMismatch, $"레시피 {recipe.Code} 는 품목 {recipe.ItemCode} 용입니다(투입 품목 {req.ItemCode})."));
        if (recipe.OperationCode != req.Step.OperationCode)
            v.Add(new(InterlockViolationCode.RecipeOperationMismatch, $"레시피 {recipe.Code} 는 {recipe.OperationCode} 공정용입니다."));

        var active = recipe.ActiveVersion;
        if (active is null)
        {
            v.Add(new(InterlockViolationCode.RecipeNotApproved, $"레시피 {recipe.Code} 에 승인된 버전이 없습니다."));
            return new(false, v, null);
        }
        if (req.RequestedRecipeVersion != active.Version)
        {
            var requested = req.RequestedRecipeVersion is { } rv ? recipe.Versions.FirstOrDefault(x => x.Version == rv) : null;
            v.Add(requested is null || requested.Status != RecipeStatus.Superseded
                ? new(InterlockViolationCode.RecipeNotApproved, $"레시피 {recipe.Code} v{req.RequestedRecipeVersion} 는 승인되지 않았습니다(현재 승인본 v{active.Version}).")
                : new(InterlockViolationCode.RecipeVersionMismatch, $"설비에 구버전 v{req.RequestedRecipeVersion} 가 로드되어 있습니다(현재 승인본 v{active.Version})."));
        }

        foreach (var p in active.Parameters)
        {
            if (!req.Setpoints.TryGetValue(p.Name, out var actual))
                v.Add(new(InterlockViolationCode.ParameterMissing, $"{p.Name} 설정값이 보고되지 않았습니다.", p.Name, p.Lower, p.Upper));
            else if (!p.Contains(actual) || double.IsNaN(actual))
                v.Add(new(InterlockViolationCode.ParameterOutOfRange, $"{p.Name}={actual}{p.Unit} 가 허용 범위 [{p.Lower}, {p.Upper}] 밖입니다.", p.Name, p.Lower, p.Upper, actual));
        }

        return new(v.Count == 0, v, v.Count == 0 ? active.Version : null);
    }
}
