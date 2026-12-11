using Mes.Domain.MasterData;
using Mes.Equipment.Simulator.Model;

namespace Mes.Equipment.Simulator.Plc;

/// <summary>가상 PLC 1대(= MES 설비 1대) 설정. 기본값은 FACTORY.md 의 F1 라인(가정값).</summary>
public sealed record PlcOptions
{
    public required string EquipmentId { get; init; }
    public required EquipmentType Type { get; init; }
    /// <summary>동시에 처리할 수 있는 트레이 수(충방전기 8베이, 에이징 랙 300슬롯 → 트레이 단위로 단순화).</summary>
    public int Capacity { get; init; } = 1;
    /// <summary>공정 시간(충방전기는 setpoint DurationMin 을 씀).</summary>
    public TimeSpan BaseCycle { get; init; } = TimeSpan.FromMinutes(3);
    /// <summary>투입·배출·접촉 확인 등 부대 시간.</summary>
    public TimeSpan Overhead { get; init; } = TimeSpan.Zero;
    public TimeSpan CycleJitterSd { get; init; } = TimeSpan.Zero;
    /// <summary>시작 전 MES 시작 허가(레시피 인터록) 필요 여부 — 충방전기만.</summary>
    public bool RequirePermit { get; init; }
    /// <summary>가동 중 고장 발생률(건/가동시간). 지수분포로 다음 고장 시각을 미리 뽑는다.</summary>
    public double FaultRatePerHour { get; init; }
    /// <summary>순간정지(문 열림 등, 2분 미만) 발생률.</summary>
    public double MicroStopRatePerHour { get; init; }
    public IReadOnlyList<ushort> FaultAlarms { get; init; } = Array.Empty<ushort>();
    /// <summary>알람 발생 → 보전 도착까지(분) 균등분포 범위.</summary>
    public (double Min, double Max) ResponseMinutes { get; init; } = (3, 15);
    /// <summary>정비 시간(분) 균등분포 범위.</summary>
    public (double Min, double Max) RepairMinutes { get; init; } = (10, 60);
    /// <summary>설비 시계 오차(수집기가 보정해야 함, 20단계).</summary>
    public TimeSpan ClockSkew { get; init; } = TimeSpan.Zero;
    public FormationSetpoints Setpoints { get; init; } = FormationSetpoints.Standard;
    public ushort RecipeNo { get; init; } = 1;
    public ushort RecipeVersion { get; init; } = 1;
    /// <summary>수집기 없이 단독 실행할 때: 결과를 스스로 확인(ACK)·시작 허가.</summary>
    public bool AutoAck { get; init; }
    public TimeSpan AutoAckDelay { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>품질 드리프트 시나리오(SPC 데모): 사이클마다 IR 측정치에 더할 값(mΩ).</summary>
    public double IrDriftPerCycle { get; init; }
    public long DriftStartCycle { get; init; } = long.MaxValue;
    /// <summary>측정 노이즈(표준편차).</summary>
    public double OcvNoiseV { get; init; } = 0.0003;
    public double IrNoiseMilliOhm { get; init; } = 0.01;
    public double CapacityNoiseAh { get; init; } = 0.02;

    /// <summary>F1 라인 표준 구성(8대). 포트는 docs/PLC_MAP.md 참고.</summary>
    public static IReadOnlyList<PlcOptions> F1Line(bool autoAck = false) => new[]
    {
        Charger("CHG-01", autoAck), Charger("CHG-02", autoAck), Charger("CHG-03", autoAck), Charger("CHG-04", autoAck),
        Aging("AGR-01", autoAck), Aging("AGR-02", autoAck),
        new PlcOptions
        {
            EquipmentId = "OCV-01", Type = EquipmentType.OcvIr, BaseCycle = TimeSpan.FromMinutes(3),
            CycleJitterSd = TimeSpan.FromSeconds(10), FaultRatePerHour = 0.01, MicroStopRatePerHour = 0.2,
            FaultAlarms = new ushort[] { 7 }, AutoAck = autoAck,
        },
        new PlcOptions
        {
            EquipmentId = "GRD-01", Type = EquipmentType.Grader, BaseCycle = TimeSpan.FromMinutes(4),
            CycleJitterSd = TimeSpan.FromSeconds(10), FaultRatePerHour = 0.02, MicroStopRatePerHour = 0.3,
            FaultAlarms = new ushort[] { 8 }, AutoAck = autoAck,
        },
    };

    public static PlcOptions Charger(string id, bool autoAck = false) => new()
    {
        EquipmentId = id, Type = EquipmentType.Charger, Capacity = 8, Overhead = TimeSpan.FromMinutes(30),
        CycleJitterSd = TimeSpan.FromMinutes(3), RequirePermit = true, FaultRatePerHour = 0.01, MicroStopRatePerHour = 0.05,
        FaultAlarms = new ushort[] { 1, 2, 3, 4, 5 }, AutoAck = autoAck,
    };

    public static PlcOptions Aging(string id, bool autoAck = false) => new()
    {
        EquipmentId = id, Type = EquipmentType.AgingRack, Capacity = 300, BaseCycle = TimeSpan.FromHours(72),
        CycleJitterSd = TimeSpan.FromMinutes(10), FaultRatePerHour = 0.001, FaultAlarms = new ushort[] { 6 }, AutoAck = autoAck,
        RepairMinutes = (20, 90),
    };

    public TimeSpan NominalCycle => Type == EquipmentType.Charger ? TimeSpan.FromMinutes(Setpoints.DurationMin) + Overhead : BaseCycle + Overhead;
}
