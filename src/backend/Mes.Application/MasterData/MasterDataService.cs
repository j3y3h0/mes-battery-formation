using Mes.Application.Abstractions;
using Mes.Application.Common;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace Mes.Application.MasterData;

public sealed record RecipeParameterDto(string Name, string Unit, double Target, double Lower, double Upper);

public sealed record RecipeVersionDto(int Version, string Status, string CreatedBy, DateTimeOffset CreatedAt, string ChangeNote,
    string? ApprovedBy, DateTimeOffset? ApprovedAt, string? RejectReason, IReadOnlyList<RecipeParameterDto> Parameters);

public sealed record RecipeDto(string Code, string OperationCode, string ItemCode, int? ActiveVersion, IReadOnlyList<RecipeVersionDto> Versions);

public sealed record EquipmentDto(string Id, string Name, string Type, string LineCode, int Capacity, double IdealCycleMinutes, bool IsActive);

public sealed record ReasonCodeDto(string Code, string GroupCode, string Name, string Category, bool IsPlanned, bool IsUnclassified);

/// <summary>기준정보 유스케이스(7단계). 레시피 승인은 4-eyes + 역할(품질) + 감사 로그.</summary>
public sealed class MasterDataService : AppServiceBase
{
    public MasterDataService(IMesDbContext db, IClock clock, ICurrentUser user) : base(db, clock, user) { }

    public async Task<IReadOnlyList<RecipeDto>> GetRecipesAsync(CancellationToken ct = default)
    {
        var list = await Db.Recipes.Include(r => r.Versions).AsNoTracking().ToListAsync(ct);
        return list.OrderBy(r => r.Code).Select(ToDto).ToList();
    }

    public async Task<RecipeDto> GetRecipeAsync(string code, CancellationToken ct = default) => ToDto(await LoadRecipe(code, ct));

    public async Task<RecipeDto> CreateRecipeAsync(string code, string operationCode, string itemCode, CancellationToken ct = default)
    {
        User.Ensure(Permission.AuthorRecipe);
        if (await Db.Recipes.AnyAsync(r => r.Code == code, ct))
            throw new DomainException("recipe_exists", $"레시피 {code} 가 이미 있습니다.");
        var r = new Recipe(code, operationCode, itemCode);
        Db.Recipes.Add(r);
        Audit("Recipe", code, AuditAction.Create, null, new { code, operationCode, itemCode });
        await Db.SaveChangesAsync(ct);
        return ToDto(r);
    }

    public async Task<RecipeVersionDto> CreateDraftAsync(string code, string changeNote, IReadOnlyList<RecipeParameterDto>? parameters, CancellationToken ct = default)
    {
        User.Ensure(Permission.AuthorRecipe);
        var r = await LoadRecipe(code, ct);
        var v = r.CreateDraft(User.UserId, Now, changeNote, parameters?.Select(ToParam));
        Audit("Recipe", $"{code}/v{v.Version}", AuditAction.Create, null, ToDto(v), changeNote);
        await Db.SaveChangesAsync(ct);
        return ToDto(v);
    }

    public async Task<RecipeVersionDto> UpdateDraftAsync(string code, int version, IReadOnlyList<RecipeParameterDto> parameters, CancellationToken ct = default)
    {
        User.Ensure(Permission.AuthorRecipe);
        var r = await LoadRecipe(code, ct);
        var before = ToDto(r.GetVersion(version));
        r.UpdateDraft(version, parameters.Select(ToParam), User.UserId);
        var after = ToDto(r.GetVersion(version));
        Audit("Recipe", $"{code}/v{version}", AuditAction.Update, before, after);
        await Db.SaveChangesAsync(ct);
        return after;
    }

    public async Task SubmitAsync(string code, int version, CancellationToken ct = default)
    {
        User.Ensure(Permission.AuthorRecipe);
        var r = await LoadRecipe(code, ct);
        r.Submit(version);
        Audit("Recipe", $"{code}/v{version}", AuditAction.StatusChange, new { Status = "Draft" }, new { Status = "PendingApproval" });
        await Db.SaveChangesAsync(ct);
    }

    public async Task ApproveAsync(string code, int version, CancellationToken ct = default)
    {
        User.Ensure(Permission.ApproveRecipe);
        var r = await LoadRecipe(code, ct);
        var prev = r.ActiveVersion?.Version;
        r.Approve(version, User.UserId, Now);
        Audit("Recipe", $"{code}/v{version}", AuditAction.Approve, new { Status = "PendingApproval", ActiveVersion = prev }, new { Status = "Approved", ActiveVersion = version });
        await Db.SaveChangesAsync(ct);
    }

    public async Task RejectAsync(string code, int version, string reason, CancellationToken ct = default)
    {
        User.Ensure(Permission.ApproveRecipe);
        var r = await LoadRecipe(code, ct);
        r.Reject(version, User.UserId, reason);
        Audit("Recipe", $"{code}/v{version}", AuditAction.Reject, new { Status = "PendingApproval" }, new { Status = "Rejected" }, reason);
        await Db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<EquipmentDto>> GetEquipmentAsync(CancellationToken ct = default) =>
        (await Db.Equipment.AsNoTracking().ToListAsync(ct)).OrderBy(e => e.Id).Select(ToDto).ToList();

    public async Task<EquipmentDto> UpdateIdealCycleTimeAsync(string equipmentId, double minutes, string reason, CancellationToken ct = default)
    {
        User.Ensure(Permission.EditMasterData);
        var e = await Db.Equipment.SingleOrDefaultAsync(x => x.Id == equipmentId, ct) ?? throw new NotFoundException("설비", equipmentId);
        var before = ToDto(e);
        e.ChangeIdealCycleTime(TimeSpan.FromMinutes(minutes));
        var after = ToDto(e);
        Audit("Equipment", equipmentId, AuditAction.Update, before, after, reason);
        await Db.SaveChangesAsync(ct);
        return after;
    }

    public async Task<IReadOnlyList<ReasonCodeDto>> GetReasonCodesAsync(ReasonCategory? category, CancellationToken ct = default)
    {
        var q = Db.ReasonCodes.AsNoTracking().Where(r => r.IsActive);
        if (category is { } c) q = q.Where(r => r.Category == c);
        return (await q.ToListAsync(ct)).OrderBy(r => r.Code)
            .Select(r => new ReasonCodeDto(r.Code, r.GroupCode, r.Name, r.Category.ToString(), r.IsPlanned, r.IsUnclassified)).ToList();
    }

    private async Task<Recipe> LoadRecipe(string code, CancellationToken ct) =>
        await Db.Recipes.Include(r => r.Versions).SingleOrDefaultAsync(r => r.Code == code, ct)
        ?? throw new NotFoundException("레시피", code);

    private static RecipeParameter ToParam(RecipeParameterDto p) => new(p.Name, p.Unit, p.Target, p.Lower, p.Upper);

    public static RecipeDto ToDto(Recipe r) => new(r.Code, r.OperationCode, r.ItemCode, r.ActiveVersion?.Version,
        r.Versions.OrderBy(v => v.Version).Select(ToDto).ToList());

    public static RecipeVersionDto ToDto(RecipeVersion v) => new(v.Version, v.Status.ToString(), v.CreatedBy, v.CreatedAt, v.ChangeNote,
        v.ApprovedBy, v.ApprovedAt, v.RejectReason, v.Parameters.Select(p => new RecipeParameterDto(p.Name, p.Unit, p.Target, p.Lower, p.Upper)).ToList());

    public static EquipmentDto ToDto(Equipment e) =>
        new(e.Id, e.Name, e.Type.ToString(), e.LineCode, e.Capacity, e.IdealCycleTime.TotalMinutes, e.IsActive);
}
