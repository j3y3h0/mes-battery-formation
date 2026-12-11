using System.Collections.Concurrent;
using Mes.Domain.Common;
using Mes.Domain.MasterData;
using Mes.Domain.Monitoring;
using Mes.Equipment.Protocols;
using Mes.Equipment.Protocols.Modbus;
using Mes.Equipment.Simulator.Model;

namespace Mes.Equipment.Simulator.Plc;

/// <summary>PLC 가 남긴 이벤트(테스트·로그용 사본. 수집기는 레지스터 링버퍼로 읽는다).</summary>
public sealed record PlcEvent(long Seq, PlcEventType Type, string? TrayId, int Arg, DateTimeOffset At);

public enum JobPhase
{
    WaitingPermit = 1,
    Running = 2,
    Done = 3,
    Published = 4,
}

public sealed class PlcJob
{
    internal PlcJob(string trayId, DateTimeOffset loadedAt)
    {
        TrayId = trayId;
        LoadedAt = loadedAt;
    }

    public string TrayId { get; }
    public DateTimeOffset LoadedAt { get; }
    public JobPhase Phase { get; internal set; } = JobPhase.WaitingPermit;
    public DateTimeOffset? StartedAt { get; internal set; }
    public DateTimeOffset? EndAt { get; internal set; }
    public TimeSpan Duration { get; internal set; }
    /// <summary>알람으로 멈춘 동안 남은 시간(재개 시 EndAt 재계산).</summary>
    internal TimeSpan? FrozenRemaining { get; set; }
    public DateTimeOffset? PublishedAt { get; internal set; }
    public long CycleNo { get; internal set; }
}

/// <summary>
/// 가상 PLC(18단계). 설비 상태 머신: 대기 → (시작 허가) → 가동 → 완료(결과 게시, ACK 대기) → 대기, 어디서든 → 알람 → 정비 → 복귀.
/// <para>
/// 결정성: 모든 난수는 SeededRandom(Derive(seed, 설비ID)), 내부 타이머(사이클 종료·고장·정비 종료·자동 ACK)는
/// 시각 순서대로 처리한다 → 같은 시드면 틱 간격과 무관하게 같은 이벤트열(테스트로 보장).
/// </para>
/// 레지스터 쓰기(START_PERMIT, RESULT_ACK, 설정값)는 서버 스레드에서 들어오므로 큐에 담았다가 틱에서 반영한다.
/// </summary>
public sealed class VirtualPlc
{
    private readonly IRandom _rnd;
    private readonly IRandom _noise;
    private readonly TrayCatalog _trays;
    private readonly List<PlcJob> _jobs = new();
    private readonly List<PlcEvent> _events = new();
    private readonly ConcurrentQueue<(int Address, ushort[] Values)> _writes = new();
    private DateTimeOffset _now;
    private EquipmentState _state = EquipmentState.Idle;
    private long _eventSeq;
    private long _cycleCounter;
    private long _ackedCycle;
    private ushort _activeAlarm;
    private DownPhase _down = DownPhase.None;
    private DateTimeOffset? _downPhaseEndAt;
    private DateTimeOffset _nextFaultAt;
    private DateTimeOffset _nextMicroAt;
    private FormationSetpoints _setpoints;
    private ushort _heartbeat;
    private TimeSpan _skew;

    private enum DownPhase
    {
        None,
        Alarm,
        Maintenance,
        MicroStop,
    }

    public VirtualPlc(PlcOptions options, int seed, DateTimeOffset start, TrayCatalog trays)
    {
        Options = options;
        _rnd = new SeededRandom(SeededRandom.Derive(seed, "plc:" + options.EquipmentId));
        _noise = new SeededRandom(SeededRandom.Derive(seed, "noise:" + options.EquipmentId));
        _trays = trays;
        _now = start;
        _setpoints = options.Setpoints;
        _skew = options.ClockSkew;
        _nextFaultAt = SampleNext(start, options.FaultRatePerHour);
        _nextMicroAt = SampleNext(start, options.MicroStopRatePerHour);
        Bank = new RegisterBank();
        Bank.Written += (addr, values) => _writes.Enqueue((addr, values.ToArray()));
        Bank.Set(RegisterMap.RecipeNo, options.RecipeNo);
        Bank.Set(RegisterMap.RecipeVersion, options.RecipeVersion);
        WriteSetpointRegisters();
        PublishClock();
    }

    public PlcOptions Options { get; }
    public RegisterBank Bank { get; }
    public string EquipmentId => Options.EquipmentId;
    public EquipmentState State => _state;
    public DateTimeOffset Now => _now;
    public long CycleCounter => _cycleCounter;
    public IReadOnlyList<PlcJob> Jobs => _jobs;
    public IReadOnlyList<PlcEvent> Events => _events;
    public int FreeCapacity => Options.Capacity - _jobs.Count;
    public FormationSetpoints Setpoints => _setpoints;

    /// <summary>트레이 배출(결과 ACK 후) 알림 — 플랜트가 다음 공정으로 보낸다.</summary>
    public event Action<VirtualPlc, string, DateTimeOffset>? TrayUnloaded;

    /// <summary>사이클(공정) 종료 — 결과 게시 전. (job, 종료 시각)</summary>
    public event Action<VirtualPlc, PlcJob, DateTimeOffset>? JobFinished;

    /// <summary>현재 설비 시계 오차.</summary>
    public TimeSpan ClockSkew => _skew;

    /// <summary>시작 허가 거부로 트레이를 돌려보냄.</summary>
    public event Action<VirtualPlc, string, DateTimeOffset>? TrayRejected;

    // ───────────── 외부(플랜트/시나리오) 조작 ─────────────

    public bool TryLoad(string trayId, DateTimeOffset at)
    {
        AdvanceTo(at);
        if (FreeCapacity <= 0 || _jobs.Any(j => j.TrayId == trayId)) return false;
        var job = new PlcJob(trayId, at);
        _jobs.Add(job);
        Emit(PlcEventType.TrayLoaded, trayId, 0, at);
        if (!Options.RequirePermit) StartJob(job, at);
        else RefreshPermitRequest(at);
        RecomputeState(at);
        return true;
    }

    /// <summary>시나리오: 지정 알람으로 고장 주입(정비 시간 지정 가능).</summary>
    public void InjectFault(ushort alarmNo, DateTimeOffset at, TimeSpan? response = null, TimeSpan? repair = null)
    {
        AdvanceTo(at);
        if (_down is DownPhase.Alarm or DownPhase.Maintenance) return;
        EnterAlarm(alarmNo, at, response, repair);
    }

    /// <summary>시나리오: 설비 시계 변경(정비원이 수동으로 잘못 맞춤 등).</summary>
    public void SetClockSkew(TimeSpan skew)
    {
        _skew = skew;
        PublishClock();
    }

    /// <summary>시나리오: 설비에서 직접 설정값 변경(정비원 실수 등).</summary>
    public void ChangeSetpoints(FormationSetpoints sp)
    {
        _setpoints = sp;
        WriteSetpointRegisters();
    }

    // ───────────── 시간 진행 ─────────────

    /// <summary>다음 내부 타이머 시각(없으면 MaxValue).</summary>
    public DateTimeOffset NextDueAt()
    {
        var next = DateTimeOffset.MaxValue;
        void Consider(DateTimeOffset? t)
        {
            if (t is { } v && v < next) next = v;
        }

        if (_down == DownPhase.None)
        {
            foreach (var j in _jobs)
                if (j.Phase == JobPhase.Running) Consider(j.EndAt);
            if (_jobs.Any(j => j.Phase == JobPhase.Running))
            {
                Consider(_nextFaultAt);
                Consider(_nextMicroAt);
            }
        }
        else
        {
            Consider(_downPhaseEndAt);
        }
        if (Options.AutoAck)
        {
            var pub = _jobs.FirstOrDefault(j => j.Phase == JobPhase.Published);
            if (pub?.PublishedAt is { } p) Consider(p + Options.AutoAckDelay);
            var waiting = _jobs.FirstOrDefault(j => j.Phase == JobPhase.WaitingPermit);
            if (waiting is not null && _down == DownPhase.None) Consider(waiting.LoadedAt + TimeSpan.FromSeconds(5));
        }
        return next;
    }

    /// <summary>외부 쓰기(수집기)를 반영한다. 틱마다 한 번, 현재 시각 기준.</summary>
    public void ApplyExternalWrites()
    {
        _heartbeat++;
        Bank.Set(RegisterMap.Heartbeat, _heartbeat);
        while (_writes.TryDequeue(out var w))
        {
            for (var i = 0; i < w.Values.Length; i++) OnWrite(w.Address + i, w.Values[i]);
        }
    }

    /// <summary>at 까지 내부 타이머를 시각 순서대로 처리한다.</summary>
    public void AdvanceTo(DateTimeOffset at)
    {
        if (at < _now) return;
        var guard = 0;
        while (true)
        {
            var due = NextDueAt();
            if (due > at) break;
            if (++guard > 1_000_000) throw new InvalidOperationException($"{EquipmentId}: 타이머 처리가 진행되지 않습니다(@{due:O}).");
            _now = due > _now ? due : _now;
            ProcessDue(_now);
        }
        _now = at;
        UpdateLive();
        PublishClock();
    }

    private void ProcessDue(DateTimeOffset t)
    {
        if (_down != DownPhase.None)
        {
            if (_downPhaseEndAt is { } end && end <= t) EndDownPhase(end);
            return;
        }
        // 자동 ACK/허가(단독 실행 모드)
        if (Options.AutoAck)
        {
            var pub = _jobs.FirstOrDefault(j => j.Phase == JobPhase.Published);
            if (pub?.PublishedAt is { } p && p + Options.AutoAckDelay <= t)
            {
                Acknowledge(pub.CycleNo, t);
                return;
            }
            var waiting = _jobs.FirstOrDefault(j => j.Phase == JobPhase.WaitingPermit);
            if (waiting is not null && waiting.LoadedAt + TimeSpan.FromSeconds(5) <= t)
            {
                Permit(1, t);
                return;
            }
        }
        var running = _jobs.Where(j => j.Phase == JobPhase.Running).ToList();
        if (running.Count > 0)
        {
            if (_nextFaultAt <= t && Options.FaultAlarms.Count > 0)
            {
                var alarm = Options.FaultAlarms[_rnd.Next(0, Options.FaultAlarms.Count)];
                _nextFaultAt = SampleNext(t, Options.FaultRatePerHour);
                EnterAlarm(alarm, t, null, null);
                return;
            }
            if (_nextMicroAt <= t)
            {
                _nextMicroAt = SampleNext(t, Options.MicroStopRatePerHour);
                EnterMicroStop(t);
                return;
            }
            var finished = running.Where(j => j.EndAt <= t).OrderBy(j => j.EndAt).ThenBy(j => j.TrayId, StringComparer.Ordinal).FirstOrDefault();
            if (finished is not null)
            {
                finished.Phase = JobPhase.Done;
                if (Options.Type == EquipmentType.Charger) _trays.Get(finished.TrayId).FormationEndAt = t;
                JobFinished?.Invoke(this, finished, t);
                PublishNextResult(t);
                RecomputeState(t);
                return;
            }
        }
        // 가동 중이 아닐 때 지난 고장/순간정지 예정 시각은 다시 뽑는다(가동 시간 기준 근사)
        if (_nextFaultAt <= t) _nextFaultAt = SampleNext(t, Options.FaultRatePerHour);
        if (_nextMicroAt <= t) _nextMicroAt = SampleNext(t, Options.MicroStopRatePerHour);
    }

    // ───────────── 상태 머신 ─────────────

    private void StartJob(PlcJob job, DateTimeOffset at)
    {
        job.Phase = JobPhase.Running;
        job.StartedAt = at;
        var jitter = Options.CycleJitterSd.TotalSeconds * _rnd.NextGaussian();
        var dur = Options.NominalCycle + TimeSpan.FromSeconds(jitter);
        if (dur < TimeSpan.FromSeconds(10)) dur = TimeSpan.FromSeconds(10);
        job.Duration = TimeSpan.FromSeconds(Math.Round(dur.TotalSeconds));
        job.EndAt = at + job.Duration;
        if (_down != DownPhase.None) Freeze(job, at);
    }

    private void EnterAlarm(ushort alarmNo, DateTimeOffset at, TimeSpan? response, TimeSpan? repair)
    {
        if (_down == DownPhase.MicroStop) ClearAlarm(at);
        FreezeAll(at);
        _down = DownPhase.Alarm;
        _activeAlarm = alarmNo;
        var resp = response ?? TimeSpan.FromMinutes(Uniform(Options.ResponseMinutes));
        _pendingRepair = repair ?? TimeSpan.FromMinutes(Uniform(Options.RepairMinutes));
        _downPhaseEndAt = at + RoundSec(resp);
        Bank.Set(RegisterMap.AlarmCode, alarmNo);
        Emit(PlcEventType.AlarmRaised, null, alarmNo, at);
        RecomputeState(at);
    }

    private TimeSpan _pendingRepair;

    private void EnterMicroStop(DateTimeOffset at)
    {
        FreezeAll(at);
        _down = DownPhase.MicroStop;
        _activeAlarm = 9; // DOOR_OPEN
        _downPhaseEndAt = at + TimeSpan.FromSeconds(Math.Round(20 + (_rnd.NextDouble() * 80)));
        Bank.Set(RegisterMap.AlarmCode, _activeAlarm);
        Emit(PlcEventType.AlarmRaised, null, _activeAlarm, at);
        RecomputeState(at);
    }

    private void EndDownPhase(DateTimeOffset at)
    {
        switch (_down)
        {
            case DownPhase.Alarm:
                _down = DownPhase.Maintenance;
                _downPhaseEndAt = at + RoundSec(_pendingRepair);
                RecomputeState(at);
                return;
            case DownPhase.Maintenance:
            case DownPhase.MicroStop:
                _down = DownPhase.None;
                _downPhaseEndAt = null;
                ClearAlarm(at);
                UnfreezeAll(at);
                RecomputeState(at);
                RefreshPermitRequest(at);
                return;
        }
    }

    private void ClearAlarm(DateTimeOffset at)
    {
        if (_activeAlarm == 0) return;
        var a = _activeAlarm;
        _activeAlarm = 0;
        Bank.Set(RegisterMap.AlarmCode, 0);
        Emit(PlcEventType.AlarmCleared, null, a, at);
    }

    private void FreezeAll(DateTimeOffset at)
    {
        foreach (var j in _jobs.Where(j => j.Phase == JobPhase.Running)) Freeze(j, at);
    }

    private static void Freeze(PlcJob j, DateTimeOffset at)
    {
        if (j.FrozenRemaining is not null || j.EndAt is null) return;
        j.FrozenRemaining = j.EndAt.Value - at;
        j.EndAt = DateTimeOffset.MaxValue;
    }

    private static void UnfreezeAll(DateTimeOffset at, IEnumerable<PlcJob> jobs)
    {
        foreach (var j in jobs)
        {
            if (j.FrozenRemaining is { } r)
            {
                j.EndAt = at + r;
                j.FrozenRemaining = null;
            }
        }
    }

    private void UnfreezeAll(DateTimeOffset at) => UnfreezeAll(at, _jobs.Where(j => j.Phase == JobPhase.Running));

    private void RecomputeState(DateTimeOffset at)
    {
        var s = _down switch
        {
            DownPhase.Alarm or DownPhase.MicroStop => EquipmentState.Alarm,
            DownPhase.Maintenance => EquipmentState.Maintenance,
            _ when _jobs.Any(j => j.Phase == JobPhase.Running) => EquipmentState.Running,
            _ when _jobs.Any(j => j.Phase is JobPhase.Done or JobPhase.Published) => EquipmentState.Completed,
            _ => EquipmentState.Idle,
        };
        Bank.Set(RegisterMap.OccupiedSlots, (ushort)_jobs.Count);
        if (s == _state) return;
        _state = s;
        Bank.Set(RegisterMap.State, (ushort)s);
        Emit(PlcEventType.StateChanged, null, (int)s, at);
    }

    // ───────────── 핸드셰이크 ─────────────

    private void RefreshPermitRequest(DateTimeOffset at)
    {
        if (!Options.RequirePermit) return;
        var pendingTray = Bank.Get(RegisterMap.TrayId);
        if (Bank.Get(RegisterMap.StartRequest) == 1 && pendingTray != 0) return; // 이미 요청 중
        var next = _jobs.FirstOrDefault(j => j.Phase == JobPhase.WaitingPermit);
        if (next is null || _down != DownPhase.None) return;
        Bank.Set(RegisterMap.TrayId, (ushort)RegisterMap.TrayNumber(next.TrayId));
        Bank.Set(RegisterMap.StartPermit, 0);
        Bank.Set(RegisterMap.StartRequest, 1);
        Emit(PlcEventType.StartRequested, next.TrayId, 0, at);
    }

    private void Permit(ushort value, DateTimeOffset at)
    {
        if (Bank.Get(RegisterMap.StartRequest) != 1) return;
        var tray = RegisterMap.TrayIdOf(Bank.Get(RegisterMap.TrayId));
        var job = _jobs.FirstOrDefault(j => j.TrayId == tray && j.Phase == JobPhase.WaitingPermit);
        Bank.Set(RegisterMap.StartRequest, 0);
        Bank.Set(RegisterMap.StartPermit, 0);
        Bank.Set(RegisterMap.TrayId, 0);
        if (job is null) return;
        if (value == 1)
        {
            StartJob(job, at);
        }
        else
        {
            _jobs.Remove(job);
            TrayRejected?.Invoke(this, job.TrayId, at);
        }
        RecomputeState(at);
        RefreshPermitRequest(at);
    }

    private void PublishNextResult(DateTimeOffset at)
    {
        if (_jobs.Any(j => j.Phase == JobPhase.Published)) return; // 이전 결과 ACK 대기 중
        var job = _jobs.Where(j => j.Phase == JobPhase.Done).OrderBy(j => j.EndAt).ThenBy(j => j.TrayId, StringComparer.Ordinal).FirstOrDefault();
        if (job is null) return;
        _cycleCounter++;
        job.CycleNo = _cycleCounter;
        job.Phase = JobPhase.Published;
        job.PublishedAt = at;
        WriteResults(job, at);
        Bank.Set32(RegisterMap.CycleCounter, (uint)_cycleCounter);
        Bank.Set(RegisterMap.ResultTray, (ushort)RegisterMap.TrayNumber(job.TrayId));
        Emit(PlcEventType.CycleCompleted, job.TrayId, (int)(_cycleCounter & 0xFFFF), at);
    }

    private void Acknowledge(long cycle, DateTimeOffset at)
    {
        _ackedCycle = Math.Max(_ackedCycle, cycle);
        var job = _jobs.FirstOrDefault(j => j.Phase == JobPhase.Published && j.CycleNo <= _ackedCycle);
        if (job is null) return;
        _jobs.Remove(job);
        TrayUnloaded?.Invoke(this, job.TrayId, at);
        PublishNextResult(at);
        RecomputeState(at);
    }

    private void OnWrite(int address, ushort value)
    {
        switch (address)
        {
            case RegisterMap.StartPermit when value is 1 or 2:
                Permit(value, _now);
                break;
            case RegisterMap.ResultAck + 1:
                Acknowledge(Bank.Get32(RegisterMap.ResultAck), _now);
                break;
            case >= RegisterMap.SpChargeCurrent and <= RegisterMap.SpDuration:
                _setpoints = ReadSetpointRegisters();
                break;
        }
    }

    // ───────────── 레지스터 ─────────────

    private void WriteResults(PlcJob job, DateTimeOffset at)
    {
        var tray = _trays.Get(job.TrayId);
        var regs = new ushort[RegisterMap.ResultSlots * RegisterMap.ResultStride];
        foreach (var c in tray.Cells.Where(c => c.Slot <= RegisterMap.ResultSlots))
        {
            var o = (c.Slot - 1) * RegisterMap.ResultStride;
            switch (Options.Type)
            {
                case EquipmentType.Charger:
                    regs[o + 0] = Scale(c.CapacityAh + (_noise.NextGaussian() * Options.CapacityNoiseAh), 100);
                    regs[o + 1] = Scale(c.Ocv0V + (_noise.NextGaussian() * Options.OcvNoiseV), 10000);
                    break;
                case EquipmentType.OcvIr:
                {
                    var days = tray.FormationEndAt is { } fe ? Math.Max(0, (at - fe).TotalDays) : 3.0;
                    var ocv1 = c.Ocv0V - (c.SelfDischargeMvPerDay * days / 1000.0);
                    var drift = _cycleCounter >= Options.DriftStartCycle ? Options.IrDriftPerCycle * (_cycleCounter - Options.DriftStartCycle + 1) : 0;
                    regs[o + 2] = Scale(ocv1 + (_noise.NextGaussian() * Options.OcvNoiseV), 10000);
                    regs[o + 3] = Scale(c.IrMilliOhm + drift + (_noise.NextGaussian() * Options.IrNoiseMilliOhm), 1000);
                    break;
                }
            }
        }
        Bank.SetRange(RegisterMap.ResultBase, regs);
    }

    /// <summary>결과 레지스터 → MES 측정값 키(수집기와 테스트가 공유하는 해석).</summary>
    public static IReadOnlyDictionary<string, double> DecodeResult(EquipmentType type, ReadOnlySpan<ushort> slot)
    {
        var d = new Dictionary<string, double>();
        switch (type)
        {
            case EquipmentType.Charger:
                d["CapacityAh"] = slot[0] / 100.0;
                d["Ocv0V"] = slot[1] / 10000.0;
                break;
            case EquipmentType.OcvIr:
                d["Ocv1V"] = slot[2] / 10000.0;
                d["IrMilliOhm"] = slot[3] / 1000.0;
                break;
        }
        return d;
    }

    private void UpdateLive()
    {
        if (Options.Type != EquipmentType.Charger) return;
        var job = _jobs.Where(j => j.Phase == JobPhase.Running && j.StartedAt is not null).OrderBy(j => j.StartedAt).FirstOrDefault();
        if (job is null || _down != DownPhase.None)
        {
            Bank.SetRange(RegisterMap.LiveVoltage, new ushort[] { 0, 0, Scale(_setpoints.ChamberTempC, 10) });
            return;
        }
        var elapsed = (_now - job.StartedAt!.Value).TotalMinutes;
        var p = ChargeCurve.Sample(elapsed / _setpoints.DurationMin, _setpoints, _noise);
        Bank.SetRange(RegisterMap.LiveVoltage, new[] { Scale(p.VoltageV, 1000), unchecked((ushort)(short)Math.Round(p.CurrentA * 100)), Scale(p.TemperatureC, 10) });
    }

    private void WriteSetpointRegisters() => Bank.SetRange(RegisterMap.SpChargeCurrent, new[]
    {
        Scale(_setpoints.ChargeCurrentA, 100), Scale(_setpoints.ChargeCutoffV, 1000), Scale(_setpoints.DischargeCurrentA, 100),
        Scale(_setpoints.DischargeCutoffV, 1000), Scale(_setpoints.ChamberTempC, 10), (ushort)Math.Round(_setpoints.DurationMin),
    });

    private FormationSetpoints ReadSetpointRegisters()
    {
        var r = Bank.Read(RegisterMap.SpChargeCurrent, 6);
        return new FormationSetpoints(r[0] / 100.0, r[1] / 1000.0, r[2] / 100.0, r[3] / 1000.0, r[4] / 10.0, r[5]);
    }

    private void PublishClock()
    {
        var eq = _now + _skew;
        Bank.Set32(RegisterMap.EquipTimeSec, (uint)eq.ToUnixTimeSeconds());
        Bank.Set(RegisterMap.EquipTimeMs, (ushort)(eq.ToUnixTimeMilliseconds() % 1000));
    }

    private void Emit(PlcEventType type, string? trayId, int arg, DateTimeOffset at)
    {
        _eventSeq++;
        var (sh, sl) = RegisterMap.Split((uint)_eventSeq);
        var (th, tl) = RegisterMap.Split((uint)(at + _skew).ToUnixTimeSeconds());
        var tray = trayId is null ? (ushort)0 : (ushort)RegisterMap.TrayNumber(trayId);
        // 내용 먼저, 시퀀스 나중(읽는 쪽이 반쯤 쓰인 엔트리를 보지 않도록)
        Bank.SetRange(RegisterMap.EventAddress(_eventSeq), new[] { sh, sl, (ushort)type, tray, (ushort)arg, th, tl });
        Bank.Set32(RegisterMap.EventSeq, (uint)_eventSeq);
        _events.Add(new PlcEvent(_eventSeq, type, trayId, arg, at));
        if (_events.Count > 20000) _events.RemoveRange(0, 10000);
    }

    // ───────────── 난수 ─────────────

    private DateTimeOffset SampleNext(DateTimeOffset from, double ratePerHour)
    {
        if (ratePerHour <= 0) return DateTimeOffset.MaxValue;
        var u = _rnd.NextDouble();
        var hours = -Math.Log(1 - u) / ratePerHour;
        return from + RoundSec(TimeSpan.FromHours(Math.Min(hours, 24 * 365)));
    }

    private double Uniform((double Min, double Max) r) => r.Min + (_rnd.NextDouble() * (r.Max - r.Min));

    private static TimeSpan RoundSec(TimeSpan t) => TimeSpan.FromSeconds(Math.Max(1, Math.Round(t.TotalSeconds)));

    private static ushort Scale(double v, double factor) => (ushort)Math.Clamp(Math.Round(v * factor), 0, ushort.MaxValue);
}
