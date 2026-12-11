namespace Mes.Domain.Monitoring;

/// <summary>
/// 설비 상태(가상 PLC 상태 머신과 동일 코드값 — docs/PLC_MAP.md 의 STATE 레지스터).
/// 대기 → 가동 → 완료 → (대기) / 어디서든 → 알람 → 정비 → 대기.
/// </summary>
public enum EquipmentState
{
    Idle = 0,         // 대기(투입 기다림)
    Running = 1,      // 가동
    Completed = 2,    // 사이클 완료(배출 대기)
    Alarm = 3,        // 알람 정지
    Maintenance = 4,  // 정비
    Offline = 9,      // 통신 두절(수집기 판단)
}

public static class EquipmentStateExtensions
{
    /// <summary>비가동(정지)으로 보는 상태. 대기·완료는 정지가 아니라 '투입 대기 손실'(성능 측면)로 본다.</summary>
    public static bool IsDown(this EquipmentState s) => s is EquipmentState.Alarm or EquipmentState.Maintenance or EquipmentState.Offline;
}
