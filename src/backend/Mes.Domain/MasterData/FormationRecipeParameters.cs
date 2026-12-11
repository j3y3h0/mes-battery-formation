namespace Mes.Domain.MasterData;

/// <summary>충방전(FORMATION) 레시피 표준 파라미터 이름. 가상 PLC 레지스터와 1:1 매핑(docs/PLC_MAP.md).</summary>
public static class FormationRecipeParameters
{
    public const string ChargeCurrentA = "ChargeCurrentA";
    public const string ChargeCutoffV = "ChargeCutoffV";
    public const string DischargeCurrentA = "DischargeCurrentA";
    public const string DischargeCutoffV = "DischargeCutoffV";
    public const string ChamberTempC = "ChamberTempC";
    public const string DurationMin = "DurationMin";

    /// <summary>CELL-P55 표준 조건(가정값).</summary>
    public static IReadOnlyList<RecipeParameter> StandardP55() => new[]
    {
        new RecipeParameter(ChargeCurrentA, "A", 11.0, 10.5, 11.5),     // 0.2C
        new RecipeParameter(ChargeCutoffV, "V", 4.20, 4.18, 4.22),
        new RecipeParameter(DischargeCurrentA, "A", 11.0, 10.5, 11.5),
        new RecipeParameter(DischargeCutoffV, "V", 2.80, 2.75, 2.85),
        new RecipeParameter(ChamberTempC, "C", 25.0, 22.0, 28.0),
        new RecipeParameter(DurationMin, "min", 360, 340, 380),
    };
}
