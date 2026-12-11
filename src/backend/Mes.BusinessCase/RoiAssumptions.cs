namespace Mes.BusinessCase;

/// <summary>
/// ROI 계산 가정값. 모든 값은 **가정값**이며 docs/business/ROI.md 의 "가정값 표"와 1:1 로 대응한다.
/// 금액 단위: 원(KRW).
/// </summary>
public sealed record RoiAssumptions
{
    // ---- 공장 운영 (FACTORY.md) ----
    public int Chargers { get; init; } = 4;
    public int BaysPerCharger { get; init; } = 8;
    public int CellsPerTray { get; init; } = 32;
    public double FormationCycleHours { get; init; } = 6.5;
    public double AnnualPlannedHoursPerCharger { get; init; } = 8760 - (52 * 4); // 주 1회 4h PM 제외
    public double UnplannedDowntimeRatio { get; init; } = 0.12;
    public int ShiftsPerDay { get; init; } = 2;
    public int OperatingDaysPerYear { get; init; } = 365;
    public double LineCellsPerHour { get; init; } = 3200.0 / 24;

    // ---- 단가 ----
    public decimal LaborRateField { get; init; } = 30_000m;      // 현장(작업자·반장) 시간당
    public decimal LaborRateEngineer { get; init; } = 45_000m;   // 엔지니어·관리 시간당
    public decimal CellManufacturingCost { get; init; } = 25_000m;
    public decimal CellContributionMargin { get; init; } = 7_000m; // 판매가 32,000 − 원가 25,000
    public decimal ReinspectionCostPerCell { get; init; } = 300m;

    // ---- AS-01 ----
    public double DailyReportMinutesPerShift { get; init; } = 40;
    // ---- AS-02 ----
    public double DowntimeReductionFromPareto { get; init; } = 0.10;
    // ---- AS-03 ----
    public int AlarmCausedStopsPerYear { get; init; } = 300;
    public double CriticalAckDelayBeforeMin { get; init; } = 22;
    public double CriticalAckDelayAfterMin { get; init; } = 5;
    // ---- AS-04 ----
    public int ClaimsPerYear { get; init; } = 36;
    public double TraceHoursBefore { get; init; } = 3.0;
    public double TraceHoursAfter { get; init; } = 0.1;
    public int QuarantineCellsBefore { get; init; } = 3200;
    public int QuarantineCellsAfter { get; init; } = 640;
    // ---- AS-05 ----
    public int RecipeMisconfigPerYear { get; init; } = 2;
    public int CellsAffectedPerMisconfig { get; init; } = 2000;
    public double ScrapRateOfAffectedCells { get; init; } = 0.30;
    // ---- AS-06 ----
    public int ProcessShiftEventsPerYear { get; init; } = 6;
    public double DetectHoursBefore { get; init; } = 36;
    public double DetectHoursAfter { get; init; } = 1;
    public double DefectRateDuringShift { get; init; } = 0.05;
    // ---- AS-07 ----
    public double MonthlyInventoryAdjustHours { get; init; } = 16;
    // ---- AS-08 ----
    public int DeploymentsPerYear { get; init; } = 12;
    public double DeployHoursBefore { get; init; } = 5.0;
    public double DeployHoursAfter { get; init; } = 0.5;
    // ---- AS-09 ----
    public int RegressionDefectsPerYearBefore { get; init; } = 12;
    public int RegressionDefectsPerYearAfter { get; init; } = 4;
    public decimal CostPerRegressionDefect { get; init; } = 2_000_000m;
    // ---- AS-12 ----
    public int IncidentsPerYear { get; init; } = 6;
    public double MttrHoursBefore { get; init; } = 4.0;
    public double MttrHoursAfter { get; init; } = 0.5;
    public double LineImpactDuringIncident { get; init; } = 0.5;

    // ---- 투자 ----
    public decimal InitialInvestment { get; init; } = 300_000_000m;
    public decimal AnnualOperatingCost { get; init; } = 30_000_000m;
    public double DiscountRate { get; init; } = 0.05;
    public int HorizonYears { get; init; } = 3;

    /// <summary>충방전기 1대의 시간당 셀 생산량 = 베이 × 셀/트레이 ÷ 사이클 시간</summary>
    public double ChargerCellsPerHour => BaysPerCharger * CellsPerTray / FormationCycleHours;
}
