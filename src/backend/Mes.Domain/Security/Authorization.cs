using Mes.Domain.Common;

namespace Mes.Domain.Security;

public enum Role
{
    Operator = 1,     // 작업자
    Supervisor = 2,   // 반장
    Quality = 3,      // 품질
    Maintenance = 4,  // 설비
    Admin = 5,        // 관리자(IT)
}

public enum Permission
{
    ViewDashboard,
    ScanTray,                 // 트레이 투입·배출
    RecordDowntimeReason,
    AcknowledgeAlarm,
    RecordAlarmAction,
    ManageWorkOrder,          // 확정·분할·완료
    CloseWorkOrder,
    AuthorRecipe,             // 레시피 작성·제출
    ApproveRecipe,            // 레시피 승인·반려
    ManageGradingCriteria,
    HoldRelease,              // 셀 홀드/해제, SPC 권고 승인
    ScrapCell,
    ReworkCell,
    EditMasterData,
    CorrectProductionResult,  // 실적 수정
    ViewAudit,
    ManageIntegration,        // ERP 실패 큐 재처리
    ManageTerminals,          // 단말 버전·설정
}

/// <summary>
/// 역할-권한 표. 표를 데이터로 두어 API 정책·웹 메뉴·테스트가 같은 정의를 쓴다.
/// 원칙: 최소 권한, 작성/승인 분리(레시피는 설비가 쓰고 품질이 승인), 관리자도 현장 데이터(승인·홀드)는 못 건드림.
/// </summary>
public static class RolePermissions
{
    public static readonly IReadOnlyDictionary<Role, IReadOnlySet<Permission>> Matrix = new Dictionary<Role, IReadOnlySet<Permission>>
    {
        [Role.Operator] = new HashSet<Permission>
        {
            Permission.ViewDashboard, Permission.ScanTray, Permission.RecordDowntimeReason, Permission.AcknowledgeAlarm,
        },
        [Role.Supervisor] = new HashSet<Permission>
        {
            Permission.ViewDashboard, Permission.ScanTray, Permission.RecordDowntimeReason, Permission.AcknowledgeAlarm,
            Permission.ManageWorkOrder, Permission.CloseWorkOrder, Permission.ReworkCell, Permission.ScrapCell,
            Permission.CorrectProductionResult, Permission.ViewAudit,
        },
        [Role.Quality] = new HashSet<Permission>
        {
            Permission.ViewDashboard, Permission.ApproveRecipe, Permission.ManageGradingCriteria, Permission.HoldRelease,
            Permission.ScrapCell, Permission.ReworkCell, Permission.ViewAudit, Permission.AcknowledgeAlarm,
        },
        [Role.Maintenance] = new HashSet<Permission>
        {
            Permission.ViewDashboard, Permission.AuthorRecipe, Permission.AcknowledgeAlarm, Permission.RecordAlarmAction,
            Permission.RecordDowntimeReason, Permission.EditMasterData,
        },
        [Role.Admin] = new HashSet<Permission>
        {
            Permission.ViewDashboard, Permission.EditMasterData, Permission.ViewAudit, Permission.ManageIntegration,
            Permission.ManageTerminals,
        },
    };

    public static bool Has(IEnumerable<Role> roles, Permission p) => roles.Any(r => Matrix[r].Contains(p));
}

/// <summary>현재 사용자(인증 결과). 공용 계정 금지 — 모든 변경은 개인 계정으로 남는다(AS-11).</summary>
public sealed record UserContext(string UserId, IReadOnlySet<Role> Roles)
{
    public bool Can(Permission p) => RolePermissions.Has(Roles, p);

    public void Ensure(Permission p)
    {
        if (!Can(p))
            throw new ForbiddenException(UserId, p);
    }

    public static UserContext System { get; } = new("system", new HashSet<Role> { Role.Admin });
}

public sealed class ForbiddenException : DomainException
{
    public ForbiddenException(string user, Permission p) : base("forbidden", $"{user} 은(는) {p} 권한이 없습니다.") { }
}
