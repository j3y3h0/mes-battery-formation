namespace Mes.Equipment.Protocols;

/// <summary>
/// 가상 PLC 홀딩 레지스터 맵(16bit). docs/PLC_MAP.md 와 1:1.
/// 설계 포인트: 폴링 사이에 지나간 짧은 상태 변화·사이클 완료를 놓치지 않도록 **이벤트 링버퍼**(EVT_*)를 둔다.
/// 결과 레지스터는 수집기가 RESULT_ACK 에 사이클 카운터를 쓸 때까지 유지된다(핸드셰이크).
/// </summary>
public static class RegisterMap
{
    public const int State = 0;
    public const int AlarmCode = 1;
    public const int CycleCounter = 2;     // uint32 (2..3)
    public const int EventSeq = 4;         // uint32 (4..5) 마지막 이벤트 번호
    public const int EquipTimeSec = 6;     // uint32 (6..7) 설비 시계 unix 초
    public const int EquipTimeMs = 8;
    public const int TrayId = 10;          // T0042 → 42
    public const int StartRequest = 11;    // 1 = 시작 허가 요청 중
    public const int StartPermit = 12;     // 수집기 쓰기: 1 허가, 2 거부
    public const int RecipeNo = 13;        // 1 = RCP-FORM-P55
    public const int RecipeVersion = 14;
    public const int Heartbeat = 15;       // 매 틱 +1 (통신 감시)
    public const int ResultAck = 16;       // uint32 (16..17) 수집기 쓰기: 읽어 간 사이클 카운터(하위 워드 쓰기 시 반영)
    public const int ResultTray = 18;      // 현재 게시된 결과의 트레이 번호

    public const int SetpointBase = 20;    // 20..25 (스케일 아래)
    public const int SpChargeCurrent = 20;    // A × 100
    public const int SpChargeCutoff = 21;     // V × 1000
    public const int SpDischargeCurrent = 22; // A × 100
    public const int SpDischargeCutoff = 23;  // V × 1000
    public const int SpChamberTemp = 24;      // ℃ × 10
    public const int SpDuration = 25;         // min

    public const int LiveVoltage = 40;     // V × 1000
    public const int LiveCurrent = 41;     // A × 100 (signed)
    public const int LiveTemp = 42;        // ℃ × 10
    public const int OccupiedSlots = 43;   // 에이징 랙 점유 트레이 수

    public const int ResultBase = 100;     // 슬롯 s(1..32): 100 + (s-1)*4 + {0 용량×100, 1 OCV0×10000, 2 OCV1×10000, 3 IR×1000}
    public const int ResultSlots = 32;
    public const int ResultStride = 4;

    public const int EventRingBase = 300;  // 16 × 7
    public const int EventRingSize = 16;
    public const int EventStride = 7;      // [seqHi, seqLo, type, tray, arg, timeHi, timeLo]

    public const int Size = 512;

    public static int ResultAddress(int slot, int field) => ResultBase + ((slot - 1) * ResultStride) + field;

    public static int EventAddress(long seq) => EventRingBase + (int)((seq - 1) % EventRingSize) * EventStride;

    public static (ushort Hi, ushort Lo) Split(uint v) => ((ushort)(v >> 16), (ushort)(v & 0xFFFF));

    public static uint Join(ushort hi, ushort lo) => ((uint)hi << 16) | lo;

    public static int TrayNumber(string trayId) => int.Parse(trayId.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);

    public static string TrayIdOf(int number) => $"T{number:D4}";
}

/// <summary>링버퍼 이벤트 종류(PLC 측 코드).</summary>
public enum PlcEventType : ushort
{
    StateChanged = 1,
    TrayLoaded = 2,
    CycleCompleted = 3,
    AlarmRaised = 4,
    AlarmCleared = 5,
    StartRequested = 6,
}

/// <summary>PLC 알람 번호 ↔ MES 알람 코드.</summary>
public static class PlcAlarmCodes
{
    public static readonly IReadOnlyDictionary<ushort, string> Map = new Dictionary<ushort, string>
    {
        [1] = "CHG_OVERTEMP",
        [2] = "CHG_COOLING_FAIL",
        [3] = "CHG_CH_VOLT_DEV",
        [4] = "CHG_CH_CURR_DEV",
        [5] = "CHG_CONTACT_NG",
        [6] = "AGR_TEMP_DEV",
        [7] = "OCV_PROBE_NG",
        [8] = "GRD_JAM",
        [9] = "DOOR_OPEN",
    };

    public static string ToCode(ushort n) => Map.TryGetValue(n, out var c) ? c : $"PLC_ALARM_{n}";
}

/// <summary>레시피 번호 ↔ 코드(설비는 번호만 안다).</summary>
public static class PlcRecipes
{
    public static readonly IReadOnlyDictionary<ushort, string> Map = new Dictionary<ushort, string> { [1] = "RCP-FORM-P55" };

    public static string? ToCode(ushort n) => Map.TryGetValue(n, out var c) ? c : null;
}
