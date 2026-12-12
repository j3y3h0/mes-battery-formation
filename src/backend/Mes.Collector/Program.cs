using Mes.Collector.Agent;
using Mes.Collector.Channels;
using Mes.Collector.Configuration;
using Mes.Collector.MesApi;
using Mes.Collector.Reliability;
using Mes.Domain.Common;

// 수집기(EAP, 19·20단계). 사용: dotnet run --project src/backend/Mes.Collector -- [설정 파일 경로] [--status | --requeue-dead]
//   --status       : 버퍼 대기·실패 큐(사유 포함)·체크포인트 출력 후 종료(RUNBOOK '수집기 끊김')
//   --requeue-dead : 실패 큐를 본 큐 뒤로 옮기고 종료. 수집기가 실행 중이면(버퍼 잠금) 75 로 거부
// 흐름: 설비 폴링 → 디스크 버퍼(저장=수락, 설비 ACK) → 전송 루프(순서 보장, 실패 큐) → MES
var command = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal));
var positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
var path = positional.Length > 0 ? positional[0] : Path.Combine(AppContext.BaseDirectory, "config", "collector.F1.json");
var cfg = CollectorConfig.Load(path);
var mesUrl = Environment.GetEnvironmentVariable("MES_BASE_URL") ?? cfg.MesBaseUrl;
using var http = new HttpClient { BaseAddress = new Uri(mesUrl), Timeout = TimeSpan.FromMilliseconds(cfg.RequestTimeoutMs) };
var token = Environment.GetEnvironmentVariable("MES_COLLECTOR_TOKEN"); // 서비스 계정 토큰(커밋 금지, 환경변수로만)
if (!string.IsNullOrEmpty(token)) http.DefaultRequestHeaders.Authorization = new("Bearer", token);
var mes = new HttpMesGateway(http);
var bufferDir = Environment.GetEnvironmentVariable("COLLECTOR_BUFFER_DIR") ?? cfg.BufferDirectory;
if (command is not null and not "--status" and not "--requeue-dead")
{
    Console.Error.WriteLine($"알 수 없는 옵션 {command} (--status, --requeue-dead)");
    return 64;
}
// 버퍼에 쓰는 실행(수집기 본체, --requeue-dead)은 버퍼 순번을 읽기 전에 독점 잠금을 잡는다. --status 는 읽기만 하므로 잠금 없이.
using var bufferLock = command == "--status" ? null : CollectorOps.TryLockBuffer(bufferDir);
if (command != "--status" && bufferLock is null)
{
    Console.Error.WriteLine($"다른 수집기 또는 운영 명령이 이 버퍼를 쓰는 중({CollectorOps.LockPath(bufferDir)}). 그 프로세스를 멈춘 뒤 다시 실행");
    return 75; // EX_TEMPFAIL
}
var buffer = new DiskBufferSink(bufferDir, mes, new BufferOptions { MaxPending = cfg.MaxPending });
if (bufferLock is not null && buffer.RemoveStaleTempFiles() is var removed and > 0)
    Console.Error.WriteLine($"쓰다 만 버퍼 임시 파일 {removed}개 정리");
if (command == "--status")
{
    Console.Write(CollectorOps.Status(buffer, bufferDir));
    return buffer.DeadLetters > 0 ? 2 : 0;
}
if (command == "--requeue-dead")
{
    Console.WriteLine($"requeued={await buffer.RequeueDeadLettersAsync(CancellationToken.None)}");
    return 0;
}
var checkpoints = new FileCheckpointStore(CollectorOps.CheckpointPath(bufferDir));
var seed = Environment.ProcessId; // 지터용(재현 불필요)
void Log(string m) => Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {m}");

var agents = cfg.Equipment.Select(e =>
{
    IEquipmentChannel ch = e.Protocol switch
    {
        "modbus" => new ModbusEquipmentChannel(e, cfg.TagMapFor(e)),
        "opcua" => new OpcUaEquipmentChannel(e, cfg.TagMapFor(e), Path.Combine(bufferDir, "pki")),
        _ => throw new NotSupportedException($"{e.Id}: 프로토콜 {e.Protocol} 미지원"),
    };
    return new EquipmentAgent(e.Id, e.Type, ch, buffer, mes, SystemClock.Instance, cfg.OfflineAfterFailures, 0, checkpoints)
    {
        Log = Log,
        Backoff = new BackoffPolicy(TimeSpan.FromMilliseconds(cfg.ReconnectInitialMs), TimeSpan.FromMilliseconds(cfg.ReconnectMaxMs), 0.2,
            new SeededRandom(SeededRandom.Derive(seed, e.Id))),
    };
}).ToList();
Log($"collector: {agents.Count} equipment → {mesUrl}, buffer={Path.GetFullPath(bufferDir)} pending={buffer.Pending} dead={buffer.DeadLetters}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var loops = agents.Select(async a =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(cfg.PollIntervalMs));
    try
    {
        while (await timer.WaitForNextTickAsync(cts.Token)) await a.PollOnceAsync(cts.Token);
    }
    catch (OperationCanceledException)
    {
    }
}).ToList();

// 전송 루프: 비우다 막히면(MES 장애) 백오프
loops.Add(Task.Run(async () =>
{
    var backoff = new BackoffPolicy(TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30), 0.2, new SeededRandom(seed));
    var failures = 0;
    try
    {
        while (!cts.IsCancellationRequested)
        {
            var before = buffer.Pending;
            var sent = await buffer.DrainAsync(cts.Token, max: 500);
            if (before > 0 && sent == 0 && buffer.Pending > 0)
            {
                failures++;
                await Task.Delay(backoff.Delay(failures), cts.Token);
            }
            else
            {
                failures = 0;
                await Task.Delay(sent == 0 ? 200 : 0, cts.Token);
            }
        }
    }
    catch (OperationCanceledException)
    {
    }
}));

// 상태 한 줄(1분마다): 로그 수집기에서 pending/dead 추이를 본다(32단계 관측성 — 수집기 쪽)
loops.Add(Task.Run(async () =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
    try
    {
        while (await timer.WaitForNextTickAsync(cts.Token))
            Log($"status pending={buffer.Pending} dead={buffer.DeadLetters} offline={agents.Count(a => a.IsOffline)}");
    }
    catch (OperationCanceledException)
    {
    }
}));
// 하트비트(report §5-4): MES 운영 지표에 버퍼 대기·실패 큐가 보이게. 실패하면 로그만 남기고 다음 주기에(이벤트 전송과 무관)
loops.Add(Task.Run(async () =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, cfg.HeartbeatSeconds)));
    try
    {
        while (await timer.WaitForNextTickAsync(cts.Token))
        {
            try
            {
                await mes.SendHeartbeatAsync(CollectorHeartbeat.Build(cfg.CollectorId, buffer, agents.Count, agents.Count(a => a.IsOffline), SystemClock.Instance.UtcNow), cts.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or MesRejectedException or TaskCanceledException && !cts.IsCancellationRequested)
            {
                Log($"heartbeat 실패: {ex.Message}");
            }
        }
    }
    catch (OperationCanceledException)
    {
    }
}));
await Task.WhenAll(loops);
return 0;
