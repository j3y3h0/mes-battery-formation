using Mes.Domain.Common;
using Mes.Domain.Monitoring;

namespace Mes.Domain.Tests.Monitoring;

public class AlarmManagerTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly AlarmDefinition[] Defs =
    {
        new("CHG_OVERTEMP", AlarmSeverity.Critical, "챔버 과온", IsRootCause: true),
        new("CHG_CH_VOLT_DEV", AlarmSeverity.Warning, "채널 전압 편차"),
        new("CHG_CH_CURR_DEV", AlarmSeverity.Warning, "채널 전류 편차"),
        new("DOOR_OPEN", AlarmSeverity.Info, "도어 열림"),
        new("COMM_LOSS", AlarmSeverity.Critical, "통신 두절", IsRootCause: true),
    };

    private int _n;
    private AlarmManager New() => new(Defs, AlarmPolicy.Default, () => new Guid(++_n, 0, 0, new byte[8]));

    [Fact]
    public void 같은_알람_반복은_한건으로_카운트만_증가()
    {
        var m = New();
        Assert.True(m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T).ShouldNotify);
        for (var i = 1; i <= 20; i++)
            Assert.Equal(AlarmOutcome.Duplicate, m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T.AddSeconds(i)).Outcome);
        var a = Assert.Single(m.Alarms);
        Assert.Equal(21, a.Count);
        Assert.Equal(T.AddSeconds(20), a.LastOccurredAt);
        // 다른 설비는 별개
        Assert.True(m.Raise("CHG-02", "CHG_CH_VOLT_DEV", T).ShouldNotify);
    }

    [Fact]
    public void 해제_직후_재발은_채터링으로_재개_창_밖이면_새_알람()
    {
        var m = New();
        m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T);
        m.Clear("CHG-01", "CHG_CH_VOLT_DEV", T.AddSeconds(10));
        Assert.Equal(AlarmOutcome.Reopened, m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T.AddSeconds(30)).Outcome);
        m.Clear("CHG-01", "CHG_CH_VOLT_DEV", T.AddSeconds(40));
        Assert.Equal(AlarmOutcome.New, m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T.AddSeconds(200)).Outcome);
        Assert.Equal(2, m.Alarms.Count);
    }

    [Fact]
    public void 원인_알람_뒤_30초_안의_연쇄_알람은_묶이고_알리지_않는다()
    {
        var m = New();
        var root = m.Raise("CHG-01", "CHG_OVERTEMP", T);
        Assert.True(root.ShouldNotify);
        var c1 = m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T.AddSeconds(5));
        var c2 = m.Raise("CHG-01", "CHG_CH_CURR_DEV", T.AddSeconds(29));
        var late = m.Raise("CHG-01", "CHG_CH_CURR_DEV", T.AddSeconds(31)); // c2 활성 중 → 중복
        var other = m.Raise("CHG-02", "CHG_CH_VOLT_DEV", T.AddSeconds(5)); // 다른 설비는 묶지 않음
        Assert.Equal(AlarmOutcome.Grouped, c1.Outcome);
        Assert.Equal(AlarmOutcome.Grouped, c2.Outcome);
        Assert.Equal(root.Alarm.Id, c1.Alarm.ParentId);
        Assert.Equal(AlarmOutcome.Duplicate, late.Outcome);
        Assert.Equal(AlarmOutcome.New, other.Outcome);
        Assert.Equal(AlarmOutcome.New, m.Raise("CHG-01", "COMM_LOSS", T.AddSeconds(6)).Outcome); // 원인 알람끼리는 묶지 않음

        // 원인 조치 → 자식도 종료
        Assert.Equal("alarm_ack_required", Assert.Throws<DomainException>(() => m.RecordAction(root.Alarm.Id, "maint", "냉각팬 교체", T.AddMinutes(10))).Code);
        root.Alarm.Acknowledge("op1", T.AddMinutes(1));
        m.RecordAction(root.Alarm.Id, "maint", "냉각팬 교체", T.AddMinutes(10));
        Assert.Equal(AlarmState.Closed, c1.Alarm.State);
        Assert.Contains("원인 알람", c2.Alarm.ActionNote);
    }

    [Fact]
    public void 원인_알람이_31초_지나면_묶지_않는다()
    {
        var m = New();
        m.Raise("CHG-01", "CHG_OVERTEMP", T);
        Assert.Equal(AlarmOutcome.New, m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T.AddSeconds(31)).Outcome);
    }

    [Fact]
    public void 정보_등급과_미정의_코드()
    {
        var m = New();
        Assert.Equal(AlarmOutcome.InfoOnly, m.Raise("CHG-01", "DOOR_OPEN", T).Outcome);
        var u = m.Raise("CHG-01", "WHAT_IS_THIS", T);
        Assert.Equal(AlarmSeverity.Warning, u.Alarm.Severity);
        Assert.True(u.ShouldNotify);
    }

    [Fact]
    public void 확인과_조치_기록()
    {
        var m = New();
        var a = m.Raise("CHG-01", "CHG_CH_VOLT_DEV", T).Alarm;
        a.Acknowledge("op1", T.AddMinutes(2));
        a.Acknowledge("op2", T.AddMinutes(3)); // 멱등: 최초 확인자 유지
        Assert.Equal("op1", a.AcknowledgedBy);
        Assert.Equal(AlarmState.Acknowledged, a.State);
        m.RecordAction(a.Id, "maint", "프로브 청소", T.AddMinutes(20));
        Assert.Equal(AlarmState.Closed, a.State);
        Assert.Throws<DomainException>(() => a.Acknowledge("x", T));
        Assert.Throws<DomainException>(() => a.RecordAction("x", "y", T));
        Assert.Throws<NotFoundException>(() => m.Get(Guid.Empty));
        // 경고 알람은 확인 없이도 조치 기록 가능
        var w = m.Raise("CHG-03", "CHG_CH_VOLT_DEV", T).Alarm;
        m.RecordAction(w.Id, "maint", "점검", T);
        Assert.Empty(m.Standing);
    }

    [Fact]
    public void 알람_홍수_지표_원시대비_관리후()
    {
        var m = New();
        var rawTimes = new List<DateTimeOffset>();
        var notified = new List<DateTimeOffset>();
        // 10분 동안 매 20초 같은 편차 알람(30건) + 과온 연쇄 5건
        for (var i = 0; i < 30; i++)
        {
            var at = T.AddSeconds(i * 20);
            rawTimes.Add(at);
            if (m.Raise("CHG-01", "CHG_CH_VOLT_DEV", at).ShouldNotify) notified.Add(at);
        }
        var root = m.Raise("CHG-02", "CHG_OVERTEMP", T.AddMinutes(1));
        rawTimes.Add(T.AddMinutes(1));
        notified.Add(T.AddMinutes(1));
        foreach (var s in new[] { 2, 4, 6, 8, 10 })
        {
            var at = T.AddMinutes(1).AddSeconds(s);
            rawTimes.Add(at);
            if (m.Raise("CHG-02", s % 4 == 0 ? "CHG_CH_CURR_DEV" : "CHG_CH_VOLT_DEV", at).ShouldNotify) notified.Add(at);
        }
        root.Alarm.Acknowledge("op1", T.AddMinutes(4));

        var raw = AlarmFloodMetrics.Calculate(rawTimes, m.Alarms, T, T.AddMinutes(20));
        var managed = AlarmFloodMetrics.Calculate(notified, m.Alarms, T, T.AddMinutes(20));
        Assert.Equal(36, raw.Annunciated);
        Assert.Equal(36, raw.PeakPer10Min);
        Assert.Equal(0.5, raw.FloodTimeRatio);
        Assert.Equal(2, managed.Annunciated);
        Assert.Equal(0, managed.FloodTimeRatio);
        Assert.Equal(3.0, managed.CriticalAckMinutesAvg!.Value, 9);
        Assert.Equal("CHG_CH_VOLT_DEV", managed.TopBadActors[0].Code);
        Assert.Equal(30 + 3, managed.TopBadActors[0].Count);
    }
}
