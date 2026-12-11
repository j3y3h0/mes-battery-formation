using System.Globalization;
using System.Text;

namespace Mes.BusinessCase;

/// <summary>개선 1건의 연간 효과(가정값 기반).</summary>
public sealed record ImprovementEffect(string ProblemId, string Name, string Formula, decimal AnnualSaving);

public sealed record RoiReport(
    IReadOnlyList<ImprovementEffect> Effects,
    decimal TotalAnnualSaving,
    decimal NetAnnualBenefit,
    double PaybackMonths,
    decimal NetPresentValue)
{
    /// <summary>ROI.md 에 그대로 들어가는 표. 문서와 코드가 어긋나면 테스트가 실패한다.</summary>
    public string ToMarkdownTable()
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("| ID | 개선 | 수식 | 연간 효과(원, 가정값 기반) |\n");
        sb.Append("|---|---|---|---:|\n");
        foreach (var e in Effects)
            sb.Append(c, $"| {e.ProblemId} | {e.Name} | {e.Formula} | {e.AnnualSaving:N0} |\n");
        sb.Append(c, $"| **합계** | | | **{TotalAnnualSaving:N0}** |\n");
        sb.Append(c, $"| 순효과 | 합계 − 연 운영비 | | {NetAnnualBenefit:N0} |\n");
        sb.Append(c, $"| 회수기간 | 초기투자 ÷ 순효과 × 12 | | {PaybackMonths:F1} 개월 |\n");
        sb.Append(c, $"| NPV | 기간·할인율 적용 | | {NetPresentValue:N0} |\n");
        return sb.ToString();
    }
}

/// <summary>
/// 개선별 연간 효과 계산기. 수식은 docs/business/ROI.md 와 같다.
/// 금액은 원 단위로 반올림한다(MidpointRounding.AwayFromZero).
/// </summary>
public static class RoiCalculator
{
    public static RoiReport Calculate(RoiAssumptions a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var effects = new List<ImprovementEffect>
        {
            DailyReportAutomation(a),
            DowntimeReasonPareto(a),
            AlarmManagement(a),
            Traceability(a),
            RecipeInterlock(a),
            Spc(a),
            InventoryReconciliation(a),
            TerminalDeployment(a),
            RegressionDefects(a),
            IncidentResponse(a),
        };
        var total = effects.Sum(e => e.AnnualSaving);
        var net = total - a.AnnualOperatingCost;
        var payback = net <= 0 ? double.PositiveInfinity : (double)(a.InitialInvestment / net) * 12.0;
        var npv = -a.InitialInvestment;
        for (var y = 1; y <= a.HorizonYears; y++)
            npv += net / (decimal)Math.Pow(1 + a.DiscountRate, y);
        return new RoiReport(effects, total, net, Math.Round(payback, 1), R(npv));
    }

    private static decimal R(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);
    private static decimal R(double v) => R((decimal)v);

    public static ImprovementEffect DailyReportAutomation(RoiAssumptions a) => new(
        "AS-01", "일보 자동화(반장 집계 공수)",
        "분/교대 ÷ 60 × 교대/일 × 가동일 × 현장 인건비",
        R(a.DailyReportMinutesPerShift / 60.0 * a.ShiftsPerDay * a.OperatingDaysPerYear * (double)a.LaborRateField));

    public static ImprovementEffect DowntimeReasonPareto(RoiAssumptions a)
    {
        var downtimeHours = a.Chargers * a.AnnualPlannedHoursPerCharger * a.UnplannedDowntimeRatio;
        var recovered = downtimeHours * a.DowntimeReductionFromPareto;
        return new("AS-02", "비가동 사유 기반 개선(비가동 감소)",
            "충방전기 수 × 계획시간 × 비가동률 × 감소율 × 대당 시간당 셀 × 공헌이익",
            R(recovered * a.ChargerCellsPerHour * (double)a.CellContributionMargin));
    }

    public static ImprovementEffect AlarmManagement(RoiAssumptions a)
    {
        var hours = a.AlarmCausedStopsPerYear * (a.CriticalAckDelayBeforeMin - a.CriticalAckDelayAfterMin) / 60.0;
        return new("AS-03", "알람 관리(치명 알람 대응 단축)",
            "알람 기인 정지 수 × (확인지연 전−후)분 ÷ 60 × 대당 시간당 셀 × 공헌이익",
            R(hours * a.ChargerCellsPerHour * (double)a.CellContributionMargin));
    }

    public static ImprovementEffect Traceability(RoiAssumptions a)
    {
        var labor = a.ClaimsPerYear * (a.TraceHoursBefore - a.TraceHoursAfter) * (double)a.LaborRateEngineer;
        var quarantine = a.ClaimsPerYear * (a.QuarantineCellsBefore - a.QuarantineCellsAfter) * (double)a.ReinspectionCostPerCell;
        return new("AS-04", "역추적(공수 + 격리 범위 축소)",
            "클레임 수 × [(추적시간 전−후) × 엔지니어 인건비 + (격리 셀 전−후) × 재검사비]",
            R(labor + quarantine));
    }

    public static ImprovementEffect RecipeInterlock(RoiAssumptions a)
    {
        var perEvent = (a.CellsAffectedPerMisconfig * a.ScrapRateOfAffectedCells * (double)a.CellManufacturingCost)
                       + (a.CellsAffectedPerMisconfig * (double)a.ReinspectionCostPerCell);
        return new("AS-05", "레시피 인터록(오설정 사전 차단)",
            "오설정 횟수 × 영향 셀 × (폐기율 × 셀 원가 + 재검사비)",
            R(a.RecipeMisconfigPerYear * perEvent));
    }

    public static ImprovementEffect Spc(RoiAssumptions a)
    {
        var cells = (a.DetectHoursBefore - a.DetectHoursAfter) * a.LineCellsPerHour;
        return new("AS-06", "SPC 조기 경보",
            "이상 사건 수 × (인지시간 전−후) × 라인 시간당 셀 × 이상 중 불량률 × 셀 원가",
            R(a.ProcessShiftEventsPerYear * cells * a.DefectRateDuringShift * (double)a.CellManufacturingCost));
    }

    public static ImprovementEffect InventoryReconciliation(RoiAssumptions a) => new(
        "AS-07", "ERP 재고 대사 자동화",
        "월 조정 시간 × 12 × 엔지니어 인건비",
        R(a.MonthlyInventoryAdjustHours * 12 * (double)a.LaborRateEngineer));

    public static ImprovementEffect TerminalDeployment(RoiAssumptions a) => new(
        "AS-08", "단말 배포 자동화",
        "배포 횟수 × (배포시간 전−후) × 엔지니어 인건비",
        R(a.DeploymentsPerYear * (a.DeployHoursBefore - a.DeployHoursAfter) * (double)a.LaborRateEngineer));

    public static ImprovementEffect RegressionDefects(RoiAssumptions a) => new(
        "AS-09", "업무 규칙 테스트화(회귀 결함 감소)",
        "(연 회귀 결함 전−후) × 건당 손실",
        R((a.RegressionDefectsPerYearBefore - a.RegressionDefectsPerYearAfter) * a.CostPerRegressionDefect));

    public static ImprovementEffect IncidentResponse(RoiAssumptions a) => new(
        "AS-12", "장애 대응(MTTR 단축)",
        "장애 수 × (MTTR 전−후) × 라인 시간당 셀 × 영향률 × 공헌이익",
        R(a.IncidentsPerYear * (a.MttrHoursBefore - a.MttrHoursAfter) * a.LineCellsPerHour
          * a.LineImpactDuringIncident * (double)a.CellContributionMargin));
}
