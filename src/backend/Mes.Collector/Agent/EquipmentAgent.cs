using Mes.Collector.Channels;
using Mes.Collector.MesApi;
using Mes.Collector.Reliability;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Mes.Equipment.Protocols;

namespace Mes.Collector.Agent;

/// <summary>MES 로 보낼 이벤트를 '안전하게 받아 줄' 대상. 19단계: MES 직접 전송, 20단계: 디스크 버퍼(저장=수락).</summary>
public interface IEventSink
{
    /// <summary>반환되면 이벤트가 유실되지 않음이 보장된 것(MES 처리 완료 또는 디스크 기록 완료).</summary>
    Task SubmitAsync(EquipmentEventDto e, CancellationToken ct);
}

public sealed class DirectSink : IEventSink
{
    private readonly IMesGateway _mes;

    public DirectSink(IMesGateway mes) => _mes = mes;

    public async Task SubmitAsync(EquipmentEventDto e, CancellationToken ct) => await _mes.SendEventAsync(e, ct);
}

public sealed record AgentStats
{
    public long Polls { get; set; }
    public long EventsForwarded { get; set; }
    public long EventsLost { get; set; }
    public long PermitsRequested { get; set; }
    public long PermitsRejected { get; set; }
    public long ResultsAcked { get; set; }
    public long Failures { get; set; }
    public long ConnectAttempts { get; set; }
    public long BackpressureStalls { get; set; }
    public DateTimeOffset? LastSuccessAt { get; set; }
}

/// <summary>
/// 설비 1대 수집 에이전트(EAP). 한 번의 폴링:
///  1) 스냅샷 읽기 → 시계 오차 표본
///  2) 이벤트 링 읽기 → 마지막 처리 seq 이후를 MES 이벤트로 번역해 전송(실패 시 그 자리에서 멈추고 다음 폴링에 재시도)
///  3) 사이클 완료면 결과 레지스터를 읽어 실어 보내고, 수락되면 RESULT_ACK
///  4) 시작 허가 요청이면 MES 인터록을 묻고 START_PERMIT 쓰기
/// 멱등 키 = {설비}:{종류}:{seq}@{설비시각} → 재시작으로 링을 다시 읽어도 MES 가 중복을 버린다.
/// </summary>
public sealed class EquipmentAgent
{
    private readonly IEquipmentChannel _channel;
    private readonly IEventSink _sink;
    private readonly IMesGateway _mes;
    private readonly IClock _clock;
    public string EquipmentType { get; }
    private readonly int _offlineAfter;
    private long _lastSeq;
    private long _submittedCycle;
    private int _consecutiveFailures;
    private bool _offlineReported;
    private DateTimeOffset? _firstFailureAt;
    private bool _needResync;
    private bool _hasBaseline;
    private readonly ICheckpointStore? _checkpoints;
    private DateTimeOffset? _nextAttemptAt;

    public EquipmentAgent(string equipmentId, string equipmentType, IEquipmentChannel channel, IEventSink sink, IMesGateway mes, IClock clock,
        int offlineAfterFailures = 3, long startAfterSeq = 0, ICheckpointStore? checkpoints = null)
    {
        _checkpoints = checkpoints;
        if (startAfterSeq == 0 && checkpoints?.Load(equipmentId) is { } saved) startAfterSeq = saved;
        EquipmentId = equipmentId;
        EquipmentType = equipmentType;
        _channel = channel;
        _sink = sink;
        _mes = mes;
        _clock = clock;
        _offlineAfter = offlineAfterFailures;
        _lastSeq = startAfterSeq;
        _needResync = startAfterSeq == 0; // 처음 붙을 때는 현재 상태부터 맞춘다
        _hasBaseline = startAfterSeq > 0;
    }

    public string EquipmentId { get; }
    public ClockSync Clock { get; } = new();
    public AgentStats Stats { get; } = new();
    public long LastSeq => _lastSeq;
    public bool IsOffline => _offlineReported;
    public EquipmentSnapshot? LastSnapshot { get; private set; }
    public Action<string>? Log { get; set; }
    /// <summary>재연결 백오프(없으면 매 폴링마다 재시도).</summary>
    public BackoffPolicy? Backoff { get; set; }
    public int ConsecutiveFailures => _consecutiveFailures;

    public async Task<bool> PollOnceAsync(CancellationToken ct)
    {
        Stats.Polls++;
        if (_nextAttemptAt is { } wait && _clock.UtcNow < wait) return false; // 백오프 대기 중
        EquipmentSnapshot snap;
        try
        {
            if (!_channel.IsConnected)
            {
                Stats.ConnectAttempts++;
                await _channel.ConnectAsync(ct);
            }
            snap = await _channel.ReadSnapshotAsync(ct);
        }
        catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested)
        {
            await OnChannelFailure(ex, ct);
            return false;
        }
        LastSnapshot = snap;
        Clock.AddSample(snap.EquipmentTime, _clock.UtcNow);
        try
        {
            if (_offlineReported) await OnRecovered(snap, ct);
            var stalled = false;
            try
            {
                await ForwardEvents(snap, ct);
                await RetryAckIfNeeded(snap, ct);
            }
            catch (BufferFullException ex)
            {
                // 배압: lastSeq 를 올리지 않고 ACK 도 쓰지 않는다 → PLC 가 결과를 붙들고 기다린다.
                // 시작 허가는 버퍼와 무관(MES 직접 호출)하므로 계속 처리한다.
                Stats.BackpressureStalls++;
                stalled = true;
                Log?.Invoke($"{EquipmentId}: {ex.Message} — 이벤트 수집 일시 중지");
            }
            await HandleStartPermit(snap, ct);
            if (stalled) return false;
            _consecutiveFailures = 0;
            _firstFailureAt = null;
            _nextAttemptAt = null;
            Stats.LastSuccessAt = _clock.UtcNow;
            return true;
        }
        catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested)
        {
            // 설비 통신 실패면 다음 폴링에 재연결, MES 실패면 같은 seq 부터 재시도
            Stats.Failures++;
            Log?.Invoke($"{EquipmentId}: {ex.GetType().Name} {ex.Message}");
            return false;
        }
    }

    private async Task ForwardEvents(EquipmentSnapshot snap, CancellationToken ct)
    {
        if (snap.EventSeq < _lastSeq)
        {
            // PLC 재기동(seq 리셋): 처음부터 다시 읽는다. 멱등 키에 설비 시각이 있어 이전 seq 와 충돌하지 않는다.
            Log?.Invoke($"{EquipmentId}: EVENT_SEQ 감소({_lastSeq}→{snap.EventSeq}) — PLC 재기동으로 판단");
            _lastSeq = 0;
            _needResync = true;
        }
        if (snap.EventSeq == _lastSeq && !_needResync)
        {
            _hasBaseline = true;
            return;
        }
        var ring = await _channel.ReadEventRingAsync(ct);
        var pending = ring.Where(e => e.Seq > _lastSeq && e.Seq <= snap.EventSeq).OrderBy(e => e.Seq).ToList();
        var expectedFirst = _lastSeq + 1;
        var firstAvailable = pending.Count > 0 ? pending[0].Seq : snap.EventSeq + 1;
        if (_hasBaseline && firstAvailable > expectedFirst)
        {
            // 링이 한 바퀴 넘게 돌았다 = 이벤트 유실. 현재 상태로 재동기화한다.
            var lost = firstAvailable - expectedFirst;
            Stats.EventsLost += lost;
            Log?.Invoke($"{EquipmentId}: 이벤트 {lost}건 유실(seq {expectedFirst}~{firstAvailable - 1}) — 상태 재동기화");
            _needResync = true;
        }
        if (_needResync)
        {
            await _sink.SubmitAsync(new EquipmentEventDto($"{EquipmentId}:RESYNC:{snap.EventSeq}@{Unix(snap.EquipmentTime)}", EquipmentId,
                EquipmentEventType.StateChanged, Clock.Correct(snap.EquipmentTime), snap.EquipmentTime, snap.EventSeq, State: snap.State), ct);
            _needResync = false;
        }
        foreach (var ev in pending)
        {
            var dto = await Translate(ev, snap, ct);
            if (dto is not null)
            {
                await _sink.SubmitAsync(dto, ct);
                Stats.EventsForwarded++;
                if (dto.Type == EquipmentEventType.CycleCompleted && dto.Cells is not null && dto.CycleCounter is { } cc)
                {
                    _submittedCycle = Math.Max(_submittedCycle, cc);
                    await _channel.WriteResultAckAsync(cc, ct);
                    Stats.ResultsAcked++;
                }
            }
            _lastSeq = ev.Seq;
            _checkpoints?.Save(EquipmentId, _lastSeq);
        }
        if (pending.Count == 0 && snap.EventSeq > _lastSeq) _lastSeq = snap.EventSeq;
        _checkpoints?.Save(EquipmentId, _lastSeq);
        _hasBaseline = true;
    }

    private async Task<EquipmentEventDto?> Translate(RawPlcEvent ev, EquipmentSnapshot snap, CancellationToken ct)
    {
        var type = (PlcEventType)ev.Type;
        var key = $"{EquipmentId}:{type}:{ev.Seq}@{Unix(ev.EquipmentTime)}";
        var at = Clock.Correct(ev.EquipmentTime);
        var tray = ev.TrayNo == 0 ? null : RegisterMap.TrayIdOf(ev.TrayNo);
        switch (type)
        {
            case PlcEventType.StateChanged:
                return new(key, EquipmentId, EquipmentEventType.StateChanged, at, ev.EquipmentTime, ev.Seq, State: ev.Arg);
            case PlcEventType.TrayLoaded:
                return new(key, EquipmentId, EquipmentEventType.TrayLoaded, at, ev.EquipmentTime, ev.Seq, TrayId: tray);
            case PlcEventType.AlarmRaised:
                return new(key, EquipmentId, EquipmentEventType.AlarmRaised, at, ev.EquipmentTime, ev.Seq, AlarmCode: PlcAlarmCodes.ToCode((ushort)ev.Arg));
            case PlcEventType.AlarmCleared:
                return new(key, EquipmentId, EquipmentEventType.AlarmCleared, at, ev.EquipmentTime, ev.Seq, AlarmCode: PlcAlarmCodes.ToCode((ushort)ev.Arg));
            case PlcEventType.CycleCompleted:
            {
                // 게시 중인 결과가 이 이벤트의 것일 때만 결과를 싣는다(ACK 전에는 PLC 가 덮어쓰지 않음).
                IReadOnlyList<CellValues>? cells = null;
                long? cycle = null;
                if (snap.ResultTrayNo == ev.TrayNo && (snap.CycleCounter & 0xFFFF) == ev.Arg && snap.CycleCounter > snap.ResultAck)
                {
                    var results = await _channel.ReadResultsAsync(ct);
                    cells = results.Select(r => new CellValues(r.Slot, r.Values)).ToList();
                    cycle = snap.CycleCounter;
                }
                return new(key, EquipmentId, EquipmentEventType.CycleCompleted, at, ev.EquipmentTime, ev.Seq, CycleCounter: cycle ?? ev.Arg, TrayId: tray, Cells: cells);
            }
            default:
                return null; // StartRequested 는 스냅샷(START_REQUEST)으로 처리
        }
    }

    private async Task RetryAckIfNeeded(EquipmentSnapshot snap, CancellationToken ct)
    {
        // 결과를 MES 에 넘겼는데 ACK 쓰기가 실패했던 경우
        if (_submittedCycle > snap.ResultAck && _submittedCycle == snap.CycleCounter)
        {
            await _channel.WriteResultAckAsync(_submittedCycle, ct);
            Stats.ResultsAcked++;
        }
    }

    private async Task HandleStartPermit(EquipmentSnapshot snap, CancellationToken ct)
    {
        if (!snap.StartRequested || snap.TrayNo == 0 || snap.StartPermit != 0) return;
        var tray = RegisterMap.TrayIdOf(snap.TrayNo);
        var recipe = PlcRecipes.ToCode((ushort)snap.RecipeNo);
        Stats.PermitsRequested++;
        var resp = await _mes.RequestStartPermitAsync(new StartPermitRequest(EquipmentId, tray, recipe, snap.RecipeVersion, snap.Setpoints), ct);
        if (!resp.Allowed)
        {
            Stats.PermitsRejected++;
            Log?.Invoke($"{EquipmentId}: {tray} 시작 거부 — {string.Join("; ", resp.Violations)}");
        }
        await _channel.WriteStartPermitAsync(resp.Allowed, ct);
    }

    private async Task OnChannelFailure(Exception ex, CancellationToken ct)
    {
        Stats.Failures++;
        _consecutiveFailures++;
        _firstFailureAt ??= _clock.UtcNow;
        await _channel.DisconnectAsync();
        if (Backoff is not null) _nextAttemptAt = _clock.UtcNow + Backoff.Delay(_consecutiveFailures);
        Log?.Invoke($"{EquipmentId}: 설비 통신 실패 {_consecutiveFailures}회 — {ex.Message}");
        if (_consecutiveFailures >= _offlineAfter && !_offlineReported)
        {
            try
            {
                var at = _firstFailureAt.Value;
                await _sink.SubmitAsync(new EquipmentEventDto($"{EquipmentId}:OFFLINE:{at.ToUnixTimeMilliseconds()}", EquipmentId,
                    EquipmentEventType.StateChanged, at, null, 0, State: (int)EquipmentState.Offline), ct);
                _offlineReported = true;
            }
            catch (Exception e2) when (IsTransient(e2))
            {
                Log?.Invoke($"{EquipmentId}: Offline 보고 실패 — {e2.Message}");
            }
        }
    }

    private async Task OnRecovered(EquipmentSnapshot snap, CancellationToken ct)
    {
        // 통신 복구: 현재 상태로 재동기화(두절 동안의 링 이벤트는 이어서 전송된다)
        await _sink.SubmitAsync(new EquipmentEventDto($"{EquipmentId}:ONLINE:{_clock.UtcNow.ToUnixTimeMilliseconds()}", EquipmentId,
            EquipmentEventType.StateChanged, Clock.Correct(snap.EquipmentTime), snap.EquipmentTime, snap.EventSeq, State: snap.State), ct);
        _offlineReported = false;
        Log?.Invoke($"{EquipmentId}: 통신 복구");
    }

    private static long Unix(DateTimeOffset t) => t.ToUnixTimeSeconds();

    internal static bool IsTransient(Exception ex) =>
        ex is IOException or BufferFullException or System.Net.Sockets.SocketException or HttpRequestException or TimeoutException or OperationCanceledException
            or global::Mes.Equipment.Protocols.Modbus.ModbusProtocolException;
}
