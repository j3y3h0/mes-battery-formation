using Mes.Domain.Common;

namespace Mes.Domain.Monitoring;

public enum AlarmSeverity
{
    Critical = 1, // 치명: 즉시 대응(안전·품질)
    Warning = 2,  // 경고: 교대 내 대응
    Info = 3,     // 정보: 기록만(작업자 콘솔에 띄우지 않음)
}

public enum AlarmState
{
    Active = 1,
    Acknowledged = 2,
    Cleared = 3,   // 설비에서 해제됨(조치 기록 전)
    Closed = 4,    // 조치 기록 완료
}

public sealed record AlarmDefinition(string Code, AlarmSeverity Severity, string Description, bool IsRootCause = false);

/// <summary>알람 발생 1건(중복 발생은 Count 로 누적).</summary>
public sealed class Alarm
{
    private Alarm() { EquipmentId = Code = Description = ""; }

    internal Alarm(Guid id, string equipmentId, AlarmDefinition def, DateTimeOffset at, Guid? parentId)
    {
        Id = id;
        EquipmentId = equipmentId;
        Code = def.Code;
        Severity = def.Severity;
        Description = def.Description;
        RaisedAt = at;
        LastOccurredAt = at;
        Count = 1;
        ParentId = parentId;
        State = AlarmState.Active;
    }

    public Guid Id { get; private set; }
    public string EquipmentId { get; private set; }
    public string Code { get; private set; }
    public AlarmSeverity Severity { get; private set; }
    public string Description { get; private set; }
    public DateTimeOffset RaisedAt { get; private set; }
    public DateTimeOffset LastOccurredAt { get; internal set; }
    public int Count { get; internal set; }
    public Guid? ParentId { get; private set; }
    public AlarmState State { get; internal set; }
    public string? AcknowledgedBy { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }
    public DateTimeOffset? ClearedAt { get; internal set; }
    public string? ActionBy { get; private set; }
    public string? ActionNote { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    public bool IsStanding => State is AlarmState.Active or AlarmState.Acknowledged;

    public void Acknowledge(string by, DateTimeOffset at)
    {
        if (State is AlarmState.Closed) throw new DomainException("alarm_closed", "이미 종료된 알람입니다.");
        if (AcknowledgedAt is not null) return; // 멱등
        AcknowledgedBy = Guard.NotBlank(by, "확인자");
        AcknowledgedAt = at;
        if (State == AlarmState.Active) State = AlarmState.Acknowledged;
    }

    public void RecordAction(string by, string note, DateTimeOffset at)
    {
        if (State is AlarmState.Closed) throw new DomainException("alarm_closed", "이미 종료된 알람입니다.");
        if (Severity == AlarmSeverity.Critical && AcknowledgedAt is null)
            throw new DomainException("alarm_ack_required", "치명 알람은 확인 후 조치를 기록할 수 있습니다.");
        ActionBy = Guard.NotBlank(by, "조치자");
        ActionNote = Guard.NotBlank(note, "조치 내용");
        ClosedAt = at;
        State = AlarmState.Closed;
    }

    internal void Reopen(DateTimeOffset at)
    {
        State = AcknowledgedAt is null ? AlarmState.Active : AlarmState.Acknowledged;
        ClearedAt = null;
        LastOccurredAt = at;
        Count++;
    }
}

public enum AlarmOutcome
{
    New,          // 새 알람 → 알림
    Duplicate,    // 같은 알람이 활성 중 → 카운트만
    Reopened,     // 해제 직후 재발(채터링) → 카운트만
    Grouped,      // 원인 알람에 묶임(연쇄) → 알림 없음
    InfoOnly,     // 정보 등급 → 기록만
}

public sealed record AlarmRaiseResult(Alarm Alarm, AlarmOutcome Outcome)
{
    public bool ShouldNotify => Outcome == AlarmOutcome.New;
}

public sealed record AlarmPolicy(TimeSpan ChatterWindow, TimeSpan CascadeWindow)
{
    public static readonly AlarmPolicy Default = new(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30));
}

/// <summary>
/// 알람 관리(AS-03 해결). 원시 알람 스트림을 '사람이 대응할 알람'으로 줄인다.
///  - 중복 억제: 같은 설비·코드가 활성 중이면 카운트만.
///  - 채터링 억제: 해제 후 ChatterWindow 안에 재발하면 같은 알람을 다시 연다.
///  - 연쇄 묶기: 같은 설비에 원인 알람(IsRootCause)이 CascadeWindow 안에 먼저 났으면 자식으로 묶고 알리지 않는다.
///  - 정보 등급은 콘솔 알림 없이 기록만.
/// </summary>
public sealed class AlarmManager
{
    private readonly IReadOnlyDictionary<string, AlarmDefinition> _defs;
    private readonly AlarmPolicy _policy;
    private readonly Func<Guid> _newId;
    private readonly List<Alarm> _alarms = new();

    public AlarmManager(IEnumerable<AlarmDefinition> definitions, AlarmPolicy policy, Func<Guid> newId, IEnumerable<Alarm>? existing = null)
    {
        _defs = definitions.ToDictionary(d => d.Code);
        _policy = policy;
        _newId = newId;
        if (existing is not null) _alarms.AddRange(existing.OrderBy(a => a.RaisedAt));
    }

    public IReadOnlyList<Alarm> Alarms => _alarms;

    public IEnumerable<Alarm> Standing => _alarms.Where(a => a.IsStanding);

    public AlarmRaiseResult Raise(string equipmentId, string code, DateTimeOffset at)
    {
        var def = _defs.GetValueOrDefault(code) ?? new AlarmDefinition(code, AlarmSeverity.Warning, $"미정의 알람 {code}");

        var same = _alarms.LastOrDefault(a => a.EquipmentId == equipmentId && a.Code == code && a.State != AlarmState.Closed);
        if (same is not null)
        {
            if (same.IsStanding)
            {
                same.Count++;
                same.LastOccurredAt = at;
                return new(same, AlarmOutcome.Duplicate);
            }
            if (same.State == AlarmState.Cleared && same.ClearedAt is { } c && at - c <= _policy.ChatterWindow)
            {
                same.Reopen(at);
                return new(same, AlarmOutcome.Reopened);
            }
        }

        var root = def.IsRootCause ? null : _alarms.LastOrDefault(a =>
            a.EquipmentId == equipmentId && a.ParentId is null && a.IsStanding &&
            _defs.TryGetValue(a.Code, out var d) && d.IsRootCause &&
            at >= a.RaisedAt && at - a.RaisedAt <= _policy.CascadeWindow);

        var alarm = new Alarm(_newId(), equipmentId, def, at, root?.Id);
        _alarms.Add(alarm);
        if (root is not null) return new(alarm, AlarmOutcome.Grouped);
        return new(alarm, def.Severity == AlarmSeverity.Info ? AlarmOutcome.InfoOnly : AlarmOutcome.New);
    }

    public void Clear(string equipmentId, string code, DateTimeOffset at)
    {
        foreach (var a in _alarms.Where(a => a.EquipmentId == equipmentId && a.Code == code && a.IsStanding))
        {
            a.State = AlarmState.Cleared;
            a.ClearedAt = at;
        }
    }

    public Alarm Get(Guid id) => _alarms.SingleOrDefault(a => a.Id == id) ?? throw new NotFoundException("알람", id);

    /// <summary>원인 알람 조치 시 묶인 자식 알람도 같이 닫는다.</summary>
    public void RecordAction(Guid id, string by, string note, DateTimeOffset at)
    {
        var a = Get(id);
        a.RecordAction(by, note, at);
        foreach (var child in _alarms.Where(c => c.ParentId == id && c.State != AlarmState.Closed))
        {
            child.Acknowledge(by, at);
            child.RecordAction(by, $"[원인 알람 조치로 종료] {note}", at);
        }
    }
}

/// <summary>ISA-18.2 기반 알람 성능 지표.</summary>
public sealed record AlarmFloodMetrics(
    int Annunciated, double AveragePer10Min, int PeakPer10Min, double FloodTimeRatio,
    double? CriticalAckMinutesAvg, double? CriticalAckMinutesMax, IReadOnlyList<(string Code, int Count)> TopBadActors)
{
    public const int FloodThresholdPer10Min = 10;

    /// <param name="annunciatedAt">운전원에게 알려진 알람 시각(알림 대상만)</param>
    public static AlarmFloodMetrics Calculate(IEnumerable<DateTimeOffset> annunciatedAt, IEnumerable<Alarm> alarms,
        DateTimeOffset from, DateTimeOffset to)
    {
        var times = annunciatedAt.Where(t => t >= from && t < to).ToList();
        var buckets = (int)Math.Ceiling((to - from).TotalMinutes / 10.0);
        var counts = new int[Math.Max(1, buckets)];
        foreach (var t in times) counts[(int)((t - from).TotalMinutes / 10.0)]++;
        var list = alarms.Where(a => a.RaisedAt >= from && a.RaisedAt < to).ToList();
        var crit = list.Where(a => a.Severity == AlarmSeverity.Critical && a.AcknowledgedAt is not null && a.ParentId is null)
            .Select(a => (a.AcknowledgedAt!.Value - a.RaisedAt).TotalMinutes).ToList();
        var top = list.GroupBy(a => a.Code).Select(g => (g.Key, g.Sum(a => a.Count)))
            .OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).Take(10).ToList();
        return new(times.Count, counts.Average(), counts.Max(), counts.Count(c => c > FloodThresholdPer10Min) / (double)counts.Length,
            crit.Count == 0 ? null : crit.Average(), crit.Count == 0 ? null : crit.Max(), top);
    }
}
