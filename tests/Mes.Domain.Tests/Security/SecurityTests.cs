using Mes.Domain.Security;

namespace Mes.Domain.Tests.Security;

public class AuthorizationTests
{
    private static UserContext U(params Role[] roles) => new("u1", roles.ToHashSet());

    [Theory]
    [InlineData(Role.Operator, Permission.ScanTray, true)]
    [InlineData(Role.Operator, Permission.ApproveRecipe, false)]
    [InlineData(Role.Operator, Permission.CorrectProductionResult, false)]
    [InlineData(Role.Maintenance, Permission.AuthorRecipe, true)]
    [InlineData(Role.Maintenance, Permission.ApproveRecipe, false)]
    [InlineData(Role.Quality, Permission.ApproveRecipe, true)]
    [InlineData(Role.Quality, Permission.AuthorRecipe, false)]
    [InlineData(Role.Quality, Permission.HoldRelease, true)]
    [InlineData(Role.Supervisor, Permission.HoldRelease, false)]
    [InlineData(Role.Supervisor, Permission.CorrectProductionResult, true)]
    [InlineData(Role.Admin, Permission.ApproveRecipe, false)]
    [InlineData(Role.Admin, Permission.HoldRelease, false)]
    [InlineData(Role.Admin, Permission.ManageIntegration, true)]
    public void 역할_권한_표(Role role, Permission p, bool expected) => Assert.Equal(expected, U(role).Can(p));

    [Fact]
    public void 작성과_승인_권한을_모두_가진_역할은_없다() =>
        Assert.DoesNotContain(RolePermissions.Matrix, kv => kv.Value.Contains(Permission.AuthorRecipe) && kv.Value.Contains(Permission.ApproveRecipe));

    [Fact]
    public void 모든_권한은_적어도_한_역할에_있다() =>
        Assert.All(Enum.GetValues<Permission>(), p => Assert.Contains(RolePermissions.Matrix, kv => kv.Value.Contains(p)));

    [Fact]
    public void 권한이_없으면_Forbidden()
    {
        var ex = Assert.Throws<ForbiddenException>(() => U(Role.Operator).Ensure(Permission.ApproveRecipe));
        Assert.Equal("forbidden", ex.Code);
        U(Role.Operator, Role.Quality).Ensure(Permission.ApproveRecipe);
    }
}

public class AuditTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 변경된_필드만_기록한다()
    {
        var before = AuditDiff.Serialize(new { Code = "CHG-01", IdealCycleMin = 390, Name = "충방전기1", Tags = new[] { 1, 2 } });
        var after = AuditDiff.Serialize(new { Code = "CHG-01", IdealCycleMin = 380, Name = "충방전기1", Tags = new[] { 1, 3 } });
        var e = new AuditEntry(T, "maint.kim", "Equipment", "CHG-01", AuditAction.Update, before, after, "사이클 단축");
        Assert.Equal("IdealCycleMin,Tags", e.ChangedFields);
        Assert.Equal("maint.kim", e.Actor);
    }

    [Fact]
    public void 생성과_삭제는_모든_필드()
    {
        var json = AuditDiff.Serialize(new { A = 1, B = "x" });
        Assert.Equal("A,B", AuditDiff.ChangedFields(null, json));
        Assert.Equal("A,B", AuditDiff.ChangedFields(json, null));
        Assert.Equal("", AuditDiff.ChangedFields(json, json));
    }
}
