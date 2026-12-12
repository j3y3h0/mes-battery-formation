using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mes.Collector.Configuration;

/// <summary>
/// 수집기 설정(태그 매핑 포함). 설비 주소·태그 주소를 코드가 아니라 설정 파일로 둔다 →
/// 설비 교체·맵 변경 시 재배포 없이 설정만 바꾼다(레거시 EAP 에서 흔한 '하드코딩 주소' 문제의 개선).
/// </summary>
public sealed record CollectorConfig
{
    public string MesBaseUrl { get; init; } = "http://localhost:5080/";
    public int PollIntervalMs { get; init; } = 500;
    public int RequestTimeoutMs { get; init; } = 3000;
    /// <summary>연속 실패 몇 번이면 MES 에 Offline 을 알릴지.</summary>
    public int OfflineAfterFailures { get; init; } = 3;
    /// <summary>디스크 버퍼·체크포인트 위치(20단계).</summary>
    public string BufferDirectory { get; init; } = "collector-buffer";
    public int MaxPending { get; init; } = 100_000;
    /// <summary>MES 운영 지표에 보이는 수집기 이름(라인마다 하나).</summary>
    public string CollectorId { get; init; } = "COL-F1";
    /// <summary>하트비트 간격(report §5-4). MES 는 3배 넘게 끊기면 '하트비트 끊김'으로 본다.</summary>
    public int HeartbeatSeconds { get; init; } = 30;
    public int ReconnectInitialMs { get; init; } = 1000;
    public int ReconnectMaxMs { get; init; } = 30_000;
    public List<EquipmentEndpoint> Equipment { get; init; } = new();
    /// <summary>프로토콜별 태그 맵 이름 → 맵.</summary>
    public Dictionary<string, TagMap> TagMaps { get; init; } = new();

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    public static CollectorConfig Load(string path)
    {
        var cfg = JsonSerializer.Deserialize<CollectorConfig>(File.ReadAllText(path), Json)
                  ?? throw new InvalidDataException($"설정 파일을 읽을 수 없습니다: {path}");
        cfg.Validate();
        return cfg;
    }

    public TagMap TagMapFor(EquipmentEndpoint e) =>
        TagMaps.TryGetValue(e.TagMap, out var m) ? m : throw new InvalidDataException($"{e.Id}: 태그 맵 '{e.TagMap}' 이 없습니다.");

    public void Validate()
    {
        var dup = Equipment.GroupBy(e => e.Id).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) throw new InvalidDataException($"설비 ID 중복: {dup.Key}");
        foreach (var e in Equipment)
        {
            var map = TagMapFor(e);
            map.Validate();
        }
    }
}

public sealed record EquipmentEndpoint
{
    public required string Id { get; init; }
    /// <summary>Charger / AgingRack / OcvIr / Grader</summary>
    public required string Type { get; init; }
    /// <summary>modbus | opcua</summary>
    public string Protocol { get; init; } = "modbus";
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; }
    public byte Unit { get; init; } = 1;
    /// <summary>OPC UA 엔드포인트(21단계).</summary>
    public string? Endpoint { get; init; }
    public string TagMap { get; init; } = "plc-v1";
}

/// <summary>태그 정의: 주소, 워드 수(1/2), 스케일(원시값 ÷ Scale), 부호.</summary>
public sealed record TagDef(int Address, int Words = 1, double Scale = 1, bool Signed = false);

public sealed record TagMap
{
    public Dictionary<string, TagDef> Tags { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public int ResultBase { get; init; }
    public int ResultSlots { get; init; }
    public int ResultStride { get; init; }
    /// <summary>슬롯 내 오프셋 → 측정값 키(스케일 포함).</summary>
    public Dictionary<string, TagDef> ResultFields { get; init; } = new();
    public int EventRingBase { get; init; }
    public int EventRingSize { get; init; }
    public int EventStride { get; init; }

    public static readonly string[] Required =
    {
        TagNames.State, TagNames.AlarmCode, TagNames.CycleCounter, TagNames.EventSeq, TagNames.EquipTimeSec,
        TagNames.TrayId, TagNames.StartRequest, TagNames.StartPermit, TagNames.RecipeNo, TagNames.RecipeVersion,
        TagNames.Heartbeat, TagNames.ResultAck, TagNames.ResultTray,
    };

    public TagDef this[string name] => Tags.TryGetValue(name, out var t) ? t : throw new KeyNotFoundException($"태그 '{name}' 이 맵에 없습니다.");

    public void Validate()
    {
        var missing = Required.Where(r => !Tags.ContainsKey(r)).ToList();
        if (missing.Count > 0) throw new InvalidDataException("필수 태그 누락: " + string.Join(", ", missing));
        if (ResultSlots <= 0 || ResultStride <= 0 || EventRingSize <= 0 || EventStride < 7)
            throw new InvalidDataException("결과/이벤트 영역 설정이 잘못되었습니다.");
        foreach (var (name, f) in ResultFields)
            if (f.Address < 0 || f.Address >= ResultStride) throw new InvalidDataException($"결과 필드 {name} 오프셋이 슬롯 범위를 벗어납니다.");
    }
}

public static class TagNames
{
    public const string State = "STATE";
    public const string AlarmCode = "ALARM_CODE";
    public const string CycleCounter = "CYCLE_COUNTER";
    public const string EventSeq = "EVENT_SEQ";
    public const string EquipTimeSec = "EQUIP_TIME_SEC";
    public const string EquipTimeMs = "EQUIP_TIME_MS";
    public const string TrayId = "TRAY_ID";
    public const string StartRequest = "START_REQUEST";
    public const string StartPermit = "START_PERMIT";
    public const string RecipeNo = "RECIPE_NO";
    public const string RecipeVersion = "RECIPE_VER";
    public const string Heartbeat = "HEARTBEAT";
    public const string ResultAck = "RESULT_ACK";
    public const string ResultTray = "RESULT_TRAY";
    public const string LiveV = "LIVE_V";
    public const string LiveI = "LIVE_I";
    public const string LiveT = "LIVE_T";
    public const string Occupied = "OCCUPIED";

    /// <summary>설정값 태그 → MES 레시피 파라미터 이름.</summary>
    public static readonly IReadOnlyDictionary<string, string> Setpoints = new Dictionary<string, string>
    {
        ["SP_CHG_CURR"] = "ChargeCurrentA",
        ["SP_CHG_CUTOFF"] = "ChargeCutoffV",
        ["SP_DCHG_CURR"] = "DischargeCurrentA",
        ["SP_DCHG_CUTOFF"] = "DischargeCutoffV",
        ["SP_CHAMBER_TEMP"] = "ChamberTempC",
        ["SP_DURATION"] = "DurationMin",
    };
}
