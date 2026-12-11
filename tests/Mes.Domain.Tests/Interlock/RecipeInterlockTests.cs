using Mes.Domain.Interlock;
using Mes.Domain.MasterData;

namespace Mes.Domain.Tests.Interlock;

public class RecipeInterlockTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Routing R = Routing.StandardFormation();
    private static readonly Equipment Chg = new("CHG-01", "충방전기1", EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(6.5));

    private static Recipe Approved(int versions = 1)
    {
        var r = new Recipe("RCP-FORM-P55", OperationCodes.Formation, "CELL-P55");
        for (var i = 1; i <= versions; i++)
        {
            r.CreateDraft("maint.kim", T, $"v{i}", FormationRecipeParameters.StandardP55());
            r.Submit(i);
            r.Approve(i, "qa.lee", T);
        }
        return r;
    }

    private static Dictionary<string, double> GoodSetpoints() =>
        FormationRecipeParameters.StandardP55().ToDictionary(p => p.Name, p => p.Target);

    private static InterlockRequest Req(Dictionary<string, double>? sp = null, int? version = 1, string? code = "RCP-FORM-P55", Equipment? eq = null, string item = "CELL-P55") =>
        new(eq ?? Chg, R.First, item, code, version, sp ?? GoodSetpoints());

    [Fact]
    public void 승인된_현재버전_범위내_설정이면_허용()
    {
        var d = RecipeInterlock.Evaluate(Req(), Approved());
        Assert.True(d.Allowed);
        Assert.Equal(1, d.AppliedRecipeVersion);
        Assert.Equal("OK", d.Summary);
    }

    [Theory]
    [InlineData(FormationRecipeParameters.ChargeCurrentA, 11.6)]
    [InlineData(FormationRecipeParameters.ChargeCurrentA, 10.4)]
    [InlineData(FormationRecipeParameters.ChargeCutoffV, 4.25)]
    [InlineData(FormationRecipeParameters.ChamberTempC, double.NaN)]
    public void 범위_밖_설정값은_거부(string name, double value)
    {
        var sp = GoodSetpoints();
        sp[name] = value;
        var d = RecipeInterlock.Evaluate(Req(sp), Approved());
        Assert.False(d.Allowed);
        var v = Assert.Single(d.Violations);
        Assert.Equal(InterlockViolationCode.ParameterOutOfRange, v.Code);
        Assert.Equal(name, v.Parameter);
    }

    [Theory]
    [InlineData(11.5, true)]
    [InlineData(10.5, true)]
    [InlineData(11.5000001, false)]
    public void 경계값은_포함한다(double current, bool allowed)
    {
        var sp = GoodSetpoints();
        sp[FormationRecipeParameters.ChargeCurrentA] = current;
        Assert.Equal(allowed, RecipeInterlock.Evaluate(Req(sp), Approved()).Allowed);
    }

    [Fact]
    public void 설정값_누락은_거부()
    {
        var sp = GoodSetpoints();
        sp.Remove(FormationRecipeParameters.DurationMin);
        var d = RecipeInterlock.Evaluate(Req(sp), Approved());
        Assert.Equal(InterlockViolationCode.ParameterMissing, Assert.Single(d.Violations).Code);
    }

    [Fact]
    public void 구버전이_로드되어_있으면_버전불일치()
    {
        var d = RecipeInterlock.Evaluate(Req(version: 1), Approved(versions: 2));
        Assert.Equal(InterlockViolationCode.RecipeVersionMismatch, Assert.Single(d.Violations).Code);
    }

    [Fact]
    public void 미승인_Draft_버전은_거부()
    {
        var r = Approved();
        r.CreateDraft("maint.kim", T, "v2");
        var d = RecipeInterlock.Evaluate(Req(version: 2), r);
        Assert.Equal(InterlockViolationCode.RecipeNotApproved, Assert.Single(d.Violations).Code);
    }

    [Fact]
    public void 승인본이_하나도_없으면_거부()
    {
        var r = new Recipe("RCP-FORM-P55", OperationCodes.Formation, "CELL-P55");
        r.CreateDraft("maint.kim", T, "v1", FormationRecipeParameters.StandardP55());
        Assert.Equal(InterlockViolationCode.RecipeNotApproved, Assert.Single(RecipeInterlock.Evaluate(Req(), r).Violations).Code);
    }

    [Fact]
    public void 레시피가_없거나_코드가_다르면_거부()
    {
        Assert.Equal(InterlockViolationCode.RecipeMissing, Assert.Single(RecipeInterlock.Evaluate(Req(), null).Violations).Code);
        Assert.Equal(InterlockViolationCode.RecipeMissing, Assert.Single(RecipeInterlock.Evaluate(Req(code: "RCP-OTHER"), Approved()).Violations).Code);
        Assert.Equal(InterlockViolationCode.RecipeMissing, Assert.Single(RecipeInterlock.Evaluate(Req(code: null), Approved()).Violations).Code);
    }

    [Fact]
    public void 다른_품목용_레시피는_거부()
    {
        var d = RecipeInterlock.Evaluate(Req(item: "CELL-P60"), Approved());
        Assert.Contains(d.Violations, v => v.Code == InterlockViolationCode.RecipeItemMismatch);
    }

    [Fact]
    public void 다른_공정용_레시피는_거부()
    {
        var r = new Recipe("RCP-FORM-P55", OperationCodes.OcvIr, "CELL-P55");
        r.CreateDraft("a", T, "", FormationRecipeParameters.StandardP55());
        r.Submit(1);
        r.Approve(1, "b", T);
        Assert.Contains(RecipeInterlock.Evaluate(Req(), r).Violations, v => v.Code == InterlockViolationCode.RecipeOperationMismatch);
    }

    [Fact]
    public void 위반은_모두_모아서_돌려준다()
    {
        var sp = GoodSetpoints();
        sp[FormationRecipeParameters.ChargeCurrentA] = 20;
        sp[FormationRecipeParameters.ChargeCutoffV] = 5;
        var inactive = new Equipment("CHG-02", "x", EquipmentType.Charger, "F1", 8, TimeSpan.FromHours(1));
        inactive.Deactivate();
        var d = RecipeInterlock.Evaluate(Req(sp, eq: inactive), Approved());
        Assert.Equal(3, d.Violations.Count);
        Assert.Null(d.AppliedRecipeVersion);
        Assert.Contains("ChargeCurrentA", d.Summary);
    }

    [Fact]
    public void 레시피가_필요없는_공정은_설비만_검사()
    {
        var ocv = new Equipment("OCV-01", "측정기", EquipmentType.OcvIr, "F1", 1, TimeSpan.FromMinutes(3));
        Assert.True(RecipeInterlock.Evaluate(new InterlockRequest(ocv, R.Steps[3], "CELL-P55", null, null, new Dictionary<string, double>()), null).Allowed);
        var d = RecipeInterlock.Evaluate(new InterlockRequest(Chg, R.Steps[3], "CELL-P55", null, null, new Dictionary<string, double>()), null);
        Assert.Equal(InterlockViolationCode.EquipmentTypeMismatch, Assert.Single(d.Violations).Code);
    }
}
