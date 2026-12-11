using Mes.Domain.Common;
using Mes.Domain.MasterData;

namespace Mes.Domain.Tests.MasterData;

public class ItemAndRoutingTests
{
    [Theory]
    [InlineData("CELL-P55")]
    [InlineData("T_01")]
    [InlineData("ABC")]
    public void 올바른_코드는_허용된다(string code) => Assert.Equal(code, Item.ValidateCode(code));

    [Theory]
    [InlineData("ab")]
    [InlineData("cell-p55")]
    [InlineData("CELL P55")]
    [InlineData("")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void 잘못된_코드는_거부된다(string code) =>
        Assert.Throws<DomainException>(() => Item.ValidateCode(code));

    [Fact]
    public void 표준_라우팅은_5공정이고_리워크는_OCV에서_FORMATION만()
    {
        var r = Routing.StandardFormation();
        Assert.Equal(5, r.Steps.Count);
        Assert.Equal(OperationCodes.Formation, r.First.OperationCode);
        Assert.Equal(OperationCodes.Aging, r.Next(OperationCodes.Formation)!.OperationCode);
        Assert.Null(r.Next(OperationCodes.Grading));
        Assert.True(r.IsLast(OperationCodes.Grading));
        Assert.True(r.CanRework(OperationCodes.OcvIr, OperationCodes.Formation));
        Assert.False(r.CanRework(OperationCodes.Grading, OperationCodes.Formation));
    }

    [Fact]
    public void 라우팅_순번이_연속이_아니면_거부()
    {
        var ex = Assert.Throws<DomainException>(() => new Routing("RT-X", new[]
        {
            new RoutingStep(1, "A", EquipmentType.Charger, false),
            new RoutingStep(3, "B", EquipmentType.Charger, false),
        }));
        Assert.Equal("routing_sequence", ex.Code);
    }

    [Fact]
    public void 라우팅_중복_공정과_빈_라우팅과_정방향_리워크는_거부()
    {
        Assert.Equal("routing_duplicate", Assert.Throws<DomainException>(() => new Routing("RT-X", new[]
        {
            new RoutingStep(1, "A", EquipmentType.Charger, false),
            new RoutingStep(2, "A", EquipmentType.Charger, false),
        })).Code);
        Assert.Equal("routing_empty", Assert.Throws<DomainException>(() => new Routing("RT-X", Array.Empty<RoutingStep>())).Code);
        Assert.Equal("routing_rework", Assert.Throws<DomainException>(() => new Routing("RT-X", new[]
        {
            new RoutingStep(1, "A", EquipmentType.Charger, false),
            new RoutingStep(2, "B", EquipmentType.Charger, false),
        }, new[] { ("A", "B") })).Code);
    }

    [Fact]
    public void 라우팅에_없는_공정의_다음은_예외() =>
        Assert.Throws<DomainException>(() => Routing.StandardFormation().Next("NOPE"));

    [Fact]
    public void 설비는_자기_타입의_공정만_수행한다()
    {
        var chg = new Equipment("CHG-01", "충방전기1", EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(6.5));
        var r = Routing.StandardFormation();
        Assert.True(chg.CanPerform(r.First));
        Assert.False(chg.CanPerform(r.Steps[3]));
        Assert.Throws<DomainException>(() => new Equipment("CHG-09", "x", EquipmentType.Charger, "F1", 0, TimeSpan.FromHours(1)));
        Assert.Throws<DomainException>(() => chg.ChangeIdealCycleTime(TimeSpan.Zero));
    }

    [Fact]
    public void 사유코드는_그룹_접두와_카테고리_접두를_지켜야_한다()
    {
        var ok = new ReasonCode("DT-EQ-01", "DT-EQ", "채널 고장", ReasonCategory.Downtime);
        Assert.False(ok.IsPlanned);
        Assert.Equal("reason_hierarchy", Assert.Throws<DomainException>(() => new ReasonCode("DT-EQ-01", "DT-MT", "x", ReasonCategory.Downtime)).Code);
        Assert.Equal("reason_prefix", Assert.Throws<DomainException>(() => new ReasonCode("DT-EQ-01", "DT-EQ", "x", ReasonCategory.Defect)).Code);
        Assert.Equal("reason_planned", Assert.Throws<DomainException>(() => new ReasonCode("DF-CAP-01", "DF-CAP", "x", ReasonCategory.Defect, isPlanned: true)).Code);
    }
}

public class RecipeVersioningTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static Recipe NewApprovedRecipe()
    {
        var r = new Recipe("RCP-FORM-P55", OperationCodes.Formation, "CELL-P55");
        r.CreateDraft("maint.kim", T0, "최초", FormationRecipeParameters.StandardP55());
        r.Submit(1);
        r.Approve(1, "qa.lee", T0.AddHours(1));
        return r;
    }

    [Fact]
    public void 최초_승인_흐름()
    {
        var r = NewApprovedRecipe();
        Assert.Equal(1, r.ActiveVersion!.Version);
        Assert.Equal("qa.lee", r.ActiveVersion.ApprovedBy);
        Assert.Single(r.DomainEvents);
        Assert.Same(r.ActiveVersion, r.EnsureApplicable(1));
    }

    [Fact]
    public void 작성자는_자기_레시피를_승인할_수_없다_4eyes()
    {
        var r = new Recipe("RCP-X", OperationCodes.Formation, "CELL-P55");
        r.CreateDraft("maint.kim", T0, "", FormationRecipeParameters.StandardP55());
        r.Submit(1);
        var ex = Assert.Throws<DomainException>(() => r.Approve(1, "MAINT.KIM", T0));
        Assert.Equal("recipe_four_eyes", ex.Code);
    }

    [Fact]
    public void 승인_전_버전은_적용할_수_없다()
    {
        var r = NewApprovedRecipe();
        r.CreateDraft("maint.kim", T0, "전류 상향");
        Assert.Equal("recipe_not_approved", Assert.Throws<DomainException>(() => r.EnsureApplicable(2)).Code);
        r.Submit(2);
        Assert.Equal("recipe_not_approved", Assert.Throws<DomainException>(() => r.EnsureApplicable(2)).Code);
        // 기존 승인본은 계속 적용 가능
        Assert.Equal(1, r.EnsureApplicable(1).Version);
    }

    [Fact]
    public void 새_버전이_승인되면_이전_버전은_Superseded_되고_적용_불가()
    {
        var r = NewApprovedRecipe();
        r.CreateDraft("maint.kim", T0, "v2");
        r.Submit(2);
        r.Approve(2, "qa.lee", T0.AddDays(1));
        Assert.Equal(RecipeStatus.Superseded, r.GetVersion(1).Status);
        Assert.Equal(2, r.ActiveVersion!.Version);
        Assert.Single(r.Versions, v => v.Status == RecipeStatus.Approved);
        Assert.Throws<DomainException>(() => r.EnsureApplicable(1));
    }

    [Fact]
    public void 새_Draft_는_현재_승인본_파라미터를_복사한다()
    {
        var r = NewApprovedRecipe();
        var d = r.CreateDraft("maint.kim", T0, "copy");
        Assert.Equal(r.GetVersion(1).Parameters, d.Parameters);
    }

    [Fact]
    public void 진행중인_버전이_있으면_새_Draft_불가()
    {
        var r = NewApprovedRecipe();
        r.CreateDraft("maint.kim", T0, "a");
        Assert.Equal("recipe_draft_exists", Assert.Throws<DomainException>(() => r.CreateDraft("maint.kim", T0, "b")).Code);
    }

    [Fact]
    public void Draft_만_수정되고_작성자만_수정한다()
    {
        var r = NewApprovedRecipe();
        r.CreateDraft("maint.kim", T0, "a");
        var ps = new[] { new RecipeParameter("ChargeCurrentA", "A", 12, 11, 13) };
        Assert.Equal("recipe_not_author", Assert.Throws<DomainException>(() => r.UpdateDraft(2, ps, "other")).Code);
        r.UpdateDraft(2, ps, "maint.kim");
        Assert.Single(r.GetVersion(2).Parameters);
        Assert.Equal("recipe_not_draft", Assert.Throws<DomainException>(() => r.UpdateDraft(1, ps, "maint.kim")).Code);
    }

    [Fact]
    public void 반려되면_승인본은_유지되고_새_Draft_가능()
    {
        var r = NewApprovedRecipe();
        r.CreateDraft("maint.kim", T0, "a");
        r.Submit(2);
        r.Reject(2, "qa.lee", "상한이 너무 넓음");
        Assert.Equal(RecipeStatus.Rejected, r.GetVersion(2).Status);
        Assert.Equal(1, r.ActiveVersion!.Version);
        Assert.Equal(3, r.CreateDraft("maint.kim", T0, "b").Version);
    }

    [Fact]
    public void 상태가_맞지_않으면_제출_승인_반려_불가()
    {
        var r = new Recipe("RCP-X", OperationCodes.Formation, "CELL-P55");
        r.CreateDraft("a", T0, "", Array.Empty<RecipeParameter>());
        Assert.Equal("recipe_no_params", Assert.Throws<DomainException>(() => r.Submit(1)).Code);
        Assert.Equal("recipe_not_pending", Assert.Throws<DomainException>(() => r.Approve(1, "b", T0)).Code);
        Assert.Equal("recipe_not_pending", Assert.Throws<DomainException>(() => r.Reject(1, "b", "x")).Code);
        Assert.Equal("recipe_version_not_found", Assert.Throws<DomainException>(() => r.GetVersion(9)).Code);
    }

    [Theory]
    [InlineData(5, 4, 6, true)]
    [InlineData(5, 5, 5, true)]
    [InlineData(5, 6, 7, false)]
    [InlineData(5, 3, 4, false)]
    public void 파라미터는_하한_목표_상한_순서여야_한다(double t, double lo, double hi, bool ok)
    {
        if (ok) Assert.True(new RecipeParameter("p", "", t, lo, hi).Contains(t));
        else Assert.Throws<DomainException>(() => new RecipeParameter("p", "", t, lo, hi));
    }

    [Fact]
    public void 파라미터_이름_중복은_거부()
    {
        var r = new Recipe("RCP-X", OperationCodes.Formation, "CELL-P55");
        var p = new RecipeParameter("a", "", 1, 0, 2);
        Assert.Equal("recipe_param_duplicate", Assert.Throws<DomainException>(() => r.CreateDraft("a", T0, "", new[] { p, p })).Code);
    }
}
