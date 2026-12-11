using System.Globalization;
using Mes.Equipment.Simulator.Model;
using Mes.Equipment.Simulator.Plc;
using Mes.Equipment.Simulator.Plant;

namespace Mes.Equipment.Simulator;

/// <summary>명령줄 옵션. 예: --seed 42 --speed 60 --base-port 5020 --feed-minutes 14.4 --auto-ack --skew CHG-02=90 --misconfig CHG-03 --opcua-port 4840</summary>
public sealed record SimulatorArgs
{
    public int Seed { get; init; } = 42;
    public double Speed { get; init; } = 60;
    public int BasePort { get; init; } = 5020;
    public double? FeedMinutes { get; init; } = 14.4;
    public bool AutoAck { get; init; }
    public Dictionary<string, int> SkewSeconds { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Misconfigured { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Start { get; init; }
    public double? RunMinutes { get; init; }
    /// <summary>OPC UA 서버 포트(0 이면 끔). CHG-01/02 를 노출.</summary>
    public int OpcUaPort { get; init; }
    public string[] OpcUaEquipment { get; init; } = { "CHG-01", "CHG-02" };
    /// <summary>충방전기 결과 파일 출력 폴더(수집기 CurveFileIngestor 가 읽음).</summary>
    public string? CurveDirectory { get; init; }

    public static SimulatorArgs Parse(string[] args)
    {
        var r = new SimulatorArgs();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 값이 없습니다.");
            switch (args[i])
            {
                case "--seed": r = r with { Seed = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                case "--speed": r = r with { Speed = double.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                case "--base-port": r = r with { BasePort = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                case "--feed-minutes":
                    var v = Next();
                    r = r with { FeedMinutes = v == "0" ? null : double.Parse(v, CultureInfo.InvariantCulture) };
                    break;
                case "--auto-ack": r = r with { AutoAck = true }; break;
                case "--start": r = r with { Start = Next() }; break;
                case "--run-minutes": r = r with { RunMinutes = double.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                case "--skew":
                    var kv = Next().Split('=', 2);
                    r.SkewSeconds[kv[0]] = int.Parse(kv[1], CultureInfo.InvariantCulture);
                    break;
                case "--misconfig": r.Misconfigured.Add(Next()); break;
                case "--curve-dir": r = r with { CurveDirectory = Next() }; break;
                case "--opcua-port": r = r with { OpcUaPort = int.Parse(Next(), CultureInfo.InvariantCulture) }; break;
                case "--opcua-equipment": r = r with { OpcUaEquipment = Next().Split(',', StringSplitOptions.RemoveEmptyEntries) }; break;
                default: throw new ArgumentException($"알 수 없는 옵션 {args[i]}");
            }
        }
        return r;
    }

    /// <summary>설비 → Modbus 포트(docs/PLC_MAP.md 표와 같음).</summary>
    public static int PortOffset(string equipmentId) => equipmentId switch
    {
        "CHG-01" => 1, "CHG-02" => 2, "CHG-03" => 3, "CHG-04" => 4,
        "AGR-01" => 11, "AGR-02" => 12, "OCV-01" => 21, "GRD-01" => 31,
        _ => throw new ArgumentOutOfRangeException(nameof(equipmentId), equipmentId, null),
    };

    public PlantOptions ToPlantOptions() => new()
    {
        Seed = Seed,
        FeedInterval = FeedMinutes is { } m ? TimeSpan.FromMinutes(m) : null,
        CurveDirectory = CurveDirectory,
        Equipment = PlcOptions.F1Line(AutoAck).Select(o => o with
        {
            ClockSkew = SkewSeconds.TryGetValue(o.EquipmentId, out var s) ? TimeSpan.FromSeconds(s) : TimeSpan.Zero,
            // 인터록 데모: 정비 후 충전 종지전압을 잘못 둔 설비(MES 기준 4.18~4.22 밖)
            Setpoints = Misconfigured.Contains(o.EquipmentId) ? FormationSetpoints.Standard with { ChargeCutoffV = 4.25 } : o.Setpoints,
        }).ToList(),
    };
}
