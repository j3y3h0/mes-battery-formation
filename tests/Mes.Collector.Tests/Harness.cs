using Mes.Collector.Agent;
using Mes.Collector.Channels;
using Mes.Collector.Configuration;
using Mes.Collector.MesApi;
using Mes.Collector.Reliability;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Equipment.Protocols.Modbus;
using Mes.Equipment.Simulator.Plant;
using Mes.Equipment.Simulator.Plc;

namespace Mes.Collector.Tests;

/// <summary>
/// 가상 라인(시뮬레이터) + 설비별 Modbus TCP 서버(임의 포트) + 수집 에이전트를 한 시계로 묶는다.
/// Step: 시뮬레이션 시각을 진행 → 에이전트 폴링(실제 TCP 왕복).
/// </summary>
public sealed class SimHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly List<ModbusTcpServer> _servers = new();

    public SimHarness(IMesGateway mes, PlantOptions? options = null, IEventSink? sink = null, ManualClock? clock = null, IEnumerable<string>? only = null)
    {
        Clock = clock ?? new ManualClock(T0);
        Mes = mes;
        Plant = new PlantSimulator(options ?? new PlantOptions
        {
            Seed = 42,
            Equipment = PlcOptions.F1Line().Select(o => o with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).ToList(),
        }, Clock.UtcNow);
        Config = CollectorConfig.Load(Path.Combine(AppContext.BaseDirectory, "config", "collector.F1.json"));
        Sink = sink ?? new DirectSink(mes);
        var filter = only?.ToHashSet();
        foreach (var plc in Plant.Plcs)
        {
            var server = new ModbusTcpServer(plc.Bank, 0);
            server.Start();
            _servers.Add(server);
            Servers[plc.EquipmentId] = server;
            if (filter is not null && !filter.Contains(plc.EquipmentId)) continue;
            Agents[plc.EquipmentId] = NewAgent(plc.EquipmentId);
        }
    }

    public ManualClock Clock { get; }
    public IMesGateway Mes { get; }
    public IEventSink Sink { get; }
    public PlantSimulator Plant { get; }
    public CollectorConfig Config { get; }
    public Dictionary<string, ModbusTcpServer> Servers { get; } = new();
    public Dictionary<string, EquipmentAgent> Agents { get; } = new();
    public List<string> Logs { get; } = new();

    public EquipmentAgent NewAgent(string equipmentId, long startAfterSeq = 0, ICheckpointStore? checkpoints = null)
    {
        var ep = Config.Equipment.Single(e => e.Id == equipmentId) with { Port = Servers[equipmentId].Port };
        var ch = new ModbusEquipmentChannel(ep, Config.TagMapFor(ep));
        return new EquipmentAgent(ep.Id, ep.Type, ch, Sink, Mes, Clock, Config.OfflineAfterFailures, startAfterSeq, checkpoints)
        {
            Log = m => { lock (Logs) Logs.Add(m); },
        };
    }

    public VirtualPlc Plc(string id) => Plant[id];

    /// <summary>시뮬레이션을 step 간격으로 total 만큼 진행. 매 step 마다 모든 에이전트가 한 번 폴링.</summary>
    public async Task RunAsync(TimeSpan total, TimeSpan step, Func<DateTimeOffset, Task>? each = null)
    {
        var end = Clock.UtcNow + total;
        while (Clock.UtcNow < end)
        {
            var next = Clock.UtcNow + step;
            if (next > end) next = end;
            Clock.Set(next);
            Plant.Tick(next);
            await PollAllAsync();
            if (each is not null) await each(next);
        }
    }

    public async Task PollAllAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        foreach (var a in Agents.Values) await a.PollOnceAsync(cts.Token);
        // 수집기가 쓴 값(허가·ACK)을 PLC 가 바로 반영하도록 같은 시각으로 한 번 더 틱
        Plant.Tick(Clock.UtcNow);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _servers) await s.DisposeAsync();
    }
}

/// <summary>MES 대역: 받은 이벤트 기록, 허가 결정 함수, 장애 주입.</summary>
public sealed class FakeMes : IMesGateway
{
    private readonly HashSet<string> _keys = new();

    public List<EquipmentEventDto> Events { get; } = new();
    public List<EquipmentEventDto> Duplicates { get; } = new();
    public List<StartPermitRequest> PermitRequests { get; } = new();
    public Func<StartPermitRequest, StartPermitResponse> Decide { get; set; } = _ => new(true, Array.Empty<string>(), 1);
    public bool Down { get; set; }

    public Task<EquipmentEventResult> SendEventAsync(EquipmentEventDto e, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("MES down");
        lock (_keys)
        {
            if (!_keys.Add(e.IdempotencyKey))
            {
                Duplicates.Add(e);
                return Task.FromResult(new EquipmentEventResult(e.IdempotencyKey, EventHandleOutcome.Duplicate));
            }
            Events.Add(e);
        }
        return Task.FromResult(new EquipmentEventResult(e.IdempotencyKey, EventHandleOutcome.Processed));
    }

    public Task<StartPermitResponse> RequestStartPermitAsync(StartPermitRequest req, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("MES down");
        PermitRequests.Add(req);
        return Task.FromResult(Decide(req));
    }

    public List<MeasurementBatchDto> Batches { get; } = new();
    private readonly HashSet<string> _batchIds = new();
    /// <summary>n번째 배치 호출에서 장애(테스트용).</summary>
    public int? FailMeasurementCallAt { get; set; }
    private int _measurementCalls;

    public Task<MeasurementBatchResult> SendMeasurementsAsync(MeasurementBatchDto batch, CancellationToken ct)
    {
        if (Down || ++_measurementCalls == FailMeasurementCallAt) throw new HttpRequestException("MES down");
        lock (_batchIds)
        {
            if (!_batchIds.Add(batch.BatchId)) return Task.FromResult(new MeasurementBatchResult(batch.BatchId, EventHandleOutcome.Duplicate, 0, 0));
            Batches.Add(batch);
        }
        return Task.FromResult(new MeasurementBatchResult(batch.BatchId, EventHandleOutcome.Processed, batch.Points.Count, 0));
    }

    public IEnumerable<EquipmentEventDto> Of(string eq, EquipmentEventType t) => Events.Where(e => e.EquipmentId == eq && e.Type == t);
}
