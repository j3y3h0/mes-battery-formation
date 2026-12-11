using Mes.Equipment.Protocols;

namespace Mes.Equipment.OpcUa;

/// <summary>
/// 가상 PLC 레지스터 → OPC UA 노드 이름·공학 단위 변환(설비 벤더 쪽 매핑에 해당).
/// 노드 ID: ns=urn:mes-battery:plc;s={설비}.{태그}. 스칼라는 Double(공학 단위), 링버퍼는 Int32[] 원시 워드, 결과는 Double[](슬롯×필드).
/// 실제 OPC UA 설비는 알람을 A&amp;C 이벤트로, 값 변화를 구독(Subscription)으로 주지만, 여기서는 Modbus 와 같은 결과를 비교하려고
/// 같은 의미의 데이터(링버퍼·핸드셰이크)를 노드로 노출한다(docs/PROTOCOLS.md).
/// </summary>
public static class PlcNodeLayout
{
    public const string NamespaceUri = "urn:mes-battery:plc";
    public const string EventRing = "EVENT_RING";
    public const string Results = "RESULTS";

    public sealed record ScalarTag(string Name, int Address, int Words, double Scale, bool Signed, bool Writable);

    public static readonly IReadOnlyList<ScalarTag> Scalars = new ScalarTag[]
    {
        new("STATE", RegisterMap.State, 1, 1, false, false),
        new("ALARM_CODE", RegisterMap.AlarmCode, 1, 1, false, false),
        new("CYCLE_COUNTER", RegisterMap.CycleCounter, 2, 1, false, false),
        new("EVENT_SEQ", RegisterMap.EventSeq, 2, 1, false, false),
        new("EQUIP_TIME_SEC", RegisterMap.EquipTimeSec, 2, 1, false, false),
        new("EQUIP_TIME_MS", RegisterMap.EquipTimeMs, 1, 1, false, false),
        new("TRAY_ID", RegisterMap.TrayId, 1, 1, false, false),
        new("START_REQUEST", RegisterMap.StartRequest, 1, 1, false, false),
        new("START_PERMIT", RegisterMap.StartPermit, 1, 1, false, true),
        new("RECIPE_NO", RegisterMap.RecipeNo, 1, 1, false, false),
        new("RECIPE_VER", RegisterMap.RecipeVersion, 1, 1, false, false),
        new("HEARTBEAT", RegisterMap.Heartbeat, 1, 1, false, false),
        new("RESULT_ACK", RegisterMap.ResultAck, 2, 1, false, true),
        new("RESULT_TRAY", RegisterMap.ResultTray, 1, 1, false, false),
        new("SP_CHG_CURR", RegisterMap.SpChargeCurrent, 1, 100, false, false),
        new("SP_CHG_CUTOFF", RegisterMap.SpChargeCutoff, 1, 1000, false, false),
        new("SP_DCHG_CURR", RegisterMap.SpDischargeCurrent, 1, 100, false, false),
        new("SP_DCHG_CUTOFF", RegisterMap.SpDischargeCutoff, 1, 1000, false, false),
        new("SP_CHAMBER_TEMP", RegisterMap.SpChamberTemp, 1, 10, false, false),
        new("SP_DURATION", RegisterMap.SpDuration, 1, 1, false, false),
        new("LIVE_V", RegisterMap.LiveVoltage, 1, 1000, false, false),
        new("LIVE_I", RegisterMap.LiveCurrent, 1, 100, true, false),
        new("LIVE_T", RegisterMap.LiveTemp, 1, 10, false, false),
        new("OCCUPIED", RegisterMap.OccupiedSlots, 1, 1, false, false),
    };

    /// <summary>결과 필드 순서와 스케일(슬롯 내 오프셋 0..3).</summary>
    public static readonly IReadOnlyList<(string Key, double Scale)> ResultFields = new[]
    {
        ("CapacityAh", 100.0), ("Ocv0V", 10000.0), ("Ocv1V", 10000.0), ("IrMilliOhm", 1000.0),
    };

    public static string NodeName(string equipmentId, string tag) => $"{equipmentId}.{tag}";

    public static double ReadScalar(IRegisterBankReader bank, ScalarTag t)
    {
        var r = bank.Read(t.Address, t.Words);
        double raw = t.Words == 2 ? ((long)r[0] << 16) | r[1] : t.Signed ? (short)r[0] : r[0];
        return raw / t.Scale;
    }

    public static ushort[] Encode(ScalarTag t, double value)
    {
        var raw = (long)Math.Round(value * t.Scale);
        return t.Words == 2 ? new[] { (ushort)(raw >> 16), (ushort)(raw & 0xFFFF) } : new[] { unchecked((ushort)raw) };
    }
}

/// <summary>읽기 전용 레지스터 접근(서버가 RegisterBank 에 의존하지 않도록).</summary>
public interface IRegisterBankReader
{
    ushort[] Read(int address, int count);
    void Write(int address, IReadOnlyList<ushort> values);
}

public sealed class RegisterBankAdapter : IRegisterBankReader
{
    private readonly Protocols.Modbus.IRegisterBank _bank;

    public RegisterBankAdapter(Protocols.Modbus.IRegisterBank bank) => _bank = bank;

    public ushort[] Read(int address, int count) => _bank.Read(address, count);

    public void Write(int address, IReadOnlyList<ushort> values) => _bank.Write(address, values);
}
