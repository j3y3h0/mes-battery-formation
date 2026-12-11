using Mes.Domain.Common;
using Mes.Domain.Downtime;
using Mes.Domain.Monitoring;
using Mes.Domain.MasterData;

namespace Mes.Domain.Tests.Downtime;

public class DowntimeTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly ReasonCode Channel = new("DT-EQ-01", "DT-EQ", "채널 고장", ReasonCategory.Downtime);
    private static readonly ReasonCode Pm = new("DT-PM-01", "DT-PM", "예방보전", ReasonCategory.Downtime, isPlanned: true);
    private static readonly ReasonCode Etc = new("DT-ETC-99", "DT-ETC", "기타", ReasonCategory.Downtime, isUnclassified: true);
    private int _n;
    private DowntimeTracker NewTracker() => new(DowntimePolicy.Default, () => new Guid(++_n, 0, 0, new byte[8]));

    [Fact]
    public void 정지가_감지되면_사유_입력_요청_이벤트와_기한이_생긴다()
    {
        var t = NewTracker();
        var e = t.OnStateChanged("CHG-01", EquipmentState.Alarm, T)!;
        var req = Assert.IsType<DowntimeReasonRequested>(Assert.Single(e.DomainEvents));
        Assert.Equal(T.AddMinutes(30), req.DueAt);
        Assert.True(e.NeedsReason);
        Assert.False(e.IsOverdue(T.AddMinutes(30)));
        Assert.True(e.IsOverdue(T.AddMinutes(31)));
    }

    [Fact]
    public void 중복_정지와_알람에서_정비로_전환은_같은_비가동이다()
    {
        var t = NewTracker();
        var e = t.OnStateChanged("CHG-01", EquipmentState.Alarm, T);
        Assert.NotNull(e);
        Assert.Null(t.OnStateChanged("CHG-01", EquipmentState.Alarm, T.AddSeconds(1)));
        Assert.Null(t.OnStateChanged("CHG-01", EquipmentState.Maintenance, T.AddMinutes(5)));
        Assert.Null(t.OnStateChanged("CHG-01", EquipmentState.Running, T.AddMinutes(40)));
        Assert.Equal(TimeSpan.FromMinutes(40), e!.Duration(T.AddHours(5)));
        Assert.Null(t.OpenFor("CHG-01"));
        // 재가동 이벤트 중복은 무시
        Assert.Null(t.OnStateChanged("CHG-01", EquipmentState.Running, T.AddMinutes(41)));
        Assert.Equal(T.AddMinutes(40), e.EndedAt);
    }

    [Fact]
    public void 순서가_뒤바뀐_재가동_이벤트는_정지를_닫지_않는다()
    {
        var t = NewTracker();
        var e = t.OnStateChanged("CHG-01", EquipmentState.Alarm, T)!;
        t.OnStateChanged("CHG-01", EquipmentState.Running, T.AddSeconds(-5));
        Assert.True(e.IsOpen);
    }

    [Fact]
    public void 이분_미만_정지는_순간정지로_사유가_필요없다()
    {
        var t = NewTracker();
        var e = t.OnStateChanged("CHG-02", EquipmentState.Alarm, T)!;
        t.OnStateChanged("CHG-02", EquipmentState.Running, T.AddSeconds(119));
        Assert.True(e.IsMicroStop);
        Assert.False(e.NeedsReason);
        var e2 = t.OnStateChanged("CHG-02", EquipmentState.Alarm, T.AddMinutes(10))!;
        t.OnStateChanged("CHG-02", EquipmentState.Idle, T.AddMinutes(12));
        Assert.False(e2.IsMicroStop);
    }

    [Fact]
    public void 사유는_비가동_카테고리만_허용하고_계획정지_여부를_따른다()
    {
        var e = new DowntimeEvent(Guid.Empty, "CHG-01", EquipmentState.Maintenance, T, DowntimePolicy.Default);
        var defect = new ReasonCode("DF-CAP-01", "DF-CAP", "용량 미달", ReasonCategory.Defect);
        Assert.Equal("downtime_reason_category", Assert.Throws<DomainException>(() => e.RecordReason(defect, "op", T)).Code);
        e.RecordReason(Pm, "op1", T.AddMinutes(10));
        Assert.True(e.IsPlanned);
        Assert.False(Assert.IsType<DowntimeReasonRecorded>(e.DomainEvents.Last()).Late);
        Assert.Throws<DomainException>(() => e.Close(T.AddMinutes(-1), DowntimePolicy.Default));
    }

    [Fact]
    public void 기록률_지표()
    {
        var now = T.AddHours(10);
        DowntimeEvent Make(int startMin, int durMin)
        {
            var e = new DowntimeEvent(Guid.NewGuid(), "CHG-01", EquipmentState.Alarm, T.AddMinutes(startMin), DowntimePolicy.Default);
            e.Close(T.AddMinutes(startMin + durMin), DowntimePolicy.Default);
            return e;
        }
        var onTime = Make(0, 60); onTime.RecordReason(Channel, "op", T.AddMinutes(20));
        var late = Make(100, 30); late.RecordReason(Channel, "op", T.AddMinutes(200));
        var missing = Make(300, 30);
        var etc = Make(400, 60); etc.RecordReason(Etc, "op", T.AddMinutes(410));
        var micro = Make(500, 1);
        var pending = new DowntimeEvent(Guid.NewGuid(), "CHG-01", EquipmentState.Alarm, now.AddMinutes(-5), DowntimePolicy.Default);

        var m = DowntimeRecordingMetrics.Calculate(new[] { onTime, late, missing, etc, micro, pending }, now);
        Assert.Equal(4, m.Eligible);       // 순간정지·기한 전 미입력 제외
        Assert.Equal(2, m.RecordedOnTime); // onTime, etc
        Assert.Equal(1, m.RecordedLate);
        Assert.Equal(1, m.Missing);
        Assert.Equal(1, m.MicroStops);
        Assert.Equal(0.5, m.OnTimeRate, 9);
        Assert.Equal(0.75, m.RecordedRate, 9);
        // 미분류 = missing 30 + etc 60 + pending 5 = 95분 / 전체 60+30+30+60+5 = 185분
        Assert.Equal(95.0 / 185.0, m.UnclassifiedDurationRatio, 9);
    }

    [Fact]
    public void 정지가_없으면_기록률은_100퍼센트()
    {
        var m = DowntimeRecordingMetrics.Calculate(Array.Empty<DowntimeEvent>(), T);
        Assert.Equal(1.0, m.OnTimeRate);
        Assert.Equal(0.0, m.UnclassifiedDurationRatio);
    }

    [Fact]
    public void 저장된_열린_정지로_추적기를_복원한다()
    {
        var open = new DowntimeEvent(Guid.NewGuid(), "CHG-03", EquipmentState.Alarm, T, DowntimePolicy.Default);
        var t = new DowntimeTracker(DowntimePolicy.Default, Guid.NewGuid, new[] { open });
        Assert.Same(open, t.OpenFor("CHG-03"));
        Assert.Null(t.OnStateChanged("CHG-03", EquipmentState.Alarm, T.AddMinutes(1)));
    }
}
