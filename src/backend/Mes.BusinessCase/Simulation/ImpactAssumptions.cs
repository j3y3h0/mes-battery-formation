namespace Mes.BusinessCase.Simulation;

/// <summary>
/// 전/후 효과 시뮬레이션(35단계) 입력값. 개인 프로젝트 / 가상 공장 — 모두 **가정**이다.
/// 세 묶음으로 나눈다.
/// (1) 공장에서 '실제로 일어나는 일'(고장·순간정지·알람·레시피 오설정·IR 드리프트·ERP 장애·클레임) — 두 모드에 똑같이 적용(같은 시드).
/// (2) AS-IS 사람·시스템 행동 — AS_IS.md 기준값을 근거로 정한 가정.
/// (3) TO-BE 사람 행동 — TO_BE.md 목표를 근거로 정한 가정(현장 실측 아님). TO-BE 의 '시스템 동작'은 가정이 아니라 실제 도메인 코드가 계산한다.
/// </summary>
public sealed record ImpactAssumptions
{
    public static ImpactAssumptions Default { get; } = new();

    // ── (1) 실제로 일어나는 일 ──
    /// <summary>시뮬레이션 시작(KST 월요일 08:00 — 주간 교대 시작).</summary>
    public DateTimeOffset Start { get; init; } = new(2026, 11, 2, 8, 0, 0, TimeSpan.FromHours(9));
    public int Days { get; init; } = 30;
    /// <summary>설비당 고장(알람) 정지 빈도(/h). 8대 × 24h × 0.05 ≈ 하루 10건.</summary>
    public double FaultsPerHour { get; init; } = 0.05;
    public double FaultMedianMinutes { get; init; } = 20;
    public double FaultLogSigma { get; init; } = 0.9;
    /// <summary>순간정지(2분 미만) 빈도(/h).</summary>
    public double MicroStopsPerHour { get; init; } = 0.4;
    /// <summary>통신 순단(알람 채터링) 빈도(설비당 /일).</summary>
    public double CommGlitchesPerDay { get; init; } = 0.5;
    /// <summary>주입 시나리오: 예방보전 뒤 충방전 전류를 범위 밖(12.0 A, 허용 10.5~11.5)으로 잘못 둔 사건 수.</summary>
    public int RecipeErrorIncidents { get; init; } = 2;
    public double WrongChargeCurrentA { get; init; } = 12.0;
    /// <summary>주입 시나리오: OCV 프로브 마모로 IR 측정값이 서서히 오르는 사건 수(셀 σ 의 배수만큼, 몇 시간에 걸쳐).</summary>
    public int DriftEpisodes { get; init; } = 3;
    public double DriftShiftSigma { get; init; } = 1.5;
    public double DriftRampHours { get; init; } = 6;
    /// <summary>원인을 안 뒤 조치(프로브 교체)까지 시간.</summary>
    public double FixHours { get; init; } = 1;
    public double IrMeanMilliOhm { get; init; } = 0.90;
    public double IrSigmaMilliOhm { get; init; } = 0.02;
    /// <summary>IR 규격 상한(평균 + 2.5σ) — 넘으면 NG.</summary>
    public double IrUslMilliOhm { get; init; } = 0.95;
    public int TraysPerDay { get; init; } = 100;
    public int ErpOutages { get; init; } = 3;
    public double ErpOutageMinHours { get; init; } = 1;
    public double ErpOutageMaxHours { get; init; } = 4;
    public int Claims { get; init; } = 20;
    public double ClaimDelayMinDays { get; init; } = 14;
    public double ClaimDelayMaxDays { get; init; } = 60;
    /// <summary>순환 트레이 수(에이징 72h × 100/일 + 여유).</summary>
    public int TrayPool { get; init; } = 450;
    /// <summary>재고 대사 키(품목×저장위치) 수와 키별 하루 이동 건수.</summary>
    public int InventoryKeys { get; init; } = 6;
    public int MovementsPerKeyPerDay { get; init; } = 100;

    // ── (2) AS-IS 행동(AS_IS.md 기준값 근거) ──
    /// <summary>
    /// 교대 끝에 기억으로 적는 비가동: 15분 미만은 잘 안 적고, 긴 정지는 대체로 적는다.
    /// **보정값**: AS_IS.md 기준값(기록률 55%, 미분류 45%)이 나오도록 맞춘 값이라 AS-IS 의 이 두 KPI 는 '결과'가 아니라 '입력'이다.
    /// </summary>
    public double AsIsWriteProbShort { get; init; } = 0.25;
    public double AsIsWriteProbLong { get; init; } = 0.72;
    /// <summary>적더라도 '기타'로 적는 비율(보정값, 위와 같음).</summary>
    public double AsIsUnclassifiedProb { get; init; } = 0.15;
    /// <summary>품질 일보 검토(매일 09:00, 전 생산일)에서 NG 율이 이 값을 넘으면 이상으로 인지.</summary>
    public double AsIsNgReviewThreshold { get; init; } = 0.02;
    /// <summary>역추적 소요: 매핑이 남아 있으면 화면+엑셀, 덮어써졌으면 설비 PC 로그·종이 기록까지(AS_IS 3h).</summary>
    public double AsIsTraceHoursMapped { get; init; } = 0.5;
    public double AsIsTraceHoursLost { get; init; } = 3.0;
    /// <summary>재고 실적: 매일 06:00 배치 1회, 실패 시 재시도 없음. 이동 1건당 중복 전송·수기 정정 오류 확률.</summary>
    public double AsIsDuplicateProb { get; init; } = 0.0005;
    public double AsIsManualErrorProb { get; init; } = 0.0005;

    // ── (3) TO-BE 사람 행동(TO_BE.md 목표 근거, 실측 아님) ──
    /// <summary>단말 사유 요청에 기한(30분) 안 응답 / 늦게 응답 / 끝내 미입력.</summary>
    public double ToBeOnTimeProb { get; init; } = 0.90;
    public double ToBeLateProb { get; init; } = 0.06;
    public double ToBeUnclassifiedProb { get; init; } = 0.03;
    /// <summary>역추적: API 조회(24단계 실측 0.8 ms) + 결과 확인 시간.</summary>
    public double ToBeTraceMinutes { get; init; } = 5;
    /// <summary>ERP 업무 거절(실패 큐) 확률과 사람이 처리하는 데 걸리는 시간.</summary>
    public double ToBeRejectProb { get; init; } = 0.0002;
    public double ToBeRejectResolveHours { get; init; } = 6;
}
