using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Equipment.Simulator.Model;
using Mes.Equipment.Simulator.Plc;

namespace Mes.Equipment.Simulator.Plant;

public sealed record PlantOptions
{
    public int Seed { get; init; } = 42;
    /// <summary>자동 투입 간격(조립동에서 트레이 도착). null 이면 외부(EnqueueTray)로만 투입.</summary>
    public TimeSpan? FeedInterval { get; init; }
    public int FeedStartNumber { get; init; } = 1;
    /// <summary>공정 간 이송 시간.</summary>
    public TimeSpan TransportDelay { get; init; } = TimeSpan.FromMinutes(5);
    public CellDistribution Cells { get; init; } = CellDistribution.Default;
    public IReadOnlyList<PlcOptions> Equipment { get; init; } = PlcOptions.F1Line();
    /// <summary>충방전기 결과 파일(원시 곡선) 출력 폴더. null 이면 쓰지 않음(22단계).</summary>
    public string? CurveDirectory { get; init; }
    public int CurveIntervalSeconds { get; init; } = 10;
}

/// <summary>
/// 라인 전체 시뮬레이터: 설비별 가상 PLC + 트레이 흐름(충방전 → 에이징 → OCV/IR → 그레이딩 → 출하).
/// 모든 설비의 내부 타이머와 이송 큐를 하나의 시간축에서 시각 순서대로 처리한다(결정성).
/// </summary>
public sealed class PlantSimulator
{
    private static readonly EquipmentType[] Flow = { EquipmentType.Charger, EquipmentType.AgingRack, EquipmentType.OcvIr, EquipmentType.Grader };
    private readonly List<(DateTimeOffset At, long Order, EquipmentType Target, string TrayId)> _transit = new();
    private long _order;
    private int _nextFeed;
    private DateTimeOffset? _nextFeedAt;
    private DateTimeOffset _now;

    public PlantSimulator(PlantOptions options, DateTimeOffset start)
    {
        Options = options;
        _now = start;
        Trays = new TrayCatalog(options.Seed, options.Cells);
        Plcs = options.Equipment.Select(o => new VirtualPlc(o, options.Seed, start, Trays)).ToList();
        foreach (var p in Plcs)
        {
            p.TrayUnloaded += OnUnloaded;
            p.TrayRejected += (plc, tray, at) => Rejected.Add((tray, plc.EquipmentId, at));
            if (options.CurveDirectory is { } dir && p.Options.Type == Mes.Domain.MasterData.EquipmentType.Charger)
            {
                p.JobFinished += (plc, job, _) => CurveFiles.Add(CurveFileWriter.Write(dir, options.Seed, plc.EquipmentId, Trays.Get(job.TrayId),
                    job.StartedAt!.Value + plc.ClockSkew, plc.Setpoints, options.CurveIntervalSeconds));
            }
        }
        _nextFeed = options.FeedStartNumber;
        if (options.FeedInterval is not null) _nextFeedAt = start;
    }

    public PlantOptions Options { get; }
    public TrayCatalog Trays { get; }
    public IReadOnlyList<VirtualPlc> Plcs { get; }
    public DateTimeOffset Now => _now;
    public List<(string TrayId, string EquipmentId, DateTimeOffset At)> Rejected { get; } = new();
    public List<(string TrayId, DateTimeOffset At)> Shipped { get; } = new();
    public List<string> CurveFiles { get; } = new();

    /// <summary>대기 중(이송·투입 대기) 트레이 수.</summary>
    public int Waiting => _transit.Count;

    public VirtualPlc this[string equipmentId] => Plcs.Single(p => p.EquipmentId == equipmentId);

    /// <summary>외부에서 트레이 투입(데모 드라이버가 MES 에 입고 등록한 뒤 호출).</summary>
    public void EnqueueTray(string trayId, DateTimeOffset? at = null) =>
        _transit.Add((at ?? _now, _order++, EquipmentType.Charger, trayId));

    /// <summary>now 까지 진행. 외부 쓰기는 시작 시점에 반영.</summary>
    public void Tick(DateTimeOffset now)
    {
        foreach (var p in Plcs) p.ApplyExternalWrites();
        ProcessPlant(_now); // 이미 도착해 있던 트레이(외부 투입 등)를 먼저 넣는다
        var guard = 0;
        while (true)
        {
            var due = NextDue();
            if (due > now) break;
            if (++guard > 10_000_000) throw new InvalidOperationException("플랜트 타이머가 진행되지 않습니다.");
            var t = due < _now ? _now : due;
            foreach (var p in Plcs) p.AdvanceTo(t);
            _now = t;
            ProcessPlant(t);
        }
        foreach (var p in Plcs) p.AdvanceTo(now);
        _now = now;
        ProcessPlant(now);
    }

    private DateTimeOffset NextDue()
    {
        var next = DateTimeOffset.MaxValue;
        foreach (var p in Plcs)
        {
            var d = p.NextDueAt();
            if (d < next) next = d;
        }
        if (_nextFeedAt is { } f && f < next) next = f;
        foreach (var (at, _, target, _) in _transit)
            if (at < next && at > _now && HasCapacity(target)) next = at;
        return next;
    }

    private bool HasCapacity(EquipmentType t) => Plcs.Any(p => p.Options.Type == t && p.FreeCapacity > 0);

    private void ProcessPlant(DateTimeOffset t)
    {
        if (_nextFeedAt is { } f && f <= t && Options.FeedInterval is { } iv)
        {
            while (_nextFeedAt <= t)
            {
                EnqueueTray(Protocols.RegisterMap.TrayIdOf(_nextFeed++), _nextFeedAt);
                _nextFeedAt += iv;
            }
        }
        // 도착한 트레이를 빈 설비에 투입(도착 순, 설비는 여유가 큰 순 → ID 순)
        foreach (var item in _transit.Where(x => x.At <= t).OrderBy(x => x.At).ThenBy(x => x.Order).ToList())
        {
            var target = Plcs.Where(p => p.Options.Type == item.Target && p.FreeCapacity > 0)
                .OrderByDescending(p => p.FreeCapacity).ThenBy(p => p.EquipmentId, StringComparer.Ordinal).FirstOrDefault();
            if (target is null) continue;
            if (target.TryLoad(item.TrayId, t)) _transit.Remove(item);
        }
    }

    private void OnUnloaded(VirtualPlc plc, string trayId, DateTimeOffset at)
    {
        var idx = Array.IndexOf(Flow, plc.Options.Type);
        if (idx < 0 || idx == Flow.Length - 1)
        {
            Shipped.Add((trayId, at));
            return;
        }
        _transit.Add((at + Options.TransportDelay, _order++, Flow[idx + 1], trayId));
    }
}
