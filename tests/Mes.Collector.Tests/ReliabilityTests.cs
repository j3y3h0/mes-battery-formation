using Mes.Collector.Agent;
using Mes.Collector.MesApi;
using Mes.Collector.Reliability;
using Mes.Contracts;
using Mes.Domain.Common;
using Mes.Domain.Monitoring;
using Mes.Equipment.Protocols;
using Mes.Equipment.Simulator.Plant;
using Mes.Equipment.Simulator.Plc;

namespace Mes.Collector.Tests;

/// <summary>
/// 20단계: 장애 재현 테스트(구현보다 먼저 작성). 각 테스트 이름 = 장애 시나리오 = RUNBOOK 항목(33단계).
/// </summary>
public class ReliabilityTests
{
    private static string NewDir(string name) =>
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "test-buffers", $"{name}-{Environment.ProcessId}-{Interlocked.Increment(ref _n)}")).FullName;

    private static int _n;

    private static EquipmentEventDto Evt(int i, string eq = "CHG-01") =>
        new($"{eq}:StateChanged:{i}@0", eq, EquipmentEventType.StateChanged, SimHarness.T0.AddSeconds(i), null, i, State: i % 2);

    private static PlantOptions NoFaults() => new()
    {
        Seed = 42,
        Equipment = PlcOptions.F1Line().Select(o => o with { FaultRatePerHour = 0, MicroStopRatePerHour = 0 }).ToList(),
    };

    // ───────── 디스크 버퍼 ─────────

    [Fact]
    public async Task MES_장애중_이벤트는_디스크에_쌓였다가_복구후_순서대로_전송된다()
    {
        var mes = new FakeMes { Down = true };
        var buf = new DiskBufferSink(NewDir("order"), mes, new BufferOptions());
        for (var i = 1; i <= 5; i++) await buf.SubmitAsync(Evt(i), default);
        Assert.Equal(0, await buf.DrainAsync(default));
        Assert.Equal(5, buf.Pending);
        mes.Down = false;
        Assert.Equal(5, await buf.DrainAsync(default));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, mes.Events.Select(e => e.Sequence));
        Assert.Equal(0, buf.Pending);
    }

    [Fact]
    public async Task 하트비트는_버퍼_대기와_가장_오래된_미전송_나이를_담는다()
    {
        var buf = new DiskBufferSink(NewDir("heartbeat"), new FakeMes { Down = true }, new BufferOptions());
        var empty = CollectorHeartbeat.Build("COL-F1", buf, 8, 0, SimHarness.T0);
        Assert.Equal((0, 0, (double?)null), (empty.BufferPending, empty.BufferDeadLetters, empty.OldestPendingSeconds));
        for (var i = 1; i <= 3; i++) await buf.SubmitAsync(Evt(i), default); // 발생 T0+1s, +2s, +3s
        var hb = CollectorHeartbeat.Build("COL-F1", buf, 8, 2, SimHarness.T0.AddSeconds(61));
        Assert.Equal(3, hb.BufferPending);
        Assert.Equal(60, hb.OldestPendingSeconds);
        Assert.Equal((8, 2), (hb.EquipmentTotal, hb.EquipmentOffline));
    }

    [Fact]
    public async Task 수집기_프로세스가_죽어도_버퍼의_이벤트는_재시작후_전송된다()
    {
        var dir = NewDir("crash");
        var mes = new FakeMes { Down = true };
        var first = new DiskBufferSink(dir, mes, new BufferOptions());
        for (var i = 1; i <= 3; i++) await first.SubmitAsync(Evt(i), default);
        // 프로세스 종료(인스턴스 폐기) 후 같은 디렉터리로 재시작
        mes.Down = false;
        var second = new DiskBufferSink(dir, mes, new BufferOptions());
        Assert.Equal(3, second.Pending);
        await second.SubmitAsync(Evt(4), default);
        Assert.Equal(4, await second.DrainAsync(default));
        Assert.Equal(new long[] { 1, 2, 3, 4 }, mes.Events.Select(e => e.Sequence));
    }

    [Fact]
    public async Task 전송_직후_삭제_전에_죽어_재전송돼도_MES가_중복으로_거른다()
    {
        var dir = NewDir("redeliver");
        var mes = new FakeMes();
        var buf = new DiskBufferSink(dir, mes, new BufferOptions { SimulateCrashAfterSend = true });
        await buf.SubmitAsync(Evt(1), default);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => buf.DrainAsync(default));
        var restarted = new DiskBufferSink(dir, mes, new BufferOptions());
        Assert.Equal(1, await restarted.DrainAsync(default));
        Assert.Single(mes.Events);
        Assert.Single(mes.Duplicates); // at-least-once 전송 + 멱등 처리 = 효과적으로 한 번
    }

    [Fact]
    public async Task 쓰다_만_버퍼_파일은_무시한다()
    {
        var dir = NewDir("torn");
        var mes = new FakeMes();
        var buf = new DiskBufferSink(dir, mes, new BufferOptions());
        await buf.SubmitAsync(Evt(1), default);
        File.WriteAllText(Path.Combine(dir, "000000000099.json.tmp"), "{\"idempotencyKey\":"); // 원자적 rename 전 크래시
        var restarted = new DiskBufferSink(dir, mes, new BufferOptions());
        Assert.Equal(1, restarted.Pending);
        Assert.Equal(1, await restarted.DrainAsync(default));
        Assert.Equal(1, restarted.RemoveStaleTempFiles()); // 다듬기(장애): 재시작 때 정리(디스크 부족 장애 뒤 공간 회수)
        Assert.False(File.Exists(Path.Combine(dir, "000000000099.json.tmp")));
    }

    /// <summary>다듬기(장애): 디스크 부족 등으로 버퍼 기록이 실패하면 쓰다 만 임시 파일을 남기지 않는다(부족한 공간을 더 잡아먹지 않게).</summary>
    [Fact]
    public async Task 버퍼_기록이_실패하면_임시_파일을_남기지_않고_대기_수도_그대로다()
    {
        var dir = NewDir("writefail");
        var buf = new DiskBufferSink(dir, new FakeMes(), new BufferOptions());
        File.WriteAllText(Path.Combine(dir, "000000000001.json"), "{}"); // 이름 충돌로 rename 실패를 재현(쓰기는 끝난 뒤 실패)
        await Assert.ThrowsAnyAsync<IOException>(() => buf.SubmitAsync(Evt(1), default));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Assert.Equal(0, buf.Pending);
    }

    /// <summary>다듬기(장애): 버퍼 기록 실패(IOException)는 배압과 같게 — ACK 하지 않아 PLC 가 결과를 붙들고, 복구되면 이어서 보낸다.</summary>
    [Fact]
    public async Task 버퍼_기록이_실패하면_ACK하지_않고_복구후_이어서_보낸다()
    {
        var mes = new FakeMes();
        var sink = new FailingSink(new DirectSink(mes));
        await using var h = new SimHarness(mes, NoFaults(), sink: sink, only: new[] { "CHG-01" });
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1));
        Assert.Equal(EquipmentState.Running, h.Plc("CHG-01").State);
        sink.Fail = true; // 디스크 부족
        await h.RunAsync(TimeSpan.FromHours(7), TimeSpan.FromMinutes(10));
        Assert.Equal(EquipmentState.Completed, h.Plc("CHG-01").State);
        Assert.Equal(0u, h.Plc("CHG-01").Bank.Get32(RegisterMap.ResultAck));
        Assert.Empty(mes.Of("CHG-01", EquipmentEventType.CycleCompleted));
        Assert.False(h.Agents["CHG-01"].IsOffline); // 설비 통신은 정상 — Offline 으로 오판하지 않음
        sink.Fail = false;
        for (var i = 0; i < 3; i++) await h.PollAllAsync();
        Assert.Equal(1u, h.Plc("CHG-01").Bank.Get32(RegisterMap.ResultAck));
        Assert.Single(mes.Of("CHG-01", EquipmentEventType.CycleCompleted));
    }

    private sealed class FailingSink(IEventSink inner) : IEventSink
    {
        public bool Fail { get; set; }

        public Task SubmitAsync(EquipmentEventDto e, CancellationToken ct) =>
            Fail ? throw new IOException("No space left on device") : inner.SubmitAsync(e, ct);
    }

    [Fact]
    public async Task MES가_거절한_이벤트는_실패_큐로_빼고_뒤의_이벤트는_막지_않는다()
    {
        var mes = new RejectingMes(rejectSequence: 2);
        var dir = NewDir("poison");
        var buf = new DiskBufferSink(dir, mes, new BufferOptions());
        for (var i = 1; i <= 3; i++) await buf.SubmitAsync(Evt(i), default);
        Assert.Equal(2, await buf.DrainAsync(default));
        Assert.Equal(new long[] { 1, 3 }, mes.Accepted.Select(e => e.Sequence));
        Assert.Equal(1, buf.DeadLetters);
        var dead = Assert.Single(buf.ListDeadLetters());
        Assert.Equal(2, dead.Event.Sequence);
        Assert.Contains("422", dead.Error, StringComparison.Ordinal);
        // 원인 수정 후 재처리(27단계 재처리 API 와 같은 개념)
        mes.RejectSequence = -1;
        Assert.Equal(1, await buf.RequeueDeadLettersAsync(default));
        Assert.Equal(1, await buf.DrainAsync(default));
        Assert.Equal(0, buf.DeadLetters);
    }

    /// <summary>34단계 데모 실행에서 발견: 체크포인트 파일을 버퍼 폴더에 두자 버퍼가 그것을 '보낼 이벤트'로 읽어 MES 에 보냄(404 → 실패 큐로 옮겨져 체크포인트 유실, 대기 수 음수), 재시작 때는 파일 이름 파싱 예외.</summary>
    [Fact]
    public async Task 버퍼_폴더의_이벤트가_아닌_파일은_보내지도_세지도_않는다()
    {
        var dir = NewDir("foreign");
        await File.WriteAllTextAsync(Path.Combine(dir, "checkpoint.json"), "{\"CHG-01\":48}");
        await File.WriteAllTextAsync(Path.Combine(dir, "notes.json"), "{}");
        var mes = new FakeMes();
        var buf = new DiskBufferSink(dir, mes, new BufferOptions()); // 재시작 상황: 생성자에서 예외 없어야
        Assert.Equal(0, buf.Pending);
        await buf.SubmitAsync(Evt(1), default);
        Assert.Equal(1, await buf.DrainAsync(default));
        Assert.Equal((0, 0), (buf.Pending, buf.DeadLetters));
        Assert.Equal(new long[] { 1 }, mes.Events.Select(e => e.Sequence));
        Assert.True(File.Exists(Path.Combine(dir, "checkpoint.json")));
        Assert.Equal(Path.Combine(dir, "state", "checkpoint.json"), CollectorOps.CheckpointPath(dir));
    }

    [Fact]
    public async Task 운영명령_status는_실패큐_사유와_설비를_보여준다()
    {
        var mes = new RejectingMes(rejectSequence: 2);
        var dir = NewDir("status");
        var buf = new DiskBufferSink(dir, mes, new BufferOptions());
        for (var i = 1; i <= 3; i++) await buf.SubmitAsync(Evt(i), default);
        await buf.DrainAsync(default);
        var text = CollectorOps.Status(buf, dir);
        Assert.Contains("pending=0 dead=1", text, StringComparison.Ordinal);
        Assert.Contains("dead ", text, StringComparison.Ordinal);
        Assert.Contains("CHG-01 StateChanged", text, StringComparison.Ordinal);
        Assert.Contains("key=CHG-01:StateChanged:2@0", text, StringComparison.Ordinal);
        Assert.Contains("422", text, StringComparison.Ordinal);
        Assert.Contains("checkpoint=(없음)", text, StringComparison.Ordinal);
        Assert.Equal(1, text.Split('\n').Count(l => l.StartsWith("  dead ", StringComparison.Ordinal)));
    }

    /// <summary>다듬기(장애): 수집기가 도는 중에 --requeue-dead 를 돌리면 두 프로세스가 같은 순번 파일을 만들 수 있다. RUNBOOK 의 "멈추고 실행" 을 잠금으로 강제.</summary>
    [Fact]
    public void 수집기가_버퍼를_잡고_있으면_운영명령은_잠금을_얻지_못한다()
    {
        var dir = NewDir("lock");
        using (var running = CollectorOps.TryLockBuffer(dir))
        {
            Assert.NotNull(running);
            Assert.True(File.Exists(CollectorOps.LockPath(dir)));
            Assert.Null(CollectorOps.TryLockBuffer(dir)); // 두 번째(운영 명령)는 실패
        }
        using var after = CollectorOps.TryLockBuffer(dir); // 수집기가 멈추면 다시 얻는다
        Assert.NotNull(after);
    }

    [Fact]
    public async Task 잠금_파일은_버퍼가_보낼_이벤트로_읽지_않는다()
    {
        var mes = new FakeMes();
        var dir = NewDir("lockfile");
        using var held = CollectorOps.TryLockBuffer(dir);
        var buf = new DiskBufferSink(dir, mes, new BufferOptions());
        Assert.Equal(0, buf.Pending);
        Assert.Equal(0, await buf.DrainAsync(default));
    }

    [Fact]
    public async Task 버퍼가_가득_차면_수락을_거부해_설비_쪽으로_배압이_걸린다()
    {
        var mes = new FakeMes { Down = true };
        var buf = new DiskBufferSink(NewDir("full"), mes, new BufferOptions { MaxPending = 3 });
        for (var i = 1; i <= 3; i++) await buf.SubmitAsync(Evt(i), default);
        await Assert.ThrowsAsync<BufferFullException>(() => buf.SubmitAsync(Evt(4), default));
        Assert.Equal(1, buf.Rejected);
    }

    [Fact]
    public async Task 배압이_걸리면_수집기는_ACK하지_않고_PLC는_결과를_붙들고_있다()
    {
        var mes = new FakeMes();
        var buf = new DiskBufferSink(NewDir("bp"), mes, new BufferOptions { MaxPending = 1 });
        await using var h = new SimHarness(mes, NoFaults(), sink: buf, only: new[] { "CHG-01" });
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1), async _ => await buf.DrainAsync(default));
        Assert.Equal(EquipmentState.Running, h.Plc("CHG-01").State);
        mes.Down = true;
        await buf.SubmitAsync(Evt(999, "OCV-01"), default); // 다른 설비 이벤트가 버퍼를 채운 상태
        await h.RunAsync(TimeSpan.FromHours(7), TimeSpan.FromMinutes(10));
        Assert.Equal(EquipmentState.Completed, h.Plc("CHG-01").State);
        Assert.Equal(0u, h.Plc("CHG-01").Bank.Get32(RegisterMap.ResultAck));
        Assert.True(buf.Rejected > 0);
        mes.Down = false;
        for (var i = 0; i < 5; i++)
        {
            await buf.DrainAsync(default);
            await h.PollAllAsync();
        }
        Assert.Equal(1u, h.Plc("CHG-01").Bank.Get32(RegisterMap.ResultAck));
        Assert.Single(mes.Of("CHG-01", EquipmentEventType.CycleCompleted));
    }

    [Fact]
    public async Task 디스크_버퍼에_기록되면_MES가_죽어있어도_ACK해서_설비가_멈추지_않는다()
    {
        var mes = new FakeMes();
        var buf = new DiskBufferSink(NewDir("ack"), mes, new BufferOptions());
        await using var h = new SimHarness(mes, NoFaults(), sink: buf, only: new[] { "CHG-01" });
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
        await buf.DrainAsync(default);
        mes.Down = true; // 시작 허가 이후 MES 장애
        await h.RunAsync(TimeSpan.FromHours(7), TimeSpan.FromMinutes(10));
        Assert.Equal(1u, h.Plc("CHG-01").Bank.Get32(RegisterMap.ResultAck)); // 저장=수락
        Assert.NotEqual(EquipmentState.Completed, h.Plc("CHG-01").State);
        mes.Down = false;
        await buf.DrainAsync(default);
        Assert.Equal(32, Assert.Single(mes.Of("CHG-01", EquipmentEventType.CycleCompleted)).Cells!.Count);
    }

    // ───────── 재연결 백오프 ─────────

    [Fact]
    public void 백오프는_지수로_늘고_상한에서_멈추며_지터는_시드로_재현된다()
    {
        var p = new BackoffPolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), jitter: 0, random: new SeededRandom(1));
        Assert.Equal(new double[] { 1, 2, 4, 8, 16, 30, 30 }, Enumerable.Range(1, 7).Select(a => p.Delay(a).TotalSeconds));
        var j1 = new BackoffPolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), jitter: 0.2, random: new SeededRandom(7));
        var j2 = new BackoffPolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), jitter: 0.2, random: new SeededRandom(7));
        var a = Enumerable.Range(1, 6).Select(x => j1.Delay(x)).ToList();
        Assert.Equal(a, Enumerable.Range(1, 6).Select(x => j2.Delay(x)));
        Assert.All(a.Zip(new double[] { 1, 2, 4, 8, 16, 30 }), x => Assert.InRange(x.First.TotalSeconds, x.Second * 0.8, x.Second * 1.2));
    }

    [Fact]
    public async Task 설비가_죽어있으면_백오프_간격으로만_재연결을_시도한다()
    {
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults(), only: new[] { "OCV-01" });
        var agent = h.NewAgent("OCV-01");
        agent.Backoff = new BackoffPolicy(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60), jitter: 0, random: new SeededRandom(1));
        h.Agents["OCV-01"] = agent;
        h.Servers["OCV-01"].Paused = true;
        // 5초마다 폴링 5분: 백오프 없으면 60번 시도, 있으면 10,20,40,60,60,60... ≈ 7번
        await h.RunAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(5));
        Assert.InRange(agent.Stats.ConnectAttempts, 5, 9);
        h.Servers["OCV-01"].Paused = false;
        await h.RunAsync(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(5));
        Assert.False(agent.IsOffline);
        Assert.Equal(0, agent.ConsecutiveFailures);
    }

    // ───────── 체크포인트 ─────────

    [Fact]
    public async Task 체크포인트가_있으면_재시작후_재동기화나_중복_전송이_없다()
    {
        var dir = NewDir("ckpt");
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults(), only: new[] { "CHG-01" });
        var store = new FileCheckpointStore(Path.Combine(dir, "checkpoint.json"));
        h.Agents["CHG-01"] = h.NewAgent("CHG-01", checkpoints: store);
        h.Plant.EnqueueTray("T0001");
        await h.RunAsync(TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(1));
        var before = mes.Events.Count;
        var lastSeq = h.Agents["CHG-01"].LastSeq;
        Assert.Equal(lastSeq, new FileCheckpointStore(Path.Combine(dir, "checkpoint.json")).Load("CHG-01"));

        h.Agents["CHG-01"] = h.NewAgent("CHG-01", checkpoints: new FileCheckpointStore(Path.Combine(dir, "checkpoint.json")));
        await h.PollAllAsync();
        Assert.Equal(before, mes.Events.Count);
        Assert.Empty(mes.Duplicates);
    }

    // ───────── 시계 오차 ─────────

    [Fact]
    public async Task 설비_시계가_중간에_바뀌어도_보정값이_따라간다()
    {
        var mes = new FakeMes();
        await using var h = new SimHarness(mes, NoFaults(), only: new[] { "OCV-01" });
        await h.RunAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.Zero, h.Agents["OCV-01"].Clock.Offset);
        h.Plc("OCV-01").SetClockSkew(TimeSpan.FromMinutes(-10)); // 정비원이 설비 시계를 잘못 맞춤
        await h.RunAsync(TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromMinutes(-10), h.Agents["OCV-01"].Clock.Offset);
        Assert.Equal(1, h.Agents["OCV-01"].Clock.JumpsDetected);
    }
}

/// <summary>특정 시퀀스 이벤트를 422 로 거절하는 MES.</summary>
public sealed class RejectingMes : IMesGateway
{
    public RejectingMes(long rejectSequence) => RejectSequence = rejectSequence;

    public long RejectSequence { get; set; }
    public List<EquipmentEventDto> Accepted { get; } = new();

    public Task<EquipmentEventResult> SendEventAsync(EquipmentEventDto e, CancellationToken ct)
    {
        if (e.Sequence == RejectSequence) throw new MesRejectedException(422, "validation: State 범위 밖");
        Accepted.Add(e);
        return Task.FromResult(new EquipmentEventResult(e.IdempotencyKey, EventHandleOutcome.Processed));
    }

    public Task<StartPermitResponse> RequestStartPermitAsync(StartPermitRequest req, CancellationToken ct) =>
        Task.FromResult(new StartPermitResponse(true, Array.Empty<string>(), 1));

    public Task<MeasurementBatchResult> SendMeasurementsAsync(MeasurementBatchDto batch, CancellationToken ct) =>
        throw new MesRejectedException(404, "tray not found");
}
