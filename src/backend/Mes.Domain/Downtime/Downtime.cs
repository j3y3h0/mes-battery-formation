using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Mes.Domain.MasterData;

namespace Mes.Domain.Downtime;

public sealed record DowntimeReasonRequested(Guid DowntimeId, string EquipmentId, DateTimeOffset StartedAt, DateTimeOffset DueAt, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record DowntimeReasonRecorded(Guid DowntimeId, string EquipmentId, string ReasonCode, bool Late, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record DowntimePolicy(TimeSpan ReasonDeadline, TimeSpan MicroStopThreshold)
{
    /// <summary>사유 입력 기한 30분, 2분 미만 정지는 순간정지(사유 불필요, 성능 손실로 분류).</summary>
    public static readonly DowntimePolicy Default = new(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(2));
}

/// <summary>설비 정지 1건.</summary>
public sealed class DowntimeEvent : AggregateRoot
{
    private DowntimeEvent() { EquipmentId = ""; }

    public DowntimeEvent(Guid id, string equipmentId, EquipmentState cause, DateTimeOffset startedAt, DowntimePolicy policy)
    {
        Id = id;
        EquipmentId = Guard.NotBlank(equipmentId, "설비");
        Cause = cause;
        StartedAt = startedAt;
        DueAt = startedAt + policy.ReasonDeadline;
        Raise(new DowntimeReasonRequested(id, equipmentId, startedAt, DueAt, startedAt));
    }

    public Guid Id { get; private set; }
    public string EquipmentId { get; private set; }
    public EquipmentState Cause { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public DateTimeOffset DueAt { get; private set; }
    public string? ReasonCode { get; private set; }
    public bool IsPlanned { get; private set; }
    public bool IsUnclassifiedReason { get; private set; }
    public string? RecordedBy { get; private set; }
    public DateTimeOffset? RecordedAt { get; private set; }
    public string? Comment { get; private set; }
    public bool IsMicroStop { get; private set; }
    public byte[]? RowVersion { get; private set; }

    public bool IsOpen => EndedAt is null;
    public bool HasReason => ReasonCode is not null;

    /// <summary>사유가 필요한가: 순간정지가 아니고 아직 사유가 없음.</summary>
    public bool NeedsReason => !IsMicroStop && !HasReason;

    public bool IsOverdue(DateTimeOffset now) => NeedsReason && now > DueAt;

    public TimeSpan Duration(DateTimeOffset now) => (EndedAt ?? now) - StartedAt;

    public void Close(DateTimeOffset at, DowntimePolicy policy)
    {
        if (!IsOpen) return; // 멱등: 중복 재가동 이벤트
        if (at < StartedAt)
            throw new DomainException("downtime_end_before_start", "정지 종료가 시작보다 이릅니다.");
        EndedAt = at;
        IsMicroStop = !HasReason && at - StartedAt < policy.MicroStopThreshold;
    }

    public void RecordReason(ReasonCode reason, string by, DateTimeOffset at, string? comment = null)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (reason.Category != ReasonCategory.Downtime || !reason.IsActive)
            throw new DomainException("downtime_reason_category", $"{reason.Code} 는 사용할 수 있는 비가동 사유가 아닙니다.");
        ReasonCode = reason.Code;
        IsPlanned = reason.IsPlanned;
        IsUnclassifiedReason = reason.IsUnclassified;
        RecordedBy = Guard.NotBlank(by, "입력자");
        RecordedAt = at;
        Comment = comment;
        IsMicroStop = false;
        Raise(new DowntimeReasonRecorded(Id, EquipmentId, reason.Code, at > DueAt, at));
    }
}

/// <summary>
/// 설비 상태 변화 → 비가동 이벤트 열기/닫기. 상태 이벤트의 중복·순서 뒤바뀜에 견딘다.
/// (수집기가 같은 정지를 두 번 보내도 비가동은 1건)
/// </summary>
public sealed class DowntimeTracker
{
    private readonly DowntimePolicy _policy;
    private readonly Func<Guid> _newId;
    private readonly Dictionary<string, DowntimeEvent> _open = new(StringComparer.Ordinal);

    public DowntimeTracker(DowntimePolicy policy, Func<Guid> newId, IEnumerable<DowntimeEvent>? openEvents = null)
    {
        _policy = policy;
        _newId = newId;
        foreach (var e in openEvents ?? Enumerable.Empty<DowntimeEvent>())
            if (e.IsOpen) _open[e.EquipmentId] = e;
    }

    /// <summary>새로 열린 비가동이 있으면 돌려준다(저장 대상). 닫힌 것은 기존 객체가 갱신된다.</summary>
    public DowntimeEvent? OnStateChanged(string equipmentId, EquipmentState state, DateTimeOffset at)
    {
        _open.TryGetValue(equipmentId, out var open);
        if (state.IsDown())
        {
            if (open is not null) return null; // 이미 정지 중(알람→정비 전환 포함): 같은 비가동으로 본다
            var e = new DowntimeEvent(_newId(), equipmentId, state, at, _policy);
            _open[equipmentId] = e;
            return e;
        }
        if (open is not null && at >= open.StartedAt)
        {
            open.Close(at, _policy);
            _open.Remove(equipmentId);
        }
        return null;
    }

    public DowntimeEvent? OpenFor(string equipmentId) => _open.GetValueOrDefault(equipmentId);
}

/// <summary>비가동 사유 기록 지표(AS-02 KPI).</summary>
public sealed record DowntimeRecordingMetrics(
    int Eligible, int RecordedOnTime, int RecordedLate, int Missing, int MicroStops,
    double OnTimeRate, double RecordedRate, double UnclassifiedDurationRatio)
{
    /// <param name="events">기간 내 정지</param>
    /// <param name="now">평가 시각(기한이 지나지 않은 미입력은 Missing 이 아니라 대기)</param>
    public static DowntimeRecordingMetrics Calculate(IEnumerable<DowntimeEvent> events, DateTimeOffset now)
    {
        var list = events.ToList();
        var micro = list.Count(e => e.IsMicroStop);
        var eligible = list.Where(e => !e.IsMicroStop && (e.HasReason || now > e.DueAt)).ToList();
        var onTime = eligible.Count(e => e.HasReason && e.RecordedAt <= e.DueAt);
        var late = eligible.Count(e => e.HasReason && e.RecordedAt > e.DueAt);
        var missing = eligible.Count(e => !e.HasReason);
        var nonMicro = list.Where(e => !e.IsMicroStop).ToList();
        var total = nonMicro.Sum(e => e.Duration(now).TotalSeconds);
        var unclassified = nonMicro.Where(e => !e.HasReason || e.IsUnclassifiedReason).Sum(e => e.Duration(now).TotalSeconds);
        return new(eligible.Count, onTime, late, missing, micro,
            eligible.Count == 0 ? 1.0 : (double)onTime / eligible.Count,
            eligible.Count == 0 ? 1.0 : (double)(onTime + late) / eligible.Count,
            total == 0 ? 0.0 : unclassified / total);
    }
}
