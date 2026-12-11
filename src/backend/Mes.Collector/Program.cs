using Mes.Collector.Agent;
using Mes.Collector.Channels;
using Mes.Collector.Configuration;
using Mes.Collector.MesApi;
using Mes.Collector.Reliability;
using Mes.Domain.Common;

// 수집기(EAP, 19·20단계). 사용: dotnet run --project src/backend/Mes.Collector -- [설정 파일 경로]
// 흐름: 설비 폴링 → 디스크 버퍼(저장=수락, 설비 ACK) → 전송 루프(순서 보장, 실패 큐) → MES
var path = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "config", "collector.F1.json");
var cfg = CollectorConfig.Load(path);
var mesUrl = Environment.GetEnvironmentVariable("MES_BASE_URL") ?? cfg.MesBaseUrl;
using var http = new HttpClient { BaseAddress = new Uri(mesUrl), Timeout = TimeSpan.FromMilliseconds(cfg.RequestTimeoutMs) };
var token = Environment.GetEnvironmentVariable("MES_COLLECTOR_TOKEN"); // 서비스 계정 토큰(커밋 금지, 환경변수로만)
if (!string.IsNullOrEmpty(token)) http.DefaultRequestHeaders.Authorization = new("Bearer", token);
var mes = new HttpMesGateway(http);
var bufferDir = Environment.GetEnvironmentVariable("COLLECTOR_BUFFER_DIR") ?? cfg.BufferDirectory;
var buffer = new DiskBufferSink(bufferDir, mes, new BufferOptions { MaxPending = cfg.MaxPending });
var checkpoints = new FileCheckpointStore(Path.Combine(bufferDir, "checkpoint.json"));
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
await Task.WhenAll(loops);
